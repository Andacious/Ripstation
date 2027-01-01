using Ripstation.Services;
using Ripstation.Terminal;
using Ripstation.ViewModels;
using Terminal.Gui.App;

namespace Ripstation;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
        {
            Console.Error.WriteLine("Ripstation requires 64-bit Windows and .NET 10.");
            return 1;
        }

        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("Ripstation needs an interactive terminal. Run it in Windows Terminal without redirecting input or output.");
            return 1;
        }

        try
        {
            RunTerminal();
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or PlatformNotSupportedException)
        {
            Console.Error.WriteLine($"Ripstation could not run in this terminal: {ex.Message}");
            return 1;
        }
    }

    private static void RunTerminal()
    {
        var store = new SettingsStore();
        var (settings, warning) = store.Load();
        var fileSystem = new FileSystem();
        var processes = new ProcessRunner();
        using var app = Application.Create();
        app.AppModel = AppModel.FullScreen;
        app.Init();

        (IMakeMkvService MakeMkv, IHandBrakeService HandBrake) Tools(IRipEngineSettings engine) =>
            (new MakeMkvService(processes, engine, fileSystem), new HandBrakeService(processes, engine, fileSystem));

        var tools = Tools(settings);
        var model = new MainViewModel(
            tools.MakeMkv,
            tools.HandBrake,
            new MediaNamingService(),
            new DriveService(),
            settings,
            new TerminalDispatcher(app),
            fileSystem,
            Tools);

        // Post once the event loop is running, instead of depending on startup dispatch.
        if (warning is not null)
            app.AddTimeout(TimeSpan.Zero, () => { model.LogFromThread(warning); return false; });

        using var dashboard = new TerminalDashboard(app, model, () => SettingsDialog.Edit(app, model, store));
        dashboard.Run();
    }
}
