using Ripstation.Services;

namespace Ripstation.ViewModels;

public enum DrivePhase
{
    Idle,
    Scanning,
    Ripping,
    WaitingToEncode,
    Encoding
}

public sealed record ActivityEntry(long? OperationId, int? DriveNumber, string Text);

internal sealed record EngineSettings(
    string RipperExecutablePath,
    string EncoderExecutablePath,
    string EncoderPresetName,
    string EncoderPresetFilePath) : IRipEngineSettings
{
    public static EngineSettings Capture(GlobalSettings settings) => new(
        settings.MakeMkvExePath, settings.HandBrakeExePath, settings.PresetName, settings.PresetFilePath);
}

internal sealed class DriveOperation(
    long id, DriveViewModel drive, int driveNumber, bool isRip, Action<long?, int?, string> log)
{
    public long Id { get; } = id;
    public DriveViewModel Drive { get; } = drive;
    public int DriveNumber { get; } = driveNumber;
    public bool IsRip { get; } = isRip;
    public CancellationTokenSource Cancellation { get; } = new();
    public CancellationTokenRegistration ExternalCancellation { get; set; }
    public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task CancellationCallbacks { get; private set; } = Task.CompletedTask;
    public object? ProgressStage { get; set; }
    public void RequestCancel() => CancellationCallbacks = Cancellation.IsCancellationRequested
        ? CancellationCallbacks
        : Cancellation.CancelAsync();
    public void Log(string text) => log(Id, DriveNumber, text);
}

internal sealed class DriveOperations(
    GlobalSettings settings,
    Action<long?, int?, string> log,
    IUiDispatcher? dispatcher = null)
{
    private readonly Dictionary<int, DriveOperation> _active = [];
    private readonly HashSet<string> _reservedPaths = new(StringComparer.OrdinalIgnoreCase);
    private SemaphoreSlim? _gate;
    private int _gateCapacity;
    private long _nextId;
    private int _activeEncodes;

    // Commands and awaited operations run on the caller's UI context. The lock also
    // serializes state and progress when running without that context (e.g. tests).
    public object SyncRoot { get; } = new();
    public event Action? ActivityChanged;
    public event Action? EncodesChanged;

    public bool HasActiveOperations { get { lock (SyncRoot) return _active.Count != 0; } }
    public int ActiveEncodes { get { lock (SyncRoot) return _activeEncodes; } }
    public bool IsBusy(int driveNumber) { lock (SyncRoot) return _active.ContainsKey(driveNumber); }

    public Task StartScan(DriveViewModel drive)
    {
        lock (SyncRoot)
        {
            if (IsBusy(drive.DiskNumber) || !drive.CanStartScan()) return Task.CompletedTask;
            var engineSettings = EngineSettings.Capture(settings);
            var operation = Register(drive, isRip: false, CancellationToken.None);
            ActivityChanged?.Invoke();
            _ = RunAsync(operation, () => drive.ExecuteScanAsync(operation, engineSettings));
            return operation.Completion.Task;
        }
    }

    public Task StartRip(DriveViewModel drive, CancellationToken ct)
    {
        lock (SyncRoot)
        {
            var active = _active.Values.FirstOrDefault(o => o.Drive == drive);
            if (active is { IsRip: true }) return active.Completion.Task;
            return StartRips([drive], ct).SingleOrDefault() ?? Task.CompletedTask;
        }
    }

    public IReadOnlyList<Task> StartRips(
        IEnumerable<DriveViewModel> drives, CancellationToken ct, Action<int>? onStarting = null)
    {
        lock (SyncRoot)
        {
            if (ct.IsCancellationRequested) return [];

            var plans = new List<(DriveViewModel Drive, RipPlan Plan)>();
            var paths = new HashSet<string>(_reservedPaths, _reservedPaths.Comparer);
            var driveNumbers = new HashSet<int>(_active.Keys);
            foreach (var drive in drives)
            {
                if (!drive.IsManagedBy(this))
                {
                    log(null, drive.DiskNumber, $"Drive {drive.DiskNumber} is not managed by this session.");
                    continue;
                }

                if (driveNumbers.Contains(drive.DiskNumber))
                {
                    log(null, drive.DiskNumber, $"Drive {drive.DiskNumber} is busy.");
                    continue;
                }

                RipPlan? plan;
                try
                {
                    plan = drive.PrepareRip();
                }
                catch (Exception ex)
                {
                    log(null, drive.DiskNumber, $"[Drive {drive.DiskNumber}] Rip preflight failed: {ex.Message}");
                    drive.RipStatus = "Failed — preflight";
                    continue;
                }

                if (plan is null) continue;
                foreach (var title in plan.Titles)
                {
                    if (!paths.Add(title.OutputPath))
                    {
                        log(null, drive.DiskNumber, $"Output path collision detected: {title.OutputPath}");
                        return [];
                    }
                }

                driveNumbers.Add(drive.DiskNumber);
                plans.Add((drive, plan));
            }

            if (plans.Count == 0) return [];

            // Register every batch member before starting any service or notifying observers.
            var jobs = plans.Select(job => (Operation: Register(job.Drive, isRip: true, ct), job.Plan)).ToArray();
            foreach (var (_, plan) in jobs)
                foreach (var title in plan.Titles)
                    _reservedPaths.Add(title.OutputPath);

            onStarting?.Invoke(jobs.Length);
            ActivityChanged?.Invoke();
            foreach (var (operation, plan) in jobs)
                _ = RunAsync(operation, () => operation.Drive.ExecuteRipAsync(operation, plan), plan);

            return jobs.Select(job => job.Operation.Completion.Task).ToArray();
        }
    }

    public void Cancel(DriveViewModel drive)
    {
        lock (SyncRoot)
            _active.Values.FirstOrDefault(o => o.Drive == drive)?.RequestCancel();
    }

    public Task[] CancelAll()
    {
        lock (SyncRoot)
        {
            var active = _active.Values.ToArray();
            // CancelAsync marks every token synchronously, before any waiter can
            // take a slot released by a canceled encode.
            foreach (var operation in active)
                operation.RequestCancel();
            return active.Select(operation => operation.Completion.Task).ToArray();
        }
    }

    private DriveOperation Register(DriveViewModel drive, bool isRip, CancellationToken ct)
    {
        if (_active.Count == 0)
        {
            var capacity = Math.Max(1, settings.MaxConcurrentEncodes);
            if (_gate is null || _gateCapacity != capacity)
            {
                _gate?.Dispose();
                _gate = new SemaphoreSlim(capacity, capacity);
                _gateCapacity = capacity;
            }
        }

        var operation = new DriveOperation(++_nextId, drive, drive.DiskNumber, isRip, log);
        _active.Add(operation.DriveNumber, operation);
        if (ct.CanBeCanceled)
            operation.ExternalCancellation = ct.Register(() =>
            {
                lock (SyncRoot)
                    if (_active.GetValueOrDefault(operation.DriveNumber) == operation)
                        operation.RequestCancel();
            });
        return operation;
    }

    private async Task RunAsync(DriveOperation operation, Func<Task> run, RipPlan? plan = null)
    {
        try
        {
            lock (SyncRoot)
                operation.Drive.BeginOperation(operation);
            operation.Cancellation.Token.ThrowIfCancellationRequested();
            await run();
        }
        catch (OperationCanceledException)
        {
            lock (SyncRoot)
                operation.Drive.FinishUnsuccessfully(operation, cancelled: true);
        }
        catch (Exception ex)
        {
            lock (SyncRoot)
                operation.Drive.FinishUnsuccessfully(operation, cancelled: false, ex.Message);
        }
        finally
        {
            Task cancellationCallbacks;
            lock (SyncRoot)
            {
                cancellationCallbacks = operation.CancellationCallbacks;
                if (cancellationCallbacks.IsCompletedSuccessfully)
                    Finish();
            }

            if (!operation.Completion.Task.IsCompleted)
            {
                try { await cancellationCallbacks; }
                catch (Exception ex) { operation.Log($"Cancellation callback failed: {ex.Message}"); }
                lock (SyncRoot)
                    Finish();
            }
        }

        void Finish()
        {
            _active.Remove(operation.DriveNumber);
            operation.ExternalCancellation.Unregister();
            operation.Cancellation.Dispose();
            if (plan is not null)
                foreach (var title in plan.Titles)
                    _reservedPaths.Remove(title.OutputPath);
            operation.Drive.EndOperation();
            ActivityChanged?.Invoke();
            operation.Completion.SetResult();
        }
    }

    public async Task EncodeAsync(CancellationToken ct, Action waiting, Func<Task> encode)
    {
        var gate = _gate!;
        Task slot;
        lock (SyncRoot)
        {
            slot = gate.WaitAsync(ct);
            if (!slot.IsCompleted)
                waiting();
        }
        await slot;
        bool counted = false;
        try
        {
            lock (SyncRoot)
            {
                ct.ThrowIfCancellationRequested();
                _activeEncodes++;
                counted = true;
                EncodesChanged?.Invoke();
            }
            await encode();
        }
        finally
        {
            lock (SyncRoot)
            {
                if (counted) _activeEncodes--;
                gate.Release();
                if (counted) EncodesChanged?.Invoke();
            }
        }
    }

    public void LogDrive(int driveNumber, string text) => log(null, driveNumber, text);

    public IProgress<(int Percent, string Status)> Progress(
        DriveOperation operation, Action<(int Percent, string Status)> report)
    {
        var stage = new object();
        operation.ProgressStage = stage;
        var context = SynchronizationContext.Current;
        return new ProgressCallback(value =>
        {
            void Apply()
            {
                lock (SyncRoot)
                    if (operation.ProgressStage == stage)
                        report(value);
            }

            if (dispatcher is not null) dispatcher.Post(Apply);
            else if (context is not null && context != SynchronizationContext.Current)
                context.Post(_ => Apply(), null);
            else Apply();
        });
    }

    private sealed class ProgressCallback(Action<(int, string)> report) : IProgress<(int, string)>
    {
        public void Report((int, string) value) => report(value);
    }
}
