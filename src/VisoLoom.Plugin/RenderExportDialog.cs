using Eto.Drawing;
using Eto.Forms;
using VisoLoom.Core;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal sealed class RenderExportDialog : Dialog
{
    private enum Format { Png, Psd, OpenRaster, PngFolder }

    private readonly CancellationTokenSource cancellation = new();
    private readonly DropDown format = new();
    private readonly CheckBox includeMaps = new() { Text = "Include Rhino maps" };
    private readonly CheckBox depthPng = new() { Text = "Save 16-bit depth PNG alongside" };
    private readonly WrappingLabel description = SettingsLayout.Secondary("");
    private readonly WrappingLabel status = SettingsLayout.Secondary("");
    private readonly Button export = new() { Text = "Export…" };
    private readonly Button cancel = new() { Text = "Cancel" };
    private readonly byte[] result;
    private readonly string filename;
    private readonly Func<ComparisonSnapshot>? readPair;
    private readonly Func<ComparisonSnapshot, SurfaceSnapshot>? readMaps;
    private readonly Func<ComparisonSnapshot, SurfaceCapture>? recapture;
    private bool busy;
    public string? ExportedPath { get; private set; }

    public RenderExportDialog(byte[] result, string filename, Func<ComparisonSnapshot>? readPair,
        Func<ComparisonSnapshot, SurfaceSnapshot>? readMaps, Func<ComparisonSnapshot, SurfaceCapture>? recapture)
    {
        this.result = result;
        this.filename = filename;
        this.readPair = readPair;
        this.readMaps = readMaps;
        this.recapture = recapture;
        Title = "VisoLoom · Export render";
        ClientSize = new Size(460, 246);
        format.Items.Add("PNG image (.png)");
        if (readPair is not null)
        {
            format.Items.Add("Photoshop (.psd)");
            format.Items.Add("OpenRaster (.ora)");
            format.Items.Add("PNG folder");
        }
        format.SelectedIndex = 0;
        includeMaps.Checked = readMaps is not null;
        Content = new Panel
        {
            Padding = 14,
            Content = SettingsLayout.Stack(
                SettingsLayout.Row(new Label { Text = "Format" }, format),
                description, includeMaps, depthPng, status,
                SettingsLayout.Rule(), SettingsLayout.Row(new Panel(),
                    SettingsLayout.Actions(new RenderButtonSurface(cancel), new RenderButtonSurface(export, primary: true))))
        };
        DefaultButton = export;
        AbortButton = cancel;
        format.SelectedIndexChanged += (_, _) => { status.Text = ""; UpdateOptions(); };
        export.Click += (_, _) => { if (!busy) StartExport(); };
        cancel.Click += (_, _) => Close();
        Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            cancellation.Cancel();
            cancel.Enabled = false;
            status.Text = "Cancelling export…";
        };
        UpdateOptions();
    }

    private void UpdateOptions()
    {
        var selected = (Format)format.SelectedIndex;
        bool canGetMaps = readMaps is not null || recapture is not null;
        includeMaps.Visible = selected != Format.Png && canGetMaps;
        depthPng.Visible = selected is Format.Psd or Format.OpenRaster && canGetMaps;
        description.Text = selected switch
        {
            Format.Png when readPair is null => "Saves the finished image. The original Rhino view is unavailable for this render.",
            Format.Png => "Saves the finished image.",
            Format.PngFolder => "Saves the render and original view as separate files. Rhino maps include a 16-bit depth PNG.",
            _ => "Saves one editable file with the render above the original Rhino view. Included maps start hidden."
        };
        if (includeMaps.Visible && readMaps is null)
            description.Text += " Exporting maps requires a matching Rhino view.";
    }

    private void StartExport()
    {
        var selected = (Format)format.SelectedIndex;
        try
        {
            string? path = ChooseDestination(selected);
            if (path is null) return;
            bool maps = includeMaps.Visible && includeMaps.Checked == true;
            bool depth = depthPng.Visible && depthPng.Checked == true;
            busy = true;
            format.Enabled = export.Enabled = includeMaps.Enabled = depthPng.Enabled = false;
            status.Text = "Exporting…";
            if ((maps || depth) && readMaps is null)
            {
                var pair = readPair!();
                var capture = recapture!(pair);
                ScanMaps(capture, surfaces => _ = WriteAsync(path, selected, maps, depth, pair, surfaces));
            }
            else
                _ = WriteAsync(path, selected, maps, depth);
        }
        catch (Exception ex) { Finish(null, ex); }
    }

    private string? ChooseDestination(Format selected)
    {
        if (selected == Format.PngFolder)
        {
            using var folder = new SelectFolderDialog { Title = "Choose where to create the PNG folder" };
            return folder.ShowDialog(this) == DialogResult.Ok ? folder.Directory : null;
        }

        string extension = selected switch { Format.Psd => ".psd", Format.OpenRaster => ".ora", _ => ".png" };
        using var picker = new SaveFileDialog { Title = "Export VisoLoom render", FileName = Path.ChangeExtension(filename, extension) };
        picker.Filters.Add(new FileFilter(format.Items[(int)selected].Text, extension));
        if (picker.ShowDialog(this) != DialogResult.Ok) return null;
        string path = Path.GetFullPath(picker.FileName);
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Use a filename ending in {extension}.");
        return path;
    }

    private void ScanMaps(SurfaceCapture capture, Action<SurfaceSnapshot> complete)
    {
        var scan = capture.Scan().GetEnumerator();
        Application.Instance.AsyncInvoke(Advance);

        void Advance()
        {
            try
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (scan.MoveNext())
                {
                    status.Text = $"Reading Rhino maps… {scan.Current}%";
                    Application.Instance.AsyncInvoke(Advance);
                    return;
                }
                scan.Dispose();
                complete(capture.Snapshot());
            }
            catch (Exception ex)
            {
                scan.Dispose();
                Finish(null, ex);
            }
        }
    }

    private async Task WriteAsync(string path, Format selected, bool maps, bool depth,
        ComparisonSnapshot? preparedPair = null, SurfaceSnapshot? captured = null)
    {
        string? published = null;
        Exception? error = null;
        var token = cancellation.Token;
        try
        {
            published = await Task.Run(() =>
            {
                if (selected == Format.Png)
                {
                    PanelImages.WritePng(path, result, token);
                    return path;
                }
                var pair = preparedPair ?? readPair!();
                var surfaces = (maps || depth) ? captured ?? readMaps!(pair) : null;
                if (selected == Format.PngFolder)
                {
                    using var render = pair.OpenResult();
                    using var source = pair.OpenSource();
                    return RenderLayers.WriteFolder(path, render, source, pair.Frame, surfaces, token, Progress);
                }
                LayerFiles.RenderDocument(path, pair, surfaces, maps, depth, token, Progress);
                return path;
            }, token).ConfigureAwait(false);
        }
        catch (Exception ex) { error = ex; }
        Application.Instance.AsyncInvoke(() => Finish(published, error));
    }

    private void Progress(int mask) => Application.Instance.AsyncInvoke(() =>
    {
        if (busy && !cancellation.IsCancellationRequested)
            status.Text = $"Exporting material mask {mask}…";
    });

    private void Finish(string? path, Exception? error)
    {
        busy = false;
        ExportedPath = path;
        if (path is not null || cancellation.IsCancellationRequested)
        {
            Close();
            return;
        }
        status.Text = error?.Message ?? "The render could not be exported.";
        format.Enabled = export.Enabled = includeMaps.Enabled = depthPng.Enabled = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) cancellation.Dispose();
        base.Dispose(disposing);
    }
}
