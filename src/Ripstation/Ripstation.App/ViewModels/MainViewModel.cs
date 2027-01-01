using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ripstation.Services;

#pragma warning disable MVVMTK0045 // Use partial property instead of [ObservableProperty] field (AOT compat warning only)

namespace Ripstation.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IMakeMkvService _makeMkv;
    private readonly IHandBrakeService _handBrake;
    private readonly IMediaNamingService _naming;
    private readonly IDriveService _driveService;
    private readonly IUiDispatcher _dispatcher;
    private readonly IFileSystem? _fileSystem;
    private readonly DriveOperations _operations;
    private readonly Func<IRipEngineSettings, (IMakeMkvService MakeMkv, IHandBrakeService HandBrake)>? _operationServices;
    private readonly HashSet<DriveViewModel> _observedDrives = [];

    private TaskCompletionSource? _activeBatch;

    private const int MaxLogLines = 500;

    // ── Shared settings ───────────────────────────────────────────────────────

    public GlobalSettings Settings { get; }

    // ── Drives ────────────────────────────────────────────────────────────────

    public ObservableCollection<DriveViewModel> Drives { get; } = [];

    public string StatusText =>
        $"{Drives.Count} drive(s)  ·  {Settings.OutputPath}";

    // ── Rip All state ─────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RipAllCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelAllCommand))]
    private bool _isRippingAll;

    public bool HasActiveOperations => _operations.HasActiveOperations;
    public int ActiveEncodes => _operations.ActiveEncodes;

    // ── Log ───────────────────────────────────────────────────────────────────

    public ObservableCollection<string> LogLines { get; } = [];
    public ObservableCollection<ActivityEntry> ActivityEntries { get; } = [];

    private readonly StringBuilder _logBuilder = new();

    [ObservableProperty]
    private string _logText = string.Empty;

    // ── Constructor ───────────────────────────────────────────────────────────

    public MainViewModel(
        IMakeMkvService makeMkv,
        IHandBrakeService handBrake,
        IMediaNamingService naming,
        IDriveService driveService,
        GlobalSettings settings,
        IUiDispatcher? dispatcher = null,
        IFileSystem? fileSystem = null,
        Func<IRipEngineSettings, (IMakeMkvService MakeMkv, IHandBrakeService HandBrake)>? operationServices = null)
    {
        _makeMkv = makeMkv;
        _handBrake = handBrake;
        _naming = naming;
        _driveService = driveService;
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        Settings = settings;
        _fileSystem = fileSystem;
        _operationServices = operationServices;
        _operations = new DriveOperations(settings, LogActivity, _dispatcher);
        _operations.ActivityChanged += () =>
        {
            OnPropertyChanged(nameof(HasActiveOperations));
            RipAllCommand.NotifyCanExecuteChanged();
            CancelAllCommand.NotifyCanExecuteChanged();
        };
        _operations.EncodesChanged += () => OnPropertyChanged(nameof(ActiveEncodes));

        Drives.CollectionChanged += (_, _) =>
        {
            var current = Drives.ToHashSet();
            foreach (var removed in _observedDrives.Except(current))
                removed.PropertyChanged -= DriveChanged;
            foreach (var added in current.Except(_observedDrives))
                added.PropertyChanged += DriveChanged;
            _observedDrives.Clear();
            _observedDrives.UnionWith(current);
            OnPropertyChanged(nameof(StatusText));
            RipAllCommand.NotifyCanExecuteChanged();
        };
        Settings.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(StatusText));
            foreach (var drive in Drives)
                drive.NotifySettingsChanged();
            RipAllCommand.NotifyCanExecuteChanged();
        };

        // Populate drives from attached optical drives on startup
        var detected = _driveService.GetOpticalDrives();
        foreach (var (idx, path) in detected)
            Drives.Add(CreateDrive(idx, path));
    }

    // ── Drive management ──────────────────────────────────────────────────────

    private DriveViewModel CreateDrive(int diskNumber, string driveLetter = "")
    {
        return new DriveViewModel(
            diskNumber, Settings,
            _makeMkv, _handBrake, _naming, _driveService,
            _operations, driveLetter, _fileSystem, _operationServices);
    }

    private void DriveChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DriveViewModel.SelectedTitleCount) or nameof(DriveViewModel.Phase)
            or nameof(DriveViewModel.IsRipping) or nameof(DriveViewModel.IsScanning)
            or nameof(DriveViewModel.IsTvMode) or nameof(DriveViewModel.Season)
            or nameof(DriveViewModel.EpisodeStart) or nameof(DriveViewModel.EpisodeEnd)
            or nameof(DriveViewModel.DiskNumber))
            RipAllCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void DetectDrives()
    {
        var detected = _driveService.GetOpticalDrives();
        if (detected.Count == 0)
        {
            LogFromThread("No optical drives detected.");
            return;
        }

        // Refresh volume labels on existing drives (disc may have changed)
        foreach (var drive in Drives)
            if (!_operations.IsBusy(drive.DiskNumber))
                drive.RefreshVolumeLabel();

        // Non-destructive: add drives not already represented
        var existingIndices = Drives.Select(d => d.DiskNumber).ToHashSet();
        int added = 0;
        foreach (var (idx, path) in detected)
        {
            if (!existingIndices.Add(idx)) continue;
            Drives.Add(CreateDrive(idx, path));
            added++;
        }

        LogFromThread(added > 0
            ? $"Detected {detected.Count} optical drive(s); added {added} new."
            : $"Detected {detected.Count} optical drive(s) — all already present.");
    }

    // ── Rip All ───────────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanRipAll))]
    private Task RipAllAsync()
    {
        lock (_operations.SyncRoot)
        {
            if (_activeBatch is not null) return _activeBatch.Task;
            var selected = Drives.Where(d => d.Titles.Any(t => t.IsSelected)).ToArray();
            if (selected.Length == 0)
            {
                LogFromThread("No drives have selected titles.");
                return Task.CompletedTask;
            }

            TaskCompletionSource? batch = null;
            var tasks = _operations.StartRips(selected, CancellationToken.None, count =>
            {
                _activeBatch = batch = new(TaskCreationOptions.RunContinuationsAsynchronously);
                IsRippingAll = true;
                LogFromThread($"Starting parallel rip on {count} drive(s)…");
            });
            if (batch is null) return Task.CompletedTask;

            _ = FinishBatchAsync(tasks, batch);
            return batch.Task;
        }
    }

    private async Task FinishBatchAsync(IReadOnlyList<Task> tasks, TaskCompletionSource batch)
    {
        await Task.WhenAll(tasks);
        lock (_operations.SyncRoot)
        {
            LogFromThread("All drives finished.");
            _activeBatch = null;
            IsRippingAll = false;
            batch.SetResult();
        }
    }

    private bool CanRipAll() => !IsRippingAll && Drives.Any(d =>
        d.IsManagedBy(_operations) && d.CanStartRip() && !_operations.IsBusy(d.DiskNumber));

    [RelayCommand(CanExecute = nameof(CanCancelAll))]
    private void CancelAll() => _operations.CancelAll();

    public Task CancelAndWaitAsync()
    {
        lock (_operations.SyncRoot)
        {
            var tasks = _operations.CancelAll();
            return Task.WhenAll(_activeBatch is null ? tasks : tasks.Append(_activeBatch.Task));
        }
    }

    private bool CanCancelAll() => HasActiveOperations;

    [RelayCommand]
    private void EjectAll()
    {
        foreach (var d in Drives)
            d.EjectCommand.Execute(null);
    }

    // ── Log ───────────────────────────────────────────────────────────────────

    [RelayCommand]
    private void ClearLog()
    {
        lock (_operations.SyncRoot)
        {
            LogLines.Clear();
            ActivityEntries.Clear();
            _logBuilder.Clear();
            LogText = string.Empty;
        }
    }

    /// <summary>
    /// Thread-safe log append, capped at MaxLogLines. Safe to call from
    /// background threads — dispatches to the UI thread without blocking.
    /// </summary>
    public void LogFromThread(string message) => LogActivity(null, null, message);

    private void LogActivity(long? operationId, int? driveNumber, string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        var entry = new ActivityEntry(operationId, driveNumber, line);
        _dispatcher.Post(() =>
        {
            lock (_operations.SyncRoot)
            {
                bool trimmed = false;
                while (LogLines.Count >= MaxLogLines)
                {
                    LogLines.RemoveAt(0);
                    trimmed = true;
                }
                while (ActivityEntries.Count >= MaxLogLines)
                    ActivityEntries.RemoveAt(0);
                LogLines.Add(line);
                ActivityEntries.Add(entry);
                if (trimmed)
                {
                    _logBuilder.Clear();
                    foreach (var l in LogLines) _logBuilder.AppendLine(l);
                }
                else
                {
                    _logBuilder.AppendLine(line);
                }
                LogText = _logBuilder.ToString();
            }
        });
    }
}
