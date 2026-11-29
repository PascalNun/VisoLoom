using System.Net.Http;
using Eto.Forms;
using VisoLoom.Protocol;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal static class ServerSettings
{
    public delegate Task<CapabilitiesResponse> Discover(Uri endpoint, string token, CancellationToken ct);

    public static Control CreateControl(Discover? discover = null) => new ServerSection(discover);

    private sealed class ServerSection : Panel
    {
        private readonly Discover discover;
        private readonly CancellationTokenSource lifetime = new();
        private readonly WrappingLabel name = VisoLoomPanel.CreateLabel("");
        private readonly WrappingLabel status = SettingsLayout.Secondary("");
        private readonly Button toggle = new() { Text = "Add server…" };
        private readonly TextBox address = new() { Width = 1 };
        private readonly PasswordBox token = new() { Width = 1 };
        private readonly WrappingLabel tokenHint = SettingsLayout.Secondary("");
        private readonly Button check = new() { Text = "Check connection", Enabled = false };
        private readonly Button remove = new() { Text = "Remove server", Visible = false };
        private readonly WrappingLabel feedback = VisoLoomPanel.CreateLabel("");
        private bool busy;

        public ServerSection(Discover? discover)
        {
            this.discover = discover ?? DiscoverAsync;
            feedback.Visible = false;
            var form = SettingsLayout.Inset(SettingsLayout.Stack(
                VisoLoomPanel.CreateLabel("Server address"), address,
                SettingsLayout.Secondary("Enter the HTTPS address of a VisoLoom-compatible server."),
                VisoLoomPanel.CreateLabel("Access token"), token,
                tokenHint,
                SettingsLayout.Actions(check, remove), feedback));
            form.Visible = false;
            Content = SettingsLayout.Stack(
                SettingsLayout.Row(SettingsLayout.Stack(name, status), toggle), form);
            toggle.Click += (_, _) =>
            {
                form.Visible = !form.Visible;
                if (form.Visible)
                    address.Focus();
            };
            address.TextChanged += (_, _) => { if (!busy) check.Enabled = address.Text.Trim().Length != 0; };
            check.Click += async (_, _) => await CheckAsync();
            remove.Click += (_, _) =>
            {
                try { ConnectionSettings.DisconnectServer(); SetFeedback(""); }
                catch (Exception ex) when (ConnectionSettings.StoreUnavailable(ex))
                { SetFeedback("The access token could not be removed from this computer’s credential store."); }
            };
            ConnectionSettings.Changed += ConnectionChanged;
            Reload();
        }

        private void ConnectionChanged(object? sender, EventArgs e)
        {
            if (!lifetime.IsCancellationRequested)
                Reload();
        }

        private async Task CheckAsync()
        {
            if (busy || lifetime.IsCancellationRequested) return;
            string entered = address.Text.Trim().TrimEnd('/');
            if (entered.Length == 0)
            {
                SetFeedback("Enter the server address.");
                address.Focus();
                return;
            }
            Uri origin;
            try
            {
                if (entered.Any(char.IsWhiteSpace)) throw new UriFormatException();
                origin = new Uri(entered, UriKind.Absolute);
                EndpointPolicy.RequireUserServerEndpoint(origin);
            }
            catch (Exception ex) when (ex is UriFormatException or ArgumentException)
            {
                SetFeedback(ex is ArgumentException argument ? argument.Message : "Enter the server address, for example https://studio.example.");
                return;
            }
            string accessToken = token.Text.Trim();
            if (accessToken.Length == 0 && origin == ConnectionSettings.ServerOrigin)
                accessToken = ConnectionSettings.ServerToken;
            if (accessToken.Length == 0)
            {
                SetFeedback("Enter your server’s access token.");
                token.Focus();
                return;
            }
            busy = true;
            check.Enabled = remove.Enabled = token.Enabled = address.Enabled = toggle.Enabled = false;
            SetFeedback("Checking available models…");
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var capabilities = await discover(origin, accessToken, timeout.Token);
                if (lifetime.IsCancellationRequested) return;
                ConnectionSettings.ConfigureServer(origin, accessToken, capabilities);
                token.Text = "";
                SetFeedback(capabilities.Models.Count == 0 ? "This server offers no compatible image-editing models."
                    : "Choose a model under Your server in the Render panel.");
            }
            catch (ProviderException ex) { if (!lifetime.IsCancellationRequested) SetFeedback(ex.Message); }
            catch (ArgumentException ex) { if (!lifetime.IsCancellationRequested) SetFeedback(ex.Message); }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            { if (!lifetime.IsCancellationRequested) SetFeedback("Could not check the connection. The server did not answer."); }
            catch (OperationCanceledException)
            { if (!lifetime.IsCancellationRequested) SetFeedback("The check timed out. Try again with the server reachable."); }
            catch (Exception ex) when (ConnectionSettings.StoreUnavailable(ex))
            { if (!lifetime.IsCancellationRequested) SetFeedback("The access token could not be saved securely. Check this computer's credential storage."); }
            finally
            {
                busy = false;
                if (!lifetime.IsCancellationRequested)
                {
                    check.Enabled = address.Text.Trim().Length != 0;
                    remove.Enabled = token.Enabled = address.Enabled = toggle.Enabled = true;
                }
            }
        }

        private void Reload()
        {
            bool added = ConnectionSettings.ServerAddress.Length != 0;
            bool connected = ConnectionSettings.ServerConnected;
            name.Text = Uri.TryCreate(ConnectionSettings.ServerAddress, UriKind.Absolute, out var saved)
                ? saved.Authority : added ? "Server address needs updating" : "No server added";
            int count = ConnectionSettings.ServerCapabilities?.Models.Count ?? 0;
            string models = count == 1 ? "1 image model" : $"{count} image models";
            status.Text = connected ? $"Connected · {models}" : count > 0 ? $"Saved · {models}"
                : added ? "Saved · Check connection" : "Use a model running on another machine";
            tokenHint.Text = ConnectionSettings.ServerToken.Length > 0
                ? "Token saved. Leave blank to check the same address, or enter a new token."
                : "Use the access token supplied by your server administrator.";
            SettingsLayout.ConnectionStatus(status, connected);
            toggle.Text = added ? "Manage…" : "Add server…";
            remove.Visible = added;
            if (!added)
            {
                address.Text = "";
                token.Text = "";
                check.Enabled = false;
            }
            else if (string.IsNullOrWhiteSpace(address.Text))
            {
                address.Text = ConnectionSettings.ServerAddress;
                check.Enabled = true;
            }
        }

        private void SetFeedback(string message)
        {
            feedback.Text = message;
            feedback.Visible = message.Length != 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ConnectionSettings.Changed -= ConnectionChanged;
                lifetime.Cancel();
                lifetime.Dispose();
            }
            base.Dispose(disposing);
        }

        private static async Task<CapabilitiesResponse> DiscoverAsync(Uri endpoint, string token, CancellationToken ct)
        {
            using var client = LocalProviderClient.ForServer(endpoint, token);
            return await client.DiscoverAsync(ct);
        }
    }
}
