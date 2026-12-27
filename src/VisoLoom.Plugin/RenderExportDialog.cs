using Eto.Drawing;
using Eto.Forms;
using VisoLoom.Core;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal sealed class RenderExportDialog : Dialog
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly CheckBox includeMaps = new() { Text = "Include Rhino maps" };
    private readonly CheckBox depthPng = new() { Text = "Save 16-bit depth PNG alongside" };
    private readonly WrappingLabel status = SettingsLayout.Secondary("");
    private readonly Button export = new() { Text = "Export" };
    private readonly Button cancel = new() { Text = "Cancel" };
    private readonly string path;
    private readonly bool folder;
    private readonly Func<ComparisonSnapshot> readPair;
    private readonly Func<ComparisonSnapshot, SurfaceSnapshot>? readMaps;
    private readonly Func<ComparisonSnapshot, SurfaceCapture>? recapture;
    private bool busy;
    public string? ExportedPath { get; private set; }

    public RenderExportDialog(string path, bool folder, Func<ComparisonSnapshot> readPair,
        Func<ComparisonSnapshot, SurfaceSnapshot>? readMaps, Func<ComparisonSnapshot, SurfaceCapture>? recapture)
    {
        this.path = path;
        this.folder = folder;
        this.readPair = readPair;
        this.readMaps = readMaps;
        this.recapture = recapture;
        Title = folder ? "VisoLoom · Export PNG folder" : "VisoLoom · Export options";
        bool canGetMaps = readMaps is not null || recapture is not null;
        includeMaps.Visible = canGetMaps;
        includeMaps.Checked = readMaps is not null;
        depthPng.Visible = canGetMaps && !folder;
        string description = folder
            ? "Rhino maps add depth, material IDs and masks to the PNG folder."
            : "Included maps start hidden. The separate depth PNG preserves 16-bit depth.";
        if (canGetMaps && readMaps is null)
            description += " Exporting maps requires a matching Rhino view.";
        ClientSize = new Size(460, canGetMaps ? 210 : 120);
        Content = new Panel
        {
            Padding = 14,
            Content = SettingsLayout.Stack(
                VisoLoomPanel.CreateLabel(folder ? "Render and source images" : Path.GetFileName(path), bold: true),
                new WrappingLabel { Text = description, Visible = canGetMaps },
                includeMaps, depthPng, status, SettingsLayout.Rule(), SettingsLayout.Row(new Panel(),
                    SettingsLayout.Actions(new RenderButtonSurface(cancel), new RenderButtonSurface(export, primary: true))))
        };
        DefaultButton = export;
        AbortButton = cancel;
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
        if (!canGetMaps)
            Shown += (_, _) => StartExport();
    }

    private void StartExport()
    {
        try
        {
            bool maps = includeMaps.Visible && includeMaps.Checked == true;
            bool depth = depthPng.Visible && depthPng.Checked == true;
            busy = true;
            export.Enabled = includeMaps.Enabled = depthPng.Enabled = false;
            status.Text = "Exporting…";
            if ((maps || depth) && readMaps is null)
            {
                var pair = readPair();
                var capture = recapture!(pair);
                ScanMaps(capture, surfaces => _ = WriteAsync(maps, depth, pair, surfaces));
            }
            else
                _ = WriteAsync(maps, depth);
        }
        catch (Exception ex) { Finish(null, ex); }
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

    private async Task WriteAsync(bool maps, bool depth,
        ComparisonSnapshot? preparedPair = null, SurfaceSnapshot? captured = null)
    {
        string? published = null;
        Exception? error = null;
        var token = cancellation.Token;
        try
        {
            published = await Task.Run(() =>
            {
                var pair = preparedPair ?? readPair();
                var surfaces = (maps || depth) ? captured ?? readMaps!(pair) : null;
                if (folder)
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
        export.Enabled = includeMaps.Enabled = depthPng.Enabled = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) cancellation.Dispose();
        base.Dispose(disposing);
    }
}
