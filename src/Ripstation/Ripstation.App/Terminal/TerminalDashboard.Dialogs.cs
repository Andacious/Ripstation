using Ripstation.ViewModels;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Row = Ripstation.Terminal.TerminalList.Row;

namespace Ripstation.Terminal;

internal sealed partial class TerminalDashboard
{
    private void ShowPalette()
    {
        using var dialog = Panel("Command palette", "palette");
        var query = Field(dialog, "Search", 0, string.Empty, 9);
        query.Id = "search";
        var results = new TerminalList { Id = "commands", Y = 2, Height = Dim.Fill(2) };
        dialog.Add(results);
        dialog.AddButton(new Button { Title = "_Close" });
        string? picked = null;

        void Update(string filter)
        {
            results.Update(Commands()
                .Where(action => action.Label.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Select(action => new Row(action.Label,
                    $"{action.Label,-26} {action.Key?.ToString() ?? "",-5} {action.Unavailable}")));
        }

        void Pick()
        {
            if (results.SelectedKey is not string label)
                return;
            picked = label;
            _app.RequestStop(dialog);
        }

        query.TextChanging += (_, args) => Update(args.Result ?? string.Empty);
        query.KeyDown += (_, key) =>
        {
            if (key == Key.Enter)
            {
                key.Handled = true;
                Pick();
            }
            else if (key == Key.CursorDown)
            {
                key.Handled = true;
                results.SetFocus();
            }
        };
        results.Accepting += (_, args) => { args.Handled = true; Pick(); };
        Update(string.Empty);
        _app.Run(dialog);
        if (!_quitting && picked is not null && Commands().FirstOrDefault(action => action.Label == picked) is { } action)
            Invoke(action);
    }

    private void PickDrive()
    {
        using var dialog = Panel("Switch drive", "drive-picker");
        var choices = new TerminalList { Id = "drive-options", Height = Dim.Fill(2) };
        dialog.Add(choices);
        dialog.AddButton(new Button { Title = "_Back" });
        void Update() => choices.Update(_model.Drives.Select(drive => new Row(drive, DriveLine(drive))));
        choices.Accepting += (_, args) =>
        {
            args.Handled = true;
            if (choices.SelectedKey is not DriveViewModel drive) return;
            _selectedDrive = drive;
            _drives.SelectKey(drive);
            _notice.Text = $"Selected {Display(drive.TabHeader)}.";
            _app.RequestStop(dialog);
        };
        Update();
        if (_selectedDrive is not null)
            choices.SelectKey(_selectedDrive);
        RunLiveDialog(dialog, Update);
    }

    private void EditTitles(DriveViewModel drive)
    {
        using var dialog = Panel($"Titles · {Display(drive.TabHeader)}", "titles");
        var list = new TerminalList { Id = "title-options", Y = 1, Height = Dim.Fill(2) };
        var info = new Label { Width = Dim.Fill() };
        dialog.Add(info, list);

        void Update()
        {
            info.Text = $"Space toggles a title.   {drive.SelectedTitleCount} selected.";
            list.Update(drive.Titles.Select(title => new Row(title,
                $"{(title.IsSelected ? "[x]" : "[ ]")} {title.Id,4}  {title.DurationDisplay,-9}  {title.Chapters,3} ch  {title.SizeDisplay,-10}  {Display(title.Name)}")));
        }

        list.KeyDown += (_, key) =>
        {
            if (key != Key.Space) return;
            key.Handled = true;
            if (list.SelectedKey is TitleViewModel title)
            {
                title.IsSelected = !title.IsSelected;
                Update();
            }
        };
        list.Accepting += (_, args) => { args.Handled = true; _app.RequestStop(dialog); };
        AddActionButton(dialog, "Select _all", () => { Execute(drive.SelectAllCommand); Update(); });
        AddActionButton(dialog, "C_lear", () => { Execute(drive.DeselectAllCommand); Update(); });
        dialog.AddButton(new Button { Title = "_Done" });
        Update();
        _app.Run(dialog);
    }

    private void EditMedia(DriveViewModel drive)
    {
        using var dialog = Panel($"Media details · {Display(drive.TabHeader)}", "media", rows: 12);
        var name = Field(dialog, "Media name", 0, drive.MediaName);
        var tv = new CheckBox { Y = 2, Title = "_TV show", Value = State(drive.IsTvMode) };
        var season = Field(dialog, "Season", 3, drive.Season.ToString());
        var first = Field(dialog, "First episode", 4, drive.EpisodeStart.ToString());
        var last = Field(dialog, "Last episode", 5, drive.EpisodeEnd.ToString());
        var eject = new CheckBox { Y = 6, Title = "_Eject after success", Value = State(drive.EjectWhenDone) };
        var error = new Label { Y = 7, Width = Dim.Fill() };
        dialog.Add(tv, eject, error);

        void ToggleEpisodeFields() => season.Enabled = first.Enabled = last.Enabled = tv.Value == CheckState.Checked;
        tv.ValueChanged += (_, _) => ToggleEpisodeFields();
        ToggleEpisodeFields();
        AddActionButton(dialog, "_Apply", () =>
        {
            var isTv = tv.Value == CheckState.Checked;
            if (isTv)
            {
                if (!int.TryParse(season.Text, out int s) || s < 1
                    || !int.TryParse(first.Text, out int start) || start < 1
                    || !int.TryParse(last.Text, out int end) || end < start)
                {
                    error.Text = "Enter a positive season and a valid episode range.";
                    return;
                }
                drive.Season = s;
                drive.EpisodeStart = start;
                drive.EpisodeEnd = end;
            }
            drive.MediaName = name.Text.Trim();
            drive.IsTvMode = isTv;
            drive.EjectWhenDone = eject.Value == CheckState.Checked;
            _app.RequestStop(dialog);
        });
        dialog.AddButton(new Button { Title = "_Back" });
        _app.Run(dialog);
    }

    private void OpenActivity()
    {
        if (_feed.SelectedKey is long operationId)
            OpenLog(operationId);
        else if (_model.ActivityEntries.Count > 0)
            OpenLog(null);
    }

    private void OpenLog(long? operationId)
    {
        using var dialog = Panel(operationId is null ? "Full activity log" : $"Job {operationId} · raw log", "log");
        var log = new TerminalList { Id = "log-entries", Height = Dim.Fill(2) };
        log.ViewportSettings |= ViewportSettingsFlags.HasHorizontalScrollBar;
        dialog.Add(log);
        dialog.AddButton(new Button { Title = "_Back" });
        void Update()
        {
            var rows = _model.ActivityEntries.Where(entry => operationId is null || entry.OperationId == operationId)
                .Select(entry => new Row(entry, Display(entry.Text))).ToArray();
            log.Update(rows.Length == 0 ? [new Row("empty", "No log entries yet.")] : rows, follow: true);
        }
        Update();
        RunLiveDialog(dialog, Update);
    }

    private void RunLiveDialog(Dialog dialog, Action update)
    {
        var timeout = _app.AddTimeout(TimeSpan.FromMilliseconds(125), () => { update(); return true; });
        try { _app.Run(dialog); }
        finally
        {
            if (timeout is not null)
                _app.RemoveTimeout(timeout);
        }
    }

    private void ShowHelp() => MessageBox.Query(_app, "Ripstation shortcuts",
        """
        Ctrl+P or /    Search all commands
        F2 / F3       Switch drive / scan disc
        F4 / F5       Select titles / rip selected drive
        F6 / F7       Rip all ready drives / cancel selected drive
        F8 / F9       Settings / full log
        F10, Ctrl+C   Quit
        Tab, arrows   Navigate   Space toggles titles
        Enter         Open or confirm   Esc backs out
        """, "Close");

    internal static Dialog Panel(string title, string id, int? rows = null) => new()
    {
        Title = title,
        Id = id,
        Width = Dim.Fill(4),
        Height = rows is int height ? height : Dim.Fill(4),
        X = Pos.Center(),
        Y = Pos.Center(),
        BorderStyle = LineStyle.Rounded
    };

    internal static TextField Field(Dialog dialog, string label, int row, string text, int labelColumns = 20)
    {
        var field = new TextField { X = labelColumns, Y = row, Width = Dim.Fill(1), Text = text };
        dialog.Add(new Label { Y = row, Text = label }, field);
        return field;
    }

    internal static void AddActionButton(Dialog dialog, string title, Action action)
    {
        var button = new Button { Title = title };
        button.Accepting += (_, args) => { args.Handled = true; action(); };
        dialog.AddButton(button);
    }

    private static CheckState State(bool value) => value ? CheckState.Checked : CheckState.UnChecked;
}
