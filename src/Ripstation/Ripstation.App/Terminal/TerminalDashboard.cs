using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Ripstation.ViewModels;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;
using Row = Ripstation.Terminal.TerminalList.Row;

namespace Ripstation.Terminal;

internal sealed partial class TerminalDashboard : Window
{
    private const int WideColumns = 104;
    private const string Spinner = "|/-\\";
    private readonly IApplication _app;
    private readonly MainViewModel _model;
    private readonly Action _editSettings;
    private readonly Label _header;
    private readonly Label _notice;
    private readonly FrameView _drivePanel;
    private readonly FrameView _feedPanel;
    private readonly TerminalList _drives;
    private readonly TerminalList _feed;
    private DriveViewModel? _selectedDrive;
    private bool? _wide;
    private bool _confirmingQuit;
    private bool _quitting;
    private int _tick;

    public TerminalDashboard(IApplication app, MainViewModel model, Action editSettings)
    {
        _app = app;
        _model = model;
        _editSettings = editSettings;

        Id = "dashboard";
        BorderStyle = LineStyle.None;
        Width = Dim.Fill();
        Height = Dim.Fill();
        _header = new Label { X = 1, Y = 0, Width = Dim.Fill(1) };
        var chrome = new Color("#17212F");
        _header.SetScheme(new Scheme(new Attribute(new Color("#57D5B0"), chrome)));
        _notice = new Label { X = 1, Y = Pos.AnchorEnd(2), Width = Dim.Fill(1) };
        var shortcuts = new Label
        {
            X = 1, Y = Pos.AnchorEnd(1), Width = Dim.Fill(1),
            Text = "  / Commands  F2 Drives  F3 Scan  F4 Titles  F5 Rip  F6 Rip all  ? Help"
        };
        shortcuts.SetScheme(new Scheme(new Attribute(new Color("#B7BFD4"), chrome)));
        _drivePanel = new FrameView { Title = " Drives ", BorderStyle = LineStyle.Rounded };
        _feedPanel = new FrameView { Title = " Activity · Enter for details ", BorderStyle = LineStyle.Rounded };
        _drives = new TerminalList { Id = "drives" };
        _feed = new TerminalList { Id = "feed" };
        _drives.Accepting += (_, args) => { args.Handled = true; SelectDrive(); };
        _feed.Accepting += (_, args) => { args.Handled = true; OpenActivity(); };
        _drivePanel.Add(_drives);
        _feedPanel.Add(_feed);
        Add(_header, _drivePanel, _feedPanel, _notice, shortcuts);
        _selectedDrive = model.Drives.FirstOrDefault();
        ApplyLayout();
        Refresh();
    }

    public void Run()
    {
        _app.Keyboard.KeyDown += OnKeyDown;
        _app.ScreenChanged += OnScreenChanged;
        Console.CancelKeyPress += OnConsoleCancel;
        var refresh = _app.AddTimeout(TimeSpan.FromMilliseconds(125), () =>
        {
            _tick = (_tick + 1) % Spinner.Length;
            Refresh();
            return true;
        });
        try
        {
            _app.Run(this);
        }
        finally
        {
            if (refresh is not null)
                _app.RemoveTimeout(refresh);
            Console.CancelKeyPress -= OnConsoleCancel;
            _app.ScreenChanged -= OnScreenChanged;
            _app.Keyboard.KeyDown -= OnKeyDown;
        }
    }

    private void OnScreenChanged(object? sender, EventArgs<System.Drawing.Rectangle> args) => ApplyLayout();

    private void ApplyLayout()
    {
        var wide = _app.Screen.Width >= WideColumns;
        if (_wide == wide)
            return;
        _wide = wide;
        _drivePanel.Y = 2;
        _drivePanel.Width = wide ? 32 : Dim.Fill();
        _drivePanel.Height = wide ? Dim.Fill(2) : 6;
        _feedPanel.X = wide ? 32 : 0;
        _feedPanel.Y = wide ? 2 : 8;
        _feedPanel.Width = Dim.Fill();
        _feedPanel.Height = Dim.Fill(2);
    }

    private void Refresh()
    {
        _selectedDrive ??= _model.Drives.FirstOrDefault();
        var selected = _selectedDrive is { } drive ? Display(drive.TabHeader) : "No optical drives";
        _header.Text = $"RIPSTATION   Encodes {_model.ActiveEncodes}/{_model.Settings.MaxConcurrentEncodes}   |   {selected}";
        _drives.Update(_model.Drives.Count > 0
            ? _model.Drives.Select(d => new Row(d, DriveLine(d)))
            : [new Row("empty", "No drives. Use Refresh drives.")]);
        _feed.Update(ActivityRows(), follow: true);
        if (_quitting)
            _notice.Text = "Cancelling jobs and waiting for the tools to exit...";
        else if (string.IsNullOrEmpty(_notice.Text))
            _notice.Text = "Enter opens details. F2 switches drives.";
    }

    private IEnumerable<Row> ActivityRows()
    {
        if (_model.ActivityEntries.Count == 0)
        {
            yield return new Row("welcome", "Ready. Use / to refresh drives or F3 to scan a disc.");
            yield break;
        }

        var entries = _model.ActivityEntries.ToArray();
        var jobs = entries.Where(entry => entry.OperationId.HasValue)
            .GroupBy(entry => entry.OperationId!.Value).ToDictionary(group => group.Key, group => group.Last());
        foreach (var entry in entries)
        {
            if (entry.OperationId is long id)
            {
                if (Equals(entry, jobs[id]))
                    yield return new Row(id, $"[Drive {entry.DriveNumber}] {Display(entry.Text)}");
            }
            else
                yield return new Row(entry, Display(entry.Text));
        }
    }

    private string DriveLine(DriveViewModel drive)
    {
        var mark = ReferenceEquals(_selectedDrive, drive) ? ">" : " ";
        var (phase, percent) = drive.Phase switch
        {
            DrivePhase.Scanning => ("Scan", drive.ScanProgress),
            DrivePhase.Ripping => ("Rip", drive.RipProgress),
            DrivePhase.WaitingToEncode => ("Waiting for slot", 0),
            DrivePhase.Encoding => ("Encode", drive.RipProgress),
            _ => ("Idle", -1)
        };
        var progress = percent > 0 ? $" {Math.Min(percent, 100),3}%" : percent == 0 ? $" {Spinner[_tick]}" : "";
        var identity = string.IsNullOrWhiteSpace(drive.DriveLetter) ? $"#{drive.DiskNumber}" : drive.DriveLetter.TrimEnd('\\');
        var label = !string.IsNullOrWhiteSpace(drive.DiscName) ? drive.DiscName : drive.VolumeLabel;
        return $"{mark} {identity,-4} {phase}{progress}  {Display(label)}";
    }

    private void SelectDrive()
    {
        if (_drives.SelectedKey is DriveViewModel drive)
        {
            _selectedDrive = drive;
            _notice.Text = $"Selected {Display(drive.TabHeader)}.";
            Refresh();
        }
    }

    private void OnConsoleCancel(object? sender, ConsoleCancelEventArgs args)
    {
        args.Cancel = true;
        _app.Invoke(() => Observe(QuitAsync));
    }

    private void OnKeyDown(object? sender, Key key)
    {
        if (key.Handled || key.EventType == KeyEventType.Release)
            return;
        if (key == Key.C.WithCtrl)
        {
            key.Handled = true;
            Observe(QuitAsync);
            return;
        }
        if (!ReferenceEquals(_app.TopRunnable, this))
            return;

        char character = key.AsRune.IsAscii ? (char)key.AsRune.Value : '\0';
        if (key == Key.P.WithCtrl || character == '/')
        {
            key.Handled = true;
            if (!_quitting) ShowPalette();
        }
        else if (character == '?')
        {
            key.Handled = true;
            if (!_quitting) ShowHelp();
        }
        else if (key == Key.Esc)
        {
            key.Handled = true;
            Observe(QuitAsync);
        }
        else if (Commands().FirstOrDefault(action => action.Key is { } shortcut && shortcut == key) is { } action)
        {
            key.Handled = true;
            Invoke(action);
        }
    }

    private IEnumerable<TerminalAction> Commands()
    {
        var drive = _selectedDrive;
        var idle = drive?.Phase == DrivePhase.Idle;
        const string noDrive = "Select an optical drive first.";
        const string busy = "The selected drive is busy.";
        string? DriveReady() => drive is null ? noDrive : idle ? null : busy;

        yield return new("Switch drive", Key.F2, _model.Drives.Count == 0 ? "No optical drives detected." : null, PickDrive);
        yield return new("Refresh drives", null, null, () => Execute(_model.DetectDrivesCommand));
        yield return new("Scan disc", Key.F3,
            DriveReady() ?? WhenUnavailable(drive?.ScanCommand, "Set the MakeMKV path in Settings."),
            () => { if (drive is not null) Observe(() => ScanAsync(drive)); });
        yield return new("Select titles", Key.F4, DriveReady() ?? (drive?.Titles.Count > 0 ? null : "Scan a disc first."),
            () => { if (drive is not null) EditTitles(drive); });
        yield return new("Edit media details", null, DriveReady(),
            () => { if (drive is not null) EditMedia(drive); });
        yield return new("Rip selected drive", Key.F5,
            DriveReady() ?? WhenUnavailable(drive?.RipStandaloneCommand, "Select valid titles and check media details and tool paths."),
            () => { if (drive is not null) Execute(drive.RipStandaloneCommand); });
        yield return new("Rip all ready drives", Key.F6,
            WhenUnavailable(_model.RipAllCommand, _model.IsRippingAll
                ? "A Rip All batch is already running. You can still start an idle drive on its own."
                : "Select valid titles on at least one idle drive."),
            () => Execute(_model.RipAllCommand));
        yield return new("Cancel selected drive", Key.F7, WhenUnavailable(drive?.CancelCommand, "No work on the selected drive."),
            () => { if (drive is not null) Execute(drive.CancelCommand); });
        yield return new("Cancel all jobs", null, WhenUnavailable(_model.CancelAllCommand, "No jobs are active."),
            () => { if (Confirm("Cancel all jobs?", "Stop all active and waiting operations?", "Cancel jobs")) Execute(_model.CancelAllCommand); });
        yield return new("Settings", Key.F8, _model.HasActiveOperations ? "Wait for active jobs to finish." : null, _editSettings);
        yield return new("View full log", Key.F9, null, () => OpenLog(null));
        yield return new("Clear activity and log", null, _model.HasActiveOperations ? "Wait for active jobs to finish." : null,
            () => { if (Confirm("Clear history?", "Remove this session's displayed activity and logs?", "Clear")) Execute(_model.ClearLogCommand); });
        yield return new("Eject selected drive", null, DriveReady(),
            () => { if (drive is not null && Confirm("Eject disc?", Display(drive.TabHeader), "Eject")) Execute(drive.EjectCommand); });
        yield return new("Eject all drives", null, _model.Drives.Count == 0 ? "No optical drives detected."
            : _model.HasActiveOperations ? "Wait for active jobs to finish." : null,
            () => { if (Confirm("Eject all drives?", "Eject discs from all detected drives?", "Eject all")) Execute(_model.EjectAllCommand); });
        yield return new("Quit", Key.F10, null, () => Observe(QuitAsync));
    }

    private void Invoke(TerminalAction action)
    {
        if (_quitting) return;
        if (action.Unavailable is { } why)
        {
            _notice.Text = $"{action.Label}: {why}";
            return;
        }
        action.Execute();
        Refresh();
    }

    private void Execute(ICommand command)
    {
        if (command.CanExecute(null))
        {
            if (command is IAsyncRelayCommand asyncCommand)
                Observe(() => asyncCommand.ExecuteAsync(null));
            else
                command.Execute(null);
        }
    }

    private async Task ScanAsync(DriveViewModel drive)
    {
        await drive.ScanCommand.ExecuteAsync(null);
        if (!_quitting && drive.Titles.Count > 0 && ReferenceEquals(_selectedDrive, drive)
            && ReferenceEquals(_app.TopRunnable, this))
            EditTitles(drive);
    }

    private async Task QuitAsync()
    {
        if (_confirmingQuit || _quitting)
            return;

        _confirmingQuit = true;
        try
        {
            if (_model.HasActiveOperations && !Confirm("Jobs are active", "Cancel all jobs and quit Ripstation?", "Cancel jobs and quit"))
                return;
            _quitting = true;
            Refresh();
            await _model.CancelAndWaitAsync();
            if (!ReferenceEquals(_app.TopRunnable, this))
                _app.RequestStop();
            _app.RequestStop(this);
        }
        finally
        {
            _confirmingQuit = false;
            if (!StopRequested)
                _quitting = false;
        }
    }

    private void Observe(Func<Task> action) => _ = ReportFailureAsync(action);

    private async Task ReportFailureAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            _notice.Text = Display(ex.Message);
            _model.LogFromThread($"Action failed: {ex.Message}");
        }
    }

    private static string? WhenUnavailable(ICommand? command, string explanation) =>
        command?.CanExecute(null) == true ? null : explanation;

    internal static string Display(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c));

    private bool Confirm(string title, string message, string action) =>
        MessageBox.Query(_app, title, message, action, "Back") == 0;

    private sealed record TerminalAction(string Label, Key? Key, string? Unavailable, Action Execute);
}
