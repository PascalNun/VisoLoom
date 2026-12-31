using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eto.Drawing;
using Eto.Forms;
using VisoLoom.Plugin;
using VisoLoom.Providers;

namespace VisoLoom.NativeChecks;

public static class SettingsCheck
{
    public static void Run(string report)
    {
        // Only the isolated fixture assembly sees this pretend connection. No
        // request or saved-key operation is part of the walkthrough.
        const BindingFlags stateFlags = BindingFlags.Static | BindingFlags.NonPublic;
        // Consent on connect: a stored key is the connection. No flags remain to stage.
        var connectionType = typeof(ConnectionSettings);
        connectionType.GetField("apiKey", stateFlags)!.SetValue(null, "fixture-key");
        connectionType.GetField("availableOpenAiModels", stateFlags)!.SetValue(null, new[] { OpenAiImageProvider.Model });

        bool savingChanged = false;
        using var settings = new ConnectionSettingsControl(imageSaving: ImageSavingSettings.CreateControl(null, _ => savingChanged = true));
        using var dialog = new Dialog { Title = "VisoLoom · Settings check", ClientSize = new Size(480, 620), MinimumSize = new Size(360, 400), Resizable = true };
        var narrow = new Button { Text = "360 pt" };
        var check = new Button { Text = "Check layout" };
        var done = new Button { Text = "Done" };
        var layout = new DynamicLayout { Padding = 8, Spacing = new Size(6, 6) };
        layout.AddRow(SettingsLayout.Actions(narrow, check, done));
        layout.Add(settings, xscale: true, yscale: true);
        dialog.Content = layout;
        dialog.AbortButton = done;
        narrow.Click += (_, _) => dialog.ClientSize = new Size(360, 620);
        done.Click += (_, _) => dialog.Close();
        var states = new List<object>();
        var checks = new Dictionary<string, bool>();
        string? error = null;
        int tokenWidth = -1;
        long revision = ConnectionSettings.Revision;
        dialog.Shown += (_, _) => Record("opened");
        dialog.SizeChanged += (_, _) => Record("resized");
        check.Click += (_, _) =>
        {
            try { CheckLayout(); }
            catch (Exception ex)
            {
                error = ex.ToString();
                check.Text = "Check failed";
            }
        };

        void CheckLayout()
        {
            void Verify(string name, bool passed) => checks[name] = checks.GetValueOrDefault(name, true) && passed;

            var openAi = ById<Button>("openai-connection");
            var openAiDetails = ById<Panel>("openai-details");
            var openAiKey = ById<PasswordBox>("openai-key");
            var googleDetails = ById<Panel>("google-details");
            var googleKey = ById<PasswordBox>("google-key");

            foreach (var row in Descendants(settings).OfType<Panel>().Where(panel => panel.ID?.EndsWith("-details") == true && panel.Visible))
                ById<Button>(row.ID![..^"-details".Length] + "-connection").PerformClick();
            Verify("compactSections", MainHeadings().SequenceEqual(["Local models", "Cloud providers", "Your server", "Image saving"]));
            Verify("consentOnConnect", Descendants(settings).OfType<CheckBox>().All(box =>
                box.Text is null || (!box.Text.Contains("Allow rendering") && !box.Text.Contains("Remember") && !box.Text.Contains("local rendering"))));
            var connected = Descendants(settings).OfType<Label>().First(label => label.Text == "Connected · Key saved");
            var unconfigured = Descendants(settings).OfType<Label>().First(label => label.Text == "No API key");
            Verify("connectionStatusHasAccent", connected.TextColor != unconfigured.TextColor);
            openAi.PerformClick();
            Verify("connectedModelAndMaskedKey", openAiDetails.Visible && HasVisibleLabel("Image models") &&
                HasVisibleLabel(OpenAiImageProvider.Model.DisplayName, contains: true) && !Visible(openAiKey));
            Verify("refreshInRow", Visible(Button("Refresh models")));
            Button("Change API key…", openAiDetails).PerformClick();
            Verify("replacementField", Visible(openAiKey) && HasVisibleLabel("Replacement API key") && openAiKey.Text.Length == 0);
            Button("Hide API key", openAiDetails).PerformClick();
            ById<Button>("google-connection").PerformClick();
            Verify("providerRowsIndependent", googleDetails.Visible && Visible(googleKey) && !openAiDetails.Visible);
            ById<Button>("google-connection").PerformClick();

            ById<Button>("gateway-add").PerformClick();
            var gatewayEditor = ById<Panel>("gateway-editor");
            var gatewayType = ById<DropDown>("gateway-type");
            var gatewayEndpoint = ById<TextBox>("gateway-endpoint");
            var gatewayRegion = ById<DropDown>("gateway-region");
            var gatewayModelId = ById<TextBox>("gateway-model-id");
            var gatewayKey = ById<PasswordBox>("gateway-key");
            var gatewayConnect = Button("Connect", gatewayEditor);
            Verify("gatewayOpenRouterForm", Visible(gatewayKey) && !Visible(gatewayEndpoint) && !Visible(gatewayRegion) && !Visible(gatewayModelId));
            gatewayType.SelectedIndex = 1;
            Verify("gatewayCompatibleForm", Visible(gatewayEndpoint) && Visible(gatewayModelId) && !Visible(gatewayRegion));
            Verify("gatewayKeyRequired", !gatewayConnect.Enabled);
            gatewayKey.Text = "fixture-entry-only";
            Verify("gatewayKeyTyping", gatewayConnect.Enabled && ConnectionSettings.Revision == revision);
            gatewayType.SelectedIndex = 2;
            Verify("gatewaySwitchClearsKey", gatewayKey.Text.Length == 0 && !gatewayConnect.Enabled);
            Verify("gatewayLangdockForm", Visible(gatewayRegion) && !Visible(gatewayEndpoint) && !Visible(gatewayModelId));
            gatewayType.SelectedIndex = 3;
            Verify("gatewayFalForm", Visible(gatewayKey) && !Visible(gatewayEndpoint) && !Visible(gatewayRegion) &&
                !Visible(gatewayModelId) && ById<TextBox>("gateway-name").Text == "fal.ai");
            ById<Button>("gateway-add").PerformClick();
            Verify("gatewayFormCollapses", !Descendants(settings).Any(control => control.ID == "gateway-editor"));

            var gateway = GatewayConnections.Prepare(null, "Fixture studio", GatewayConnectionType.OpenAiCompatible,
                new Uri("https://studio.example/proxy/v1"), "fixture-secret", "studio/image");
            var another = GatewayConnections.Prepare(null, "Fixture studio two", GatewayConnectionType.OpenAiCompatible,
                gateway.ApiBase, "fixture-secret-two", "studio/image");
            var serialize = typeof(GatewayConnections).GetMethod("Serialize", stateFlags)!;
            string saved = (string)serialize.Invoke(null, new object[] { new[] { gateway, another } })!;
            Verify("gatewaySettingsOmitKeys", !saved.Contains("fixture-secret") && saved.Contains(gateway.ProviderId) && saved.Contains(another.ProviderId));
            Verify("gatewayPreservesBasePrefix", gateway.ApiBase.AbsoluteUri == "https://studio.example/proxy/v1/");
            Verify("gatewayIdentityIsDistinct", gateway.ProviderId != another.ProviderId);
            var staleOpenRouter = new GatewayConnection("gateway-" + Guid.NewGuid().ToString("N"), "Fixture OpenRouter",
                GatewayConnectionType.OpenRouter, OpenRouterImageProvider.Origin, "fixture-secret", null, [],
                refreshedAt: DateTimeOffset.UtcNow - TimeSpan.FromHours(25));
            var staleFal = new GatewayConnection("gateway-" + Guid.NewGuid().ToString("N"), "Fixture fal",
                GatewayConnectionType.Fal, FalImageProvider.Origin, "fixture-secret", null, [],
                refreshedAt: DateTimeOffset.UtcNow - TimeSpan.FromHours(25));
            var freshFal = new GatewayConnection("gateway-" + Guid.NewGuid().ToString("N"), "Fixture fresh fal",
                GatewayConnectionType.Fal, FalImageProvider.Origin, "fixture-secret", null, [],
                refreshedAt: DateTimeOffset.UtcNow);
            Verify("gatewayBackgroundDiscoveryFalOnly",
                !staleOpenRouter.ShouldRefreshInBackground && staleFal.ShouldRefreshInBackground && !freshFal.ShouldRefreshInBackground);
            var scope = typeof(GatewayConnections).GetMethod("CredentialId", stateFlags)!;
            string credentialScope(GatewayConnection connection, Uri uri) => (string)scope.Invoke(null, [connection.ProviderId, uri])!;
            Verify("gatewayCredentialScope", credentialScope(gateway, gateway.ApiBase) != credentialScope(another, another.ApiBase) &&
                credentialScope(gateway, gateway.ApiBase) != credentialScope(gateway, new Uri("https://studio.example/other/v1/")));
            Verify("gatewaySavedRowsRoundTrip", GatewayConnections.ReadSavedRows(saved).Count == 2);
            var savedRows = JsonNode.Parse(saved)!.AsArray();
            savedRows[1]!["type"] = "telepathy";
            var recoveredRows = GatewayConnections.ReadSavedRows(savedRows.ToJsonString());
            Verify("gatewaySkipsOnlyMalformedSavedRow", recoveredRows.Count == 1 && recoveredRows[0].ProviderId == gateway.ProviderId);

            string beforeSubmit = CaptureCoordinator.CancellationMessage(false, true, "openai");
            string afterSubmit = CaptureCoordinator.CancellationMessage(true, true, "openai");
            string afterTimeout = CaptureCoordinator.CancellationMessage(true, false, "openai");
            Verify("cancellationBeforeSubmission", beforeSubmit == "Stopped before submission.");
            Verify("cancellationAfterSubmissionHonest", afterSubmit.StartsWith("Stop requested after submission.") &&
                afterSubmit.Contains("charge") && afterSubmit.Contains("Check the job state"));
            Verify("timeoutAfterSubmissionHonest", afterTimeout.StartsWith("The provider stopped waiting after submission.") &&
                afterTimeout.Contains("charge"));
            Verify("deleteGuardUsesSessionWideRender", LocalModelsControl.DeleteFilesBlocked(false, false, true, false));
            Verify("deleteGuardHonorsDownloadAndDocument", LocalModelsControl.DeleteFilesBlocked(false, true, false, false) &&
                LocalModelsControl.DeleteFilesBlocked(false, false, false, true));
            Verify("deleteGuardAllowsIdle", !LocalModelsControl.DeleteFilesBlocked(false, false, false, false));

            var browseModels = Button("Browse models…");
            var useExisting = Button("Use existing files…");
            if (Visible(Button("Change…"))) browseModels.PerformClick();
            if (Visible(Button("Choose folder…", settings))) useExisting.PerformClick();
            browseModels.PerformClick();
            Verify("catalogueAndDownloadFolder", HasVisibleLabel("Download folder") && Visible(Button("Change…")));
            // The native layout pass follows the catalogue visibility change.
            check.Enabled = false;
            Application.Instance.AsyncInvoke(() =>
            {
                try { CheckExpandedCatalogue(); }
                catch (Exception ex) { error = ex.ToString(); check.Text = "Check failed"; }
                finally { check.Enabled = true; }
            });

            void CheckExpandedCatalogue()
            {
                var token = ById<PasswordBox>("huggingface-token");
                tokenWidth = (int)token.Width;
                var saveToken = Button("Save token");
                var forgetToken = Button("Forget");
                var hasToken = HasVisibleLabel("Token saved");
                // Painted width, not Visible: a collapsed field still reports
                // Visible while painting nothing, which is exactly the
                // one-pixel row bug this check exists to catch.
                Verify("tokenRow", HasVisibleLabel("Hugging Face token") && token.Width >= 40 &&
                    (hasToken || HasVisibleLabel("No token saved")) && !saveToken.Enabled &&
                    hasToken == forgetToken.Visible &&
                    Visible(Descendants(settings).OfType<LinkButton>().First(button => button.Text == "Create a token on huggingface.co")));
                // Typing alone must never touch the credential store, only the
                // save button stores; the fixture never clicks it.
                token.Text = "fixture-entry-only";
                Verify("tokenTypingUnlocksSave", saveToken.Enabled);
                token.Text = "";
                Verify("tokenEntryClears", token.Text.Length == 0 && !saveToken.Enabled);
                useExisting.PerformClick();
                Verify("existingFilesInline", Visible(Button("Choose folder…")) && !HasVisibleLabel("Download folder"));
                useExisting.PerformClick();

                var options = Button("Options…");
                if (HasVisibleLabel("Project render folder")) options.PerformClick();
                options.PerformClick();
                Verify("savingOptionsInline", HasVisibleLabel("Project render folder") && HasVisibleLabel("Temporary renders"));
                options.PerformClick();
                Verify("savingOptionsCollapse", !HasVisibleLabel("Project render folder"));
                Verify("serverEmptyState", HasVisibleLabel("No server added") && HasVisibleLabel("Use a model running on another machine") && Visible(Button("Add server…")));
                openAi.PerformClick();
                Record("checked");
            }
        }
        try { dialog.ShowModal(Application.Instance.Windows.FirstOrDefault(window => window.Title.Contains("Rhino", StringComparison.OrdinalIgnoreCase))); }
        finally
        {
            Record("closed");
            File.WriteAllText(report, JsonSerializer.Serialize(new { states, checks, error, tokenWidth, savingChanged, connectionUnchanged = revision == ConnectionSettings.Revision }));
        }

        Button Button(string text, Control? parent = null) =>
            Descendants(parent ?? settings).OfType<Button>().First(button => button.Text == text);
        T ById<T>(string id) where T : Control => Descendants(settings).OfType<T>().First(control => control.ID == id);
        bool HasVisibleLabel(string text, bool contains = false) =>
            Descendants(settings).OfType<Label>().Any(label => Visible(label) && (contains ? label.Text.Contains(text) : label.Text == text));
        IEnumerable<string> MainHeadings() => Descendants(settings).OfType<Label>().Where(label => label.Text is
            "Local models" or "Cloud providers" or "Your server" or "Image saving").Select(label => label.Text);
        void Record(string action) => states.Add(new
        {
            action, width = dialog.ClientSize.Width,
            horizontalOverflow = Descendants(settings).OfType<Scrollable>()
                .Where(scroll => Visible(scroll)).Select(scroll => Math.Max(0, scroll.ScrollSize.Width - scroll.VisibleRect.Width)).DefaultIfEmpty().Max()
        });
    }

    internal static bool Visible(Control control)
    {
        for (Control? current = control; current is not null; current = current.Parent)
            if (!current.Visible) return false;
        return true;
    }

    internal static IEnumerable<Control> Descendants(Control control)
    {
        yield return control;
        if (control is Container container)
            foreach (var child in container.Controls)
                foreach (var descendant in Descendants(child)) yield return descendant;
    }
}
