using Eto.Forms;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal sealed class GatewayConnectionsView : Panel
{
    private readonly CancellationToken lifetime;
    private readonly Panel body = new();
    private IReadOnlyList<GatewayConnection>? shownConnections;
    private GatewayConnection? editing;
    private bool adding;
    private bool busy;
    private bool disposed;

    public GatewayConnectionsView(CancellationToken lifetime)
    {
        this.lifetime = lifetime;
        Content = body;
        ConnectionSettings.Changed += ConnectionsChanged;
        Rebuild();
    }

    private void Rebuild()
    {
        var connections = GatewayConnections.Available;
        var rows = new List<Control>();
        foreach (var connection in connections)
        {
            var status = SettingsLayout.Secondary(connection.IsReady
                ? connection.Models.Count == 0 ? "Key saved · No image models found" : $"Connected · Key saved · {connection.Models.Count} image model{(connection.Models.Count == 1 ? "" : "s")}"
                : "No API key");
            SettingsLayout.ConnectionStatus(status, connection.IsReady && connection.Models.Count != 0);
            var manage = new Button { Text = editing == connection ? "Close" : connection.IsReady ? "Manage…" : "Connect…" };
            manage.Click += (_, _) =>
            {
                if (busy) return;
                adding = false;
                editing = editing == connection ? null : connection;
                Rebuild();
            };
            rows.Add(SettingsLayout.Row(SettingsLayout.Caption(connection.Name, status), manage));
            if (editing == connection)
                rows.Add(BuildEditor(connection));
            rows.Add(SettingsLayout.Rule());
        }
        var add = new Button { ID = "gateway-add", Text = adding ? "Cancel" : "Add connection…" };
        add.Click += (_, _) =>
        {
            if (busy) return;
            editing = null;
            adding = !adding;
            Rebuild();
        };
        rows.Add(SettingsLayout.Actions(add));
        if (adding) rows.Add(BuildEditor(null));
        var old = body.Content;
        body.Content = SettingsLayout.Stack([.. rows]);
        shownConnections = connections;
        old?.Dispose();
    }

    private Control BuildEditor(GatewayConnection? connection)
    {
        var types = Enum.GetValues<GatewayConnectionType>();
        var type = new DropDown { ID = "gateway-type", DataStore = types.Select(GatewayConnections.TypeName).ToArray(), SelectedIndex = connection is null ? 0 : Array.IndexOf(types, connection.Type) };
        var name = new TextBox { ID = "gateway-name", Width = 1, Text = connection?.Name ?? "OpenRouter" };
        var endpoint = new TextBox { ID = "gateway-endpoint", Width = 1, Text = connection?.ApiBase.AbsoluteUri ?? "" };
        var region = new DropDown { ID = "gateway-region", DataStore = new[] { "Europe", "United States" }, SelectedIndex = connection?.ApiBase == CompatibleImageProvider.LangdockUsBase ? 1 : 0 };
        var secret = new PasswordBox { ID = "gateway-key", Width = 1 };
        var manualModel = new TextBox { ID = "gateway-model-id", Width = 1, Text = connection?.ManualModelId ?? "" };
        var feedback = VisoLoomPanel.CreateLabel("");
        feedback.Visible = false;
        var save = new Button { Text = connection?.IsReady == true ? "Check and save" : "Connect" };
        var refresh = new Button { Text = "Refresh models", Visible = connection?.IsReady == true };
        var forget = new Button { Text = "Remove connection", Visible = connection is not null };
        var modelNames = connection?.Models.Select(model => "• " + model.DisplayName).ToArray() ?? [];
        Control modelRows = modelNames.Length == 0
            ? SettingsLayout.Secondary("No compatible image models found. Check the models enabled for this account.")
            : new Scrollable
            {
                Content = VisoLoomPanel.CreateLabel(string.Join("\n", modelNames)),
                Height = Math.Min(160, modelNames.Length * 24),
                ExpandContentWidth = true,
                Border = BorderType.None
            };
        var modelList = SettingsLayout.Stack(VisoLoomPanel.CreateLabel("Image models", bold: true), modelRows);
        modelList.Visible = connection?.IsReady == true;
        var endpointSection = SettingsLayout.Stack(VisoLoomPanel.CreateLabel("API base URL"), endpoint,
            SettingsLayout.Secondary("Enter the administrator-provided HTTPS API address, including its path prefix."));
        var regionSection = SettingsLayout.Stack(VisoLoomPanel.CreateLabel("Processing region"), region);
        var manualSection = SettingsLayout.Stack(VisoLoomPanel.CreateLabel("Compatible image model ID · optional"), manualModel,
            SettingsLayout.Secondary("Use the exact listed deployment ID for a custom GPT Image-compatible editor."));
        var keyHint = SettingsLayout.Secondary("");
        var editor = SettingsLayout.Inset(SettingsLayout.Stack(VisoLoomPanel.CreateLabel("Connection type"), type,
            VisoLoomPanel.CreateLabel("Name"), name, endpointSection, regionSection,
            VisoLoomPanel.CreateLabel("API key"), secret, keyHint, manualSection,
            SettingsLayout.Actions(save, refresh), feedback, modelList, SettingsLayout.Actions(forget)));
        editor.ID = "gateway-editor";
        type.Enabled = connection is null;
        endpoint.Enabled = connection is null;
        region.Enabled = connection is null;

        void SetFeedback(string message)
        {
            feedback.Text = message;
            feedback.Visible = message.Length > 0;
        }
        GatewayConnectionType SelectedType() => types[type.SelectedIndex];
        void UpdateType()
        {
            if (type.SelectedIndex < 0) return;
            GatewayConnectionType selected = SelectedType();
            endpointSection.Visible = selected == GatewayConnectionType.OpenAiCompatible;
            regionSection.Visible = selected == GatewayConnectionType.Langdock;
            manualSection.Visible = selected == GatewayConnectionType.OpenAiCompatible;
            keyHint.Text = selected switch
            {
                GatewayConnectionType.Langdock => "Use a personal Langdock Model Gateway key.",
                GatewayConnectionType.Fal => "Use a fal API key. Checking model pricing sends no image. Renders use fal.run.",
                _ => "The API key is saved in this computer's credential store."
            };
            if (connection?.IsReady == true) keyHint.Text += " Leave blank to keep the current key.";
            save.Enabled = !busy && (secret.Text.Trim().Length != 0 || connection?.IsReady == true);
            refresh.Enabled = !busy && connection?.IsReady == true && secret.Text.Trim().Length == 0 &&
                name.Text == connection.Name && manualModel.Text == (connection.ManualModelId ?? "");
        }
        type.SelectedIndexChanged += (_, _) =>
        {
            if (type.SelectedIndex < 0) return;
            if (connection is null)
            {
                secret.Text = "";
                name.Text = GatewayConnections.TypeName(SelectedType());
            }
            UpdateType();
        };
        secret.TextChanged += (_, _) => UpdateType();
        name.TextChanged += (_, _) => UpdateType();
        manualModel.TextChanged += (_, _) => UpdateType();
        save.Click += async (_, _) => await CheckAsync(refreshOnly: false);
        refresh.Click += async (_, _) => await CheckAsync(refreshOnly: true);
        forget.Click += (_, _) =>
        {
            if (busy || connection is null) return;
            busy = true;
            try
            {
                GatewayConnections.Remove(connection);
                editing = null;
                Rebuild();
            }
            catch (Exception ex) when (ConnectionSettings.StoreUnavailable(ex))
            {
                SetFeedback("The API key could not be removed from this computer's credential store.");
            }
            finally { busy = false; }
        };
        UpdateType();
        return editor;

        async Task CheckAsync(bool refreshOnly)
        {
            if (busy || disposed || lifetime.IsCancellationRequested) return;
            busy = true;
            bool saved = false;
            editor.Enabled = false;
            SetFeedback("Checking available models…");
            try
            {
                GatewayConnection prepared;
                if (refreshOnly && connection is not null)
                    prepared = connection;
                else
                {
                    Uri apiBase = SelectedType() switch
                    {
                        GatewayConnectionType.OpenRouter => OpenRouterImageProvider.Origin,
                        GatewayConnectionType.Fal => FalImageProvider.Origin,
                        GatewayConnectionType.Langdock => region.SelectedIndex == 1 ? CompatibleImageProvider.LangdockUsBase : CompatibleImageProvider.LangdockBase,
                        _ => Uri.TryCreate(endpoint.Text.Trim(), UriKind.Absolute, out var address) ? address : throw new ArgumentException("Enter an HTTPS API base URL.")
                    };
                    string key = string.IsNullOrWhiteSpace(secret.Text) ? connection?.ApiKey ?? "" : secret.Text.Trim();
                    prepared = GatewayConnections.Prepare(connection, name.Text, SelectedType(), apiBase, key, manualSection.Visible ? manualModel.Text : null);
                }
                using var ct = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                // A full fal.ai discovery may page through the catalogue; its own deadline is 90 seconds.
                ct.CancelAfter(TimeSpan.FromSeconds(120));
                var capabilities = await GatewayConnections.RefreshModelsAsync(prepared, ct.Token);
                if (disposed || lifetime.IsCancellationRequested) return;
                if (refreshOnly && connection is not null)
                {
                    if (!GatewayConnections.PublishIfCurrent(connection, capabilities))
                        throw new ArgumentException("The connection changed. Check it again.");
                }
                else GatewayConnections.Save(connection, prepared, capabilities);
                adding = false;
                editing = GatewayConnections.Find(prepared.ProviderId);
                saved = true;
            }
            catch (ProviderException ex) { if (!disposed && !lifetime.IsCancellationRequested) SetFeedback(ex.Message); }
            catch (ArgumentException ex) { if (!disposed && !lifetime.IsCancellationRequested) SetFeedback(ex.Message); }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            { if (!disposed && !lifetime.IsCancellationRequested) SetFeedback("Could not check the connection. Check the API address, network and key, then try again."); }
            catch (Exception ex) when (ConnectionSettings.StoreUnavailable(ex))
            { if (!disposed && !lifetime.IsCancellationRequested) SetFeedback("The connection could not be saved. Check this computer's credential storage and try again."); }
            finally
            {
                busy = false;
                if (!disposed && !lifetime.IsCancellationRequested)
                {
                    if (saved) Rebuild();
                    else
                    {
                        editor.Enabled = true;
                        UpdateType();
                        if (shownConnections != GatewayConnections.Available) ConnectionsChanged(null, EventArgs.Empty);
                    }
                }
            }
        }
    }

    private void ConnectionsChanged(object? sender, EventArgs e)
    {
        if (disposed || lifetime.IsCancellationRequested || busy || shownConnections == GatewayConnections.Available) return;
        if (editing is not null) editing = GatewayConnections.Find(editing.ProviderId);
        Rebuild();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            disposed = true;
            ConnectionSettings.Changed -= ConnectionsChanged;
        }
        base.Dispose(disposing);
    }
}
