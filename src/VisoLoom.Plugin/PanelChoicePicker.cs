using Eto.Drawing;
using Eto.Forms;

namespace VisoLoom.Plugin;

internal sealed record PanelChoice(string Key, string Section, string Name, string Destination, string Status = "",
    string Subgroup = "", string Description = "", string ModelId = "", string Version = "");

internal sealed class PanelChoicePicker : StackLayout
{
    private const int RowHeight = 23;
    private const int VisibleRows = 13;
    private sealed record ChoiceRow(string Title, PanelChoice? Choice = null, bool Section = false);
    private readonly Button opener = new() { Width = 1, Cursor = Cursors.Pointer };
    private readonly WrappingLabel destination = SettingsLayout.Secondary("");
    private readonly StackLayout rows = SettingsLayout.Stack();
    private readonly Panel options;
    private GridView? list;
    private IReadOnlyList<PanelChoice> choices = [];
    private PanelChoice? selection;

    public PanelChoicePicker()
    {
        Orientation = Orientation.Vertical;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Spacing = 2;
        rows.Spacing = 4;
        options = SettingsLayout.Inset(rows);
        options.Visible = false;
        Items.Add(opener);
        Items.Add(destination);
        opener.Click += (_, _) =>
        {
            if (options.Visible) Dismiss();
            else Open();
        };
        opener.KeyDown += (_, e) =>
        {
            if (e.Key == Keys.Down)
            {
                if (!options.Visible) Open();
                if (list is { } grid && grid.DataStore is ChoiceRow[] items)
                {
                    grid.Focus();
                    Move(grid, items, 1);
                }
                e.Handled = true;
            }
            else
                HandleEscape(e);
        };
    }

    public Control Options => options;
    public event Action<string>? ChoiceSelected;
    public event Action? Opened;
    public void Dismiss() => options.Visible = false;

    private void Open()
    {
        PopulateRows();
        options.Visible = true;
        opener.Focus();
        Opened?.Invoke();
    }

    public void Update(IReadOnlyList<PanelChoice> next, PanelChoice current)
    {
        if (selection == current && choices.SequenceEqual(next))
            return;
        selection = current;
        choices = next;
        UpdateOpener();
        destination.Text = current.Status.Length == 0 ? current.Destination : $"{current.Destination} · {current.Status}";
        destination.Visible = destination.Text.Length != 0;

        if (options.Visible)
            PopulateRows();
    }

    private void UpdateOpener()
    {
        opener.Text = selection?.Name + "  ▾";
        opener.ToolTip = selection is { } choice ? ChoiceDetails(choice) : null;
    }

    private void PopulateRows()
    {
        var old = rows.Items.Select(item => item.Control).ToArray();
        rows.Items.Clear();
        foreach (var control in old)
            control.Dispose();

        var items = new List<ChoiceRow>();
        foreach (var section in choices.Where(choice => choice.Section != "Diagnostics").GroupBy(choice => choice.Section))
        {
            items.Add(new(section.Key, Section: true));
            foreach (var provider in section.GroupBy(choice => choice.Subgroup))
            {
                if (provider.Key.Length > 0) items.Add(new(provider.Key));
                items.AddRange(provider.Select(Choice));
            }
        }
        list = ChoiceRows(items.ToArray(), VisibleRows);
        rows.Items.Add(list);
        var diagnostics = choices.Where(choice => choice.Section == "Diagnostics").Select(Choice).ToArray();
        if (diagnostics.Length > 0)
        {
            rows.Items.Add(SettingsLayout.Rule());
            rows.Items.Add(new Expander { Header = "Diagnostics", Expanded = false, Content = ChoiceRows(diagnostics, 1) });
        }
    }

    private static ChoiceRow Choice(PanelChoice entry) =>
        new(entry.Status.Length > 0 ? $"{entry.Name} · {entry.Status}" : entry.Name, entry);

    private GridView ChoiceRows(ChoiceRow[] items, int visibleRows)
    {
        var grid = new GridView
        {
            ShowHeader = false, Border = BorderType.None, GridLines = GridLines.None,
            RowHeight = RowHeight, Width = 1, Height = Math.Min(items.Length, visibleRows) * RowHeight + 2,
            DataStore = items, BackgroundColor = SystemColors.Control
        };
        grid.Columns.Add(new GridColumn
        {
            Expand = true,
            DataCell = new TextBoxCell { Binding = Binding.Property<ChoiceRow, string>(row => row.Title) }
        });
        grid.Columns.Add(new GridColumn
        {
            Width = 23,
            DataCell = new TextBoxCell
            {
                TextAlignment = TextAlignment.Center,
                Binding = Binding.Property<ChoiceRow, string>(row => IsCurrent(row) ? "✓" : "")
            }
        });
        int hovered = -1;
        grid.CellFormatting += (_, e) =>
        {
            if (e.Item is not ChoiceRow row)
                return;
            // The saved choice uses a persistent tint. Leave active keyboard
            // selection colors to the host, which draws its own focus highlight.
            if (e.Row == grid.SelectedRow && grid.HasFocus)
                return;
            bool marked = IsCurrent(row);
            var surface = SystemColors.Control;
            if (row.Choice is null || marked) e.Font = SystemFonts.Bold();
            e.ForegroundColor = SystemColors.ControlText;
            e.BackgroundColor = marked ? Color.Blend(surface, SystemColors.Highlight, 0.19f)
                : e.Row == hovered ? Color.Blend(surface, SystemColors.Highlight, 0.10f)
                : row.Section ? Color.Blend(surface, SystemColors.ControlText, 0.06f) : surface;
        };
        grid.MouseMove += (_, e) =>
        {
            var cell = grid.GetCellAt(e.Location);
            Hover(cell?.Item is ChoiceRow { Choice: not null } ? cell.RowIndex : -1);
        };
        grid.MouseLeave += (_, _) => Hover(-1);
        grid.CellClick += (_, e) =>
        {
            if ((e.Buttons & MouseButtons.Primary) == 0)
                return;
            if (e.Item is ChoiceRow { Choice: { } choice })
                Choose(choice);
            else
                grid.SelectedRow = -1;
        };
        grid.KeyDown += (_, e) =>
        {
            if (e.Key is Keys.Up or Keys.Down)
            {
                Move(grid, items, e.Key == Keys.Down ? 1 : -1);
                e.Handled = true;
            }
            else if (e.Key is Keys.Enter or Keys.Space && grid.SelectedItem is ChoiceRow { Choice: { } choice })
            {
                Choose(choice);
                e.Handled = true;
            }
            else HandleEscape(e);
        };
        return grid;

        void Hover(int next)
        {
            if (hovered == next) return;
            int previous = hovered;
            hovered = next;
            if (previous >= 0) grid.ReloadData(previous);
            if (next >= 0) grid.ReloadData(next);
            grid.Cursor = next >= 0 ? Cursors.Pointer : Cursors.Default;
            grid.ToolTip = next >= 0 && items[next].Choice is { } choice ? ChoiceDetails(choice) : null;
        }
    }

    private static void Move(GridView grid, ChoiceRow[] items, int step)
    {
        int row = grid.SelectedRow < 0 && step < 0 ? items.Length : grid.SelectedRow;
        for (int index = row + step; (uint)index < (uint)items.Length; index += step)
        {
            if (items[index].Choice is not { } choice) continue;
            grid.SelectedRow = index;
            grid.ToolTip = ChoiceDetails(choice);
            grid.ScrollToRow(index);
            break;
        }
    }

    private bool IsCurrent(ChoiceRow row) => row.Choice is { } choice && choice.Key == selection?.Key;

    private void HandleEscape(KeyEventArgs e)
    {
        if (e.Key != Keys.Escape || !options.Visible) return;
        Dismiss();
        opener.Focus();
        e.Handled = true;
    }

    private void Choose(PanelChoice choice)
    {
        if (!Enabled || !options.Visible || !choices.Any(available => available.Key == choice.Key))
            return;
        Dismiss();
        ChoiceSelected?.Invoke(choice.Key);
        opener.Focus();
    }

    private static string ChoiceDetails(PanelChoice choice)
    {
        if (choice.ModelId.Length == 0)
            return choice.Description.Length > 0 ? choice.Description : choice.Name;
        string detail = $"{choice.Name}\nModel ID · {choice.ModelId}";
        if (choice.Version.Length > 0 && choice.Version != choice.ModelId)
            detail += $"\nVersion · {choice.Version}";
        return detail;
    }
}
