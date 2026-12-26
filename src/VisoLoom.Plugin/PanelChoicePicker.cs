using Eto.Drawing;
using Eto.Forms;

namespace VisoLoom.Plugin;

internal sealed record PanelChoice(string Key, string Section, string Name, string Destination, string Status = "",
    string Subgroup = "", string Description = "", string ModelId = "", string Version = "");

internal sealed class PanelChoicePicker : StackLayout
{
    private const int RowHeight = 28;
    private const int VisibleRows = 13;
    private const int PickerHeight = 260;
    private sealed record ChoiceRow(string Title, PanelChoice? Choice = null, bool Section = false);
    private readonly Button opener = new() { Width = 1, Height = RenderControlStyle.FieldHeight - 2, Cursor = Cursors.Pointer };
    private readonly Drawable chevron = new() { Width = 21, Cursor = Cursors.Pointer, CanFocus = false };
    private readonly Panel field = new() { Padding = 1 };
    private readonly Panel insetRule = new() { Width = 2 };
    private bool hovering;
    private readonly WrappingLabel destination = SettingsLayout.Secondary("");
    private readonly StackLayout rows = SettingsLayout.Stack();
    private readonly Panel options;
    private readonly ContextMenu? menu;
    private readonly bool groupProviders;
    private readonly StackLayout providerLayout = SettingsLayout.Stack();
    private readonly StackLayout variants = SettingsLayout.Stack();
    private readonly StackLayout grouped;
    private readonly Dictionary<string, ToggleButton> providerButtons = [];
    private readonly List<RenderButtonSurface> providerSurfaces = [];
    private string? shownProvider;
    private IGrouping<string, PanelChoice>? shownGroup;
    private readonly TextBox search = new() { PlaceholderText = "Search models…" };
    private readonly StackLayout searchRow;
    private int dockWidth;
    private GridView? list;
    private Panel? variantFrame;
    private IReadOnlyList<PanelChoice> choices = [];
    private PanelChoice? selection;

    public PanelChoicePicker(bool groupProviders = false, bool useMenu = false)
    {
        this.groupProviders = groupProviders;
        Orientation = Orientation.Vertical;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Spacing = 2;
        rows.Spacing = 4;
        grouped = SettingsLayout.Row(providerLayout, variants);
        grouped.VerticalContentAlignment = VerticalAlignment.Top;
        grouped.Items[0].Expand = false;
        grouped.Items[1].Expand = true;
        search.Width = 1;
        searchRow = SettingsLayout.Stack(search);
        searchRow.Visible = false;
        search.KeyDown += (_, e) => HandleEscape(e);
        search.TextChanged += (_, _) =>
        {
            if (isOpen && shownGroup is not null)
                ShowProvider(shownGroup);
        };
        options = new Panel
        {
            Padding = new Padding(0, 7),
            Visible = false,
            Content = new TableLayout
            {
                Spacing = new Size(10, 0),
                Rows = { new TableRow(insetRule, new TableCell(groupProviders
                    ? (Control)SettingsLayout.Stack(searchRow, grouped) : rows, true)) }
            }
        };
        if (useMenu)
        {
            menu = new ContextMenu();
            menu.Closed += (_, _) =>
            {
                Dismiss();
                MenuClosed?.Invoke();
            };
        }
        var fieldText = groupProviders ? SettingsLayout.Stack(opener, destination) : null;
        if (fieldText is not null)
        {
            fieldText.Spacing = 0;
            fieldText.Padding = new Padding(0, 0, 0, 4);
        }
        field.Content = new TableLayout
        {
            Padding = new Padding(7, 0, 3, 0),
            Rows = { new TableRow(new TableCell((Control?)fieldText ?? opener, true), chevron) }
        };
        Items.Add(field);
        field.Load += (_, _) => RenderControlStyle.RoundSurface(field);
        if (!groupProviders) Items.Add(destination);
        destination.Visible = false;
        RenderControlStyle.StyleButton(opener, alignLeft: true);
        opener.Load += (_, _) => RenderControlStyle.StyleButton(opener, alignLeft: true);
        chevron.Paint += (_, e) =>
        {
            float x = chevron.Width / 2f, y = chevron.Height / 2f;
            float offset = isOpen ? -2.5f : 2.5f;
            var color = Enabled ? RenderControlStyle.Text(RenderControlStyle.IsDark) : RenderControlStyle.Secondary(RenderControlStyle.IsDark);
            using var pen = new Pen(color, 1.35f);
            e.Graphics.DrawLine(pen, x - 4, y - offset, x, y + offset);
            e.Graphics.DrawLine(pen, x, y + offset, x + 4, y - offset);
        };
        chevron.MouseDown += (_, e) => ActivateField(e);
        if (groupProviders) destination.MouseDown += (_, e) => ActivateField(e);
        foreach (var target in new Control[] { opener, chevron })
        {
            target.MouseEnter += (_, _) => { hovering = true; UpdateOutline(); };
            target.MouseLeave += (_, _) => { hovering = false; UpdateOutline(); };
        }
        opener.GotFocus += (_, _) => UpdateOutline();
        opener.LostFocus += (_, _) => UpdateOutline();
        RefreshAppearance();
        opener.Click += (_, _) => { if (isOpen) Dismiss(); else Open(); };
        opener.KeyDown += (_, e) =>
        {
            if (e.Key == Keys.Down)
            {
                if (!isOpen) Open();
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
    public event Action? MenuClosed;
    private bool isOpen;

    public void Dismiss()
    {
        if (!isOpen) return;
        isOpen = options.Visible = false;
        chevron.Invalidate();
    }

    public void RefreshAppearance()
    {
        bool dark = RenderControlStyle.IsDark;
        field.Content.BackgroundColor = RenderControlStyle.Field(dark);
        opener.BackgroundColor = RenderControlStyle.Field(dark);
        opener.TextColor = RenderControlStyle.Text(dark);
        destination.TextColor = RenderControlStyle.Secondary(dark);
        insetRule.BackgroundColor = RenderControlStyle.Divider(dark);
        foreach (var surface in providerSurfaces) surface.Refresh();
        foreach (var rule in providerLayout.Items.Select(item => item.Control).OfType<Panel>().Where(panel => panel.Content is null))
            rule.BackgroundColor = RenderControlStyle.Divider(dark);
        if (variantFrame is not null) variantFrame.BackgroundColor = RenderControlStyle.Divider(dark);
        if (list is { } grid)
        {
            grid.BackgroundColor = RenderControlStyle.Field(dark);
            if (grid.DataStore is ChoiceRow[] items)
                for (int row = 0; row < items.Length; row++) grid.ReloadData(row);
        }
        UpdateOutline();
        chevron.Invalidate();
    }

    private void ActivateField(MouseEventArgs e)
    {
        if (Enabled && (e.Buttons & MouseButtons.Primary) != 0) opener.PerformClick();
    }

    private void UpdateOutline()
    {
        bool dark = RenderControlStyle.IsDark;
        field.BackgroundColor = !Enabled ? RenderControlStyle.Divider(dark)
            : opener.HasFocus ? RenderControlStyle.Focus(dark)
            : hovering ? Color.Blend(RenderControlStyle.Divider(dark), RenderControlStyle.Focus(dark), 0.30f)
            : RenderControlStyle.Divider(dark);
    }

    public void SetDockWidth(int width)
    {
        if (dockWidth == width) return;
        dockWidth = width;
        if (isOpen && groupProviders) PopulateProviders();
    }

    private void Open()
    {
        if (groupProviders)
            search.Text = "";
        if (menu is not null)
        {
            if (choices.Count == 0) return;
            BuildMenu();
            opener.Focus();
            isOpen = true;
            chevron.Invalidate();
            Opened?.Invoke();
            menu.Show(field, new PointF(0, field.Height));
            return;
        }

        isOpen = options.Visible = true;
        chevron.Invalidate();
        shownProvider = selection is { } selected ? Provider(selected) : null;
        PopulateRows();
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

        if (isOpen && menu is null)
            PopulateRows();
    }

    private void BuildMenu()
    {
        if (menu is null) return;
        var previous = menu.Items.ToArray();
        menu.Items.Clear();
        foreach (var item in previous) item.Dispose();
        foreach (var choice in choices)
            menu.Items.Add(new CheckMenuItem((_, _) =>
            {
                if (choice.Key != selection?.Key) Choose(choice);
            })
            {
                Text = choice.Name,
                Checked = choice.Key == selection?.Key
            });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && menu is not null)
        {
            menu.Dispose();
            options.Dispose();
        }
        base.Dispose(disposing);
    }

    private void UpdateOpener()
    {
        opener.Text = selection?.Name ?? "";
        opener.ToolTip = selection is { } choice ? ChoiceDetails(choice) : null;
        if (groupProviders) opener.Font = SystemFonts.Bold();
    }

    private void PopulateRows()
    {
        if (groupProviders)
        {
            PopulateProviders();
            return;
        }
        Clear(rows);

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

    private static string Provider(PanelChoice choice) => choice.Subgroup.Length == 0 ? choice.Section : choice.Subgroup;

    private void PopulateProviders()
    {
        var providers = choices.Where(choice => choice.Section != "Diagnostics").GroupBy(Provider).ToArray();
        Clear(providerLayout);
        providerButtons.Clear();
        providerSurfaces.Clear();
        bool narrow = dockWidth < 345;
        grouped.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
        grouped.Spacing = 9;
        providerLayout.Width = narrow ? 1 : 134;
        providerLayout.Spacing = variants.Spacing = RenderControlStyle.Gap;
        var local = providers.Where(group => group.Key == "This computer").ToArray();
        var cloud = providers.Where(group => group.First().Section == "Cloud").ToArray();
        var remote = providers.Except(local).Except(cloud).ToArray();
        foreach (var group in local) providerLayout.Items.Add(ProviderButton(group.Key));
        if (cloud.Length > 0 && local.Length > 0) providerLayout.Items.Add(RenderControlStyle.Rule());
        if (narrow && dockWidth >= 280)
        {
            foreach (var pair in cloud.Chunk(2))
            {
                var row = SettingsLayout.Actions();
                foreach (var group in pair) row.Items.Add(new StackLayoutItem(ProviderButton(group.Key), true));
                providerLayout.Items.Add(row);
            }
        }
        else
            foreach (var group in cloud) providerLayout.Items.Add(ProviderButton(group.Key));
        if (remote.Length > 0 && (local.Length > 0 || cloud.Length > 0)) providerLayout.Items.Add(RenderControlStyle.Rule());
        foreach (var group in remote) providerLayout.Items.Add(ProviderButton(group.Key));

        ShowProvider(providers.FirstOrDefault(group => group.Key == shownProvider) ?? providers.FirstOrDefault());

        RenderButtonSurface ProviderButton(string key)
        {
            var button = new ToggleButton { Text = key, Height = RenderControlStyle.FieldHeight, Cursor = Cursors.Pointer };
            providerButtons.Add(key, button);
            button.Click += (_, _) =>
            {
                if (shownProvider != key) ShowProvider(providers.First(group => group.Key == key));
                else button.Checked = true;
            };
            button.KeyDown += (_, e) => HandleEscape(e);
            var surface = new RenderButtonSurface(button, alignLeft: true, quiet: true);
            providerSurfaces.Add(surface);
            return surface;
        }
    }

    private void ShowProvider(IGrouping<string, PanelChoice>? group)
    {
        shownProvider = group?.Key;
        shownGroup = group;
        Clear(variants);
        list = null;
        variantFrame = null;
        if (group is null)
        {
            searchRow.Visible = false;
            return;
        }
        foreach (var (name, button) in providerButtons)
            button.Checked = name == group.Key;

        int overhead = dockWidth < 280 ? 190 : dockWidth < 345 ? 153 : 48;
        int available = Math.Clamp((PickerHeight - overhead) / RowHeight, 2, VisibleRows);
        searchRow.Visible = group.Count() > available;
        // Colliding display names show the exact model identifier next to the name.
        var duplicated = group.GroupBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase)
            .Where(name => name.Count() > 1).Select(name => name.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ChoiceRow Titled(PanelChoice entry) => duplicated.Contains(entry.Name) && entry.ModelId.Length > 0
            ? new($"{(entry.Status.Length > 0 ? entry.Name + " · " + entry.Status : entry.Name)} · {entry.ModelId}", entry)
            : Choice(entry);
        var matched = Filter(group).Select(Titled).ToArray();
        var items = matched.Length == 0 ? new[] { new ChoiceRow("No matching models") } : matched;
        list = ChoiceRows(items, Math.Max(1, available));
        variantFrame = new Panel
        {
            Padding = 1, BackgroundColor = RenderControlStyle.Divider(RenderControlStyle.IsDark), Content = list
        };
        var frame = variantFrame;
        frame.Load += (_, _) => RenderControlStyle.RoundSurface(frame);
        variants.Items.Add(frame);
        if (choices.FirstOrDefault(choice => choice.Section == "Diagnostics") is { } diagnostic)
            variants.Items.Add(new Expander { Header = "Diagnostics", Content = ChoiceRows([Choice(diagnostic)], 1) });
        int marked = Array.FindIndex(items, IsCurrent);
        if (marked >= available) list.ScrollToRow(marked);
    }

    private IEnumerable<PanelChoice> Filter(IEnumerable<PanelChoice> group)
    {
        string query = search.Text.Trim();
        return query.Length == 0 ? group : group.Where(choice =>
            choice.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            choice.Subgroup.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            choice.ModelId.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private static void Clear(StackLayout layout)
    {
        var controls = layout.Items.Select(item => item.Control).ToArray();
        layout.Items.Clear();
        foreach (var control in controls) control.Dispose();
    }

    private static ChoiceRow Choice(PanelChoice entry) =>
        new(entry.Status.Length > 0 ? $"{entry.Name} · {entry.Status}" : entry.Name, entry);

    private GridView ChoiceRows(ChoiceRow[] items, int visibleRows)
    {
        var grid = new GridView
        {
            ShowHeader = false, Border = BorderType.None, GridLines = GridLines.None,
            RowHeight = RowHeight, Width = 1, Height = Math.Min(items.Length, visibleRows) * RowHeight + 2,
            DataStore = items, BackgroundColor = RenderControlStyle.Field(RenderControlStyle.IsDark)
        };
        RenderControlStyle.UseFullWidthRows(grid);
        grid.Load += (_, _) => RenderControlStyle.UseFullWidthRows(grid);
        grid.Columns.Add(new GridColumn { Width = 7, DataCell = new TextBoxCell() });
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
            bool dark = RenderControlStyle.IsDark;
            var surface = RenderControlStyle.Field(dark);
            var text = RenderControlStyle.Text(dark);
            var accent = RenderControlStyle.Focus(dark);
            if (row.Choice is null || marked) e.Font = SystemFonts.Bold();
            e.ForegroundColor = text;
            e.BackgroundColor = marked ? RenderControlStyle.Selected(dark)
                : e.Row == hovered ? Color.Blend(surface, accent, 0.10f)
                : row.Section ? Color.Blend(surface, text, 0.06f) : surface;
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
        if (e.Key != Keys.Escape || !isOpen) return;
        Dismiss();
        opener.Focus();
        e.Handled = true;
    }

    private void Choose(PanelChoice choice)
    {
        if (!Enabled || !isOpen || !choices.Any(available => available.Key == choice.Key))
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
