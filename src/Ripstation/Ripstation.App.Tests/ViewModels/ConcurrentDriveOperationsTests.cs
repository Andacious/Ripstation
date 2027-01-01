using System.Collections.Concurrent;
using System.Threading.Channels;
using Ripstation.Models;
using Ripstation.Services;
using Ripstation.ViewModels;
using RipstationApp.Tests.Helpers;

namespace RipstationApp.Tests.ViewModels;

public class ConcurrentDriveOperationsTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task RipAll_ThreeDrivesRipTogether_TwoEncodeWhileThirdWaits()
    {
        var jobs = new Jobs(3, cap: 2);
        var batch = jobs.Main.RipAllCommand.ExecuteAsync(null);
        var rips = await jobs.ReadRips(3);
        Assert.Equal(3, rips.Select(r => r.Drive).Distinct().Count());
        Assert.Equal(3, rips.Select(r => r.Staging).Distinct().Count());
        Assert.All(jobs.Drives, d => Assert.Equal(DrivePhase.Ripping, d.Phase));
        Assert.Equal(0, jobs.Main.ActiveEncodes);
        Assert.True(jobs.Main.HasActiveOperations);

        jobs.FinishRip(rips[0]);
        var first = await Next(jobs.Tools.Encodes);
        Assert.Equal(DrivePhase.Encoding, jobs.Drives[0].Phase);
        Assert.Equal(DrivePhase.Ripping, jobs.Drives[1].Phase);
        Assert.Equal(1, jobs.Main.ActiveEncodes);

        jobs.FinishRip(rips[1]);
        var second = await Next(jobs.Tools.Encodes);
        Assert.Equal(2, jobs.Main.ActiveEncodes);

        var waiting = WhenPhase(jobs.Drives[2], DrivePhase.WaitingToEncode);
        jobs.FinishRip(rips[2]);
        await waiting;
        Assert.Equal(DrivePhase.WaitingToEncode, jobs.Drives[2].Phase);
        Assert.False(jobs.Tools.Encodes.Reader.TryRead(out _));
        Assert.Equal(2, jobs.Main.ActiveEncodes);

        first.Succeed(true);
        var third = await Next(jobs.Tools.Encodes);
        Assert.Equal(rips[2].Mkv, third.Input);
        Assert.Equal(DrivePhase.Encoding, jobs.Drives[2].Phase);
        second.Succeed(true);
        third.Succeed(true);
        await batch.WaitAsync(Timeout);
        AssertIdle(jobs);
        Assert.All(rips, rip => Assert.False(jobs.Fs.FileExists(rip.Mkv)));
    }

    [Fact]
    public async Task EncodeCap_OneDoesNotThrottleRipping_ChangesTakeEffectOnlyWhenIdle()
    {
        var jobs = new Jobs(3, cap: 1);
        var a = jobs.StartRip(0);
        var ra = await Next(jobs.Tools.Rips);
        jobs.FinishRip(ra);
        var ea = await Next(jobs.Tools.Encodes);

        jobs.Settings.MaxConcurrentEncodes = 2;
        var b = jobs.StartRip(1);
        var c = jobs.StartRip(2);
        var rb = await Next(jobs.Tools.Rips);
        var rc = await Next(jobs.Tools.Rips);
        var waitingB = WhenPhase(jobs.Drives[1], DrivePhase.WaitingToEncode);
        var waitingC = WhenPhase(jobs.Drives[2], DrivePhase.WaitingToEncode);
        jobs.FinishRip(rb);
        jobs.FinishRip(rc);
        await Task.WhenAll(waitingB, waitingC);
        Assert.Equal(1, jobs.Main.ActiveEncodes);
        Assert.False(jobs.Tools.Encodes.Reader.TryRead(out _));

        ea.Succeed(true);
        var next = await Next(jobs.Tools.Encodes);
        Assert.Equal(1, jobs.Main.ActiveEncodes);
        next.Succeed(true);
        (await Next(jobs.Tools.Encodes)).Succeed(true);
        await Task.WhenAll(a, b, c).WaitAsync(Timeout);
        AssertIdle(jobs);

        var freshA = jobs.StartRip(0);
        var freshB = jobs.StartRip(1);
        foreach (var rip in await jobs.ReadRips(2)) jobs.FinishRip(rip);
        var first = await Next(jobs.Tools.Encodes);
        var second = await Next(jobs.Tools.Encodes);
        Assert.Equal(2, jobs.Main.ActiveEncodes);
        first.Succeed(true);
        second.Succeed(true);
        await Task.WhenAll(freshA, freshB).WaitAsync(Timeout);
        AssertIdle(jobs);
    }

    [Fact]
    public async Task CancelOneWhileWaiting_PreservesStagedMkvAndExistingOutput_WithoutCancelingPeer()
    {
        var jobs = new Jobs(2, cap: 1);
        var a = jobs.StartRip(0);
        jobs.FinishRip(await Next(jobs.Tools.Rips));
        var ea = await Next(jobs.Tools.Encodes);

        var originalOutput = jobs.Drives[1].GetPlannedOutputPaths().Single();
        jobs.Fs.Add(originalOutput);
        var b = jobs.StartRip(1);
        var rb = await Next(jobs.Tools.Rips);
        var waiting = WhenPhase(jobs.Drives[1], DrivePhase.WaitingToEncode);
        jobs.FinishRip(rb);
        await waiting;
        Assert.True(jobs.Fs.FileExists(originalOutput));
        Assert.False(jobs.Drives[1].ScanCommand.CanExecute(null));
        Assert.False(jobs.Drives[1].EjectCommand.CanExecute(null));
        jobs.Drives[1].EjectCommand.Execute(null);
        Assert.Empty(jobs.DriveService.EjectedIndices);

        Assert.True(jobs.Drives[1].CancelCommand.CanExecute(null));
        jobs.Drives[1].CancelCommand.Execute(null);
        await b.WaitAsync(Timeout);
        Assert.Equal("Cancelled", jobs.Drives[1].RipStatus);
        Assert.True(jobs.Fs.FileExists(rb.Mkv));
        Assert.True(jobs.Fs.FileExists(originalOutput));
        Assert.False(ea.Token.IsCancellationRequested);
        Assert.False(a.IsCompleted);

        ea.Succeed(true);
        await a.WaitAsync(Timeout);
        Assert.False(jobs.Tools.Encodes.Reader.TryRead(out _));
        AssertIdle(jobs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedEncode_ReleasesSlotAndPath_AndLeavesMkv(bool cancel)
    {
        var jobs = new Jobs(2, cap: 1);
        var a = jobs.StartRip(0);
        var ra = await Next(jobs.Tools.Rips);
        jobs.FinishRip(ra);
        var ea = await Next(jobs.Tools.Encodes);

        var b = jobs.StartRip(1);
        var rb = await Next(jobs.Tools.Rips);
        var waiting = WhenPhase(jobs.Drives[1], DrivePhase.WaitingToEncode);
        jobs.FinishRip(rb);
        await waiting;

        if (cancel) jobs.Drives[0].CancelCommand.Execute(null);
        else ea.Fail("encoder crashed");
        await a.WaitAsync(Timeout);
        Assert.Equal(cancel ? "Cancelled" : "Failed", jobs.Drives[0].RipStatus);
        Assert.True(jobs.Fs.FileExists(ra.Mkv));
        Assert.Contains(jobs.Main.ActivityEntries, entry => entry.OperationId == jobs.Drives[0].OperationId &&
            entry.Text.Contains(cancel ? "Rip cancelled" : "encoder crashed"));

        var eb = await Next(jobs.Tools.Encodes);
        Assert.Equal(rb.Mkv, eb.Input);
        Assert.False(eb.Token.IsCancellationRequested);
        var retry = jobs.StartRip(0);
        var retryRip = await Next(jobs.Tools.Rips);
        Assert.Equal(ra.Drive, retryRip.Drive);
        jobs.FinishRip(retryRip);
        eb.Succeed(true);
        var retryEncode = await Next(jobs.Tools.Encodes);
        Assert.Equal(ea.Output, retryEncode.Output);
        retryEncode.Succeed(true);
        await Task.WhenAll(b, retry).WaitAsync(Timeout);
        AssertIdle(jobs);
    }

    [Fact]
    public async Task CancelAllAndWait_CoversBatchStandaloneScanAndWaitingJobs()
    {
        var jobs = new Jobs(4, cap: 1, selected: 2);
        jobs.Tools.HoldCanceledCalls = true;
        var batch = jobs.Main.RipAllCommand.ExecuteAsync(null);
        var rips = await jobs.ReadRips(2);
        jobs.FinishRip(rips[0]);
        var encode = await Next(jobs.Tools.Encodes);
        var waiting = WhenPhase(jobs.Drives[1], DrivePhase.WaitingToEncode);
        jobs.FinishRip(rips[1]);
        await waiting;

        Select(jobs.Drives[2]);
        var standalone = jobs.StartRip(2);
        var rip = await Next(jobs.Tools.Rips);
        var scanTask = jobs.Drives[3].ScanCommand.ExecuteAsync(null);
        var scan = await Next(jobs.Tools.Scans);
        Assert.Equal(DrivePhase.Scanning, jobs.Drives[3].Phase);
        Assert.True(jobs.Main.CancelAllCommand.CanExecute(null));

        jobs.Main.CancelAllCommand.Execute(null);
        var shutdown = jobs.Main.CancelAndWaitAsync();
        Assert.True(encode.Token.IsCancellationRequested);
        Assert.True(rip.Token.IsCancellationRequested);
        Assert.True(scan.Token.IsCancellationRequested);
        Assert.False(shutdown.IsCompleted);
        encode.Succeed(true);
        rip.Succeed(rip.Mkv);
        Assert.False(shutdown.IsCompleted); // scan hasn't stopped
        scan.Finish("Late scan result");
        await shutdown.WaitAsync(Timeout);
        Assert.True(batch.IsCompleted && standalone.IsCompleted && scanTask.IsCompleted);
        Assert.Empty(jobs.Drives[3].Titles);
        Assert.Equal("Cancelled", jobs.Drives[3].ScanStatus);
        Assert.All(jobs.Drives.Take(3), drive => Assert.Equal("Cancelled", drive.RipStatus));
        Assert.False(jobs.Tools.Encodes.Reader.TryRead(out _));
        Assert.All(rips, item => Assert.True(jobs.Fs.FileExists(item.Mkv)));
        AssertIdle(jobs);
    }

    [Fact]
    public async Task OneDrive_EncodesEachTitleBeforeRippingNext_UsingAdmissionSnapshot()
    {
        var engineSettings = new List<IRipEngineSettings>();
        var jobs = new Jobs(1, cap: 2, selected: 0, captureSettings: engineSettings.Add);
        var drive = jobs.Drives[0];
        drive.IsTvMode = true;
        drive.Season = 2;
        drive.EpisodeStart = 4;
        drive.EpisodeEnd = 5;
        drive.EjectWhenDone = true;
        Select(drive, 12);
        Select(drive, 3);

        var originalPaths = drive.GetPlannedOutputPaths().ToArray();
        var originalEncoder = jobs.Settings.HandBrakeExePath;
        var task = jobs.StartRip(0);
        var id = Assert.IsType<long>(drive.OperationId);
        var firstRip = await Next(jobs.Tools.Rips);
        Assert.Equal(3, firstRip.Title);
        drive.Titles.Clear();
        drive.MediaName = "Edited";
        drive.EpisodeStart = 9;
        drive.EjectWhenDone = false;
        drive.DriveIndex = 10;
        jobs.Settings.IntermediatePath = @"E:\changed";
        jobs.Settings.OutputPath = @"E:\changed";
        jobs.Settings.HandBrakeExePath = @"E:\tools\new.exe";

        jobs.FinishRip(firstRip);
        var firstEncode = await Next(jobs.Tools.Encodes);
        Assert.Equal(originalPaths[0], firstEncode.Output);
        Assert.False(jobs.Tools.Rips.Reader.TryRead(out _));
        firstEncode.Succeed(true);

        var secondRip = await Next(jobs.Tools.Rips);
        Assert.Equal(12, secondRip.Title);
        Assert.Equal(firstRip.Staging, secondRip.Staging);
        Assert.False(jobs.Fs.FileExists(firstRip.Mkv));
        Assert.Equal(id, drive.OperationId);
        jobs.FinishRip(secondRip);
        var secondEncode = await Next(jobs.Tools.Encodes);
        Assert.Equal(originalPaths[1], secondEncode.Output);
        secondEncode.Succeed(true);

        await task.WaitAsync(Timeout);
        Assert.Equal(originalEncoder, Assert.Single(engineSettings).EncoderExecutablePath);
        Assert.Equal(0, Assert.Single(jobs.DriveService.EjectedIndices));
        Assert.Equal(id, drive.OperationId);
        AssertIdle(jobs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutputReservation_RejectsNormalizedCollisionBetweenBatchAndStandalone(bool standaloneFirst)
    {
        var jobs = new Jobs(2, cap: 2, selected: 1);
        jobs.Drives[0].MediaName = "Shared";
        var first = standaloneFirst ? jobs.StartRip(0) : jobs.Main.RipAllCommand.ExecuteAsync(null);
        var firstRip = await Next(jobs.Tools.Rips);
        jobs.Drives[1].MediaName = "sHaReD";
        Select(jobs.Drives[1]);
        jobs.Settings.OutputPath = @"C:\media\different\..\out";

        var blocked = standaloneFirst ? jobs.Main.RipAllCommand.ExecuteAsync(null) : jobs.StartRip(1);
        await blocked.WaitAsync(Timeout);
        Assert.False(jobs.Tools.Rips.Reader.TryRead(out _));
        Assert.Null(jobs.Drives[1].OperationId);
        Assert.Contains(jobs.Main.ActivityEntries, entry => entry.DriveNumber == 1 && entry.Text.Contains("collision"));

        jobs.FinishRip(firstRip);
        (await Next(jobs.Tools.Encodes)).Succeed(true);
        await first.WaitAsync(Timeout);
        var retry = jobs.StartRip(1);
        var rip = await Next(jobs.Tools.Rips);
        Assert.Equal(1, rip.Drive);
        jobs.FinishRip(rip);
        (await Next(jobs.Tools.Encodes)).Succeed(true);
        await retry.WaitAsync(Timeout);
        AssertIdle(jobs);
    }

    [Fact]
    public async Task RipAll_RejectsInvalidAndBusyDrives_AndOnlyAwaitsAdmittedDrives()
    {
        var jobs = new Jobs(3, cap: 2);
        var standalone = jobs.StartRip(0);
        var busyRip = await Next(jobs.Tools.Rips);
        jobs.Drives[1].DiskNumber = -1;
        await jobs.StartRip(1).WaitAsync(Timeout);
        Assert.False(jobs.Drives[1].ScanCommand.CanExecute(null));

        var batch = jobs.Main.RipAllCommand.ExecuteAsync(null);
        var batchRip = await Next(jobs.Tools.Rips);
        Assert.Equal(2, batchRip.Drive);
        Assert.False(jobs.Tools.Rips.Reader.TryRead(out _));
        jobs.FinishRip(batchRip);
        (await Next(jobs.Tools.Encodes)).Succeed(true);
        await batch.WaitAsync(Timeout);

        Assert.Null(jobs.Drives[1].OperationId);
        Assert.False(standalone.IsCompleted);
        Assert.False(busyRip.Token.IsCancellationRequested);
        Assert.True(jobs.Main.HasActiveOperations);
        Assert.False(jobs.Main.IsRippingAll);
        await jobs.Main.CancelAndWaitAsync().WaitAsync(Timeout);
        AssertIdle(jobs);
    }

    [Fact]
    public async Task RipPreflight_RejectsMissingRootForEitherEntryPointAndCanRetryAfterCorrection()
    {
        var jobs = new Jobs(1, cap: 1);
        jobs.Fs.MissingRoot = @"C:\";
        await jobs.StartRip(0).WaitAsync(Timeout);
        await jobs.Main.RipAllCommand.ExecuteAsync(null).WaitAsync(Timeout);
        Assert.False(jobs.Tools.Rips.Reader.TryRead(out _));
        Assert.Null(jobs.Drives[0].OperationId);
        AssertIdle(jobs);

        jobs.Fs.MissingRoot = null;
        var task = jobs.StartRip(0);
        jobs.FinishRip(await Next(jobs.Tools.Rips));
        (await Next(jobs.Tools.Encodes)).Succeed(true);
        await task.WaitAsync(Timeout);
        AssertIdle(jobs);
    }

    [Fact]
    public async Task QueuedLogsUseInvocationIdentity_AndStaleProgressCannotOverwriteNewPhase()
    {
        var dispatcher = new QueuedDispatcher();
        var jobs = new Jobs(2, cap: 2, selected: 0, dispatcher: dispatcher);
        var drive = jobs.Drives[0];
        var scanTask = drive.ScanCommand.ExecuteAsync(null);
        var scan = await Next(jobs.Tools.Scans);
        var scanId = drive.OperationId;
        scan.Progress!.Report((34, "Stale scan progress"));
        scan.Log("scan callback");
        scan.Finish("Scanned name");
        await scanTask.WaitAsync(Timeout);
        drive.SelectAllCommand.Execute(null);
        Select(jobs.Drives[1]);

        var a = jobs.StartRip(0);
        var b = jobs.StartRip(1);
        var rips = await jobs.ReadRips(2);
        var ripId = drive.OperationId;
        Assert.NotEqual(scanId, ripId);
        Assert.NotEqual(ripId, jobs.Drives[1].OperationId);
        Assert.Empty(jobs.Main.ActivityEntries);

        rips[0].Log("rip callback A");
        rips[1].Log("rip callback B");
        scan.Log("late callback from scan");
        rips[0].Progress!.Report((15, "Stale rip progress"));
        jobs.FinishRip(rips[0]);
        var encode = await Next(jobs.Tools.Encodes);
        encode.Progress!.Report((62, "Current encode progress"));
        encode.Log("encode callback A");
        dispatcher.Drain();

        Assert.Equal("1 title(s) found", drive.ScanStatus);
        Assert.Equal("Current encode progress", drive.RipStatus);
        Assert.Equal(62, drive.RipProgress);
        AssertLog("scan callback", scanId, 0);
        AssertLog("late callback from scan", scanId, 0);
        AssertLog("rip callback A", ripId, 0);
        AssertLog("rip callback B", jobs.Drives[1].OperationId, 1);
        AssertLog("encode callback A", ripId, 0);
        encode.Succeed(true);
        await a.WaitAsync(Timeout);
        await jobs.Main.CancelAndWaitAsync().WaitAsync(Timeout);
        Assert.True(b.IsCompleted);

        void AssertLog(string text, long? id, int driveNumber)
        {
            var entry = Assert.Single(jobs.Main.ActivityEntries, item => item.Text.EndsWith(text));
            Assert.Equal(id, entry.OperationId);
            Assert.Equal(driveNumber, entry.DriveNumber);
        }
    }

    [Fact]
    public void WorkerCallbacksAndContinuations_NotifyOnTheUiContext()
    {
        using var context = new PumpContext();
        context.Run(async () =>
        {
            var jobs = new Jobs(1, cap: 1, selected: 0, dispatcher: context);
            var drive = jobs.Drives[0];
            var notifications = new ConcurrentQueue<SynchronizationContext?>();
            var progressSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            jobs.Main.PropertyChanged += (_, _) => notifications.Enqueue(SynchronizationContext.Current);
            jobs.Main.ActivityEntries.CollectionChanged += (_, _) => notifications.Enqueue(SynchronizationContext.Current);
            drive.Titles.CollectionChanged += (_, _) => notifications.Enqueue(SynchronizationContext.Current);
            drive.PropertyChanged += (_, args) =>
            {
                notifications.Enqueue(SynchronizationContext.Current);
                if (args.PropertyName == nameof(drive.ScanProgress) && drive.ScanProgress == 41)
                    progressSeen.TrySetResult();
            };

            var task = drive.ScanCommand.ExecuteAsync(null);
            var scan = await Next(jobs.Tools.Scans);
            await Task.Run(() =>
            {
                scan.Progress!.Report((41, "Worker progress"));
                scan.Log("Worker log");
            });
            await progressSeen.Task.WaitAsync(Timeout);
            await Task.Run(() => scan.Finish("Worker result"));
            await task.WaitAsync(Timeout);
            Assert.Equal("Worker result", drive.DiscName);
            Assert.Contains(jobs.Main.ActivityEntries, entry => entry.Text.EndsWith("Worker log"));
            Assert.NotEmpty(notifications);
            Assert.All(notifications, actual => Assert.Same(context, actual));
            AssertIdle(jobs);
        });
    }

    private static Task WhenPhase(DriveViewModel drive, DrivePhase phase)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        drive.PropertyChanged += OnPhaseChanged;
        if (drive.Phase == phase) reached.TrySetResult();
        return reached.Task.WaitAsync(Timeout);

        void OnPhaseChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(drive.Phase) || drive.Phase != phase) return;
            drive.PropertyChanged -= OnPhaseChanged;
            reached.TrySetResult();
        }
    }

    private static void AssertIdle(Jobs jobs)
    {
        Assert.False(jobs.Main.HasActiveOperations);
        Assert.False(jobs.Main.IsRippingAll);
        Assert.False(jobs.Main.CancelAllCommand.CanExecute(null));
        Assert.Equal(0, jobs.Main.ActiveEncodes);
        Assert.All(jobs.Drives, d => Assert.Equal(DrivePhase.Idle, d.Phase));
    }

    private static void Select(DriveViewModel drive, int id = 0) =>
        drive.Titles.Add(new TitleViewModel(new Title { Id = id, Name = $"Title {id}" }) { IsSelected = true });

    private static Task<T> Next<T>(Channel<T> channel) => channel.Reader.ReadAsync().AsTask().WaitAsync(Timeout);

    private sealed class Jobs
    {
        public ControlledServices Tools { get; } = new();
        public MemoryFileSystem Fs { get; } = new();
        public FakeDriveService DriveService { get; }
        public GlobalSettings Settings { get; }
        public MainViewModel Main { get; }
        public IReadOnlyList<DriveViewModel> Drives => Main.Drives;

        public Jobs(int drives, int cap, int? selected = null, IUiDispatcher? dispatcher = null,
            Action<IRipEngineSettings>? captureSettings = null)
        {
            Settings = new()
            {
                IntermediatePath = @"C:\media\staging",
                OutputPath = @"C:\media\out",
                MaxConcurrentEncodes = cap
            };
            DriveService = new FakeDriveService(Enumerable.Range(0, drives).Select(d => (d, $@"{(char)('D' + d)}:\")).ToArray());
            Main = new MainViewModel(Tools, Tools, new MediaNamingService(), DriveService, Settings,
                dispatcher ?? new SynchronousDispatcher(), Fs, snapshot =>
                {
                    captureSettings?.Invoke(snapshot);
                    return (Tools, Tools);
                });
            for (var i = 0; i < drives; i++)
            {
                Drives[i].MediaName = $"Disc {i}";
                if (i < (selected ?? drives)) Select(Drives[i]);
            }
        }

        public Task StartRip(int drive) => Drives[drive].RipStandaloneCommand.ExecuteAsync(null);

        public async Task<RipCall[]> ReadRips(int count)
        {
            var result = new RipCall[count];
            for (var i = 0; i < count; i++) result[i] = await Next(Tools.Rips);
            return result;
        }

        public void FinishRip(RipCall rip)
        {
            Fs.Add(rip.Mkv);
            rip.Succeed(rip.Mkv);
        }
    }

    private class ProcessCall<T>(IProgress<(int, string)>? progress, Action<string> log, CancellationToken token)
    {
        private readonly TaskCompletionSource<T> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; } = token;
        public IProgress<(int, string)>? Progress { get; } = progress;
        public Action<string> Log { get; } = log;
        public void Succeed(T result) => _result.SetResult(result);
        public void Fail(string message) => _result.SetException(new InvalidOperationException(message));
        public Task<T> Run(bool holdCanceledCalls) => holdCanceledCalls ? _result.Task : _result.Task.WaitAsync(Token);
    }

    private sealed class RipCall(int drive, int title, string staging,
        IProgress<(int, string)>? progress, Action<string> log, CancellationToken token)
        : ProcessCall<string>(progress, log, token)
    {
        public int Drive { get; } = drive;
        public int Title { get; } = title;
        public string Staging { get; } = staging;
        public string Mkv => Path.Combine(Staging, $"title{Title}.mkv");
    }

    private sealed class EncodeCall(string input, string output,
        IProgress<(int, string)>? progress, Action<string> log, CancellationToken token)
        : ProcessCall<bool>(progress, log, token)
    {
        public string Input { get; } = input;
        public string Output { get; } = output;
    }

    private sealed class ScanCall(IProgress<(int, string)>? progress, Action<string> log, CancellationToken token)
        : ProcessCall<(Disk, List<Title>)>(progress, log, token)
    {
        public void Finish(string disc) => Succeed((new Disk { Name = disc }, [new Title { Id = 4, Name = "Scanned title" }]));
    }

    private sealed class ControlledServices : IMakeMkvService, IHandBrakeService
    {
        public Channel<RipCall> Rips { get; } = Channel.CreateUnbounded<RipCall>();
        public Channel<EncodeCall> Encodes { get; } = Channel.CreateUnbounded<EncodeCall>();
        public Channel<ScanCall> Scans { get; } = Channel.CreateUnbounded<ScanCall>();
        public bool HoldCanceledCalls { get; set; }

        public Task<string> RipTitleAsync(string titleId, string diskNumber, string outputPath,
            IProgress<(int Percent, string Status)>? progress, Action<string> log, CancellationToken ct)
        {
            var call = new RipCall(int.Parse(diskNumber), int.Parse(titleId), outputPath, progress, log, ct);
            var task = call.Run(HoldCanceledCalls);
            Rips.Writer.TryWrite(call);
            return task;
        }

        public Task ConvertVideoAsync(string inputFile, string outputFile,
            IProgress<(int Percent, string Status)>? progress, Action<string> log, CancellationToken ct)
        {
            var call = new EncodeCall(inputFile, outputFile, progress, log, ct);
            var task = call.Run(HoldCanceledCalls);
            Encodes.Writer.TryWrite(call);
            return task;
        }

        public Task<(Disk Disk, List<Title> Titles)> ScanDiskAsync(string diskNumber,
            IProgress<(int Percent, string Status)>? progress, Action<string> log, CancellationToken ct)
        {
            var call = new ScanCall(progress, log, ct);
            var task = call.Run(HoldCanceledCalls);
            Scans.Writer.TryWrite(call);
            return task;
        }
    }

    private sealed class MemoryFileSystem : IFileSystem
    {
        private readonly ConcurrentDictionary<string, byte> _files = new(StringComparer.OrdinalIgnoreCase);
        public string? MissingRoot { get; set; }
        public bool DirectoryExists(string path) => path != MissingRoot;
        public void DirectoryCreate(string path) { }
        public bool FileExists(string path) => _files.ContainsKey(path);
        public void FileDelete(string path) => _files.TryRemove(path, out _);
        public void Add(string path) => _files.TryAdd(path, 0);
    }

    private sealed class QueuedDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _actions = new();
        public void Post(Action action) => _actions.Enqueue(action);
        public void Drain()
        {
            while (_actions.TryDequeue(out var action)) action();
        }
    }

    private sealed class PumpContext : SynchronizationContext, IUiDispatcher, IDisposable
    {
        private readonly BlockingCollection<Action> _actions = [];
        public override void Post(SendOrPostCallback d, object? state) => Post(() => d(state));
        public void Post(Action action) => _actions.Add(action);

        public void Run(Func<Task> scenario)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                var completed = scenario();
                while (!completed.IsCompleted)
                {
                    Assert.True(_actions.TryTake(out var action, Timeout), "Timed out waiting for UI work.");
                    action!();
                }
                completed.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public void Dispose() => _actions.Dispose();
    }
}
