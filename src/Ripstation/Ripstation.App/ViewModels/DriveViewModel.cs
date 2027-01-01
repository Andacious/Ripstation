using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ripstation.Services;

#pragma warning disable MVVMTK0045 // Use partial property instead of [ObservableProperty] field (AOT compat warning only — reflection bindings work fine)

namespace Ripstation.ViewModels;

public partial class DriveViewModel : ObservableObject
{
    private readonly GlobalSettings _settings;
    private readonly IMakeMkvService _makeMkv;
    private readonly IHandBrakeService _handBrake;
    private readonly IMediaNamingService _naming;
    private readonly IDriveService _driveService;
    private readonly IFileSystem _fs;
    private readonly DriveOperations _operations;
    private readonly Func<IRipEngineSettings, (IMakeMkvService MakeMkv, IHandBrakeService HandBrake)>? _operationServices;

    // ── Disc identity ──────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabHeader))]
    [NotifyPropertyChangedFor(nameof(RadioGroupName))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(RipStandaloneCommand))]
    private int _diskNumber;

    public string RadioGroupName => $"MediaType_{DiskNumber}";

    /// <summary>
    /// WMP CD-ROM index used for ejection (usually same as DiskNumber but
    /// may differ on some systems).
    /// </summary>
    [ObservableProperty]
    private int _driveIndex;

    /// <summary>Drive letter from OS detection (display only, e.g. "D:\").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabHeader))]
    private string _driveLetter = string.Empty;

    // ── Media settings ─────────────────────────────────────────────────────────

    [ObservableProperty] private string _mediaName = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RipStandaloneCommand))]
    [NotifyPropertyChangedFor(nameof(IsTvShow))]
    private bool _isTvMode;

    public bool IsTvShow => IsTvMode;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RipStandaloneCommand))]
    private int _season = 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RipStandaloneCommand))]
    [NotifyPropertyChangedFor(nameof(EpisodeCount))]
    [NotifyPropertyChangedFor(nameof(EpisodeCountText))]
    private int _episodeStart = 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RipStandaloneCommand))]
    [NotifyPropertyChangedFor(nameof(EpisodeCount))]
    [NotifyPropertyChangedFor(nameof(EpisodeCountText))]
    private int _episodeEnd = 1;

    public int EpisodeCount => Math.Max(0, EpisodeEnd - EpisodeStart + 1);
    public string EpisodeCountText => $"{EpisodeCount} episodes";

    [ObservableProperty] private bool _ejectWhenDone;

    // ── Scan state ─────────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(RipStandaloneCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isScanning;

    [ObservableProperty] private int _scanProgress;

    [ObservableProperty] private string _scanStatus = string.Empty;

    public bool IsScanStatusVisible => !string.IsNullOrEmpty(ScanStatus);
    partial void OnScanStatusChanged(string value) => OnPropertyChanged(nameof(IsScanStatusVisible));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabHeader))]
    [NotifyPropertyChangedFor(nameof(IsDiscNameVisible))]
    private string _discName = string.Empty;

    public bool IsDiscNameVisible => !string.IsNullOrEmpty(DiscName);

    /// <summary>OS volume label — read from the drive at detection time, never cleared by scanning.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabHeader))]
    private string _volumeLabel = string.Empty;

    // ── Rip state ──────────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(RipStandaloneCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyPropertyChangedFor(nameof(IsRipStatusIdleVisible))]
    private bool _isRipping;

    [ObservableProperty] private int _ripProgress;
    [ObservableProperty] private string _ripStatus = string.Empty;

    private DrivePhase _phase;
    public DrivePhase Phase
    {
        get => _phase;
        private set
        {
            if (!SetProperty(ref _phase, value)) return;
            ScanCommand.NotifyCanExecuteChanged();
            RipStandaloneCommand.NotifyCanExecuteChanged();
            EjectCommand.NotifyCanExecuteChanged();
            SelectAllCommand.NotifyCanExecuteChanged();
            DeselectAllCommand.NotifyCanExecuteChanged();
        }
    }

    private long? _operationId;
    public long? OperationId
    {
        get => _operationId;
        private set => SetProperty(ref _operationId, value);
    }

    public bool IsRipStatusIdleVisible => !IsRipping && !string.IsNullOrEmpty(RipStatus);
    partial void OnRipStatusChanged(string value) => OnPropertyChanged(nameof(IsRipStatusIdleVisible));

    // ── Titles ─────────────────────────────────────────────────────────────────

    public ObservableCollection<TitleViewModel> Titles { get; } = [];
    private readonly HashSet<TitleViewModel> _observedTitles = [];

    public bool HasTitles => Titles.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RipStandaloneCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelectedTitles))]
    [NotifyPropertyChangedFor(nameof(SelectedTitleCountText))]
    private int _selectedTitleCount;

    public bool HasSelectedTitles => SelectedTitleCount > 0;
    public string SelectedTitleCountText => $"{SelectedTitleCount} title(s) selected";

    // ── Derived ────────────────────────────────────────────────────────────────

    public string TabHeader
    {
        get
        {
            var driveId = string.IsNullOrEmpty(DriveLetter)
                ? $"Drive {DiskNumber}"
                : DriveLetter.TrimEnd('\\', '/');

            var label = !string.IsNullOrEmpty(DiscName) ? DiscName
                      : !string.IsNullOrEmpty(VolumeLabel) ? VolumeLabel
                      : null;

            return label is null ? driveId : $"{label} ({driveId})";
        }
    }

    private bool IsIdle => Phase == DrivePhase.Idle && !IsScanning && !IsRipping;

    // ── Constructor ────────────────────────────────────────────────────────────

    public DriveViewModel(
        int diskNumber,
        GlobalSettings settings,
        IMakeMkvService makeMkv,
        IHandBrakeService handBrake,
        IMediaNamingService naming,
        IDriveService driveService,
        Action<string> sharedLog,
        string driveLetter = "",
        IFileSystem? fileSystem = null)
        : this(diskNumber, settings, makeMkv, handBrake, naming, driveService,
            new DriveOperations(settings, (_, _, text) => sharedLog(text)), driveLetter, fileSystem)
    {
        settings.PropertyChanged += (_, _) => NotifySettingsChanged();
    }

    internal DriveViewModel(
        int diskNumber,
        GlobalSettings settings,
        IMakeMkvService makeMkv,
        IHandBrakeService handBrake,
        IMediaNamingService naming,
        IDriveService driveService,
        DriveOperations operations,
        string driveLetter,
        IFileSystem? fileSystem,
        Func<IRipEngineSettings, (IMakeMkvService MakeMkv, IHandBrakeService HandBrake)>? operationServices = null)
    {
        _diskNumber = diskNumber;
        _driveIndex = diskNumber;
        _driveLetter = driveLetter;
        _settings = settings;
        _makeMkv = makeMkv;
        _handBrake = handBrake;
        _naming = naming;
        _driveService = driveService;
        _operations = operations;
        _fs = fileSystem ?? new FileSystem();
        _operationServices = operationServices;

        // Show the OS volume label immediately so the tab has a name before scanning
        if (!string.IsNullOrEmpty(driveLetter))
            _volumeLabel = driveService.GetVolumeLabel(driveLetter) ?? string.Empty;

        Titles.CollectionChanged += (_, _) =>
        {
            var current = Titles.ToHashSet();
            foreach (var removed in _observedTitles.Except(current))
                removed.PropertyChanged -= TitleChanged;
            foreach (var added in current.Except(_observedTitles))
                added.PropertyChanged += TitleChanged;
            _observedTitles.Clear();
            _observedTitles.UnionWith(current);
            RefreshSelectedCount();
            OnPropertyChanged(nameof(HasTitles));
        };
    }

    internal void NotifySettingsChanged()
    {
        ScanCommand.NotifyCanExecuteChanged();
        RipStandaloneCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Re-reads the OS volume label (call after Detect Drives to pick up newly inserted discs).</summary>
    public void RefreshVolumeLabel()
    {
        if (!string.IsNullOrEmpty(DriveLetter))
            VolumeLabel = _driveService.GetVolumeLabel(DriveLetter) ?? string.Empty;
    }

    // ── Scan command ───────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task ScanAsync() => _operations.StartScan(this);

    private bool CanScan() => CanStartScan() && !_operations.IsBusy(DiskNumber);

    internal bool CanStartScan() =>
        IsIdle && DiskNumber >= 0 && !string.IsNullOrWhiteSpace(_settings.MakeMkvExePath);

    internal async Task ExecuteScanAsync(DriveOperation operation, EngineSettings settings)
    {
        var ct = operation.Cancellation.Token;
        IProgress<(int Percent, string Status)> progress;
        lock (_operations.SyncRoot)
        {
            ScanProgress = 0;
            ScanStatus = "Scanning…";
            DiscName = string.Empty;
            Titles.Clear();
            progress = _operations.Progress(operation, p =>
            {
                ScanProgress = p.Percent;
                ScanStatus = p.Status;
            });
        }

        operation.Log($"Scanning disc {operation.DriveNumber}…");
        var makeMkv = _operationServices?.Invoke(settings).MakeMkv ?? _makeMkv;
        var (disk, titles) = await makeMkv.ScanDiskAsync(
            operation.DriveNumber.ToString(), progress, operation.Log, ct);
        lock (_operations.SyncRoot)
        {
            ct.ThrowIfCancellationRequested();
            operation.ProgressStage = null;
            DiscName = disk.Name;
            foreach (var title in titles)
                Titles.Add(new TitleViewModel(title));

            operation.Log($"Found {titles.Count} title(s) on disc {operation.DriveNumber} — {disk.Name}");
            ScanStatus = $"{titles.Count} title(s) found";
            ScanProgress = 100;
        }
    }

    // ── Rip commands ───────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanRip))]
    private Task RipStandaloneAsync() => RipAsync(CancellationToken.None);

    public Task RipAsync(CancellationToken externalCt) => _operations.StartRip(this, externalCt);

    internal void BeginOperation(DriveOperation operation)
    {
        OperationId = operation.Id;
        Phase = operation.IsRip ? DrivePhase.Ripping : DrivePhase.Scanning;
        if (operation.IsRip)
            IsRipping = true;
        else
            IsScanning = true;
    }

    internal void EndOperation()
    {
        IsScanning = false;
        IsRipping = false;
        Phase = DrivePhase.Idle;
    }

    internal void FinishUnsuccessfully(DriveOperation operation, bool cancelled, string? error = null)
    {
        operation.ProgressStage = null;
        if (operation.IsRip)
        {
            RipStatus = cancelled ? "Cancelled" : "Failed";
            operation.Log(cancelled
                ? $"[Drive {operation.DriveNumber}] Rip cancelled."
                : $"[Drive {operation.DriveNumber}] Rip failed: {error}");
        }
        else
        {
            ScanStatus = cancelled ? "Cancelled" : "Failed";
            operation.Log(cancelled
                ? $"Scan cancelled (disc {operation.DriveNumber})."
                : $"Scan failed (disc {operation.DriveNumber}): {error}");
        }
    }

    internal async Task ExecuteRipAsync(DriveOperation operation, RipPlan plan)
    {
        var ct = operation.Cancellation.Token;
        var (makeMkv, handBrake) = _operationServices?.Invoke(plan.EngineSettings) ?? (_makeMkv, _handBrake);
        var drive = operation.DriveNumber;
        _fs.DirectoryCreate(plan.IntermediateDirectory);

        for (int i = 0; i < plan.Titles.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var title = plan.Titles[i];
            var step = $"[Drive {drive}] [{i + 1}/{plan.Titles.Count}]";
            IProgress<(int Percent, string Status)> ripProgress;
            lock (_operations.SyncRoot)
            {
                ripProgress = SetRipPhase(operation, DrivePhase.Ripping, $"Ripping title {title.Id}…");
            }
            operation.Log($"{step} Ripping title {title.Id} ({title.DurationDisplay})…");
            var actualMkv = await makeMkv.RipTitleAsync(
                title.Id.ToString(), drive.ToString(), plan.IntermediateDirectory,
                ripProgress, operation.Log, ct);

            lock (_operations.SyncRoot)
            {
                operation.ProgressStage = null;
                ct.ThrowIfCancellationRequested();
            }

            await _operations.EncodeAsync(ct, waiting: () =>
            {
                RipProgress = 0;
                RipStatus = $"Waiting to encode title {title.Id}…";
                Phase = DrivePhase.WaitingToEncode;
            }, encode: async () =>
            {
                IProgress<(int Percent, string Status)> encodeProgress;
                lock (_operations.SyncRoot)
                {
                    ct.ThrowIfCancellationRequested();
                    encodeProgress = SetRipPhase(operation, DrivePhase.Encoding, $"Encoding title {title.Id}…");
                }

                ct.ThrowIfCancellationRequested();
                _fs.DirectoryCreate(Path.GetDirectoryName(title.OutputPath)!);
                if (_fs.FileExists(title.OutputPath))
                {
                    operation.Log($"[Drive {drive}] Deleting existing: {title.OutputPath}");
                    ct.ThrowIfCancellationRequested();
                    _fs.FileDelete(title.OutputPath);
                }

                operation.Log($"{step} Encoding → {title.OutputPath}");
                await handBrake.ConvertVideoAsync(actualMkv, title.OutputPath, encodeProgress, operation.Log, ct);
                lock (_operations.SyncRoot)
                    operation.ProgressStage = null;
            });

            ct.ThrowIfCancellationRequested();
            if (_fs.FileExists(actualMkv))
            {
                _fs.FileDelete(actualMkv);
                operation.Log($"[Drive {drive}] Deleted: {actualMkv}");
            }
            operation.Log($"[Drive {drive}] ✓ {title.OutputPath}");
        }

        if (plan.EjectWhenDone)
        {
            ct.ThrowIfCancellationRequested();
            operation.Log($"[Drive {drive}] Ejecting…");
            _driveService.EjectDrive(plan.DriveIndex);
        }

        lock (_operations.SyncRoot)
        {
            RipStatus = "Done ✓";
            operation.Log($"[Drive {drive}] Rip and encode complete ({plan.Titles.Count} title(s)).");
            RipProgress = 100;
        }
    }

    private IProgress<(int Percent, string Status)> SetRipPhase(
        DriveOperation operation, DrivePhase phase, string status)
    {
        var progress = _operations.Progress(operation, p =>
        {
            RipProgress = p.Percent;
            RipStatus = p.Status;
        });
        RipProgress = 0;
        RipStatus = status;
        Phase = phase;
        return progress;
    }

    private bool CanRip() => CanStartRip() && !_operations.IsBusy(DiskNumber);

    internal bool CanStartRip() => GetRipValidationError(Titles.Count(t => t.IsSelected)) is null;

    internal bool IsManagedBy(DriveOperations operations) => _operations == operations;

    private string? GetRipValidationError(int selectedCount)
    {
        if (!IsIdle) return "drive is busy.";
        if (DiskNumber < 0) return "invalid drive number.";
        if (selectedCount == 0) return "no titles selected.";
        if (string.IsNullOrWhiteSpace(_settings.MakeMkvExePath) ||
            string.IsNullOrWhiteSpace(_settings.HandBrakeExePath) ||
            string.IsNullOrWhiteSpace(_settings.IntermediatePath) ||
            string.IsNullOrWhiteSpace(_settings.OutputPath) ||
            string.IsNullOrWhiteSpace(_settings.PresetName) ||
            string.IsNullOrWhiteSpace(_settings.PresetFilePath))
            return "required settings are missing.";

        if (IsTvMode)
        {
            if (Season < 1 || EpisodeStart < 1 || EpisodeEnd < EpisodeStart)
                return "invalid season or episode range.";
            return EpisodeEnd - EpisodeStart + 1 == selectedCount ? null : "episode/title count mismatch.";
        }

        return selectedCount == 1 ? null : "select exactly one movie title.";
    }

    internal RipPlan? PrepareRip()
    {
        var selected = SelectedTitles();
        var validationError = GetRipValidationError(selected.Length);
        if (validationError is not null)
        {
            Log($"[Drive {DiskNumber}] Cannot rip: {validationError}");
            return null;
        }

        var settings = _settings.Snapshot();
        var intermediate = Path.GetFullPath(settings.IntermediatePath);
        var output = Path.GetFullPath(settings.OutputPath);
        if (!CheckRoot(intermediate, "Intermediate path") || !CheckRoot(output, "Output path"))
            return null;

        var titles = selected.Select((title, index) => new RipTitle(
            title.Id, title.Title.DurationDisplay, Path.GetFullPath(GetOutputPath(output, title, index)))).ToArray();
        return new RipPlan(
            Path.Combine(intermediate, $"disc{DiskNumber}"), titles, EjectWhenDone, DriveIndex,
            EngineSettings.Capture(_settings));

        bool CheckRoot(string path, string label)
        {
            var root = Path.GetPathRoot(path)!;
            if (_fs.DirectoryExists(root)) return true;
            Log($"[Drive {DiskNumber}] {label} drive '{root}' not found. Update the path in settings.");
            RipStatus = "Failed — path not found";
            return false;
        }
    }

    // ── Other commands ─────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => CancelCurrentOperation();

    /// <summary>Cancels any active scan or rip on this drive.</summary>
    public void CancelCurrentOperation() => _operations.Cancel(this);

    private bool CanCancel() => IsScanning || IsRipping;

    private bool CanEditDisc() => IsIdle && !_operations.IsBusy(DiskNumber);

    [RelayCommand(CanExecute = nameof(CanEditDisc))]
    private void Eject()
    {
        if (!CanEditDisc()) return;
        try
        {
            Log($"[Drive {DiskNumber}] Ejecting…");
            _driveService.EjectDrive(DriveIndex);
        }
        catch (Exception ex)
        {
            Log($"[Drive {DiskNumber}] Eject failed: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditDisc))]
    private void SelectAll()
    {
        if (!CanEditDisc()) return;
        foreach (var t in Titles) t.IsSelected = true;
    }

    [RelayCommand(CanExecute = nameof(CanEditDisc))]
    private void DeselectAll()
    {
        if (!CanEditDisc()) return;
        foreach (var t in Titles) t.IsSelected = false;
    }

    // ── Output path helpers ────────────────────────────────────────────────────

    /// <summary>
    /// Computes output M4V paths for the current selection without starting work.
    /// </summary>
    public IEnumerable<string> GetPlannedOutputPaths()
    {
        var selected = SelectedTitles();
        if (IsTvMode && (EpisodeStart < 1 || EpisodeEnd < EpisodeStart ||
                         EpisodeEnd - EpisodeStart + 1 != selected.Length))
            yield break;
        for (int i = 0; i < selected.Length; i++)
            yield return GetOutputPath(_settings.OutputPath, selected[i], i);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private TitleViewModel[] SelectedTitles() => Titles.Where(t => t.IsSelected).OrderBy(t => t.Id).ToArray();

    private string GetOutputPath(string output, TitleViewModel title, int index)
    {
        var mediaName = string.IsNullOrWhiteSpace(MediaName)
            ? _naming.GetTitleFileName(!string.IsNullOrEmpty(title.Title.Name) ? title.Title.Name : DiscName)
            : MediaName;
        return _naming.GetMediaFilePath(output, mediaName, IsTvMode ? Season : 0, IsTvMode ? EpisodeStart + index : 0);
    }

    private void TitleChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TitleViewModel.IsSelected))
            RefreshSelectedCount();
    }

    private void RefreshSelectedCount()
    {
        SelectedTitleCount = Titles.Count(t => t.IsSelected);
        RipStandaloneCommand.NotifyCanExecuteChanged();
    }

    private void Log(string message) => _operations.LogDrive(DiskNumber, message);
}

internal sealed record RipTitle(int Id, string DurationDisplay, string OutputPath);

internal sealed record RipPlan(
    string IntermediateDirectory, IReadOnlyList<RipTitle> Titles, bool EjectWhenDone, int DriveIndex,
    EngineSettings EngineSettings);
