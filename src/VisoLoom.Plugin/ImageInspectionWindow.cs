using Eto.Drawing;
using Eto.Forms;
using VisoLoom.Core;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal sealed class ImageInspectionWindow : Dialog
{
    private enum ImageMode { Source, Result, Compare }

    private readonly Drawable canvas = new() { CanFocus = true, Width = 1, Height = 1, ToolTip = "Scroll to zoom. Drag to pan." };
    private readonly Label zoom = new() { Width = 55, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider divider = new() { MinValue = 0, MaxValue = 100, Value = 50, Width = 1, ToolTip = "Move the divider between source and result" };
    private bool wipe;
    private readonly ImageInspection view;
    private PointF? dragging;

    private ImageInspectionWindow(Bitmap source, Bitmap? result, string description, string processing, string singleImageLabel,
        bool startWithWipe = false, bool startWithSource = false)
    {
        Title = result is null ? "VisoLoom · " + singleImageLabel : "VisoLoom · Compare with Rhino capture";
        ClientSize = new Size(960, 720);
        MinimumSize = new Size(640, 400);
        Resizable = true;
        view = new(new(source.Width, source.Height));
        bool paired = result is not null;
        wipe = paired && startWithWipe;
        if (paired && startWithSource) view.Toggle();
        bool dark = RenderControlStyle.IsDark;
        var secondary = RenderControlStyle.Secondary(dark);
        canvas.BackgroundColor = RenderControlStyle.Field(dark);
        zoom.TextColor = secondary;

        var showSource = new ToggleButton { Text = "Source", ToolTip = "Show the original Rhino capture (T to switch)", Visible = paired };
        var showResult = new ToggleButton { Text = "Result", ToolTip = "Show the generated image (T to switch)", Visible = paired };
        var compare = new ToggleButton { Text = "Compare", ToolTip = "Compare with the Rhino capture using a movable divider (W)", Visible = paired };
        var fit = new ToggleButton { Text = "Fit", ToolTip = "Fit the complete image in the window" };
        var actual = new ToggleButton { Text = "100%", ToolTip = "Show one image pixel per screen pixel" };
        var smaller = new Button { Text = "−", Width = RenderControlStyle.FieldHeight - 2, ToolTip = "Zoom out" };
        var larger = new Button { Text = "+", Width = RenderControlStyle.FieldHeight - 2, ToolTip = "Zoom in" };
        var close = new Button { Text = "Close" };

        var imageTitle = new Label { Text = singleImageLabel, Font = SystemFonts.Bold(), Visible = !paired };
        var modeControls = SettingsLayout.Actions(imageTitle, new RenderButtonSurface(showSource),
            new RenderButtonSurface(showResult), new RenderButtonSurface(compare));
        var zoomControls = SettingsLayout.Actions(new RenderButtonSurface(fit), new RenderButtonSurface(actual),
            new RenderButtonSurface(smaller, inset: 0), new RenderButtonSurface(larger, inset: 0), zoom);
        var toolbar = new Panel
        {
            Padding = new Padding(RenderControlStyle.Gutter, 7),
            BackgroundColor = RenderControlStyle.Header(dark),
            Content = SettingsLayout.Row(modeControls, zoomControls)
        };
        var frame = new Panel { Padding = 1, BackgroundColor = RenderControlStyle.Divider(dark), Content = canvas };
        frame.Load += (_, _) => RenderControlStyle.RoundSurface(frame);

        var dimensions = $"{source.Width:N0} × {source.Height:N0} px";
        string info = string.Join(" · ", description.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (!info.Contains(dimensions, StringComparison.Ordinal))
            info = info.Length == 0 ? dimensions : $"{info} · {dimensions}";
        var caption = SettingsLayout.Secondary(info);
        caption.TextColor = secondary;
        var details = SettingsLayout.Secondary(processing);
        details.TextColor = secondary;
        details.Visible = processing.Length != 0;
        var compareRail = new TableLayout
        {
            Spacing = new Size(RenderControlStyle.Gap, 0),
            Rows = { new TableRow(Endpoint("Source"), new TableCell(divider, scaleWidth: true), Endpoint("Result")) }
        };
        // Keep the footer height stable so changing comparison mode doesn't move a fitted image.
        var lowerControls = new DynamicLayout
        {
            Padding = new Padding(0, RenderControlStyle.Gap),
            Spacing = new Size(RenderControlStyle.Gap, 1)
        };
        lowerControls.AddRow(SettingsLayout.Row(caption, new RenderButtonSurface(close)));
        var railSpace = new Panel { Height = 27, Width = 265, Content = compareRail, Visible = paired };
        var detailRow = SettingsLayout.Row(details, railSpace);
        detailRow.Visible = paired || details.Visible;
        lowerControls.AddRow(detailRow);
        var body = new DynamicLayout
        {
            Padding = new Padding(RenderControlStyle.Gutter, RenderControlStyle.Gap, RenderControlStyle.Gutter, 0)
        };
        body.Add(frame, xscale: true, yscale: true);
        body.AddRow(lowerControls);
        var layout = new DynamicLayout { BackgroundColor = RenderControlStyle.Surface(dark) };
        layout.AddRow(toolbar);
        layout.AddRow(RenderControlStyle.Rule());
        layout.Add(body, xscale: true, yscale: true);
        Content = layout;
        AbortButton = close;
        close.Click += (_, _) => Close();
        fit.Click += (_, _) => { view.Fit(); RefreshImage(); };
        actual.Click += (_, _) => { view.ActualSize(); RefreshImage(); };
        smaller.Click += (_, _) => Zoom(1 / 1.25);
        larger.Click += (_, _) => Zoom(1.25);
        showSource.Click += (_, _) => SelectMode(ImageMode.Source);
        showResult.Click += (_, _) => SelectMode(ImageMode.Result);
        compare.Click += (_, _) => ToggleCompare();
        divider.ValueChanged += (_, _) => canvas.Invalidate();
        canvas.Paint += (_, e) =>
        {
            var bounds = view.Bounds;
            var rect = new RectangleF((float)bounds.X, (float)bounds.Y, (float)bounds.Width, (float)bounds.Height);
            if (!wipe || result is null)
            {
                e.Graphics.DrawImage(result is not null && view.ShowResult ? result : source, rect);
                return;
            }
            DrawWipe(e.Graphics, source, result, rect, canvas.Size.Width * divider.Value / 100f);
        };
        canvas.SizeChanged += (_, _) => ResizeImage();
        LogicalPixelSizeChanged += (_, _) => ResizeImage();
        Shown += (_, _) => { ResizeImage(); canvas.Focus(); };
        canvas.KeyDown += (_, e) =>
        {
            if (result is not null && e.KeyData == Keys.T)
            { SelectMode(view.ShowResult ? ImageMode.Source : ImageMode.Result); e.Handled = true; }
            if (result is not null && e.KeyData == Keys.W)
            { ToggleCompare(); e.Handled = true; }
        };
        canvas.MouseWheel += (_, e) =>
        {
            if (e.Delta.Height == 0) return;
            view.Zoom(Math.Pow(1.15, Math.Clamp(e.Delta.Height, -3, 3)), e.Location.X, e.Location.Y);
            RefreshImage(); e.Handled = true;
        };
        canvas.MouseDown += (_, e) =>
        {
            if ((e.Buttons & MouseButtons.Primary) == 0) return;
            canvas.Focus(); dragging = e.Location; e.Handled = true;
        };
        canvas.MouseMove += (_, e) =>
        {
            if (dragging is not { } previous) return;
            if ((e.Buttons & MouseButtons.Primary) == 0) { dragging = null; return; }
            view.Pan(e.Location.X - previous.X, e.Location.Y - previous.Y);
            dragging = e.Location; RefreshImage(); e.Handled = true;
        };
        canvas.MouseUp += (_, _) => dragging = null;
        canvas.MouseLeave += (_, _) => dragging = null;
        RefreshImage();

        Label Endpoint(string text) => new() { Text = text, TextColor = secondary, VerticalAlignment = VerticalAlignment.Center };
        void ResizeImage()
        {
            if (canvas.Size.Width <= 0 || canvas.Size.Height <= 0) return;
            view.SetViewport(canvas.Size.Width, canvas.Size.Height, LogicalPixelSize);
            RefreshImage();
        }
        void Zoom(double factor)
        {
            view.Zoom(factor, canvas.Size.Width / 2d, canvas.Size.Height / 2d);
            RefreshImage();
        }
        void RefreshImage()
        {
            showSource.Checked = !wipe && !view.ShowResult;
            showResult.Checked = !wipe && view.ShowResult;
            compare.Checked = wipe;
            compareRail.Visible = divider.Visible = wipe;
            fit.Checked = view.IsFit;
            actual.Checked = !view.IsFit && Math.Abs(view.ZoomPercent - 100) < 0.05;
            zoom.Text = $"{view.ZoomPercent:0.#}%";
            canvas.Invalidate();
        }

        void SelectMode(ImageMode mode)
        {
            wipe = mode == ImageMode.Compare;
            if (!wipe && view.ShowResult != (mode == ImageMode.Result)) view.Toggle();
            RefreshImage();
        }

        void ToggleCompare() => SelectMode(!wipe ? ImageMode.Compare : view.ShowResult ? ImageMode.Result : ImageMode.Source);
    }

    internal static void DrawWipe(Graphics graphics, Bitmap source, Bitmap result, RectangleF frame, float position)
    {
        if (frame.Width <= 0 || frame.Height <= 0)
            return;
        float split = Math.Clamp(position, frame.Left, frame.Right);
        float fraction = (split - frame.Left) / frame.Width;
        float sourceWidth = source.Width * fraction;
        float resultWidth = result.Width * fraction;
        if (split > frame.Left)
            graphics.DrawImage(source, new RectangleF(0, 0, sourceWidth, source.Height),
                new RectangleF(frame.Left, frame.Top, split - frame.Left, frame.Height));
        if (split < frame.Right)
            graphics.DrawImage(result, new RectangleF(resultWidth, 0, result.Width - resultWidth, result.Height),
                new RectangleF(split, frame.Top, frame.Right - split, frame.Height));
        if (split > frame.Left && split < frame.Right)
        {
            graphics.DrawLine(Colors.Black, split - 1, frame.Top, split - 1, frame.Bottom);
            graphics.DrawLine(Colors.White, split, frame.Top, split, frame.Bottom);
        }
    }

    public static void ShowComparison(Control owner, ComparisonSnapshot snapshot, string viewDescription,
        bool startWithWipe = false, bool startWithSource = false)
    {
        using var sourceStream = snapshot.OpenSource();
        using var resultStream = snapshot.OpenResult();
        using var source = new Bitmap(sourceStream);
        using var result = new Bitmap(resultStream);
        if (source.Width != snapshot.Frame.Width || source.Height != snapshot.Frame.Height || result.Size != source.Size)
            throw new ArgumentException("The comparison images did not decode to their recorded frame.");
        string info = $"Rhino capture · {viewDescription} · {snapshot.CapturedAt.ToLocalTime():g}";
        string processing = snapshot.IsUnchangedReference ? "Capture test · Reference image" :
            $"Model canvas · {snapshot.ModelCanvas.Width:N0} × {snapshot.ModelCanvas.Height:N0} px";
        using var dialog = new ImageInspectionWindow(source, result, info, processing, "Result", startWithWipe, startWithSource);
        dialog.ShowModal(owner);
    }

    public static void ShowPreview(Control owner, byte[] png, string description)
    {
        ResolutionPlanner.ValidateSize(VisoLoom.Protocol.PngHeader.Read(png));
        using var stream = new MemoryStream(png.ToArray(), writable: false);
        using var image = new Bitmap(stream);
        using var dialog = new ImageInspectionWindow(image, null, description, "Includes any padding or scaling used to prepare the model input.", "Source image");
        dialog.ShowModal(owner);
    }

    public static void ShowResult(Control owner, byte[] png, PixelSize frame, string description)
    {
        ResolutionPlanner.ValidateSize(frame, ResolutionPlanner.ExportPixelLimit);
        if (VisoLoom.Protocol.PngHeader.ReadExport(png) != frame)
            throw new ArgumentException("The result does not match its recorded size.");
        using var stream = new MemoryStream(png, writable: false);
        using var image = new Bitmap(stream);
        if (image.Width != frame.Width || image.Height != frame.Height)
            throw new ArgumentException("The result did not decode to its recorded size.");
        using var dialog = new ImageInspectionWindow(image, null, description, "", "Result");
        dialog.ShowModal(owner);
    }
}
