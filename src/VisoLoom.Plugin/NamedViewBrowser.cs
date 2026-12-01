using Eto.Drawing;
using Eto.Forms;
using Rhino;

namespace VisoLoom.Plugin;

internal static class NamedViewBrowser
{
    public static string? Choose(Control owner, RhinoDoc doc, string? selected)
    {
        bool dark = RenderControlStyle.IsDark;
        using var dialog = new Dialog
        {
            Title = "VisoLoom · Named views",
            ClientSize = new Size(710, 465),
            MinimumSize = new Size(335, 375),
            Resizable = true,
            BackgroundColor = RenderControlStyle.Surface(dark)
        };
        var names = doc.NamedViews.Select(view => view.Name).ToArray();
        var list = new GridView
        {
            Width = 1, Height = 1, RowHeight = 28, DataStore = names,
            ShowHeader = false, Border = BorderType.None, GridLines = GridLines.None,
            BackgroundColor = RenderControlStyle.Field(dark), Enabled = names.Length > 0
        };
        list.Columns.Add(new GridColumn { Width = 7, DataCell = new TextBoxCell() });
        list.Columns.Add(new GridColumn
        {
            Expand = true,
            DataCell = new TextBoxCell { Binding = Binding.Property<string, string>(name => name) }
        });
        list.Columns.Add(new GridColumn
        {
            Width = 23,
            DataCell = new TextBoxCell
            {
                TextAlignment = TextAlignment.Center,
                Binding = Binding.Property<string, string>(name => Equals(name, list.SelectedItem) ? "✓" : "")
            }
        });
        RenderControlStyle.UseFullWidthRows(list);
        list.Load += (_, _) => RenderControlStyle.UseFullWidthRows(list);
        list.CellFormatting += (_, e) =>
        {
            bool selectedRow = e.Row == list.SelectedRow;
            if (selectedRow && list.HasFocus) return;
            e.ForegroundColor = RenderControlStyle.Text(dark);
            e.BackgroundColor = selectedRow ? RenderControlStyle.Selected(dark) : RenderControlStyle.Field(dark);
            if (selectedRow) e.Font = SystemFonts.Bold();
        };

        var image = new ImageView { Width = 1, Height = 1, BackgroundColor = RenderControlStyle.Header(dark) };
        var description = VisoLoomPanel.CreateLabel("");
        description.TextColor = RenderControlStyle.Secondary(dark);
        var refresh = new Button { Text = "Refresh thumbnail", Enabled = false, ToolTip = "Update the preview using Rhino’s current display style" };
        var choose = new Button { Text = "Choose view", Enabled = false };
        var cancel = new Button { Text = "Cancel" };
        var refreshSurface = new RenderButtonSurface(refresh);
        var chooseSurface = new RenderButtonSurface(choose, primary: true);
        Bitmap? bitmap = null;
        string? choice = null;
        var listFrame = Frame(list);
        var savedViews = SettingsLayout.Stack(VisoLoomPanel.CreateLabel("Saved views", bold: true));
        savedViews.Width = 184;
        savedViews.Height = 1;
        savedViews.Items.Add(new StackLayoutItem(listFrame, expand: true));
        var thumbnail = SettingsLayout.Stack(VisoLoomPanel.CreateLabel("Thumbnail", bold: true));
        thumbnail.Items.Add(new StackLayoutItem(Frame(image), expand: true));
        thumbnail.Items.Add(description);
        thumbnail.Items.Add(SettingsLayout.Actions(refreshSurface));
        var panes = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = RenderControlStyle.Gutter,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            Items = { savedViews, new StackLayoutItem(thumbnail, expand: true) }
        };
        var layout = new DynamicLayout { Padding = RenderControlStyle.Gutter, Spacing = new Size(RenderControlStyle.Gap, 9) };
        layout.Add(panes, xscale: true, yscale: true);
        layout.AddRow(RenderControlStyle.Rule());
        layout.AddRow(new TableLayout
        {
            Spacing = new Size(RenderControlStyle.Gap, 0),
            Rows = { new TableRow(new TableCell(null, scaleWidth: true), new RenderButtonSurface(cancel), chooseSurface) }
        });
        dialog.Content = layout;
        dialog.DefaultButton = choose;
        dialog.AbortButton = cancel;

        void Arrange()
        {
            bool narrow = dialog.ClientSize.Width < 545;
            var orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
            if (panes.Orientation == orientation) return;
            savedViews.Width = narrow ? 1 : 184;
            savedViews.Height = narrow ? 134 : 1;
            panes.Orientation = orientation;
        }

        void Preview()
        {
            image.Image = null;
            bitmap?.Dispose();
            bitmap = null;
            var name = list.SelectedItem as string;
            choose.Enabled = refresh.Enabled = name is not null && doc.NamedViews.FindByName(name) >= 0;
            chooseSurface.Refresh();
            refreshSurface.Refresh();
            if (!choose.Enabled)
            {
                description.Text = "This named view is unavailable. Choose another saved view.";
                return;
            }
            try
            {
                byte[] png = NamedViewThumbnail.Create(doc, name!);
                using var stream = new MemoryStream(png);
                bitmap = new Bitmap(stream);
                image.Image = bitmap;
                description.Text = name + " · Current Rhino display style";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
            {
                description.Text = "Thumbnail unavailable. You can still choose this view and show it in Rhino.";
            }
        }
        int previousRow = -1;
        list.SelectionChanged += (_, _) =>
        {
            int currentRow = list.SelectedRow;
            if (previousRow == currentRow) return;
            int oldRow = previousRow;
            previousRow = currentRow;
            if (oldRow >= 0) list.ReloadData(oldRow);
            if (currentRow >= 0) list.ReloadData(currentRow);
            Preview();
        };
        refresh.Click += (_, _) => Preview();
        choose.Click += (_, _) =>
        {
            if (list.SelectedItem is string name && doc.NamedViews.FindByName(name) >= 0)
            { choice = name; dialog.Close(); }
            else Preview();
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.SizeChanged += (_, _) => Arrange();
        dialog.Shown += (_, _) =>
        {
            Arrange();
            if (names.Length == 0)
            {
                description.Text = "No named views yet. Save a view in Rhino to use it here.";
                return;
            }
            list.SelectedRow = Math.Max(0, Array.IndexOf(names, selected));
            list.ScrollToRow(list.SelectedRow);
        };
        try { dialog.ShowModal(owner); }
        finally { image.Image = null; bitmap?.Dispose(); }
        return choice;

        Panel Frame(Control content)
        {
            var frame = new Panel { Padding = 1, BackgroundColor = RenderControlStyle.Divider(dark), Content = content };
            frame.Load += (_, _) => RenderControlStyle.RoundSurface(frame);
            return frame;
        }
    }
}
