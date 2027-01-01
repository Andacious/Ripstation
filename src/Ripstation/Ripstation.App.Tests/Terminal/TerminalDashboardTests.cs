using System.Collections.Concurrent;
using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NSubstitute;
using Ripstation.Models;
using Ripstation.Services;
using Ripstation.Terminal;
using Ripstation.ViewModels;
using RipstationApp.Tests.Helpers;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Time;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace RipstationApp.Tests.Terminal;

public sealed class TerminalDashboardTests
{
    [Fact]
    public void PaletteSearchInvokesRefreshAndCompactLayoutPreservesDriveSelection()
    {
        using var harness = new DashboardHarness();
        harness.Run(
        () =>
        {
            Assert.Equal(32, harness.FeedPanel.Frame.X);
            harness.Key(Key.F2);
        },
        () =>
        {
            var picker = harness.View<TerminalList>("drive-options");
            harness.Key(Key.CursorDown);
            Assert.Same(harness.Model.Drives[1], picker.SelectedKey);
            harness.Key(Key.Enter);
        },
        () =>
        {
            Assert.Same(harness.Model.Drives[1], harness.View<TerminalList>("drives").SelectedKey);
            harness.App.Driver!.SetScreenSize(80, 24);
        },
        () =>
        {
            Assert.Equal(0, harness.FeedPanel.Frame.X);
            Assert.Same(harness.Model.Drives[1], harness.View<TerminalList>("drives").SelectedKey);
            harness.Key(Key.P.WithCtrl);
        },
        () =>
        {
            foreach (var c in "refresh")
                harness.Key(new Key(c));
            Assert.Equal("Refresh drives", harness.View<TerminalList>("commands").SelectedKey);
            harness.Key(Key.Enter);
        },
        () =>
        {
            Assert.Contains(harness.Model.LogLines, line => line.Contains("Detected 2 optical drive(s)"));
            harness.Key(Key.F10);
        });
    }

    [Fact]
    public void ScanOpensTitlePickerAndKeyboardSelectionCanStartRip()
    {
        using var harness = new DashboardHarness();
        harness.MakeMkv.ScanDiskAsync("0", Arg.Any<IProgress<(int, string)>>(),
                Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
            .Returns((new Disk { Name = "Test movie" }, new List<Title> { new() { Id = 4, Name = "Title four" } }));
        harness.MakeMkv.RipTitleAsync("4", "0", Arg.Any<string>(), Arg.Any<IProgress<(int, string)>>(),
                Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
            .Returns("staged.mkv");
        harness.Run(
        () => harness.Key(Key.F3),
        () =>
        {
            Assert.Equal("titles", harness.App.TopRunnableView?.Id);
            harness.Key(Key.Space);
            Assert.True(harness.Model.Drives[0].Titles[0].IsSelected);
            harness.Key(Key.Enter);
        },
        () => harness.Key(Key.F5),
        () =>
        {
            Assert.Contains(harness.Model.LogLines, line => line.Contains("Rip and encode complete"));
            Assert.False(harness.Model.HasActiveOperations);
            harness.Key(Key.F10);
        });
    }

    [Fact]
    public void ActivityDrillDownSeparatesTwoDriveJobs()
    {
        using var harness = new DashboardHarness();
        harness.MakeMkv.ScanDiskAsync(Arg.Any<string>(), Arg.Any<IProgress<(int, string)>>(),
                Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var drive = call.Arg<string>();
                call.Arg<Action<string>>()($"unique-drive-{drive}");
                return (new Disk { Name = $"Disc {drive}" }, new List<Title>());
            });
        harness.Run((1, () => harness.View<TerminalList>("feed").Source?.Count == 2),
        () =>
        {
            _ = harness.Model.Drives[0].ScanCommand.ExecuteAsync(null);
            _ = harness.Model.Drives[1].ScanCommand.ExecuteAsync(null);
        },
        () =>
        {
            var feed = harness.View<TerminalList>("feed");
            feed.SetFocus();
            feed.SelectKey(harness.Model.Drives[0].OperationId!.Value);
            harness.Key(Key.Enter);
        },
        () =>
        {
            var rows = harness.View<TerminalList>("log-entries").Source!.ToList().Cast<string>();
            Assert.Contains(rows, line => line.Contains("unique-drive-0"));
            Assert.DoesNotContain(rows, line => line.Contains("unique-drive-1"));
            harness.Key(Key.Esc);
        },
        () => harness.Key(Key.F10));
    }

    [Fact]
    public void QuitDuringScanConfirmsAndWaitsForTheTool()
    {
        using var harness = new DashboardHarness();
        var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.MakeMkv.ScanDiskAsync("0", Arg.Any<IProgress<(int, string)>>(),
                Arg.Any<Action<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => HoldScan(call.Arg<CancellationToken>()));
        harness.Run(
        () =>
        {
            harness.Key(Key.F3);
            Assert.True(harness.Model.HasActiveOperations);
            harness.Key(Key.C.WithCtrl);
        },
        () =>
        {
            Assert.NotEqual("dashboard", harness.App.TopRunnableView?.Id);
            harness.Key(Key.Esc);
        },
        () =>
        {
            Assert.True(harness.Model.HasActiveOperations);
            Assert.False(interrupted.Task.IsCompleted);
            harness.Key(Key.C.WithCtrl);
        },
        () => harness.ChooseButton("Cancel jobs and quit"),
        () =>
        {
            Assert.Equal("dashboard", harness.App.TopRunnableView?.Id);
            Assert.True(harness.Model.HasActiveOperations);
            release.TrySetResult();
        });
        Assert.True(interrupted.Task.IsCompletedSuccessfully);
        Assert.False(harness.Model.HasActiveOperations);
        Assert.Equal("Cancelled", harness.Model.Drives[0].ScanStatus);

        async Task<(Disk, List<Title>)> HoldScan(CancellationToken token)
        {
            using var registration = token.Register(() => interrupted.TrySetResult());
            await interrupted.Task;
            await release.Task;
            token.ThrowIfCancellationRequested();
            return (new Disk(), []);
        }
    }

    [Fact]
    public void SettingsApplyValidatesCapAndOnlyExplicitApplySaves()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ripstation-{Guid.NewGuid():N}.json");
        var store = new SettingsStore(path);
        try
        {
            using var harness = new DashboardHarness(store);
            harness.Run(
            () => harness.Key(Key.F8),
            () =>
            {
                harness.View<TextField>("encode-cap").Text = "9";
                harness.Key(Key.Esc);
            },
            () =>
            {
                Assert.False(File.Exists(path));
                Assert.Equal(2, harness.Model.Settings.MaxConcurrentEncodes);
                harness.Key(Key.F8);
            },
            () =>
            {
                harness.View<TextField>("encode-cap").Text = "0";
                harness.ChooseButton("Apply");
                Assert.Contains("positive integer", harness.View<Label>("settings-error").Text);
                Assert.False(File.Exists(path));
                harness.View<TextField>("encode-cap").Text = "3";
                harness.ChooseButton("Apply");
            },
            () =>
            {
                Assert.Equal(3, harness.Model.Settings.MaxConcurrentEncodes);
                Assert.Equal(3, store.Load().Settings.MaxConcurrentEncodes);
                harness.Key(Key.F10);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ListUpdatesKeepSelectionByIdentityAndFollowNewActivityOnlyAtEnd()
    {
        using var list = new TerminalList();
        list.Update([new(1, "First"), new(2, "Second"), new(3, "Last")]);
        list.SelectKey(2);
        list.Update([new(2, "Second updated"), new(3, "Last"), new(4, "New")], follow: true);
        Assert.Equal(2, list.SelectedKey);

        list.SelectKey(4);
        list.Update([new(3, "Last"), new(4, "New"), new(5, "Most recent")], follow: true);
        Assert.Equal(5, list.SelectedKey);
    }

    private sealed class DashboardHarness : IDisposable
    {
        private readonly TerminalDashboard _dashboard;
        private ExceptionDispatchInfo? _failure;

        public DashboardHarness(SettingsStore? settingsStore = null)
        {
            var input = Substitute.For<IInput<ConsoleKeyInfo>>();
            input.When(i => i.Run(Arg.Any<CancellationToken>()))
                .Do(call => call.Arg<CancellationToken>().WaitHandle.WaitOne());
            var output = new TestOutput();
            var monitor = Substitute.For<ISizeMonitor>();
            monitor.InitialSizeReceived.Returns(true);
            var inputProcessor = Substitute.For<IInputProcessor>();
            inputProcessor.GetParser().Returns(Substitute.For<IAnsiResponseParser>());
            var factory = Substitute.For<IComponentFactory<ConsoleKeyInfo>>();
            factory.CreateInput().Returns(input);
            factory.CreateOutput().Returns(output);
            factory.CreateSizeMonitor(Arg.Any<IOutput>(), Arg.Any<IOutputBuffer>()).Returns(monitor);
            factory.CreateInputProcessor(Arg.Any<ConcurrentQueue<ConsoleKeyInfo>>(), Arg.Any<ITimeProvider>())
                .Returns(inputProcessor);

            factory.GetDriverName().Returns(DriverRegistry.Names.DOTNET);
            // Terminal.Gui 2.6 uses this factory constructor for its own headless loop tests.
            var appType = typeof(Application).Assembly.GetType("Terminal.Gui.App.ApplicationImpl", throwOnError: true)!;
            var app = (IApplication)Activator.CreateInstance(appType, BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null, args: [factory], culture: null)!;
            App = app.Init();
            var settings = new GlobalSettings();
            Model = new MainViewModel(MakeMkv, Substitute.For<IHandBrakeService>(), new MediaNamingService(),
                new FakeDriveService((0, @"D:\"), (1, @"E:\")), settings, new TerminalDispatcher(App), new FakeFileSystem());
            _dashboard = new TerminalDashboard(App, Model,
                () => SettingsDialog.Edit(App, Model, settingsStore ?? throw new InvalidOperationException("Unexpected settings dialog.")));
        }

        public IApplication App { get; }
        public MainViewModel Model { get; }
        public IMakeMkvService MakeMkv { get; } = Substitute.For<IMakeMkvService>();
        public View FeedPanel => View<TerminalList>("feed").SuperView!;

        public T View<T>(string id) where T : View =>
            Assert.IsType<T>(Find(App.TopRunnableView, id));

        private static View? Find(View? parent, string id) => parent is null ? null : parent.Id == id ? parent
            : parent.SubViews.Select(child => Find(child, id)).FirstOrDefault(result => result is not null);

        public void Key(Key key) => App.Keyboard.RaiseKeyDownEvent(key);

        public void ChooseButton(string title)
        {
            var dialog = Assert.IsAssignableFrom<Dialog>(App.TopRunnableView);
            var button = Assert.Single(dialog.Buttons, button => button.Title.Replace("_", "") == title);
            if (!button.HasFocus)
                button.SetFocus();
            Assert.True(button.HasFocus);
            Key(global::Terminal.Gui.Input.Key.Enter);
        }

        private void After(Action action, int milliseconds = 20) =>
            App.AddTimeout(TimeSpan.FromMilliseconds(milliseconds), () =>
            {
                try { action(); }
                catch (Exception ex)
                {
                    _failure ??= ExceptionDispatchInfo.Capture(ex);
                    Stop();
                }
                return false;
            });

        public void Run(params Action[] steps) => Run(null, steps);

        public void Run((int Step, Func<bool> Ready)? waitBefore, params Action[] steps)
        {
            void Schedule(int index)
            {
                if (index < steps.Length)
                    After(() =>
                    {
                        if (waitBefore is { } wait && wait.Step == index && !wait.Ready())
                        {
                            Schedule(index);
                            return;
                        }
                        Schedule(index + 1);
                        steps[index]();
                    });
            }
            After(() => throw new TimeoutException("The terminal flow did not finish."), 5000);
            Schedule(0);
            _dashboard.Run();
            _failure?.Throw();
        }

        private void Stop()
        {
            if (App.TopRunnable is { } top) App.RequestStop(top);
            App.RequestStop(_dashboard);
        }

        public void Dispose()
        {
            _dashboard.Dispose();
            App.Dispose();
        }
    }

    private sealed class TestOutput : IOutput
    {
        private readonly ConcurrentQueue<SixelToRender> _sixels = new();
        private Size _size = new(120, 36);
        private Cursor _cursor = new();

        public bool Force16Colors { get; set; }
        public bool IsLegacyConsole { get; set; }
        public bool UseKittyGraphics { get; set; }
        public ConcurrentQueue<SixelToRender> GetSixels() => _sixels;
        public Size GetSize() => _size;
        public void SetSize(int width, int height) => _size = new Size(width, height);
        public void SetCursor(Cursor cursor) => _cursor = cursor;
        public Cursor GetCursor() => _cursor;
        public void Write(ReadOnlySpan<char> text) { }
        public void Write(IOutputBuffer buffer) { }
        public void Suspend() { }
        public string GetLastOutput() => string.Empty;
        public string ToAnsi(IOutputBuffer buffer) => string.Empty;
        public void Dispose() { }
    }
}
