using System.Collections.ObjectModel;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Ripstation.Terminal;

internal sealed class TerminalList : ListView
{
    private Row[] _rows = [];

    public TerminalList()
    {
        Width = Dim.Fill();
        Height = Dim.Fill();
        ViewportSettings |= ViewportSettingsFlags.HasVerticalScrollBar;
    }

    public object? SelectedKey => SelectedItem is int index && index >= 0 && index < _rows.Length
        ? _rows[index].Key
        : null;

    public void Update(IEnumerable<Row> rows, bool follow = false)
    {
        Row[] next = rows.ToArray();
        if (_rows.SequenceEqual(next))
            return;

        var selected = SelectedKey;
        var previous = SelectedItem.GetValueOrDefault();
        var offset = Viewport.Location;
        var top = offset.Y >= 0 && offset.Y < _rows.Length ? _rows[offset.Y].Key : null;
        var atEnd = _rows.Length == 0 || previous == _rows.Length - 1;
        _rows = next;
        SetSource(new ObservableCollection<string>(next.Select(row => row.Text)));

        if (next.Length == 0)
            return;

        var selectedIndex = Array.FindIndex(next, row => Equals(row.Key, selected));
        SelectedItem = follow && atEnd ? next.Length - 1
            : selectedIndex >= 0 ? selectedIndex : Math.Clamp(previous, 0, next.Length - 1);

        if (follow && atEnd)
            EnsureSelectedItemVisible();
        else
        {
            var topIndex = Array.FindIndex(next, row => Equals(row.Key, top));
            var viewport = Viewport;
            viewport.Location = new(offset.X, topIndex >= 0 ? topIndex : offset.Y);
            Viewport = viewport;
        }
    }

    public void SelectKey(object key)
    {
        var index = Array.FindIndex(_rows, row => Equals(row.Key, key));
        if (index >= 0)
        {
            SelectedItem = index;
            EnsureSelectedItemVisible();
        }
    }

    public sealed record Row(object Key, string Text);
}
