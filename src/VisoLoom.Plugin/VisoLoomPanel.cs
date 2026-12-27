using System.Runtime.InteropServices;
using Eto.Drawing;
using Eto.Forms;
using Rhino;
using VisoLoom.Core;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

[Guid("bbf16d98-c114-4f65-9790-6ee8dfe5806e")]
public sealed class VisoLoomPanel : Panel
{
    private readonly uint serial;
    private readonly CaptureCoordinator session;
    private readonly bool connectAutomatically;
    private readonly PanelChoicePicker model = new(groupProviders: true);
    private readonly PanelChoicePicker preset = new();
    private readonly Button editPreset = new() { Text = "Edit…", Height = RenderControlStyle.FieldHeight, ToolTip = "Edit the selected preset or save a personal version" };
    private readonly TextArea prompt = new() { Width = 1, Height = 49, ToolTip = "Describe how you want the view represented" };
    private readonly WrappingLabel disclosure = SettingsLayout.Secondary("");
    private readonly Expander guidance = new() { Header = "Scene guidance", Expanded = false };
    private readonly WrappingLabel sceneContext = CreateLabel("");
    private readonly Label guidanceSummary = new();
    private readonly CheckBox rhinoMaterials = new() { Text = "Use visible Rhino materials", Checked = false };
    private readonly WrappingLabel materialGuidanceStatus = SettingsLayout.Secondary("");
    private readonly Button maps = new() { Text = "Depth and material maps…", ToolTip = "Inspect the current Rhino view and save local PNG files" };
    private readonly Button reviewPrompt = new() { Text = "View full prompt…", Enabled = false };
    private readonly Button refreshPreview = new() { Text = "Update source image", Visible = false };
    private readonly PanelImages images;
    // The honest render bar: a local run fills it by the sampler's own steps,
    // a cloud run moves it — a synchronous call reports no percentage, and
    // the bar never pretends otherwise.
    private readonly StackLayout feedback;
    private bool startingEngine;
    private bool localStartupRequested;
    private string? engineError;
    // The primary button's refusal reason. A disabled button swallows the
    // click without any event under Wine, which reads as a dead button; a
    // blocked button answers the click with this reason instead.
    private string? blockedPrimary;
    private IReadOnlyList<VisoLoom.Protocol.ManagedModelDefinition> installedModels = [];
    private bool checkingInventory;
    private readonly ProgressBar renderBar = new() { MinValue = 0, MaxValue = 1000, Height = 10, Visible = false };
    // The local model's live preview while its runner writes it; absent for
    // every cloud, hidden whenever no readable frame exists.
    private readonly ImageView livePreview = new() { Visible = false };
    // The sampling dial: the review recipe is the model default, and the
    // choices come from the selected local profile's own bounds.
    private readonly PanelChoicePicker samplingSteps = new(useMenu: true)
    { ToolTip = "How many refinement steps the local model uses. More steps can take longer." };
    private VisoLoom.Protocol.ManagedModelDefinition? stepsDefinition;
    private readonly ImageView symbol = new() { Width = 24, Height = 24 };
    private Bitmap? lightSymbol;
    private Bitmap? darkSymbol;
    private readonly List<StackLayout> fields = [];
    private readonly StackLayout representation;
    private readonly StackLayout sampling;
    private readonly StackLayout promptLabel;
    private readonly StackLayout setup;
    private readonly StackLayout setupSection;
    private readonly Button toggleSetup = new() { Text = "Hide setup", Visible = false };
    private readonly Label optionalPrompt = new() { Text = "Optional" };
    private readonly Panel headerRule = RenderControlStyle.Rule();
    private readonly Panel guidanceRule = RenderControlStyle.Rule();
    private readonly Panel setupRule = RenderControlStyle.Rule();
    private readonly Panel footerRule = RenderControlStyle.Rule();
    private bool? darkAppearance;
    private readonly Button settings = new() { Text = "Settings…", Height = RenderControlStyle.FieldHeight };
    private readonly WrappingLabel viewLabel = SettingsLayout.Secondary("");
    private readonly PanelChoicePicker sourceView = new(useMenu: true);
    private readonly Button browseViews = new() { Text = "Named views…", Height = RenderControlStyle.FieldHeight, ToolTip = "Browse Rhino named views" };
    private readonly Button showNamedView = new() { Text = "Show in Rhino", ToolTip = "Restore the selected named view in Rhino", Visible = false };
    private bool updatingControls;
    private bool loaded;
    private bool customHeightEdited;
    private readonly WrappingLabel status = CreateLabel("");
    private readonly WrappingLabel failureDetails = SettingsLayout.Secondary("");
    private readonly Expander failure = new() { Header = "Technical details", Expanded = false, Visible = false };
    private readonly RenderSizePicker resolution = new();
    private readonly RenderButtonSurface[] setupActions;
    private readonly TableLayout header;
    private readonly TextBox width = new() { Text = "1920", Width = 1, Height = RenderControlStyle.FieldHeight, ToolTip = "Output width in pixels" };
    private readonly TextBox height = new() { Text = "1080", Width = 1, Height = RenderControlStyle.FieldHeight, ToolTip = "Output height in pixels" };
    private readonly CheckBox lockRatio = new() { Text = "Lock", Checked = true, ToolTip = "Lock the viewport aspect ratio. Clear to set width and height independently." };
    private readonly WrappingLabel dimensions = SettingsLayout.Secondary("");
    private readonly WrappingLabel sizeDetails = SettingsLayout.Secondary("");
    private readonly Panel customSizeRow = new();
    private readonly Button primary = new() { Text = "Preview view", Font = SystemFonts.Bold(), Height = 32 };
    private readonly Panel actionSurface = new() { Padding = 1 };
    private bool primaryHovered;
    private bool primaryFocused;
    private bool primaryPressed;
    private bool renderReady;
    private readonly Scrollable scroll;
    private readonly Panel footer;
    private readonly Button cancel = new()
    {
        Text = "Cancel",
        Enabled = false
    };
    private readonly Button reconnect = new()
    {
        Text = "Reconnect",
        Visible = false
    };
    private readonly UITimer timer = new() { Interval = 1 };
    public VisoLoomPanel(RhinoDoc doc) : this(doc, CaptureCoordinator.ForDocument(doc.RuntimeSerialNumber), true) { }

    internal VisoLoomPanel(RhinoDoc doc, CaptureCoordinator session, bool connectAutomatically)
    {
        serial = doc.RuntimeSerialNumber;
        this.session = session;
        rhinoMaterials.Checked = session.UseRhinoMaterials;
        this.connectAutomatically = connectAutomatically;
        RenderButtonSurface settingsSurface = new(settings);
        RenderButtonSurface browseSurface = new(browseViews);
        RenderButtonSurface editSurface = new(editPreset);
        RenderButtonSurface namedSurface = new(showNamedView);
        RenderButtonSurface mapSurface = new(maps);
        RenderButtonSurface promptSurface = new(reviewPrompt);
        RenderButtonSurface refreshSurface = new(refreshPreview);
        RenderButtonSurface reconnectSurface = new(reconnect);
        RenderButtonSurface cancelSurface = new(cancel);
        setupActions = [settingsSurface, browseSurface, editSurface, namedSurface, mapSurface, promptSurface, refreshSurface, reconnectSurface, cancelSurface];
        header = new TableLayout
        {
            Padding = new Padding(RenderControlStyle.Gutter, 7),
            BackgroundColor = RenderControlStyle.Header(RenderControlStyle.IsDark),
            Spacing = new Size(6, 0),
            Rows = { new TableRow(symbol, new TableCell(CreateLabel("Render", bold: true), true), settingsSurface) }
        };
        setup = SettingsLayout.Stack();
        setup.Spacing = 7;
        images = new PanelImages(toggleSetup, document: () => RhinoDoc.FromRuntimeSerialNumber(serial));
        UpdatePresetChoices();
        prompt.Text = session.UserPrompt;
        var viewChoices = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = RenderControlStyle.Gap,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            Items = { new StackLayoutItem(sourceView, true), browseSurface }
        };
        var viewControl = SettingsLayout.Stack(viewChoices, viewLabel, namedSurface);
        viewControl.Spacing = 2;
        setup.Items.Add(Field("View", viewControl));
        var representationChoices = new StackLayout
        {
            Orientation = Orientation.Horizontal, Spacing = RenderControlStyle.Gap,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            Items = { new StackLayoutItem(preset, true), editSurface }
        };
        representation = Field("Representation", representationChoices);
        setup.Items.Add(representation);
        setup.Items.Add(preset.Options);
        setup.Items.Add(Field("Model", model));
        setup.Items.Add(model.Options);
        sampling = Field("Sampling steps", samplingSteps);
        sampling.Visible = false;
        setup.Items.Add(sampling);
        promptLabel = SettingsLayout.Actions(new Label { Text = "Prompt", Font = SystemFonts.Bold() }, optionalPrompt);
        var promptField = SettingsLayout.Stack(promptLabel, prompt);
        promptField.Spacing = 3;
        setup.Items.Add(promptField);
        var outputSize = new StackLayout
        {
            Orientation = Orientation.Vertical, Spacing = 5,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Items = { resolution, new StackLayoutItem(dimensions, true) }
        };
        var sizing = SettingsLayout.Stack(CreateLabel("Output size", bold: true), outputSize, customSizeRow, sizeDetails);
        sizing.Spacing = 3;
        setup.Items.Add(sizing);
        customSizeRow.Content = new TableLayout
        {
            Spacing = new Size(6, 0),
            Rows = { new TableRow(new TableCell(width, true), new Label { Text = "×", VerticalAlignment = VerticalAlignment.Center }, new TableCell(height, true), lockRatio) }
        };
        var advanced = new DynamicLayout { Padding = new Padding(0, 2, 0, 3), Spacing = new Size(6, 4) };
        advanced.AddRow(sceneContext);
        advanced.AddRow(rhinoMaterials);
        advanced.AddRow(materialGuidanceStatus);
        advanced.AddRow(mapSurface);
        advanced.AddRow(promptSurface);
        advanced.AddRow(refreshSurface);
        guidance.Header = SettingsLayout.Actions(
            new Label { Text = "Scene guidance", Font = SystemFonts.Bold() }, guidanceSummary);
        guidance.Content = SettingsLayout.Inset(advanced);
        setup.Items.Add(guidanceRule);
        setup.Items.Add(guidance);
        var setupPadding = new Padding(RenderControlStyle.Gutter, 9);
        var layout = new DynamicLayout { Padding = setupPadding, Spacing = new Size(6, 0) };
        setupSection = SettingsLayout.Stack(setup, setupRule);
        setupSection.Spacing = 0;
        layout.AddRow(setupSection);
        actionSurface.Content = primary;
        actionSurface.Load += (_, _) => RenderControlStyle.RoundSurface(actionSurface);
        RenderControlStyle.StyleButton(primary, alignLeft: false);
        primary.Load += (_, _) => RenderControlStyle.StyleButton(primary, alignLeft: false);
        primary.MouseEnter += (_, _) => { primaryHovered = true; UpdatePrimaryAppearance(); };
        primary.MouseLeave += (_, _) => { primaryHovered = primaryPressed = false; UpdatePrimaryAppearance(); };
        primary.MouseDown += (_, _) => { primaryPressed = true; UpdatePrimaryAppearance(); };
        primary.MouseUp += (_, _) => { primaryPressed = false; UpdatePrimaryAppearance(); };
        primary.GotFocus += (_, _) => { primaryFocused = true; UpdatePrimaryAppearance(); };
        primary.LostFocus += (_, _) => { primaryFocused = false; UpdatePrimaryAppearance(); };
        var actions = new TableLayout
        {
            Spacing = new Size(5, 0),
            Rows = { new TableRow(new TableCell(actionSurface, true), cancelSurface) }
        };
        failure.Content = failureDetails;
        feedback = SettingsLayout.Stack(status, renderBar, reconnectSurface, disclosure, failure);
        feedback.Spacing = 3;
        layout.AddRow(new Panel
        {
            Padding = new Padding(0, 6, 0, 0),
            Content = SettingsLayout.Stack(livePreview, images)
        });
        footer = new Panel
        {
            Padding = new Padding(RenderControlStyle.Gutter, 7),
            Content = SettingsLayout.Stack(actions, feedback)
        };
        scroll = new Scrollable { Content = layout, Border = BorderType.None, ExpandContentWidth = true };
        var shell = new DynamicLayout();
        shell.AddRow(header);
        shell.AddRow(headerRule);
        shell.Add(scroll, xscale: true, yscale: true);
        shell.AddRow(footerRule);
        shell.AddRow(footer);
        Content = shell;
        model.Opened += () =>
        {
            preset.Dismiss();
            if (loaded && connectAutomatically) _ = RefreshInstalledModelsAsync();
        };
        SizeChanged += (_, _) => LayoutDock();

        void LayoutDock()
        {
            if (Size.Width <= 0) return;
            var orientation = Size.Width < 324 ? Orientation.Vertical : Orientation.Horizontal;
            foreach (var field in fields)
                if (field.Orientation != orientation) field.Orientation = orientation;
            if (viewChoices.Orientation != orientation) viewChoices.Orientation = orientation;
            if (representationChoices.Orientation != orientation) representationChoices.Orientation = orientation;
            var sizeOrientation = Size.Width >= 365 ? Orientation.Horizontal : Orientation.Vertical;
            if (outputSize.Orientation != sizeOrientation) outputSize.Orientation = sizeOrientation;
            dimensions.TextAlignment = sizeOrientation == Orientation.Horizontal ? TextAlignment.Right : TextAlignment.Left;
            resolution.SetDockWidth(Size.Width - setupPadding.Horizontal);

            guidanceSummary.Visible = Size.Width >= 310;
            images.SetPanelWidth(Size.Width);
            model.SetDockWidth(Math.Max(1, Size.Width - setupPadding.Horizontal - 12));
        }

        lightSymbol = LoadSymbol("light");
        darkSymbol = LoadSymbol("dark");
        symbol.Image = lightSymbol;
        if (session.CustomSize is { } customSize)
        {
            width.Text = customSize.Width.ToString(System.Globalization.CultureInfo.InvariantCulture);
            height.Text = customSize.Height.ToString(System.Globalization.CultureInfo.InvariantCulture);
            resolution.SelectedIndex = 3;
        }
        else
            resolution.SelectedIndex = session.Multiplier switch { 2 => 1, 4 => 2, _ => 0 };
        lockRatio.Checked = session.LinkedRatio;
        UpdateLockTooltips(session.LinkedRatio);
        resolution.SelectedIndexChanged += (_, _) =>
        {
            if (updatingControls || resolution.SelectedIndex < 0)
                return;
            session.InvalidatePreview();
            if (resolution.SelectedIndex == 3 && session.CustomSize is null)
            {
                var document = RhinoDoc.FromRuntimeSerialNumber(serial);
                try
                {
                    if (document is not null)
                        SetCustomSize(SceneBuilder.ViewportSize(session.SourceView(document)));
                }
                catch (InvalidOperationException) { /* RefreshView explains unavailable sources. */ }
            }
            RefreshView();
        };
        sourceView.ChoiceSelected += key =>
        {
            session.InvalidatePreview();
            session.NamedView.Select(key.StartsWith("named:", StringComparison.Ordinal) ? key[6..] : null);
            session.SourceViewportId = key is "active" || session.NamedView.Name is not null ? null : Guid.Parse(key);
            RefreshView();
        };
        browseViews.Click += (_, _) =>
        {
            if (RhinoDoc.FromRuntimeSerialNumber(serial) is { } document &&
                NamedViewBrowser.Choose(this, document, session.NamedView.Name) is { } name)
            {
                session.InvalidatePreview();
                session.NamedView.Select(name);
                session.SourceViewportId = null;
                RefreshView();
            }
        };
        showNamedView.Click += (_, _) =>
        {
            if (RhinoDoc.FromRuntimeSerialNumber(serial) is { } document)
                session.ShowNamedView(document);
        };
        width.TextChanged += (_, _) =>
        {
            if (updatingControls)
                return;
            session.InvalidatePreview();
            customHeightEdited = false;
        };
        height.TextChanged += (_, _) =>
        {
            if (updatingControls)
                return;
            session.InvalidatePreview();
            customHeightEdited = true;
        };
        // ADR 0030's per-session lock: on, the typed dimension keeps the view's
        // proportions; off, both dimensions are typed freely and their ratio
        // frames a centered safe frame inside the view.
        lockRatio.CheckedChanged += (_, _) =>
        {
            if (updatingControls)
                return;
            bool linked = lockRatio.Checked == true;
            session.LinkedRatio = linked;
            session.InvalidatePreview();
            UpdateLockTooltips(linked);
            ApplyCustomSize();
            RefreshView();
        };
        foreach (var input in new[] { width, height })
        {
            input.LostFocus += (_, _) => { ApplyCustomSize(); RefreshView(); };
            input.KeyDown += (_, e) =>
            {
                if (e.Key != Keys.Enter) return;
                e.Handled = true;
                ApplyCustomSize();
                settings.Focus();
                RefreshView();
            };
        }
        settings.Click += (_, _) => ConnectionSettingsControl.ShowSettings(this, RhinoDoc.FromRuntimeSerialNumber(serial));
        editPreset.Click += (_, _) =>
        {
            preset.Dismiss();
            model.Dismiss();
            PromptPresetEditor.Show(this, session, RefreshPresets);
        };
        preset.Opened += model.Dismiss;
        toggleSetup.Click += (_, _) =>
        {
            setupSection.Visible = setup.Visible = !setup.Visible;
            toggleSetup.Text = setup.Visible ? "Hide setup" : "Show setup";
            if (!setup.Visible)
            {
                model.Dismiss();
                preset.Dismiss();
                RevealImage();
            }
            else
                scroll.ScrollPosition = Point.Empty;
        };
        preset.ChoiceSelected += id =>
        {
            var choice = PromptPresets.All.FirstOrDefault(p => p.Id == id);
            if (choice is not null)
                SelectPreset(choice);
        };
        rhinoMaterials.CheckedChanged += (_, _) =>
        {
            session.UseRhinoMaterials = rhinoMaterials.Checked == true;
            session.InvalidatePreview();
            Refresh();
            RefreshView();
        };
        prompt.TextChanged += (_, _) =>
        {
            session.InvalidatePreview();
            session.UserPrompt = prompt.Text;
            RefreshView();
        };
        samplingSteps.ChoiceSelected += key =>
        {
            if (stepsDefinition is null) return;
            session.InvalidatePreview();
            session.SamplingSteps = key == "default" ? null : int.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
            RefreshSteps();
            RefreshView();
        };
        refreshPreview.Click += (_, _) =>
        {
            ApplyCustomSize();
            if (resolution.SelectedIndex == 3) settings.Focus();
            RefreshView();
            if (refreshPreview.Enabled && RhinoDoc.FromRuntimeSerialNumber(serial) is { } document)
                session.Preview(document);
        };
        maps.Click += (_, _) =>
        {
            if (session.IsBusy || RhinoDoc.FromRuntimeSerialNumber(serial) is not { } doc) return;
            try
            {
                using var dialog = new SurfaceWindow(session.CaptureSurfaces(doc));
                dialog.ShowModal(this);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "VisoLoom · Surface maps", MessageBoxType.Error); }
        };
        reviewPrompt.Click += (_, _) =>
        {
            using var dialog = new Dialog { Title = "VisoLoom · Full prompt", ClientSize = new Size(560, 500), Resizable = true };
            var close = new Button { Text = "Close" };
            var layout = new DynamicLayout { Padding = 8, Spacing = new Size(8, 8) };
            layout.Add(new TextArea { ReadOnly = true, Text = session.Intent?.EffectivePrompt ?? "" }, yscale: true);
            layout.AddRow(close);
            dialog.Content = layout;
            dialog.AbortButton = close;
            close.Click += (_, _) => dialog.Close();
            dialog.ShowModal(this);
        };
        model.ChoiceSelected += key =>
        {
            if (RhinoDoc.FromRuntimeSerialNumber(serial) is not { } document)
                return;
            engineError = null;
            localStartupRequested = false;
            session.ForgetExitedLocalEngine();
            session.ChooseModel(document, key);
            RequestLocalStartup();
            UpdateModels();
            Refresh();
        };
        ConnectionSettings.Changed += ConnectionChanged;
        UpdateModels();
        primary.Click += async (_, _) =>
        {
            // A click must never fail silently: the host can swallow an
            // async handler's exception (observed under Wine, where the
            // button then appears completely dead). Whatever happens, name
            // it in the panel's own status area.
            try
            {
                PanelTrace.Write($"click: needsEngine={NeedsLocalEngine()} starting={IsStartingLocalEngine} " +
                    $"busy={session.IsBusy} connecting={session.IsConnecting} provider={session.SelectedProvider} " +
                    $"model={session.SelectedModel?.Capabilities.Id ?? "none"} enabled={primary.Enabled}");
                if (blockedPrimary is { } reason)
                {
                    // The click always answers. Under Wine a disabled button
                    // swallows the click with no event at all, which reads as
                    // a dead button, so the blocked states stay clickable and
                    // name their reason instead.
                    PanelTrace.Write($"click: blocked '{reason}'");
                    status.Text = reason;
                    status.Visible = feedback.Visible = true;
                    return;
                }
                if (NeedsLocalEngine())
                {
                    PanelTrace.Write("click: branch engine-start");
                    if (!IsStartingLocalEngine) await StartLocalEngineAsync(previewAfter: true);
                    return;
                }
                ApplyCustomSize();
                if (resolution.SelectedIndex == 3) settings.Focus();
                RefreshView();
                if (!primary.Enabled || RhinoDoc.FromRuntimeSerialNumber(serial) is not { } document)
                {
                    PanelTrace.Write($"click: return enabled={primary.Enabled} " +
                        $"doc={(RhinoDoc.FromRuntimeSerialNumber(serial) is null ? "gone" : "open")}");
                    return;
                }
                if (session.PreviewIsCurrent(document))
                {
                    PanelTrace.Write("click: branch start");
                    if (!images.IsShowingInput) images.SelectInput();
                    else session.Start(document, session.SelectedPreset, prompt.Text);
                }
                else
                {
                    PanelTrace.Write("click: branch preview");
                    session.Preview(document);
                }
                PanelTrace.Write($"click: done previewPng={session.PreviewPng?.LongLength ?? -1} busy={session.IsBusy} status='{session.Status}'");
            }
            catch (Exception ex)
            {
                PanelTrace.Write($"click: EXCEPTION {ex.GetType().Name}: {ex.Message}");
                engineError = ex.Message;
                RefreshView();
            }
        };
        reconnect.Click += (_, _) => session.Reconnect();
        cancel.Click += (_, _) => session.Cancel();
        session.Changed += SessionChanged;
        images.SelectionChanged += (_, _) => RefreshView();
        images.ImagePresented += (_, _) => RevealImage();
        foreach (var menu in new[] { sourceView, samplingSteps })
        {
            // Polling a native layout while its menu is open can dismiss the menu.
            menu.Opened += () =>
            {
                model.Dismiss();
                preset.Dismiss();
                timer.Stop();
            };
            menu.MenuClosed += () =>
            {
                if (loaded)
                {
                    timer.Start();
                    RefreshView();
                }
            };
        }
        timer.Elapsed += OnTimerElapsed;
        UnLoad += (_, _) =>
        {
            loaded = false;
            timer.Stop();
            model.Dismiss();
            preset.Dismiss();
        };
        Load += (_, _) =>
        {
            loaded = true;
            darkAppearance = null;
            LayoutDock();
            timer.Start();
            if (connectAutomatically)
            {
                _ = RefreshInstalledModelsAsync();
                _ = Task.Run(ProjectImageStorage.TrimTemporary);
            }
            RequestLocalStartup();
            Refresh();
            // Covers a start-time refresh that could not reach the network:
            // the panel open retries once a session has not yet listed.
            AccountListRefresh.RunOnce();
        };
        Refresh();
        // A personal-preset file that could not be read is named once here;
        // the supplied presets keep working and the editor shows the same reason.
        if (PromptPresets.Problem is { Length: > 0 } problem)
        {
            status.Text = problem;
            status.Visible = true;
        }
    }

    private void OnTimerElapsed(object? sender, EventArgs e)
    {
        // The panel tears down on document close; a tick that still runs after
        // disposal would assign disposed bitmaps and take Rhino's runtime down.
        if (!loaded)
            return;
        if (connectAutomatically && session.ForgetExitedLocalEngine())
            RequestLocalStartup();
        RefreshView();
        if (connectAutomatically && session.SelectedProvider == "local" && session.CaptureTestSelected)
            _ = session.TryConnectAutomaticallyAsync();
    }

    // Rebuilt after a personal preset is saved, copied or deleted: the choices
    // come from the edited store, the affected preset lands selected, and the
    // fallback after a deletion is the user's persisted default choice.
    private void RefreshPresets(string? selectId)
    {
        PromptPresets.Refresh();
        SelectPreset(PromptPresets.All.FirstOrDefault(choice => choice.Id == selectId) ?? PromptPresets.DefaultChoice());
    }

    private void SelectPreset(RepresentationPreset choice)
    {
        if (session.SelectedPreset != choice)
            session.InvalidatePreview();
        session.SelectedPreset = choice;
        PromptPresets.RememberDefault(choice);
        Refresh();
        RefreshView();
    }

    private void UpdatePresetChoices()
    {
        var choices = PromptPresets.All.Select(p => new PanelChoice(p.Id,
            PromptPresets.IsPersonal(p) ? "My presets" : "Built-in presets", p.Name, "", Description: p.Description)).ToArray();
        var current = choices.FirstOrDefault(choice => choice.Key == session.SelectedPreset.Id)
            ?? new(session.SelectedPreset.Id, "", session.SelectedPreset.Name, "");
        preset.Update(choices, current);
    }

    private StackLayout Field(string name, Control control)
    {
        var label = CreateLabel(name);
        label.Width = 102;
        var field = new StackLayout
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            AlignLabels = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Items = { new Panel { Padding = new Padding(0, 5, 0, 0), Content = label }, new StackLayoutItem(control, expand: true) }
        };
        fields.Add(field);
        return field;
    }

    private static Bitmap? LoadSymbol(string appearance)
    {
        using var resource = typeof(VisoLoomPanel).Assembly.GetManifestResourceStream($"VisoLoom.Plugin.Resources.PanelSymbol-{appearance}.png");
        return resource is null ? null : new Bitmap(resource);
    }

    internal static WrappingLabel CreateLabel(string text, bool bold = false)
    {
        var label = new WrappingLabel
        {
            Text = text,
            TextAlignment = TextAlignment.Left,
            Wrap = WrapMode.Word,
            Width = 1
        };
        if (bold)
            label.Font = SystemFonts.Bold();
        return label;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            loaded = false;
            session.Changed -= SessionChanged;
            ConnectionSettings.Changed -= ConnectionChanged;
            timer.Elapsed -= OnTimerElapsed;
            timer.Stop();
            timer.Dispose();
            symbol.Image = null;
            lightSymbol?.Dispose();
            darkSymbol?.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ConnectionChanged(object? sender, EventArgs e)
    {
        UpdateModels();
        Refresh();
    }

    private async Task RefreshInstalledModelsAsync()
    {
        if (checkingInventory) return;
        checkingInventory = true;
        try
        {
            var available = await LocalEngineHost.InstalledModelsAsync();
            if (!loaded || installedModels.SequenceEqual(available)) return;
            installedModels = available;
            UpdateModels();
            RefreshView();
        }
        finally { checkingInventory = false; }
    }

    private void UpdateModels()
    {
        var choices = new List<PanelChoice>();
        foreach (var local in session.ManagedModels)
            choices.Add(new("managed:" + local.Id, "This computer", ModelName(local.DisplayName), "This computer",
                "Ready", ModelId: local.Id, Version: local.Version));
        foreach (var local in installedModels.Where(local => session.ManagedModels.All(ready => ready.Id != local.Id)))
            choices.Add(new("managed:" + local.Id, "This computer", ModelName(local.DisplayName), "This computer",
                "Installed", ModelId: local.Id));
        if (choices.Count == 0)
            choices.Add(new("managed", "This computer", "Local models", "This computer", "Needs setup"));

        AddCloud("openai", "OpenAI", OpenAiImageProvider.AccountModel(OpenAiImageProvider.ModelId),
            ConnectionSettings.IsReady, ConnectionSettings.AvailableOpenAiModels);
        AddCloud("google", "Google", GoogleImageProvider.AccountModel(GoogleImageProvider.ModelId),
            ConnectionSettings.GoogleIsReady, ConnectionSettings.AvailableGoogleModels);
        AddCloud("xai", "xAI", XaiImageProvider.AccountModel(XaiImageProvider.ModelId),
            ConnectionSettings.XaiIsReady, ConnectionSettings.AvailableXaiModels);
        AddCloud("bfl", "Black Forest Labs", BflImageProvider.AccountModel(BflImageProvider.ModelId),
            ConnectionSettings.BflIsReady, ConnectionSettings.AvailableBflModels.Where(model => BflImageProvider.IsCuratedModel(model.Id)));

        foreach (var connection in GatewayConnections.Available.Where(connection => connection.IsReady))
        {
            if (connection.ShouldRefreshInBackground)
                GatewayConnections.ScheduleBackgroundRefresh(connection);
            // fal.ai discovery lists recommended editors first; the remaining
            // matches stay reachable under their own searchable group.
            string more = connection.Type == GatewayConnectionType.Fal ? connection.Name + " · More models" : connection.Name;
            foreach (var capability in connection.Models)
            {
                bool recommended = connection.Type != GatewayConnectionType.Fal ||
                    FalImageProvider.RecommendedIds.Contains(capability.Id);
                choices.Add(new(connection.ProviderId + ":" + capability.Id, "Cloud", capability.DisplayName,
                    "Cloud · " + connection.Name, Subgroup: recommended ? connection.Name : more,
                    ModelId: capability.Id, Version: capability.Version));
            }
        }

        foreach (var server in ConnectionSettings.ServerCapabilities?.Models ?? [])
            choices.Add(new("server:" + server.Id, "Your server", ModelName(server.DisplayName),
                "Your server · " + ConnectionSettings.ServerOrigin?.Authority, ModelId: server.Id, Version: server.Version));

        var profile = session.SelectedModel;
        choices.Add(new("local", "Diagnostics", "Capture test", "This computer"));

        string providerKey = session.SelectedProvider;
        string currentKey = providerKey == "managed" && session.RequestedManagedModelId.Length > 0
            ? "managed:" + session.RequestedManagedModelId
            : profile is not null && providerKey != "local"
            ? providerKey + ":" + profile.Capabilities.Id : session.SelectedModelKey;
        var current = choices.Find(choice => choice.Key == currentKey)
            ?? new(currentKey, "", ModelName(profile?.Capabilities.DisplayName ?? currentKey), "Model", "Unavailable");
        if (session.ProjectPin is { } saved && (session.UsingProjectPin ||
            GatewayConnections.IsGateway(providerKey) && saved.ProviderId == providerKey) &&
            (profile is null || !choices.Any(choice => choice.Key == currentKey)) &&
            (providerKey != "managed" || current.Status != "Installed"))
        {
            string destination = saved.ProviderId switch
            {
                "local" => "This computer",
                "openai" => "Cloud · OpenAI",
                "google" => "Cloud · Google",
                "xai" => "Cloud · xAI",
                "bfl" => "Cloud · Black Forest Labs",
                "server" => "Your server",
                _ when GatewayConnections.IsGateway(saved.ProviderId) => "Cloud · " + (GatewayConnections.Find(saved.ProviderId)?.Name ?? "Connection unavailable"),
                _ => "Model"
            };
            string section = providerKey switch { "managed" => "This computer", "server" => "Your server", _ => "Cloud" };
            current = new("", section, PinnedModelName(saved), destination,
                "Unavailable", Subgroup: CloudProviderName(providerKey), ModelId: saved.ModelId, Version: saved.ModelVersion);
        }
        if (providerKey == "managed" && profile is null)
        {
            if (IsStartingLocalEngine) current = current with { Status = "Starting engine…" };
            else if (engineError is not null) current = current with { Status = "Couldn’t start" };
        }
        if (session.SelectedProvider == "local" && !session.CaptureTestSelected)
            current = current with { Key = "", Name = "Choose a model…", Destination = "" };
        model.Update(choices, current);
        if (stepsDefinition?.Id != (session.SelectedProvider == "managed" ? profile?.Capabilities.Id : null))
            RefreshSteps();

        void AddCloud(string key, string provider, ModelCapabilities fallback, bool ready,
            IEnumerable<ModelCapabilities> available)
        {
            var profiles = ready ? available.DefaultIfEmpty(fallback) : [fallback];
            foreach (var capability in profiles)
            {
                string name = ModelDisplayName(capability.Id, capability.DisplayName);
                choices.Add(new(key + ":" + capability.Id, "Cloud", name, "Cloud · " + provider,
                    ready ? "" : "Needs setup", provider, ModelId: capability.Id, Version: capability.Version));
            }
        }

        static string CloudProviderName(string key) => key switch
        {
            "openai" => "OpenAI", "google" => "Google", "xai" => "xAI", "bfl" => "Black Forest Labs", _ => GatewayConnections.Find(key)?.Name ?? ""
        };
    }

    private static string ModelName(string name) => name
        .Replace(" · this computer", "", StringComparison.OrdinalIgnoreCase)
        .Replace("OpenAI · ", "", StringComparison.Ordinal)
        .Replace("Google · ", "", StringComparison.Ordinal)
        .Replace("xAI · ", "", StringComparison.Ordinal)
        .Replace("BFL · ", "", StringComparison.Ordinal);

    private static string ModelDisplayName(string id, string displayName) => id switch
    {
        "gemini-2.5-flash-image" => "Gemini 2.5 Flash Image",
        "gemini-3-pro-image-preview" => "Gemini 3 Pro Image · Preview",
        "gemini-3-pro-image" => "Gemini 3 Pro Image",
        "nano-banana-pro-preview" => "Nano Banana Pro · Preview",
        "gemini-3.1-flash-image-preview" => "Gemini 3.1 Flash Image · Preview",
        "gemini-3.1-flash-image" => "Nano Banana 2 · Gemini 3.1 Flash Image",
        "gemini-3.1-flash-lite-image" => "Nano Banana 2 Lite · Gemini 3.1 Flash Lite Image",
        _ when id == OpenAiImageProvider.ModelId => $"GPT Image 2.5 Sunburst · {id[^10..]}",
        _ => ModelName(displayName)
    };

    private static string PinnedModelName(ProjectModelPin pin) => ModelDisplayName(pin.ModelId, pin.ProviderId switch
    {
        "local" => VisoLoom.Protocol.ManagedModels.Find(pin.ModelId)?.DisplayName ?? pin.ModelId,
        "openai" when OpenAiImageProvider.IsFamilyModel(pin.ModelId) => OpenAiImageProvider.AccountModel(pin.ModelId).DisplayName,
        "google" when GoogleImageProvider.IsImageModel(pin.ModelId) => GoogleImageProvider.AccountModel(pin.ModelId).DisplayName,
        "xai" when XaiImageProvider.IsImageModel(pin.ModelId) => XaiImageProvider.AccountModel(pin.ModelId).DisplayName,
        "bfl" when BflImageProvider.IsCuratedModel(pin.ModelId) => BflImageProvider.AccountModel(pin.ModelId).DisplayName,
        _ => GatewayConnections.Find(pin.ProviderId)?.Models.FirstOrDefault(model => model.Id == pin.ModelId)?.DisplayName ?? pin.ModelId
    });

    private void SessionChanged(object? sender, EventArgs e)
    {
        StartRequestedEngine();
        UpdateModels();
        Refresh();
    }

    // The sampling dial: the selected local profile's reviewed recipe is the
    // "model default", and the dial's other choices are that profile's own
    // bounds — a cloud model renders on its provider's fixed contract, so
    // the dial hides. The standing choice survives a redraw when it still
    // fits the profile; otherwise the recipe returns.
    private void RefreshSteps()
    {
        var definition = session.SelectedProvider == "managed" && session.SelectedModel?.Capabilities is { } local
            ? VisoLoom.Protocol.ManagedModels.Find(local.Id)
            : null;
        stepsDefinition = definition;
        sampling.Visible = definition is not null;
        if (definition is null) return;
        if (session.SamplingSteps is { } chosen && (chosen < definition.MinSteps || chosen > definition.MaxSteps))
            session.SamplingSteps = null;
        var choices = new List<PanelChoice> { new("default", "", $"Default · {definition.RecipeSteps}", "") };
        for (int value = definition.MinSteps; value <= definition.MaxSteps; value++)
        {
            string count = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            choices.Add(new(count, "", count, ""));
        }
        samplingSteps.Update(choices, session.SamplingSteps is { } steps ? choices[1 + steps - definition.MinSteps] : choices[0]);
    }

    // Draws the live render feedback: the bar fills from the local sampler's
    // own steps and moves for a cloud — a synchronous call reports no
    // percentage, so the seconds waited run beside the phase sentence. The
    // local model's current preview frame appears while its worker writes it.
    private void DrawRenderProgress()
    {
        var live = session.LiveProgress;
        bool busy = session.IsBusy;
        renderBar.Visible = busy;
        renderBar.Indeterminate = busy && live?.Step is null;
        if (busy && live?.Step is { } step && live.Steps is { } total && total > 0)
        {
            renderBar.Indeterminate = false;
            renderBar.Value = (int)Math.Clamp(step * 1000L / total, 0, 1000);
        }
        if (busy && session.RenderStarted is { } started && live?.EtaSeconds is null)
            status.Text = session.Status.TrimEnd('…') + " · " +
                Math.Max(0, (int)(DateTime.UtcNow - started).TotalSeconds) + " s…";
        DrawLivePreview(live?.PreviewPath);
        feedback.Visible = status.Visible || renderBar.Visible || reconnect.Visible || disclosure.Visible || failure.Visible;
    }

    private void DrawLivePreview(string? path)
    {
        try
        {
            if (path is null || !File.Exists(path) || new FileInfo(path).Length is 0 or > 16_777_216)
            {
                HideLivePreview();
                return;
            }
            using var stream = File.OpenRead(path);
            using var frame = new Bitmap(stream);
            // A proportional thumbnail: the live frame is a progress signal,
            // the completed result remains the record.
            double scale = Math.Min(1.0, Math.Min(320d / frame.Width, 180d / frame.Height));
            var thumbnail = new Bitmap(
                new Size((int)Math.Max(1, frame.Width * scale), (int)Math.Max(1, frame.Height * scale)),
                PixelFormat.Format32bppRgba);
            using (var surface = new Graphics(thumbnail))
                surface.DrawImage(frame, 0, 0, thumbnail.Width, thumbnail.Height);
            livePreview.Image?.Dispose();
            livePreview.Image = thumbnail;
            livePreview.Visible = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // The worker rewrites the file while sampling; a torn read keeps
            // the previous frame for one more tick instead of raising.
        }
    }

    private void HideLivePreview()
    {
        if (livePreview.Image is { } old)
        {
            livePreview.Image = null;
            old.Dispose();
        }
        livePreview.Visible = false;
    }
    private void Refresh()
    {
        status.Text = session.Status;
        failureDetails.Text = session.FailureDetails ?? "";
        failure.Visible = session.FailureDetails is not null;
        if (!failure.Visible) failure.Expanded = false;
        reconnect.Visible = session.CanReconnect;
        reconnect.Enabled = !session.IsBusy;
        bool captureTest = session.SelectedProvider == "local" && session.CaptureTestSelected;
        bool generating = !captureTest;
        samplingSteps.Enabled = !session.IsBusy;
        if (session.IsBusy)
        {
            model.Dismiss();
            preset.Dismiss();
        }
        disclosure.Text = session.SelectedProvider switch
        {
            "managed" => "",
            "server" => $"Sends the prepared image, prompt and framing to {ConnectionSettings.ServerOrigin?.Authority}.",
            "openai" => "Sends the source image and scene guidance to OpenAI.",
            "google" => "Sends the source image and scene guidance to Google.",
            "xai" => "Sends the source image and scene guidance to xAI.",
            "bfl" => "Sends the source image and scene guidance to Black Forest Labs.",
            "local" when captureTest => "Capture test returns the source image.",
            _ when GatewayConnections.Find(session.SelectedProvider) is { } gateway => $"Sends the source image and scene guidance to {gateway.Name} ({gateway.ApiBase.Authority}).",
            _ => ""
        };
        cancel.Text = session.ActiveProvider is { } active && CaptureCoordinator.IsCloud(active) ? "Stop waiting" : "Cancel";
        settings.Enabled = !session.IsBusy;
        cancel.Enabled = cancel.Visible = session.ActiveProvider is not null;
        bool previewCurrent = RhinoDoc.FromRuntimeSerialNumber(serial) is { } previewDoc && session.PreviewIsCurrent(previewDoc);
        reviewPrompt.Visible = previewCurrent && session.Intent is { EffectivePrompt.Length: > 0 };
        maps.Enabled = reviewPrompt.Enabled = !session.IsBusy;
        resolution.Enabled = sourceView.Enabled = showNamedView.Enabled = browseViews.Enabled = model.Enabled = !session.IsBusy;
        preset.Enabled = editPreset.Enabled = prompt.Enabled = generating && !session.IsBusy;
        representation.Visible = promptLabel.Visible = prompt.Visible = generating;
        if (!generating) preset.Dismiss();
        preset.Options.Enabled = generating && !session.IsBusy;
        UpdatePresetChoices();
        PanelInput? prepared = null;
        if (session.Capture is { } captured && session.PreviewPng is { } png)
        {
            var frame = session.PreviewPlan?.Native ?? captured.Manifest.Frame;
            prepared = new(captured.Manifest.SceneId, png, frame,
                $"{captured.ViewName}\n{captured.DisplayStyle}\n{session.PreviewModelName}\n{frame.Width:N0} × {frame.Height:N0} px · {captured.Manifest.CapturedAt.ToLocalTime():t}");
        }
        sceneContext.Text = session.SelectedProvider switch
        {
            "managed" => "Uses the Rhino capture and the composed prompt on this computer.",
            "server" => "Sends the prepared image, composed prompt, camera, framing and units to your server.",
            "openai" or "google" or "xai" or "bfl" => "Uses the Rhino capture, composed prompt, camera, framing, units, active clipping planes and material context. Names depend on your connection settings.",
            "local" when captureTest => "Returns the captured image.",
            _ when GatewayConnections.IsGateway(session.SelectedProvider) => "Uses the Rhino capture, composed prompt, camera, framing, units, active clipping planes and material context.",
            _ => "Choose a model to see what it uses."
        };
        rhinoMaterials.Visible = session.OffersRhinoMaterials;
        rhinoMaterials.Enabled = !session.IsBusy;
        bool materialGuidanceEnabled = rhinoMaterials.Visible && session.UseRhinoMaterials;
        materialGuidanceStatus.Visible = materialGuidanceEnabled;
        materialGuidanceStatus.Text = materialGuidanceEnabled && previewCurrent && session.MaterialGuidanceStatus is { } materialStatus
            ? materialStatus
            : "Preview a view showing assigned Rhino materials to add finish notes.";
        guidanceSummary.Text = session.SelectedProvider switch
        {
            "managed" => materialGuidanceEnabled ? "Rhino materials" : "Image and prompt",
            "server" => "Image, prompt and framing",
            _ when CaptureCoordinator.IsCloud(session.SelectedProvider) => "Image, prompt and Rhino context",
            _ => ""
        };
        images.Update(prepared, session.RecentRenders, session.ProjectRenders);
        if (!images.Visible && !setup.Visible)
        {
            setupSection.Visible = setup.Visible = true;
            toggleSetup.Text = "Hide setup";
        }
        toggleSetup.Visible = images.Visible;
        RefreshView();
    }

    private void RefreshAppearance()
    {
        bool dark = RenderControlStyle.IsDark;
        if (darkAppearance == dark) return;
        darkAppearance = dark;
        symbol.Image = dark ? darkSymbol : lightSymbol;
        BackgroundColor = scroll.BackgroundColor = scroll.Content.BackgroundColor = RenderControlStyle.Surface(dark);
        header.BackgroundColor = RenderControlStyle.Header(dark);
        footer.BackgroundColor = RenderControlStyle.Surface(dark);
        prompt.BackgroundColor = RenderControlStyle.Field(dark);
        prompt.TextColor = RenderControlStyle.Text(dark);
        var secondary = RenderControlStyle.Secondary(dark);
        optionalPrompt.TextColor = guidanceSummary.TextColor = secondary;
        viewLabel.TextColor = dimensions.TextColor = sizeDetails.TextColor = disclosure.TextColor = failureDetails.TextColor = secondary;
        headerRule.BackgroundColor = guidanceRule.BackgroundColor = setupRule.BackgroundColor =
            footerRule.BackgroundColor = RenderControlStyle.Divider(dark);
        resolution.RefreshAppearance();
        sourceView.RefreshAppearance();
        samplingSteps.RefreshAppearance();
        model.RefreshAppearance();
        preset.RefreshAppearance();
        images.RefreshAppearance(dark);
    }

    private void RefreshView()
    {
        try { RefreshViewState(); }
        finally
        {
            foreach (var action in setupActions) action.Refresh();
        }
    }

    private void RefreshViewState()
    {
        var document = RhinoDoc.FromRuntimeSerialNumber(serial);
        session.UpdateFrameOverlay();
        RefreshAppearance();
        bool custom = resolution.SelectedIndex == 3;
        bool linked = lockRatio.Checked != false;
        customSizeRow.Visible = custom;
        width.Enabled = height.Enabled = custom && !session.IsBusy;
        // Native text fields must own their text while editing. Polling and
        // linked-aspect updates previously replaced every partially typed value.
        if (custom && (width.HasFocus || height.HasFocus)) return;
        if (document is null)
        {
            viewLabel.Text = "No model viewport";
            DisablePreview("Open a model viewport to preview it.");
            return;
        }
        UpdateViews(document);
        showNamedView.Visible = session.NamedView.Name is not null;
        try
        {
            var view = session.SourceView(document);
            var viewport = view.ActiveViewport;
            string projection = viewport.IsParallelProjection ? "Parallel"
                : viewport.IsTwoPointPerspectiveProjection ? "Two-point perspective" : "Perspective";
            viewLabel.Text = (viewport.Name == projection ? projection : viewport.Name + " · " + projection) + " · " + viewport.DisplayMode.LocalName;
            var pixels = new PixelSize(viewport.Size.Width, viewport.Size.Height);
            var multiplier = resolution.SelectedIndex switch
            {
                1 => 2,
                2 => 4,
                _ => 1
            };
            if (!session.IsBusy)
            {
                session.Multiplier = multiplier;
            }
            var size = custom
                ? linked ? ReadCustomSize(pixels) : ReadFreeSize()
                : ResolutionPlanner.ScaleViewport(pixels, multiplier);
            if (!session.IsBusy)
            {
                SetCustomSize(size);
                session.CustomSize = custom ? size : null;
                session.Multiplier = multiplier;
            }
            bool framed = custom && !linked && !ResolutionPlanner.KeepsLinkedAspect(pixels, size);
            string sizeText = $"{size.Width:N0} × {size.Height:N0} px" + (framed ? $" · {RatioLabel(size)}" : "");
            string processing = "";
            string sizeHelp = framed
                ? "Saved image size. The centered frame in the view is captured at one uniform scale; the excluded edges stay out of your image."
                : "Saved image size. The complete view is kept at one uniform scale; small borders can result from whole-pixel rounding.";
            if (session.SelectedProvider == "local" && !session.CaptureTestSelected)
            {
                dimensions.Text = sizeText;
                sizeDetails.Visible = false;
                DisablePreview("Choose a model to prepare a preview.");
                return;
            }
            if (session.SelectedModel is not { } selectedModel)
            {
                dimensions.Text = sizeText;
                sizeDetails.Visible = false;
                bool installedVersionChanged = session.SelectedProvider == "managed" && session.UsingProjectPin &&
                    session.ManagedModels.Any(ready => ready.Id == session.RequestedManagedModelId);
                DisablePreview(installedVersionChanged
                    ? "The installed model version changed. Choose it in Model to continue."
                    : session.ModelUnavailableMessage);
                if (NeedsLocalEngine())
                {
                    primary.Text = IsStartingLocalEngine ? "Starting engine…" : engineError is null ? "Preview view" : "Retry preview";
                    status.Text = session.FailureDetails is not null ? session.Status :
                        IsStartingLocalEngine ? "Checking the installed models…" : engineError ?? "";
                    status.Visible = status.Text.Length != 0;
                    primary.ToolTip = "Prepare the Rhino view. The local engine starts if needed.";
                    blockedPrimary = null;
                    primary.Enabled = !IsStartingLocalEngine;
                    UpdatePrimaryAppearance();
                }
                return;
            }
            if (!selectedModel.Capabilities.IsDevelopmentPassthrough)
            {
                var plan = selectedModel.Plan(ResolutionPlanner.CaptureSize(pixels, size), size);
                sizeHelp += $" Model canvas: {plan.Native.Width:N0} × {plan.Native.Height:N0} pixels.";
                if (session.SelectedProvider == "managed")
                    sizeHelp += " Local generation takes minutes for a large canvas; the status line follows each step while it works.";
                if (framed)
                {
                    var frame = SafeFrame.LargestCentered(pixels, size);
                    sizeHelp += $" Frame: the centered {frame.Width:N0} × {frame.Height:N0} px rectangle inside the view.";
                }
                if (plan.HasPadding)
                {
                    sizeHelp += " The surrounding padding is removed for export.";
                }
                if (plan.RequiresResampling)
                {
                    processing = $"Generated at {plan.ContentRectangle.Width:N0} × {plan.ContentRectangle.Height:N0} px · resized to output";
                    sizeHelp += $" The model paints {plan.ContentRectangle.Width:N0} × {plan.ContentRectangle.Height:N0} content pixels before export scaling.";
                }
                if (session.SelectedProvider == "managed" || plan.Native.Pixels > 2560L * 1440)
                    sizeHelp += " This model's resolution support is experimental.";
                if (session.SelectedProvider == "openai" && plan.Native.Pixels > 2560L * 1440)
                    processing = processing.Length > 0 ? processing + "\nExperimental image size" : "Experimental image size";
            }
            dimensions.Text = sizeText;
            sizeDetails.Text = processing;
            sizeDetails.Visible = processing.Length > 0;
            if (dimensions.ToolTip != sizeHelp) dimensions.ToolTip = sizeHelp;
            if (images.InputFailed) session.InvalidatePreview();
            bool current = !session.IsBusy && session.PreviewIsCurrent(document);
            bool hasInput = session.PreviewPng is not null;
            bool reviewInput = current && !images.IsShowingInput;
            disclosure.Visible = current && !reviewInput && disclosure.Text.Length != 0;
            primary.Text = session.IsBusy ? "Working…" : current
                ? reviewInput ? "Review source" : session.SelectedProvider == "local" ? "Test capture" : "Render view"
                : hasInput ? "Update preview" : "Preview view";
            primary.Enabled = !session.IsBusy && (!current || reviewInput || !session.IsConnecting && session.IsConfigured);
            blockedPrimary = null;
            renderReady = current && !reviewInput;
            UpdatePrimaryAppearance();
            images.SetPrimaryReviewsInput(reviewInput);
            primary.ToolTip = current ? reviewInput ? "Return to the reviewed source image." : "Send the reviewed source image to the selected model."
                : "Capture the selected Rhino view locally for review.";
            refreshPreview.Visible = hasInput;
            refreshPreview.Enabled = !session.IsBusy;
            status.Text = session.Status;
            if (!session.IsBusy && session.StatusIsGuidance)
            {
                status.Text = hasInput && !current ? "The view or settings changed. Update the preview." :
                    "";
                if (!session.IsConfigured)
                    status.Text = session.SelectedProvider == "local" ? "Start the local service to test capture." :
                        "Connect this model in Settings to render.";
            }
            status.Visible = status.Text.Length != 0;
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            sizeDetails.Visible = false;
            dimensions.Text = ex is OverflowException ? "Choose a smaller image size." : ex.Message;
            DisablePreview("Enter a supported size to preview the view.");
        }
        catch (InvalidOperationException ex)
        {
            viewLabel.Text = ex.Message;
            dimensions.Text = "";
            DisablePreview("Choose or show a supported view, then preview again.");
        }
        DrawRenderProgress();
    }

    private void DisablePreview(string message)
    {
        session.InvalidatePreview();
        blockedPrimary = message;
        primary.Enabled = true;
        refreshPreview.Enabled = false;
        renderReady = false;
        UpdatePrimaryAppearance();
        images.SetPrimaryReviewsInput(false);
        disclosure.Visible = false;
        primary.Text = session.PreviewPng is null ? "Preview view" : "Update preview";
        status.Text = session.FailureDetails is not null ? session.Status : message;
        status.Visible = feedback.Visible = true;
    }

    private void RevealImage()
    {
        Application.Instance.AsyncInvoke(() =>
        {
            if (!loaded || !images.Visible) return;
            int top = (int)Math.Round(scroll.Content.PointFromScreen(images.PointToScreen(PointF.Empty)).Y);
            var viewport = scroll.VisibleRect;
            if (top >= viewport.Top && top + Math.Min(images.Height, 120) <= viewport.Bottom)
                return;
            int maximum = Math.Max(0, scroll.ScrollSize.Height - viewport.Height);
            scroll.ScrollPosition = new Point(0, Math.Clamp(top - 6, 0, maximum));
        });
    }

    private void UpdatePrimaryAppearance()
    {
        bool dark = RenderControlStyle.IsDark;
        var accent = RenderControlStyle.Focus(dark);
        bool interactive = primary.Enabled;
        bool hover = interactive && primaryHovered;
        bool focused = interactive && primaryFocused;
        primary.Cursor = interactive ? Cursors.Pointer : Cursors.Default;
        bool filled = interactive && renderReady;
        var rest = RenderControlStyle.Field(dark);
        var fill = filled ? Color.FromRgb(primaryPressed ? 0x204E83 : hover ? 0x3775BC : 0x2B65A6)
            : hover ? Color.Blend(rest, accent, 0.10f) : rest;
        primary.BackgroundColor = fill;
        primary.TextColor = filled ? Colors.White :
            interactive ? RenderControlStyle.Text(dark) : RenderControlStyle.Secondary(dark);
        actionSurface.BackgroundColor = filled && !focused ? fill :
            interactive && (focused || hover || primaryPressed) ? accent : RenderControlStyle.Divider(dark);
    }

    private bool NeedsLocalEngine() => session.SelectedProvider == "managed" && session.SelectedModel is null &&
        session.ManagedModels.All(ready => ready.Id != session.RequestedManagedModelId) &&
        !session.IsBusy;

    private bool IsStartingLocalEngine => startingEngine || session.IsConnecting;

    private void RequestLocalStartup()
    {
        if (!connectAutomatically || !loaded || !NeedsLocalEngine()) return;
        localStartupRequested = true;
        StartRequestedEngine();
    }

    private void StartRequestedEngine()
    {
        if (!localStartupRequested || !loaded || IsStartingLocalEngine || session.IsBusy) return;
        localStartupRequested = false;
        if (NeedsLocalEngine()) _ = StartLocalEngineAsync(previewAfter: false);
    }

    private async Task StartLocalEngineAsync(bool previewAfter)
    {
        if (RhinoDoc.FromRuntimeSerialNumber(serial) is not { } document) return;
        string requested = session.RequestedManagedModelId;
        startingEngine = true;
        engineError = null;
        PanelTrace.Write($"engine: start check requested={requested}");
        UpdateModels();
        RefreshView();
        try
        {
            await session.CheckLocalEngineAsync();
            PanelTrace.Write($"engine: check done model={session.SelectedModel?.Capabilities.Id ?? "none"}");
            if (loaded && session.SelectedProvider == "managed" && session.SelectedModel is not null)
                session.RememberModel(document);
            if (!ShowingLocalModel()) return;
            if (NeedsLocalEngine())
                throw new InvalidOperationException("This model did not pass the engine check. Check its files in Settings or choose another model.");
            if (previewAfter && session.SelectedModel is not null && session.RequestedManagedModelId == requested)
            {
                ApplyCustomSize();
                RefreshView();
                session.Preview(document);
                PanelTrace.Write($"engine: previewed after start previewPng={session.PreviewPng?.LongLength ?? -1}");
            }
        }
        catch (Exception ex) when (ex is ProviderException or InvalidOperationException)
        { if (ShowingLocalModel()) engineError = ex.Message; PanelTrace.Write($"engine: refused {ex.GetType().Name}: {ex.Message}"); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        { if (ShowingLocalModel()) engineError = "The engine could not start. Check Local models in Settings."; PanelTrace.Write($"engine: failed {ex.GetType().Name}: {ex.Message}"); }
        finally
        {
            startingEngine = false;
            localStartupRequested = false;
            if (loaded) { UpdateModels(); RefreshView(); }
        }

        bool ShowingLocalModel() => loaded && session.SelectedProvider == "managed";
    }

    private void SetCustomSize(PixelSize size)
    {
        updatingControls = true;
        try
        {
            string w = size.Width.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string h = size.Height.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (width.Text != w) width.Text = w;
            if (height.Text != h) height.Text = h;
        }
        finally { updatingControls = false; }
    }

    private PixelSize ReadCustomSize(PixelSize viewport)
    {
        string text = customHeightEdited ? height.Text : width.Text;
        if (!int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int value) || value is < 1 or > 16384)
            throw new ArgumentException("Enter a whole number from 1 to 16,384 pixels.");
        return customHeightEdited ? ResolutionPlanner.OutputHeight(viewport, value) : ResolutionPlanner.OutputWidth(viewport, value);
    }

    // Unlocked dimensions are typed freely; the pair's ratio drives the frame.
    private PixelSize ReadFreeSize()
    {
        if (!TryReadDimension(width.Text, out int freeWidth) || !TryReadDimension(height.Text, out int freeHeight))
            throw new ArgumentException("Enter a whole number from 1 to 16,384 pixels for width and height.");
        var size = new PixelSize(freeWidth, freeHeight);
        ResolutionPlanner.ValidateSize(size, ResolutionPlanner.ExportPixelLimit);
        return size;
    }

    private void UpdateLockTooltips(bool linked)
    {
        width.ToolTip = linked
            ? "Width in pixels. Height follows the view's proportions. Press Enter or leave the field to apply."
            : "Width in pixels, typed freely. The pair's ratio frames a centered safe frame in the view. Press Enter or leave the field to apply.";
        height.ToolTip = linked
            ? "Height in pixels. Width follows the view's proportions. Press Enter or leave the field to apply."
            : "Height in pixels, typed freely. The width stays exactly as typed. Press Enter or leave the field to apply.";
    }

    private static bool TryReadDimension(string text, out int value) =>
        int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value) && value is >= 1 and <= 16384;

    // A plain reduced ratio, e.g. "4:3" or "23:9".
    internal static string RatioLabel(PixelSize size)
    {
        int a = size.Width, b = size.Height;
        while (b != 0)
            (a, b) = (b, a % b);
        return $"{size.Width / a}:{size.Height / a}";
    }

    private void ApplyCustomSize()
    {
        if (resolution.SelectedIndex != 3 || session.IsBusy || RhinoDoc.FromRuntimeSerialNumber(serial) is not { } document) return;
        try
        {
            if (lockRatio.Checked == false)
            {
                // Unlocked: both dimensions are the typed truth, no rounding.
                session.CustomSize = ReadFreeSize();
                return;
            }
            var size = ReadCustomSize(SceneBuilder.ViewportSize(session.SourceView(document)));
            SetCustomSize(size);
            session.CustomSize = size;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            dimensions.Text = ex.Message;
            DisablePreview("Enter a supported size to preview the view.");
        }
    }

    private void UpdateViews(RhinoDoc document)
    {
        var views = SceneBuilder.ModelViews(document);
        var choices = new List<PanelChoice> { new("active", "", "Current view", "") };
        foreach (var named in document.NamedViews)
            choices.Add(new("named:" + named.Name, "", "Named view · " + named.Name, ""));
        foreach (var view in views)
        {
            string name = view.MainViewport.Name;
            if (views.Count(v => v.MainViewport.Name == name) > 1)
                name += $" · view {Array.IndexOf(views, view) + 1}";
            choices.Add(new(view.MainViewport.Id.ToString("D"), "", name, ""));
        }
        string selected = session.NamedView.Name is { } namedName ? "named:" + namedName : session.SourceViewportId?.ToString("D") ?? "active";
        var current = choices.Find(choice => choice.Key == selected);
        if (current is null)
        {
            current = new(selected, "", "Unavailable view · choose another", "");
            choices.Add(current);
        }
        sourceView.Update(choices, current);
    }


}
