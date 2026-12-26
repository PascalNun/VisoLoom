using Eto.Drawing;
using Eto.Forms;
using VisoLoom.Core;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal sealed class LayerExportDialog : Dialog
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly Label status = new() { Text = "Reading visible surfaces…" };
    private readonly Button cancel = new() { Text = "Cancel" };
    private readonly IEnumerator<int>? scan;
    private readonly Func<SurfaceSnapshot> read;
    private readonly ComparisonSnapshot pair;
    private readonly string parent;
    private bool writing;
    public bool PngOnly { get; private set; }
    public string? Folder { get; private set; }

    public LayerExportDialog(SurfaceCapture capture, ComparisonSnapshot pair, string parent)
        : this(capture.Snapshot, pair, parent) => scan = capture.Scan().GetEnumerator();

    public LayerExportDialog(Func<SurfaceSnapshot> read, ComparisonSnapshot pair, string parent)
    {
        this.read = read;
        this.pair = pair;
        this.parent = parent;
        Title = "VisoLoom · Export render layers";
        ClientSize = new Size(460, 92);
        var body = new DynamicLayout { Padding = 12, Spacing = new Size(6, 8) };
        body.AddRow(status);
        body.AddRow(SettingsLayout.Row(new Label { Text = $"{pair.Frame.Width:N0} × {pair.Frame.Height:N0} px" },
            new RenderButtonSurface(cancel)));
        Content = body;
        AbortButton = cancel;
        cancel.Click += (_, _) => Close();
        Closing += (_, e) =>
        {
            cancellation.Cancel();
            // Keep the dialog alive until staging files have been cleaned up.
            if (!writing) return;
            e.Cancel = true;
            cancel.Enabled = false;
            status.Text = "Cancelling export…";
        };
        Shown += (_, _) => Application.Instance.AsyncInvoke(Advance);
    }

    private void Advance()
    {
        if (cancellation.IsCancellationRequested) return;
        try
        {
            if (scan is not null && scan.MoveNext())
            {
                status.Text = $"Reading visible surfaces… {scan.Current}%";
                Application.Instance.AsyncInvoke(Advance);
                return;
            }
            writing = true;
            status.Text = "Saving render, source and depth…";
            _ = WriteAsync();
        }
        catch (Exception ex) { Finish(null, ex); }
    }

    private async Task WriteAsync()
    {
        string? path = null;
        Exception? error = null;
        try
        {
            path = await Task.Run(() =>
            {
                var capture = read();
                var names = capture.Names;
                int count = names.Length + 4;
                PngOnly = count > LayerDocument.MaxLayers || pair.Frame.Pixels > LayerDocument.MaxLayerPixels ||
                    count * pair.Frame.Pixels > LayerDocument.MaxTotalPixels;
                using var render = pair.OpenResult();
                using var source = pair.OpenSource();
                return RenderLayers.Write(parent, render, source, capture.Size, pair.Frame, capture.Ids,
                    capture.Depths, names, cancellation.Token, n => Application.Instance.AsyncInvoke(() =>
                    {
                        if (writing && !cancellation.IsCancellationRequested)
                            status.Text = $"Saving material mask {n} of {names.Length}…";
                    }), PngOnly ? null : stage => LayerFiles.RenderDocuments(stage, pair.Frame, cancellation.Token));
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { error = ex; }
        Application.Instance.AsyncInvoke(() => Finish(path, error));
    }

    private void Finish(string? path, Exception? error)
    {
        writing = false;
        Folder = path;
        if (error is not null) MessageBox.Show(this, error.Message, Title, MessageBoxType.Error);
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            scan?.Dispose();
            cancellation.Dispose();
        }
        base.Dispose(disposing);
    }
}
