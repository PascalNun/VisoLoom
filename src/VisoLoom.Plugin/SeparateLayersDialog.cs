using Eto.Drawing;
using Eto.Forms;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal sealed class SeparateLayersDialog : Dialog
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly DropDown provider = new();
    private readonly Button start = new() { Text = "Separate and save…" };
    private readonly Button cancel = new() { Text = "Cancel" };
    private readonly WrappingLabel status = SettingsLayout.Secondary("");
    private readonly List<GatewayConnection?> connections = [];
    private bool busy;
    public string? Folder { get; private set; }

    public SeparateLayersDialog(byte[] image)
    {
        Title = "VisoLoom · Separate image into layers";
        ClientSize = new Size(460, 254);
        if (ConnectionSettings.GoogleIsReady)
        {
            connections.Add(null);
            provider.Items.Add("Google · Nano Banana 3");
        }
        foreach (var connection in GatewayConnections.Available.Where(c =>
            c.IsReady && c.Type == GatewayConnectionType.OpenRouter && c.Models.Any(m => m.Id == "bytedance-seed/seedream-5-5")))
        {
            connections.Add(connection);
            provider.Items.Add($"{connection.Name} · Seedream 5.5");
        }
        start.Enabled = connections.Count > 0;
        if (start.Enabled) provider.SelectedIndex = 0;
        else status.Text = "Connect Google or refresh an OpenRouter connection in Settings to use this feature.";
        provider.Visible = start.Enabled;
        Content = new Panel
        {
            Padding = 14,
            Content = SettingsLayout.Stack(
                VisoLoomPanel.CreateLabel("Separate the finished render", bold: true), provider,
                SettingsLayout.Secondary("This sends the finished image to the selected service for a paid 1K request. The Rhino model and surface maps stay on this computer."),
                SettingsLayout.Secondary("Saves the original image, separate PNGs and layered PSD and OpenRaster files. Some details may change."),
                SettingsLayout.Rule(), status,
                SettingsLayout.Row(new Panel(), SettingsLayout.Actions(new RenderButtonSurface(cancel), new RenderButtonSurface(start, primary: true))))
        };
        start.Click += (_, _) =>
        {
            if (busy || provider.SelectedIndex < 0) return;
            using var picker = new SelectFolderDialog { Title = "Choose where to save the separated layers" };
            if (picker.ShowDialog(this) == DialogResult.Ok)
                _ = SeparateAsync(image, connections[provider.SelectedIndex], picker.Directory);
        };
        AbortButton = cancel;
        cancel.Click += (_, _) => Close();
        Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            cancellation.Cancel();
            cancel.Enabled = false;
            status.Text = "Cancelling… The service may still charge for this request.";
        };
    }

    private async Task SeparateAsync(byte[] image, GatewayConnection? connection, string parent)
    {
        busy = true;
        provider.Enabled = start.Enabled = false;
        status.Text = "Separating layers… Cancelling may still incur a charge.";
        var token = cancellation.Token;
        string key = connection?.ApiKey ?? ConnectionSettings.GoogleApiKey;
        string? path = null;
        Exception? error = null;
        try
        {
            path = await Task.Run(async () =>
            {
                // Check write access before placing a billable request.
                using (File.Create(Path.Combine(parent, ".visoloom-" + Guid.NewGuid().ToString("N")), 4096, FileOptions.DeleteOnClose)) { }
                var layers = await (connection is null ? LayerSeparation.GoogleAsync(key, image, token)
                    : LayerSeparation.OpenRouterAsync(key, image, token)).ConfigureAwait(false);
                Application.Instance.AsyncInvoke(() =>
                {
                    if (busy && !token.IsCancellationRequested) status.Text = "Saving PNG, PSD and OpenRaster files…";
                });
                return LayerFiles.Separate(parent, image, layers, token);
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { error = ex; }
        Application.Instance.AsyncInvoke(() =>
        {
            busy = false;
            Folder = path;
            if (error is not null)
                MessageBox.Show(this, error.Message + " Check provider usage before repeating the request.", Title, MessageBoxType.Error);
            Close();
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) cancellation.Dispose();
        base.Dispose(disposing);
    }
}
