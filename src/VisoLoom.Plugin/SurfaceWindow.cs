using Eto.Drawing;
using Eto.Forms;
using VisoLoom.Core;

namespace VisoLoom.Plugin;

internal sealed class SurfaceWindow : Dialog
{
    private readonly SurfaceCapture capture;
    private readonly IEnumerator<int> scan;
    private readonly Drawable canvas = new() { Width = 1, Height = 1 };
    private readonly DropDown pass = new() { Width = 150 };
    private readonly DropDown range = new() { Width = 160 };
    private readonly DropDown finish = new() { Width = 210, Visible = false };
    private readonly CheckBox combine = new() { Text = "Match by name", Visible = false };
    private readonly Slider split = new() { MinValue = 0, MaxValue = 100, Value = 0, Width = 1 };
    private readonly Label status = new() { Text = "Reading visible surfaces…" };
    private readonly Button save = new() { Text = "Save PNG…", Enabled = false };
    private readonly Button close = new() { Text = "Cancel" };
    private readonly RenderButtonSurface saveSurface;
    private readonly Bitmap source;
    private Bitmap? preview;
    private SurfaceMap? map;
    private bool closed;
    private bool ready;

    public SurfaceWindow(SurfaceCapture capture)
    {
        this.capture = capture;
        scan = capture.Scan().GetEnumerator();
        source = Decode(capture.Source.Png);
        Title = "VisoLoom · Depth and material maps";
        ClientSize = new Size(860, 680);
        MinimumSize = new Size(680, 420);
        Resizable = true;
        pass.DataStore = new[] { "Depth", "Material IDs", "Material mask" };
        range.DataStore = new[] { "Automatic range", "Full scene", "Centre of view" };
        pass.SelectedIndex = range.SelectedIndex = 0;
        pass.Enabled = range.Enabled = split.Enabled = false;
        saveSurface = new(save, primary: true);
        var header = SettingsLayout.Row(SettingsLayout.Actions(pass, range, finish, combine), saveSurface);
        var rail = new TableLayout
        {
            Spacing = new Size(8, 0),
            Rows = { new TableRow(new Label { Text = "Rhino" }, new TableCell(split, true), new Label { Text = "Map" }) }
        };
        var body = new DynamicLayout { Padding = 12, Spacing = new Size(8, 8) };
        body.AddRow(header);
        body.Add(canvas, xscale: true, yscale: true);
        body.AddRow(rail);
        body.AddRow(status);
        var note = SettingsLayout.Secondary($"{capture.Source.ViewName} · {source.Width:N0} × {source.Height:N0} px · Rhino view only. Generated edges may shift.");
        body.AddRow(SettingsLayout.Row(note, new RenderButtonSurface(close)));
        Content = body;
        AbortButton = close;
        close.Click += (_, _) => Close();
        Closed += (_, _) => closed = true;
        save.Click += (_, _) => Save();
        Shown += (_, _) => Application.Instance.AsyncInvoke(Advance);
        pass.SelectedIndexChanged += (_, _) => RefreshMap();
        range.SelectedIndexChanged += (_, _) => RefreshMap();
        finish.SelectedIndexChanged += (_, _) => RefreshMap();
        combine.CheckedChanged += (_, _) => RefreshMap();
        split.ValueChanged += (_, _) => canvas.Invalidate();
        canvas.Paint += (_, e) =>
        {
            float scale = Math.Min((float)canvas.Width / source.Width, (float)canvas.Height / source.Height);
            if (scale <= 0) return;
            float w = source.Width * scale, h = source.Height * scale;
            var frame = new RectangleF((canvas.Width - w) / 2, (canvas.Height - h) / 2, w, h);
            if (preview is null) e.Graphics.DrawImage(source, frame);
            else ImageInspectionWindow.DrawWipe(e.Graphics, source, preview, frame, frame.Left + w * split.Value / 100);
        };
    }

    private static Bitmap Decode(byte[] png)
    {
        using var stream = new MemoryStream(png, false);
        return new Bitmap(stream);
    }

    private void Advance()
    {
        if (closed) return;
        try
        {
            if (scan.MoveNext())
            {
                status.Text = $"Reading visible surfaces… {scan.Current}%";
                Application.Instance.AsyncInvoke(Advance);
                return;
            }
            finish.DataStore = capture.Finishes.Select(f => $"{f.Id} · {f.Name}").ToArray();
            finish.SelectedIndex = 0;
            ready = true;
            RefreshMap();
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void Fail(Exception ex)
    {
        close.Text = "Close";
        status.Text = ex.Message;
        status.ToolTip = ex.Message;
    }

    private void RefreshMap()
    {
        if (!ready || closed) return;
        ready = false;
        int choice = pass.SelectedIndex;
        var mode = (DepthMode)range.SelectedIndex;
        range.Visible = choice == 0;
        finish.Visible = combine.Visible = choice == 2;
        var selected = capture.Finishes[finish.SelectedIndex];
        bool group = combine.Checked == true;
        var selection = capture.Finishes.Where(f => f.Id == selected.Id ||
            group && f.Name == selected.Name && f.Section == selected.Section).Select(f => f.Id).ToHashSet();
        pass.Enabled = range.Enabled = finish.Enabled = combine.Enabled = save.Enabled = false;
        saveSurface.Refresh();
        status.Text = "Preparing map…";
        // Only detached arrays cross the thread boundary. At most one encode is in flight.
        _ = EncodeAsync();

        async Task EncodeAsync()
        {
            try
            {
                var result = await Task.Run(() => choice == 0
                    ? SurfaceMaps.Depth(capture.Size, capture.Ids, capture.Depths, mode)
                    : SurfaceMaps.Materials(capture.Size, capture.Ids, choice == 2 ? selection : null)).ConfigureAwait(false);
                Application.Instance.AsyncInvoke(() =>
                {
                    if (closed) return;
                    try
                    {
                        var bitmap = Decode(result.Preview);
                        preview?.Dispose();
                        preview = bitmap;
                        map = result;
                        canvas.Invalidate();
                        close.Text = "Close";
                        status.Text = choice switch
                        {
                            0 => $"White is near · {result.Near:N2} – {result.Far:N2} {capture.Units} · {result.Clipped:N0} clipped pixels · 16-bit PNG",
                            1 => $"{capture.Finishes.Count} visible assignments · Choose Material mask to isolate a finish.",
                            _ => $"White selects {selected.Name} · {selection.Count} visible {(selection.Count == 1 ? "assignment" : "assignments")}"
                        };
                        pass.Enabled = range.Enabled = finish.Enabled = combine.Enabled = split.Enabled = save.Enabled = true;
                        saveSurface.Refresh();
                        ready = true;
                    }
                    catch (Exception ex) { Fail(ex); }
                });
            }
            catch (Exception ex) { Application.Instance.AsyncInvoke(() => { if (!closed) Fail(ex); }); }
        }
    }

    private void Save()
    {
        if (!ready || map is null) return;
        var material = capture.Finishes[finish.SelectedIndex];
        string label = new string(material.Name.Take(60).Select(c => char.IsLetterOrDigit(c) || c == ' ' ? c : '-').ToArray()).Trim();
        string name = pass.SelectedIndex switch
        {
            0 => "Depth-" + (DepthMode)range.SelectedIndex,
            1 => "Material-IDs",
            _ => $"Mask-{material.Id}-{label}" + (combine.Checked == true ? "-combined" : "")
        };
        PanelImages.SavePng(this, name + ".png", map.Export, (message, path) => status.Text = message);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closed = true;
            scan.Dispose();
            preview?.Dispose();
            source.Dispose();
        }
        base.Dispose(disposing);
    }
}
