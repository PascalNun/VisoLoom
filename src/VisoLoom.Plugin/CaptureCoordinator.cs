using System.Text.Json;
using Rhino;
using VisoLoom.Core;
using VisoLoom.Protocol;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal sealed record CompletedRender(CapturedScene Capture, ProviderResult Output, ImageSaveReport Saving)
{
    public long Bytes => Capture.Png.LongLength + Output.PngBytes.LongLength + (Capture.SavedMaps?.LongLength ?? 0);
}

internal sealed class CaptureCoordinator
{
    public const string ProjectModelKey = "project-model";
    private static readonly Dictionary<uint, CaptureCoordinator> Sessions = [];
    private static readonly RenderModelProfile CaptureTestModel = new("local", ReferenceCapabilities.Create().Models.Single());
    private static readonly RenderModelProfile OpenAiDefault = new("openai", OpenAiImageProvider.Model, OpenAiImageProvider.MaximumInputBytes);
    private static readonly RenderModelProfile GoogleDefault = new("google", GoogleImageProvider.AccountModel(GoogleImageProvider.ModelId), GoogleImageProvider.MaximumInputBytes);
    private static readonly RenderModelProfile XaiDefault = new("xai", XaiImageProvider.AccountModel(XaiImageProvider.ModelId), XaiImageProvider.MaximumInputBytes);
    private static readonly RenderModelProfile BflDefault = new("bfl", BflImageProvider.AccountModel(BflImageProvider.ModelId));
    private static bool jobInFlight;
    // The cloud providers share one prompt, consent and provenance flow; xAI
    // and BFL are wired exactly like OpenAI and Google (ADR 0026/0027).
    internal static bool IsCloud(string providerId) => providerId is "openai" or "google" or "xai" or "bfl" || GatewayConnections.IsGateway(providerId);
    private static string CloudName(string providerId) => providerId switch { "openai" => "OpenAI", "google" => "Google", "xai" => "xAI", "bfl" => "BFL", _ => GatewayConnections.Find(providerId)?.Name ?? "Cloud connection" };
    internal static string CancellationMessage(bool submissionStarted, bool cancellationRequested, string providerId)
    {
        if (!submissionStarted) return "Stopped before submission.";
        string status = cancellationRequested ? "Stop requested after submission." : "The provider stopped waiting after submission.";
        return IsCloud(providerId)
            ? status + " " + CloudName(providerId) + " may still finish and charge this request. Check the job state before trying again."
            : status + " Check the server's job state before trying again.";
    }
    // The status line follows the local worker's own phases, so a full-canvas
    // edit on a small computer shows its real pace instead of one silent string.
    private static string LocalStatusLabel(string providerId, ProviderProgress progress)
    {
        if (providerId == "local")
            return "Returning the unchanged reference…";
        if (providerId == "server")
        {
            if (progress.Step is { } step && progress.Steps is { } total && step > 0 && step <= total)
                return $"Rendering on your server · step {step} of {total}…";
            return "Rendering on your server…";
        }
        switch (progress.Phase)
        {
            case "checkingLocalFiles":
            case "checkingPrompt":
            case "decodingReference":
                return "Preparing the local edit…";
            case "loadingModel":
                return "Loading the local model…";
            case "validatingOutput":
                return "Checking the generated image…";
            case "generating" when progress.Step is { } step && progress.Steps is { } steps:
                return $"Generating with the selected local model · step {step} of {steps}" +
                    (progress.EtaSeconds is { } eta ? $" · {WaitLabel(eta)} left" : "") + "…";
            default:
                return "Generating with the selected local model…";
        }
    }
    private static string WaitLabel(double seconds)
    {
        if (seconds >= 90)
            return $"about {Math.Max(2, (int)Math.Round(seconds / 60.0))} minutes";
        if (seconds >= 45)
            return "about a minute";
        if (seconds >= 15)
            return $"about {Math.Max(15, (int)Math.Round(seconds / 15.0) * 15)} seconds";
        return "moments";
    }
    private static bool IsCloudConnected(string providerId) => providerId switch
    {
        "openai" => ConnectionSettings.IsReady,
        "google" => ConnectionSettings.GoogleIsReady,
        "xai" => ConnectionSettings.XaiIsReady,
        "bfl" => ConnectionSettings.BflIsReady,
        _ => GatewayConnections.Find(providerId)?.IsReady == true
    };
    // The guidance status every cloud provider shares, named for its own connection check.
    private static string CloudStatus(string providerId) => IsCloudConnected(providerId)
        ? CloudName(providerId) + " is connected. Preview the view to continue."
        : "Connect " + CloudName(providerId) + " in Settings to render.";
    private readonly uint documentSerial;
    private readonly string sessionId = Guid.NewGuid().ToString("N");
    private string token = "";
    private CancellationTokenSource? cancellation;
    private bool closed;
    private FrameOverlay? overlay;
    private bool automaticConnection;
    private LocalDevelopmentCredentials? hostedConnection;
    private DateTime nextConnectionAttempt;
    private ResolutionPlan? savedPlan;
    private PreparedCapture? preview;
    private RenderDestination? outputDestination;
    private bool previewing;
    private readonly List<CompletedRender> recentRenders = [];
    private readonly Dictionary<Guid, string> promotedTemporaries = [];
    public bool CanReconnect { get; private set; }
    public Uri Endpoint { get; private set; } = new("http://127.0.0.1:5179/");
    public bool IsConnecting { get; private set; }
    public ModelCapabilities? LocalModel { get; private set; }
    // Every local model the connected engine validated; the menu lists each.
    public IReadOnlyList<ModelCapabilities> ManagedModels { get; private set; } = [];
    private string selectedModelKey = "local";
    public ProjectModelPin? ProjectPin { get; private set; }
    public IReadOnlyList<ProjectRenderRow> ProjectRenders { get; private set; } = [];
    private string selectedOpenAiModelId = "";
    private string selectedGoogleModelId = "";
    private string selectedXaiModelId = "";
    private string selectedBflModelId = "";
    private string selectedManagedModelId = "";
    private string selectedServerModelId = "";
    private string selectedGatewayModelId = "";
    public bool UsingProjectPin => SelectedModelKey == ProjectModelKey;
    public bool CaptureTestSelected { get; private set; }
    public string SelectedProvider => !UsingProjectPin ? SelectedModelKey : ProjectPin?.ProviderId switch
    {
        "local" => "managed",
        "openai" => "openai",
        "google" => "google",
        "xai" => "xai",
        "bfl" => "bfl",
        "server" => "server",
        { } id when GatewayConnections.IsGateway(id) => id,
        _ => ""
    };
    public string SelectedModelKey
    {
        get => selectedModelKey;
        set
        {
            if (selectedModelKey == value || IsBusy || closed ||
                (value is not ("local" or "openai" or "google" or "xai" or "bfl" or "managed" or "server") && !GatewayConnections.IsGateway(value)))
                return;
            selectedModelKey = value;
            InvalidatePreview();
            if (SelectedModel is null)
                SetStatus(ModelUnavailableMessage);
            else if (IsCloud(SelectedProvider))
                SetStatus(CloudStatus(SelectedProvider), isGuidance: true);
            else if (SelectedProvider == "server")
                SetStatus("Preview the view to render on your server.", isGuidance: true);
            else if (SelectedProvider == "managed")
                SetStatus("Preview the view to render on this computer.", isGuidance: true);
            else
                SetStatus(token.Length != 0 ? "Capture test connected." : "Set up the capture test connection in Settings.", isGuidance: true);
        }
    }
    // The in-session OpenAI account model. Empty keeps the compiled tested
    // profile; an explicit Model-menu choice names one image model the account
    // listed. A project pin supplies its own id while it is selected.
    public string SelectedOpenAiModelId
    {
        get => selectedOpenAiModelId;
        set
        {
            if (closed || IsBusy)
                return;
            if (value == OpenAiImageProvider.ModelId)
                value = "";
            if (value.Length > 127 || value.Any(char.IsControl) ||
                value.Length != 0 && !OpenAiImageProvider.IsFamilyModel(value))
                return;
            // The compiled row is the provider's default id: choosing it while
            // another provider is selected still switches the provider — an
            // unchanged stored id means "already there" only when already
            // selected here.
            if (value == selectedOpenAiModelId && selectedModelKey == "openai" && !UsingProjectPin)
                return;
            selectedOpenAiModelId = value;
            InvalidatePreview();
            bool wasOpenAi = selectedModelKey == "openai" && !UsingProjectPin;
            SelectedModelKey = "openai";
            if (wasOpenAi)
                SetStatus(ConnectionSettings.IsReady ? "OpenAI is connected. Preview the view to continue." : "Connect OpenAI in Settings to render.", isGuidance: true);
        }
    }

    // The in-session Google account model: empty keeps the compiled tested
    // profile; an explicit Model-menu choice names one image model the account
    // listed. A project pin supplies its own id while it is selected.
    public string SelectedGoogleModelId
    {
        get => selectedGoogleModelId;
        set
        {
            if (closed || IsBusy)
                return;
            if (value == GoogleImageProvider.ModelId)
                value = "";
            if (value.Length > 127 || value.Any(char.IsControl) ||
                value.Length != 0 && !GoogleImageProvider.IsImageModel(value))
                return;
            // Same as the OpenAI selection: the compiled row switches here even
            // though it stores as the empty default id.
            if (value == selectedGoogleModelId && selectedModelKey == "google" && !UsingProjectPin)
                return;
            selectedGoogleModelId = value;
            InvalidatePreview();
            bool wasGoogle = selectedModelKey == "google" && !UsingProjectPin;
            SelectedModelKey = "google";
            if (wasGoogle)
                SetStatus(CloudStatus("google"), isGuidance: true);
        }
    }

    // The in-session xAI account model: empty keeps the compiled tested
    // profile; an explicit Model-menu choice names one image model the account
    // listed. A project pin supplies its own id while it is selected.
    public string SelectedXaiModelId
    {
        get => selectedXaiModelId;
        set
        {
            if (closed || IsBusy)
                return;
            if (value == XaiImageProvider.ModelId)
                value = "";
            if (value.Length > 127 || value.Any(char.IsControl) ||
                value.Length != 0 && !XaiImageProvider.IsImageModel(value))
                return;
            // Same as the OpenAI selection: the compiled row switches here even
            // though it stores as the empty default id.
            if (value == selectedXaiModelId && selectedModelKey == "xai" && !UsingProjectPin)
                return;
            selectedXaiModelId = value;
            InvalidatePreview();
            bool wasXai = selectedModelKey == "xai" && !UsingProjectPin;
            SelectedModelKey = "xai";
            if (wasXai)
                SetStatus(CloudStatus("xai"), isGuidance: true);
        }
    }

    // The in-session BFL model: BFL has no account list, so the documented
    // klein profile is the selectable set; empty keeps the default row.
    // A project pin supplies its own id while it is selected.
    public string SelectedBflModelId
    {
        get => selectedBflModelId;
        set
        {
            if (closed || IsBusy)
                return;
            if (value == BflImageProvider.ModelId)
                value = "";
            // Same as the OpenAI selection: the default row switches the model
            // even though it stores as the empty default id — an unchanged
            // stored id means "already there" only when already selected here.
            if (value == selectedBflModelId && selectedModelKey == "bfl" && !UsingProjectPin)
                return;
            selectedBflModelId = value;
            InvalidatePreview();
            bool wasBfl = selectedModelKey == "bfl" && !UsingProjectPin;
            SelectedModelKey = "bfl";
            if (wasBfl)
                SetStatus(CloudStatus("bfl"), isGuidance: true);
        }
    }

    // The in-session local model: empty keeps the engine's first listed row;
    // an explicit Model-menu choice names one installed model the engine
    // validated. A project pin supplies its own id while it is selected.
    public string SelectedManagedModelId
    {
        get => selectedManagedModelId;
        set
        {
            if (closed || IsBusy)
                return;
            if (value.Length != 0 && VisoLoom.Protocol.ManagedModels.Find(value) is null)
                return;
            // The first listed row switches the provider even though it stores
            // as the empty default id, exactly like the compiled cloud rows.
            if (value == selectedManagedModelId && selectedModelKey == "managed" && !UsingProjectPin)
                return;
            selectedManagedModelId = value;
            LocalModel = SelectedManagedModel(value);
            InvalidatePreview();
            bool wasManaged = selectedModelKey == "managed" && !UsingProjectPin;
            SelectedModelKey = "managed";
            if (wasManaged)
                SetStatus("Preview the view to render on this computer.", isGuidance: true);
        }
    }

    public string RequestedManagedModelId => UsingProjectPin ? ProjectPin?.ModelId ?? "" : selectedManagedModelId;

    private ModelCapabilities? SelectedManagedModel(string id) => id.Length == 0
        ? ManagedModels.FirstOrDefault()
        : ManagedModels.FirstOrDefault(model => model.Id == id);

    public RenderModelProfile? SelectedModel
    {
        get
        {
            var local = UsingProjectPin && SelectedProvider == "managed"
                ? ManagedModels.FirstOrDefault(model => model.Id == ProjectPin?.ModelId)
                : LocalModel;
            RenderModelProfile? model = SelectedProvider switch
            {
                "local" when !UsingProjectPin => CaptureTestModel,
                "openai" => OpenAiSelection(),
                "google" => GoogleSelection(),
                "xai" => XaiSelection(),
                "bfl" => BflSelection(),
                "server" => ServerSelection(),
                "managed" when local is not null &&
                    VisoLoom.Protocol.ManagedModels.Find(local.Id) is { } definition => new("managed", local, definition.MaximumImageBytes),
                _ => GatewaySelection(SelectedProvider)
            };
            if (!UsingProjectPin || ProjectPin is not { } saved)
                return model;
            if (model?.Identity != saved ||
                CompatibilityCatalogueStore.Current?.Find(saved.ProviderId, saved.ModelId) is { Retired: true })
                return null;
            var available = saved.ProviderId switch
            {
                "openai" => ConnectionSettings.AvailableOpenAiModels,
                "google" => ConnectionSettings.AvailableGoogleModels,
                "xai" => ConnectionSettings.AvailableXaiModels,
                "bfl" => ConnectionSettings.AvailableBflModels,
                _ => GatewayConnections.Find(saved.ProviderId)?.Models ?? []
            };
            return IsCloudConnected(saved.ProviderId) && available.Count > 0 &&
                available.All(capability => capability.Id != saved.ModelId) ? null : model;
        }
    }

    // Any account image model resolves to its profile: the compiled tested
    // profile for the reviewed snapshot, the family baseline for later ones.
    private RenderModelProfile? OpenAiSelection()
    {
        string id = UsingProjectPin ? ProjectPin?.ModelId ?? "" : selectedOpenAiModelId;
        return id.Length == 0
            ? OpenAiDefault
            : OpenAiImageProvider.IsFamilyModel(id)
                ? new("openai", OpenAiImageProvider.AccountModel(id), OpenAiImageProvider.MaximumInputBytes)
                : null;
    }

    private RenderModelProfile? GoogleSelection()
    {
        string id = UsingProjectPin ? ProjectPin?.ModelId ?? "" : selectedGoogleModelId;
        return id.Length == 0
            ? GoogleDefault
            : GoogleImageProvider.IsImageModel(id)
                ? new("google", GoogleImageProvider.AccountModel(id), GoogleImageProvider.MaximumInputBytes)
                : null;
    }

    private RenderModelProfile? XaiSelection()
    {
        string id = UsingProjectPin ? ProjectPin?.ModelId ?? "" : selectedXaiModelId;
        return id.Length == 0
            ? XaiDefault
            : XaiImageProvider.IsImageModel(id)
                ? new("xai", XaiImageProvider.AccountModel(id), XaiImageProvider.MaximumInputBytes)
                : null;
    }

    private RenderModelProfile? BflSelection()
    {
        string id = UsingProjectPin ? ProjectPin?.ModelId ?? "" : selectedBflModelId;
        return id.Length == 0
            ? BflDefault
            : BflImageProvider.IsCuratedModel(id)
                ? new("bfl", BflImageProvider.AccountModel(id))
                : null;
    }
    private RenderModelProfile? ServerSelection()
    {
        if (ConnectionSettings.ServerOrigin is not { } origin || ConnectionSettings.ServerCapabilities is not { } capabilities)
            return null;
        var id = UsingProjectPin ? ProjectPin?.ModelId : selectedServerModelId;
        var model = capabilities.Models.FirstOrDefault(model => model.Id == id);
        if (model is null) return null;
        long limit = Math.Min(capabilities.MaximumImageBytes,
            VisoLoom.Protocol.ManagedModels.Find(model.Id)?.MaximumImageBytes ?? capabilities.MaximumImageBytes);
        return new("server", model, limit, origin, capabilities.MaximumDecodedPixels);
    }

    private RenderModelProfile? GatewaySelection(string providerId)
    {
        var connection = GatewayConnections.Find(providerId);
        if (connection?.IsReady != true) return null;
        string? id = UsingProjectPin ? ProjectPin?.ModelId : selectedGatewayModelId;
        var model = connection.Models.FirstOrDefault(model => model.Id == id);
        return model is null ? null : new(providerId, model, connection.MaximumInputBytes, MaximumInputPixels: connection.MaximumInputPixels);
    }

    public string ModelUnavailableMessage => UsingProjectPin
        ? ProjectPin is { } pin && CompatibilityCatalogueStore.Current?.Find(pin.ProviderId, pin.ModelId) is { Retired: true }
            ? "This project's saved model is retired. Choose another model in the Model menu."
            : "This project's saved model is unavailable. Reconnect it in Settings or choose another model."
        : SelectedProvider == "server" ? "Choose an available model or check Your server in Settings."
        : GatewayConnections.IsGateway(SelectedProvider) ? "Choose a model or reconnect the cloud connection in Settings."
        : "No local model is connected. Check the connection in Settings.";
    // The representation default is a per-user preference: the last chosen
    // preset id persists in Rhino settings, restored when it still exists.
    public RepresentationPreset SelectedPreset { get; set; } = PromptPresets.DefaultChoice();
    public string UserPrompt { get; set; } = "";
    public bool UseRhinoMaterials { get; set; }
    public bool OffersRhinoMaterials => RhinoMaterialGuidance.Supports(SelectedModel, SelectedPreset);
    public string? MaterialGuidanceStatus => preview?.MaterialGuidanceStatus;
    // The run's sampling dial: a per-render override of the reviewed recipe,
    // null meaning the recipe itself. It freezes into the preview's intent.
    public int? SamplingSteps { get; set; }
    // The live progress record of a running render, for the panel's bar,
    // preview image and clock; null whenever nothing renders.
    public ProviderProgress? LiveProgress { get; private set; }
    // When the running render started — the cloud clock's honest source,
    // because a synchronous cloud call reports no percentage of its own.
    public DateTime? RenderStarted { get; private set; }
    public RenderIntent? Intent { get; private set; }
    public string? ActiveProvider { get; private set; }
    public bool IsConfigured => SelectedModel is not null && SelectedProvider switch
    {
        "openai" => ConnectionSettings.IsReady,
        "google" => ConnectionSettings.GoogleIsReady,
        "xai" => ConnectionSettings.XaiIsReady,
        "bfl" => ConnectionSettings.BflIsReady,
        "server" => ConnectionSettings.ServerToken.Length != 0,
        "local" or "managed" => token.Length != 0,
        _ => GatewayConnections.Find(SelectedProvider)?.IsReady == true
    };
    public bool IsBusy => previewing || cancellation is not null;
    // A render can outlive its Rhino document. Count engine use until the
    // operation finishes so closing a document cannot permit an early refresh.
    private static int activeLocalOperations;
    public static bool HasActiveLocalOperations => Volatile.Read(ref activeLocalOperations) != 0;
    public byte[]? PreviewPng => preview?.PreparedPng;
    public ResolutionPlan? PreviewPlan => preview?.Plan;
    public string? PreviewModelName => preview?.Choice.Model.Capabilities.DisplayName;
    public bool PreviewSubmitted => preview?.Guard.IsSubmitted == true;
    public int Multiplier { get; set; } = 1;
    public PixelSize? CustomSize { get; set; }
    public bool LinkedRatio { get; set; } = true;
    // Null follows the active view; an ID pins an open model viewport without activating it.
    public Guid? SourceViewportId { get; set; }
    public NamedViewSource NamedView { get; } = new();
    public string Status { get; private set; } = "Choose a model in Settings to get started.";
    public bool StatusIsGuidance { get; private set; } = true;
    public string? FailureDetails { get; private set; }
    public string? HistoryDirectory { get; private set; }
    public CapturedScene? Capture { get; private set; }
    public ProviderResult? Result { get; private set; }
    public ImageSaveReport? ImageSave { get; private set; }
    public IReadOnlyList<CompletedRender> RecentRenders => recentRenders;

    public event EventHandler? Changed;
    static CaptureCoordinator()
    {
        RhinoDoc.EndSaveDocument += (_, e) =>
        {
            if (e.ExportSelected || e.Document is not { } document || !Sessions.TryGetValue(document.RuntimeSerialNumber, out var session))
                return;
            session.ProjectRenders = ProjectRenderIndex.Read(document);
            if (string.Equals(e.FileName, document.Path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                session.ReleasePromotedTemporaries();
            session.Changed?.Invoke(session, EventArgs.Empty);
        };
        RhinoDoc.CloseDocument += (_, e) =>
        {
            if (Sessions.Remove(e.Document.RuntimeSerialNumber, out var session))
            {
                session.closed = true;
                session.token = "";
                session.preview = null;
                session.Capture = null;
                session.Result = null;
                session.ImageSave = null;
                session.recentRenders.Clear();
                session.Changed = null;
            }
        };
    }

    private CaptureCoordinator(uint serial)
    {
        documentSerial = serial;
        var document = RhinoDoc.FromRuntimeSerialNumber(serial);
        ProjectPin = ProjectModelPin.Parse(document?.Strings.GetValue(ProjectModelPin.DocumentKey));
        ProjectRenders = ProjectRenderIndex.Read(document);
        if (ProjectPin is not null)
            // Restore the exact saved selection. The reviewed Render action
            // still uses this machine's configured connection and consent.
            selectedModelKey = ProjectModelKey;
        ShowRecommendationChange();
    }

    // A recommendation is guidance before the next preview, never a silent
    // switch: this Rhino session remembers, per provider, the recommendation it
    // last showed and says when a newer compiled catalogue changes it.
    private void ShowRecommendationChange()
    {
        var catalogue = CompatibilityCatalogueStore.Current;
        if (catalogue is null || RecommendationPolicy.Recommended(catalogue, SelectedProvider) is not { } recommended)
            return;
        string key = "ModelRecommendation.Seen." + SelectedProvider;
        // The fixture assembly has no registered plug-in; its settings getter
        // fails loudly if reached there.
        string seen = VisoLoomPlugIn.Instance!.Settings.GetString(key, "");
        if (RecommendationPolicy.ChangeNotice(catalogue, SelectedProvider,
                string.IsNullOrEmpty(seen) ? null : seen, SelectedModel?.Capabilities.Id) is { } notice)
            SetStatus(notice, isGuidance: true);
        VisoLoomPlugIn.Instance!.Settings.SetString(key, recommended.ModelId);
    }

    public void ChooseModel(RhinoDoc doc, string key)
    {
        if (doc.RuntimeSerialNumber != documentSerial || IsBusy || closed)
            return;

        if (UsingProjectPin && SelectedModel is { } restored && key == SelectedProvider + ":" + restored.Capabilities.Id)
            return;

        if (key == "local" && !CaptureTestSelected)
        {
            CaptureTestSelected = true;
            InvalidatePreview();
        }

        int separator = key.IndexOf(':');
        if (key.StartsWith("openai:", StringComparison.Ordinal))
            SelectedOpenAiModelId = key["openai:".Length..];
        else if (key.StartsWith("google:", StringComparison.Ordinal))
            SelectedGoogleModelId = key["google:".Length..];
        else if (key.StartsWith("xai:", StringComparison.Ordinal))
            SelectedXaiModelId = key["xai:".Length..];
        else if (key.StartsWith("bfl:", StringComparison.Ordinal))
            SelectedBflModelId = key["bfl:".Length..];
        else if (key.StartsWith("managed:", StringComparison.Ordinal))
            SelectedManagedModelId = key["managed:".Length..];
        else if (key.StartsWith("server:", StringComparison.Ordinal))
        {
            string id = key["server:".Length..];
            if (ConnectionSettings.ServerCapabilities?.Models.Any(model => model.Id == id) != true) return;
            selectedServerModelId = id;
            InvalidatePreview();
            SelectedModelKey = "server";
            SetStatus("Preview the view to render on your server.", isGuidance: true);
        }
        else if (separator > 0 && GatewayConnections.IsGateway(key[..separator]))
        {
            string provider = key[..separator];
            string id = key[(separator + 1)..];
            if (GatewayConnections.Find(provider) is not { IsReady: true } connection ||
                !connection.Models.Any(model => model.Id == id)) return;
            selectedGatewayModelId = id;
            InvalidatePreview();
            SelectedModelKey = provider;
            SetStatus(CloudStatus(provider), isGuidance: true);
        }
        else
            SelectedModelKey = key;

        RememberModel(doc);
    }

    public void RememberModel(RhinoDoc doc)
    {
        if (closed || doc.RuntimeSerialNumber != documentSerial || doc.IsReadOnly ||
            SelectedModel is not { Capabilities.IsDevelopmentPassthrough: false } model ||
            model.Identity == ProjectPin)
            return;
        string value = JsonSerializer.Serialize(model.Identity, WireJson.Options);
        if (ProjectModelPin.Parse(value) is null)
        {
            SetStatus("This model does not provide a version that can be saved in the Rhino file.");
            return;
        }
        doc.Strings.SetString(ProjectModelPin.DocumentKey, value);
        if (doc.Strings.GetValue(ProjectModelPin.DocumentKey) != value)
        {
            SetStatus("Rhino could not save the model choice with this project.");
            return;
        }
        ProjectPin = model.Identity;
        doc.Modified = true;
    }

    public Rhino.Display.RhinoView SourceView(RhinoDoc doc) => NamedView.Name is null
        ? SceneBuilder.FindView(doc, SourceViewportId)
        : NamedView.Resolve(doc);

    public void ShowNamedView(RhinoDoc doc)
    {
        if (IsBusy || closed || doc.RuntimeSerialNumber != documentSerial)
            return;
        try
        {
            InvalidatePreview();
            NamedView.Show(doc);
            SetStatus("Named view shown. Preview the visible frame to continue.", isGuidance: true);
        }
        catch (InvalidOperationException ex) { SetStatus(ex.Message); }
    }

    public void InvalidatePreview() => preview?.Guard.Invalidate();

    public bool PreviewIsCurrent(RhinoDoc doc)
    {
        if (preview is null || closed || doc.RuntimeSerialNumber != documentSerial)
            return false;
        try { return preview.Guard.IsCurrent(PreviewFingerprint(doc)); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            preview.Guard.Invalidate();
            return false;
        }
    }

    private PixelSize RequestedSize(Rhino.Display.RhinoView view)
    {
        var viewport = SceneBuilder.ViewportSize(view);
        var size = CustomSize ?? ResolutionPlanner.ScaleViewport(viewport, Multiplier);
        ResolutionPlanner.ValidateSize(size, ResolutionPlanner.ExportPixelLimit);
        return size;
    }

    // ADR 0030: the frame conduit exists only while the panel holds a lock-off
    // custom size. It is constructed lazily on the first lock-off request, not
    // with the panel: a conduit registered into Rhino's display pipeline - even
    // one that never draws - breaks the offscreen viewport capture under Wine,
    // and every capture of a session that never used a safe frame must stay
    // clean. Locked, viewport-multiple and unavailable states turn it off, and
    // the capture path suspends it around the capture call.
    public void UpdateFrameOverlay()
    {
        if (closed)
        {
            overlay?.TurnOff();
            return;
        }
        Rhino.Display.RhinoView? view = null;
        RhinoDoc? document = null;
        try
        {
            document = RhinoDoc.FromRuntimeSerialNumber(documentSerial);
            view = document is null ? null : SourceView(document);
        }
        catch (InvalidOperationException) { /* RefreshView explains unavailable sources. */ }
        if (view is null)
        {
            overlay?.TurnOff();
            return;
        }
        var chosen = !LinkedRatio && CustomSize is { } size ? size : (PixelSize?)null;
        if (chosen is null)
        {
            overlay?.TurnOff();
            return;
        }
        var conduit = overlay ??= new FrameOverlay();
        // Redraw only on a real overlay change. A redraw per timer tick while
        // the frame was shown made Rhino recompute the camera frustum with
        // rounding noise, which expired a fresh preview within a second.
        if (conduit.Update(view.ActiveViewportID, chosen))
            view.Redraw();
    }

    internal SurfaceCapture CaptureSurfaces(RhinoDoc doc) => new(doc, SourceView(doc), overlay);

    internal SurfaceCapture CaptureLayers(RhinoDoc doc, PixelSize final, byte[] original, SceneManifest? scene)
    {
        if (IsBusy || closed) throw new InvalidOperationException("Wait for the render to finish.");
        var view = SourceView(doc);
        var size = PngHeader.Read(original);
        var viewport = SceneBuilder.ViewportSize(view);
        const string mismatch = "Restore the original Rhino view, size and display mode, or render again before exporting layers.";
        if ((long)size.Width * viewport.Height != (long)size.Height * viewport.Width)
            throw new InvalidOperationException(mismatch);
        var maps = new SurfaceCapture(doc, view, overlay, final, size);
        var current = maps.Source.Manifest;
        // A redraw can change shading noise even when the camera and document are unchanged.
        bool sameScene = scene is not null && scene.Snapshot.DocumentSessionId == sessionId &&
            scene.Snapshot.ConsistencyToken == current.Snapshot.ConsistencyToken &&
            scene.View.ViewportId == current.View.ViewportId && scene.View.DisplayModeId == current.View.DisplayModeId &&
            CameraComparison.SameView(scene.Camera, current.Camera);
        if (!sameScene && !original.AsSpan().SequenceEqual(maps.Source.Png))
            throw new InvalidOperationException(mismatch);
        return maps;
    }

    internal bool FrameOverlaySuspended => overlay?.IsSuspended ?? false;

    private RenderChoice CurrentChoice()
    {
        var model = SelectedModel ?? throw new InvalidOperationException(ModelUnavailableMessage);
        var gateway = GatewayConnections.Find(model.ProviderId);
        var destination = model.ProviderId switch
        {
            "openai" => OpenAiImageProvider.Origin,
            "google" => GoogleImageProvider.Origin,
            "xai" => XaiImageProvider.Origin,
            "bfl" => BflImageProvider.Origin,
            _ => gateway?.ApiBase ?? model.ServerOrigin ?? Endpoint
        };
        bool includeNames = ProviderCatalogue.OffersSceneNames(model.ProviderId) && ConnectionSettings.IncludeNames;
        return new(model, destination, model.Identity == ProjectPin, SelectedPreset, UserPrompt, includeNames, SamplingSteps,
            UseRhinoMaterials && RhinoMaterialGuidance.Supports(model, SelectedPreset), gateway?.Name);
    }

    private string PreviewFingerprint(RhinoDoc doc)
    {
        var view = SourceView(doc);
        return JsonSerializer.Serialize(new
        {
            SceneBuilder.Revision,
            ConnectionRevision = ConnectionSettings.Revision,
            NamedView.Name,
            SourceViewportId,
            Signature = SceneBuilder.ViewSignature(view),
            Size = RequestedSize(view),
            Choice = CurrentChoice()
        }, WireJson.Options);
    }

    // UI-thread only. No credentials, connection discovery, history writes or provider calls.
    public void Preview(RhinoDoc doc)
    {
        if (IsBusy || jobInFlight || closed || doc.RuntimeSerialNumber != documentSerial)
        {
            // A refused capture must say so: a silent return here reads as a
            // dead button, and under Wine that is indistinguishable from a
            // lost click.
            PanelTrace.Write($"preview: refused busy={IsBusy} jobInFlight={jobInFlight} closed={closed} " +
                $"serialMatch={doc.RuntimeSerialNumber == documentSerial}");
            if (IsBusy)
                SetStatus("A capture or render is already running. Wait for it or cancel it.");
            else if (jobInFlight)
                SetStatus("The engine check is still running. Try the preview again in a moment.");
            return;
        }
        InvalidatePreview();
        previewing = true;
        SetStatus("Capturing the Rhino view…");
        try
        {
            string? materialStatus = null;
            string fingerprint = PreviewFingerprint(doc);
            var view = SourceView(doc);
            var size = RequestedSize(view);
            var choice = CurrentChoice();
            var captureSize = ResolutionPlanner.CaptureSize(SceneBuilder.ViewportSize(view), size);
            var plan = choice.Model.Plan(captureSize, size);
            if (plan.Native.Pixels > choice.Model.MaximumInputPixels)
                throw new ArgumentException("The prepared image exceeds your server’s pixel limit. Choose a smaller size.");
            CapturedScene captured;
            // ADR 0030: the frame conduit is disabled around the capture call,
            // so the overlay never reaches a saved source image.
            overlay?.Suspend();
            try
            {
                captured = SceneBuilder.Capture(doc, view.ActiveViewportID, captureSize, sessionId);
            }
            finally { overlay?.Resume(); }
            if (NamedView.Name is { } name)
                captured = captured with { ViewName = name };
            var localScene = captured;
            if (choice.ProviderId == "server")
                captured = captured with { Manifest = ServerScene(captured.Manifest) };
            var intent = IsCloud(choice.ProviderId)
                ? ScenePromptComposer.Compose(captured.Manifest, choice.Preset, choice.UserPrompt, plan, choice.IncludeNames)
                : VisoLoom.Protocol.ManagedModels.Find(choice.Model.Capabilities.Id) is { } definition
                    ? definition.Compose(choice.Preset, choice.UserPrompt, size, choice.SamplingSteps, forServer: choice.ProviderId == "server")
                : choice.ProviderId == "server" ? ServerModelProfile.Compose(choice.Preset, choice.UserPrompt, size)
                : new RenderIntent { RequestedOutput = size };
            byte[] prepared = choice.ProviderId != "local"
                ? new RhinoImageProcessor().PrepareReference(captured.Png, plan) : captured.Png;
            if (PngHeader.Read(prepared) != plan.Native || prepared.LongLength > choice.Model.MaximumInputBytes)
                throw new ArgumentException("The prepared image exceeds the model's input limits. Choose a smaller size.");
            if (choice.UseRhinoMaterials)
            {
                try
                {
                    string? cues = RhinoMaterialGuidance.Collect(doc, view.ActiveViewport, captured.Manifest, plan, prepared);
                    if (cues is null)
                        materialStatus = "No finish notes added. This preview uses the source image and prompt.";
                    else
                    {
                        var localModel = VisoLoom.Protocol.ManagedModels.Find(choice.Model.Capabilities.Id)!;
                        if (System.Text.Encoding.UTF8.GetByteCount(intent.EffectivePrompt) +
                            System.Text.Encoding.UTF8.GetByteCount(cues) + 2 > localModel.MaximumPromptBytes)
                            materialStatus = "The prompt is too long to add finish guidance. Shorten it and update the preview.";
                        else
                        {
                            intent = localModel.Compose(choice.Preset, choice.UserPrompt, size, choice.SamplingSteps, materialGuidance: cues);
                            materialStatus = "Visible finishes added. Open View full prompt to check them.";
                        }
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                {
                    materialStatus = ex.Message + " This preview uses the source image and prompt.";
                }
            }
            if (fingerprint != PreviewFingerprint(doc))
                throw new InvalidOperationException("The scene or view changed during preview. Preview the capture again.");
            preview = new(captured, prepared, plan, intent, choice, fingerprint, new(fingerprint), materialStatus, localScene);
            PanelTrace.SaveImages(captured.Png, prepared);
            PanelTrace.Write($"preview: captured {captured.Png.Length} bytes, prepared {prepared.Length} bytes, " +
                $"native={plan.Native.Width}x{plan.Native.Height} final={plan.Final.Width}x{plan.Final.Height}");
            Capture = captured;
            Intent = intent;
            Result = null;
            ImageSave = null;
            HistoryDirectory = null;
            CanReconnect = false;
            SetStatus("Source image ready. Review it before rendering.", isGuidance: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            PanelTrace.Write($"preview: failed {ex.GetType().Name}: {ex.Message}");
            SetStatus(ex.Message);
        }
        catch (OverflowException)
        {
            PanelTrace.Write("preview: failed OverflowException");
            SetStatus("The requested capture dimensions are too large.");
        }
        catch (Exception ex)
        {
            // The prepared-image step throws here on a host that cannot
            // process the capture; the trace names the real failure because
            // the status line keeps its honest but generic wording.
            PanelTrace.Write($"preview: failed {ex.GetType().Name}: {ex.Message}");
            SetStatus("Rhino could not prepare the preview. Choose a smaller size or another native display style.");
        }
        finally
        {
            previewing = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
    internal static SceneManifest ServerScene(SceneManifest manifest) => manifest with
    {
        Layers = [], Materials = [], Objects = [], Bindings = [], Instances = [], Clipping = [], Warnings = [],
        Passes = manifest.Passes.Where(pass => pass.Kind == PassKind.Reference).ToArray()
    };

    public static CaptureCoordinator ForDocument(uint serial)
    {
        if (!Sessions.TryGetValue(serial, out var session))
            Sessions.Add(serial, session = new(serial));
        return session;
    }

    public void Configure(Uri endpoint, string sessionToken)
    {
        if (IsBusy || IsConnecting)
            throw new InvalidOperationException("Wait for the current connection check or capture test to finish.");
        EndpointPolicy.RequireLocalEndpoint(endpoint);
        if (sessionToken.Length < 32 || sessionToken.Any(char.IsControl))
            throw new ArgumentException("Enter the server's session token (at least 32 characters).");
        if (CanReconnect && endpoint != Endpoint)
            throw new ArgumentException("Reconnect uses the original local server. Start a new capture test to change destinations.");
        InvalidatePreview();
        Endpoint = endpoint;
        token = sessionToken;
        LocalModel = null;
        ManagedModels = [];
        automaticConnection = false;
        hostedConnection = null;
        SetStatus("Local connection saved for this session.", isGuidance: true);
    }

    public bool ForgetExitedLocalEngine()
    {
        if (closed || IsBusy || IsConnecting || hostedConnection is not { } connection || LocalEngineHost.IsRunning(connection))
            return false;
        hostedConnection = null;
        automaticConnection = false;
        token = "";
        LocalModel = null;
        ManagedModels = [];
        if (SelectedProvider is "local" or "managed") InvalidatePreview();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void UseLocalConnection(LocalDevelopmentCredentials connection)
    {
        Endpoint = connection.Endpoint;
        token = connection.Token;
        automaticConnection = true;
        hostedConnection = LocalEngineHost.Owns(connection) ? connection : null;
    }

    // Called on the UI thread; discovery never captures or uploads a Rhino scene.
    public async Task TryConnectAutomaticallyAsync()
    {
        if (closed || SelectedProvider is not ("local" or "managed") || token.Length != 0 || IsBusy || IsConnecting || DateTime.UtcNow < nextConnectionAttempt)
            return;
        nextConnectionAttempt = DateTime.UtcNow.AddSeconds(5);
        IsConnecting = true;
        Changed?.Invoke(this, EventArgs.Empty);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            var connection = await LocalEngineHost.FindAsync(deadline.Token).ConfigureAwait(false);
            if (connection is null)
                return;
            using var provider = new LocalProviderClient(connection.Endpoint, connection.Token);
            var capabilities = await provider.DiscoverAsync(deadline.Token).ConfigureAwait(false);
            await OnUi(() =>
            {
                if (!closed && token.Length == 0)
                {
                    UseLocalConnection(connection);
                    ManagedModels = LocalProviderClient.ActiveManagedModels(capabilities);
                    LocalModel = SelectedManagedModel(selectedManagedModelId);
                    if (SelectedProvider == "local")
                        SetStatus("Capture test connected. Preview the view to continue.", isGuidance: true);
                }
                return true;
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ProviderException or IOException or ArgumentException)
        {
            // The launcher may still be starting. Retry without interrupting Rhino work.
        }
        finally
        {
            await OnUi(() =>
            {
                IsConnecting = false;
                if (!closed)
                    Changed?.Invoke(this, EventArgs.Empty);
                return true;
            }).ConfigureAwait(false);
        }
    }

    public async Task<ModelCapabilities> CheckLocalEngineAsync()
    {
        if (IsBusy || IsConnecting || closed)
            throw new InvalidOperationException("Wait for the current connection check or render to finish.");
        IsConnecting = true;
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(95));
            var connection = await LocalEngineHost.FindAsync(deadline.Token);
            CapabilitiesResponse? capabilities = null;
            if (connection is not null)
            {
                try
                {
                    using var probe = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                    probe.CancelAfter(TimeSpan.FromSeconds(3));
                    using var existing = new LocalProviderClient(connection.Endpoint, connection.Token);
                    capabilities = await existing.DiscoverAsync(probe.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException ||
                    ex is ProviderException { Code: "engineUnavailable" or "authenticationRequired" })
                {
                    // A handoff can outlive its service. Verify it before reusing it.
                }
            }
            if (connection is null || capabilities is null)
            {
                connection = await LocalEngineHost.StartAsync(deadline.Token);
                using var provider = new LocalProviderClient(connection.Endpoint, connection.Token);
                capabilities = await provider.DiscoverAsync(deadline.Token);
            }
            ManagedModels = LocalProviderClient.ActiveManagedModels(capabilities);
            var model = SelectedManagedModel(RequestedManagedModelId) ?? ManagedModels.FirstOrDefault()
                ?? throw new InvalidOperationException("The engine started, but no model is ready. Check the installed model files in Settings.");
            if (closed || IsBusy)
                throw new InvalidOperationException("The document closed or started rendering during the connection check.");
            if (SelectedProvider is "local" or "managed" && (LocalModel != model || Endpoint != connection.Endpoint))
                InvalidatePreview();
            LocalModel = SelectedManagedModel(selectedManagedModelId);
            UseLocalConnection(connection);
            return model;
        }
        catch
        {
            if (!closed && !IsBusy)
            {
                if (SelectedProvider is "local" or "managed") InvalidatePreview();
                LocalModel = null;
                ManagedModels = [];
                if (automaticConnection)
                {
                    token = "";
                    automaticConnection = false;
                    hostedConnection = null;
                }
            }
            throw;
        }
        finally
        {
            IsConnecting = false;
            if (!closed)
                Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task RefreshAutomaticConnectionAsync(bool reconnect, CancellationToken ct)
    {
        if (!automaticConnection)
            return;
        var connection = hostedConnection is not null
            ? await LocalEngineHost.StartAsync(ct).ConfigureAwait(false)
            : await LocalEngineHost.FindAsync(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The local service is unavailable. See Local setup in Settings.");
        await OnUi(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (closed)
                throw new InvalidOperationException("The source document closed before connection.");
            if (reconnect && connection.Endpoint != Endpoint)
                throw new InvalidOperationException("The local destination changed. Start a new capture test instead of reconnecting the saved job.");
            UseLocalConnection(connection);
            return true;
        }).ConfigureAwait(false);
    }

    public void Start(RhinoDoc doc, RepresentationPreset? preset = null, string? userPrompt = null)
    {
        if (IsBusy)
            return;
        if (IsConnecting)
        {
            SetStatus("Checking the local connection. Please wait…");
            return;
        }
        if (jobInFlight)
        {
            SetStatus("VisoLoom is already working on an image. Wait for it to finish or cancel it first.");
            return;
        }

        if (!IsConfigured)
        {
            SetStatus(SelectedModel is null ? ModelUnavailableMessage : "Set up the selected model connection in Settings to render.");
            return;
        }

        if (doc.RuntimeSerialNumber != documentSerial || closed)
            return;
        SelectedPreset = preset ?? SelectedPreset;
        UserPrompt = userPrompt ?? UserPrompt;
        if (!PreviewIsCurrent(doc))
        {
            SetStatus("Update the source image before rendering.");
            return;
        }
        var prepared = preview!;
        prepared.Guard.Submit(PreviewFingerprint(doc));
        var choice = prepared.Choice;
        string key = choice.ProviderId switch
        {
            "openai" => ConnectionSettings.ApiKey,
            "google" => ConnectionSettings.GoogleApiKey,
            "xai" => ConnectionSettings.XaiApiKey,
            "bfl" => ConnectionSettings.BflApiKey,
            "server" => ConnectionSettings.ServerToken,
            _ => ""
        };
        // Connecting stores the key; consent travels with the connection.
        bool cloudAllowed = key.Length != 0;
        ActiveProvider = choice.ProviderId;
        jobInFlight = true;
        cancellation = new();
        Result = null;
        ImageSave = null;
        HistoryDirectory = null;
        CanReconnect = false;
        SetStatus(IsCloud(choice.ProviderId)
            ? "Checking " + CloudName(choice.ProviderId) + " image editing…"
            : choice.ProviderId == "server" ? "Checking your server…" : "Checking local server…");
        outputDestination = ProjectImageStorage.Destination(doc);
        _ = RunAsync(prepared, key, cloudAllowed, outputDestination, cancellation.Token);
    }

    // Scan only on submission. The full local manifest never replaces the filtered server request.
    private async Task<byte[]> FreezeMapsAsync(PreparedCapture prepared, CancellationToken ct)
    {
        var capture = await OnUi(() =>
        {
            ct.ThrowIfCancellationRequested();
            var doc = RhinoDoc.FromRuntimeSerialNumber(documentSerial);
            if (closed || doc is null || PreviewFingerprint(doc) != prepared.Fingerprint)
                throw new InvalidOperationException("The view changed before the maps could be captured.");
            SetStatus("Reading depth and materials…");
            return new SurfaceCapture(doc, SourceView(doc), final: prepared.Plan.Final,
                savedSize: prepared.Plan.Capture, source: prepared.LocalScene);
        }).ConfigureAwait(false);
        var scan = capture.Scan().GetEnumerator();
        try
        {
            while (await OnUi(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (closed) throw new OperationCanceledException(ct);
                if (!scan.MoveNext()) return false;
                SetStatus($"Reading depth and materials… {scan.Current}%");
                return true;
            }).ConfigureAwait(false))
                await Task.Delay(1, ct).ConfigureAwait(false);
        }
        finally { await OnUi(() => { scan.Dispose(); return true; }).ConfigureAwait(false); }
        return await Task.Run(() => capture.Snapshot().Encode(prepared.Capture.Manifest.SceneId, prepared.Plan.Final), ct)
            .ConfigureAwait(false);
    }

    private async Task RunAsync(PreparedCapture prepared, string key, bool cloudAllowed, RenderDestination? destination, CancellationToken ct)
    {
        var choice = prepared.Choice;
        var captured = prepared.Capture;
        var plan = prepared.Plan;
        var intent = prepared.Intent;
        bool usesLocalEngine = choice.ProviderId is "local" or "managed";
        bool submissionStarted = false;
        if (usesLocalEngine)
            Interlocked.Increment(ref activeLocalOperations);
        try
        {
            // Cloud jobs go to their own provider origin; only local and managed
            // jobs need this computer's engine connection to be where the
            // preview planned it. A cloud destination is never the loopback
            // endpoint, and no local refresh belongs before a cloud submission.
            if (usesLocalEngine)
            {
                await RefreshAutomaticConnectionAsync(reconnect: false, ct).ConfigureAwait(false);
                if (Endpoint != choice.Destination)
                    throw new InvalidOperationException("The local destination changed. Preview again before rendering.");
            }
            using IRenderProvider provider = choice.ProviderId switch
            {
                "openai" => new OpenAiImageProvider(key, cloudAllowed, new RhinoImageProcessor(), modelId: choice.Model.Capabilities.Id),
                "google" => new GoogleImageProvider(key, cloudAllowed, new RhinoImageProcessor(), modelId: choice.Model.Capabilities.Id),
                "xai" => new XaiImageProvider(key, cloudAllowed, new RhinoImageProcessor(), modelId: choice.Model.Capabilities.Id),
                "bfl" => new BflImageProvider(key, cloudAllowed, new RhinoImageProcessor(), modelId: choice.Model.Capabilities.Id),
                "server" => LocalProviderClient.ForServer(choice.Destination, key, choice.Model.Capabilities.Id, new RhinoImageProcessor()),
                "local" or "managed" => new LocalProviderClient(choice.Destination, token, modelId: choice.Model.Capabilities.Id,
                    images: new RhinoImageProcessor()),
                _ when GatewayConnections.Find(choice.ProviderId) is { IsReady: true } gateway && gateway.ApiBase == choice.Destination
                    => GatewayConnections.CreateProvider(gateway, new RhinoImageProcessor(), choice.Model.Capabilities.Id),
                _ => throw new InvalidOperationException("The cloud connection changed. Preview again before rendering.")
            };
            var caps = await provider.DiscoverAsync(ct).ConfigureAwait(false);
            var available = caps.Models.SingleOrDefault(model => model.Id == choice.Model.Capabilities.Id && model.Version == choice.Model.Capabilities.Version)
                ?? throw new InvalidOperationException("The selected model changed or is unavailable. Check the connection in Settings and preview again.");
            if (plan != new RenderModelProfile(choice.ProviderId, available).Plan(captured.Manifest.Frame, intent.RequestedOutput))
                throw new InvalidOperationException("The model's image limits changed. Preview again before rendering.");
            await OnUi(() =>
            {
                ct.ThrowIfCancellationRequested();
                var document = closed ? null : RhinoDoc.FromRuntimeSerialNumber(documentSerial);
                if (document is null)
                    throw new InvalidOperationException("The source document closed before submission.");
                if (PreviewFingerprint(document) != prepared.Fingerprint)
                    throw new InvalidOperationException("The scene or settings changed while connecting. Preview again before rendering. No image was sent.");
                return true;
            }).ConfigureAwait(false);
            try
            {
                var maps = await FreezeMapsAsync(prepared, ct).ConfigureAwait(false);
                captured = captured with { SavedMaps = maps };
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InvalidDataException or IOException)
            {
                captured = captured with { MapWarning = "Depth and material maps unavailable. " + ex.Message };
            }
            string uploadLabel = choice.ProviderId == "server" ? "Sending the prepared view to your server…" : "Uploading reference to this computer…";
            savedPlan = plan;
            string directory = await Task.Run(() => LocalHistory.SaveCapture(captured, intent, plan, choice.Model.Identity,
                choice.ProjectPinned, prepared.PreparedPng), ct).ConfigureAwait(false);
            await OnUi(() =>
            {
                ct.ThrowIfCancellationRequested();
                var document = closed ? null : RhinoDoc.FromRuntimeSerialNumber(documentSerial);
                if (document is null || PreviewFingerprint(document) != prepared.Fingerprint)
                    throw new InvalidOperationException("The scene or settings changed before submission. Preview again. No image was sent.");
                Capture = captured;
                Intent = intent;
                HistoryDirectory = directory;
                RenderStarted = DateTime.UtcNow;
                LiveProgress = null;
                SetStatus(IsCloud(choice.ProviderId)
                    ? "Sending the captured view and selected context to " + CloudName(choice.ProviderId) + "…"
                    : uploadLabel);
                return true;
            }).ConfigureAwait(false);
            // Every progress report publishes the live record beside its
            // sentence, so the panel's bar, preview and clock draw from the
            // same report instead of re-parsing text.
            var progress = new CallbackProgress(p => RhinoApp.InvokeOnUiThread(new Action(() =>
            {
                LiveProgress = p;
                SetStatus(p.Stage switch
            {
                "queued" => IsCloud(choice.ProviderId) ? "Queued at " + CloudName(choice.ProviderId) + "…" : choice.ProviderId == "server" ? "Queued on your server…" : "Queued on the local server…",
                "rendering" => IsCloud(choice.ProviderId) ? "Rendering…" : LocalStatusLabel(choice.ProviderId, p),
                "downloading" => "Checking returned PNG…",
                "generating" => IsCloud(choice.ProviderId) ? "Generating with " + CloudName(choice.ProviderId) + "…" : "Generating…",
                "preparing" => IsCloud(choice.ProviderId) ? "Checking the prepared reference for " + CloudName(choice.ProviderId) + "…" : "Checking the prepared reference…",
                "processing" => "Restoring the complete Rhino frame…",
                _ => uploadLabel
                });
                Changed?.Invoke(this, EventArgs.Empty);
            })));
            var assets = new Dictionary<string, byte[]> { ["reference.png"] = captured.Png };
            // Cancellation or a timeout from here on is ambiguous: the provider
            // may already have accepted work, including billable cloud work.
            submissionStarted = true;
            var result = provider is OpenAiImageProvider openAi
                ? await openAi.RenderPreparedAsync(captured.Manifest, assets, intent, plan, prepared.PreparedPng, progress, ct).ConfigureAwait(false)
                : provider is GoogleImageProvider google
                ? await google.RenderPreparedAsync(captured.Manifest, assets, intent, plan, prepared.PreparedPng, progress, ct).ConfigureAwait(false)
                : provider is XaiImageProvider xai
                ? await xai.RenderPreparedAsync(captured.Manifest, assets, intent, plan, prepared.PreparedPng, progress, ct).ConfigureAwait(false)
                : provider is BflImageProvider bfl
                ? await bfl.RenderPreparedAsync(captured.Manifest, assets, intent, plan, prepared.PreparedPng, progress, ct).ConfigureAwait(false)
                : provider is OpenRouterImageProvider router
                ? await router.RenderPreparedAsync(captured.Manifest, assets, intent, plan, prepared.PreparedPng, progress, ct).ConfigureAwait(false)
                : provider is FalImageProvider fal
                ? await fal.RenderPreparedAsync(captured.Manifest, assets, intent, plan, prepared.PreparedPng, progress, ct).ConfigureAwait(false)
                : provider is CompatibleImageProvider compatible
                ? await compatible.RenderPreparedAsync(captured.Manifest, assets, intent, plan, prepared.PreparedPng, progress, ct).ConfigureAwait(false)
                : choice.ProviderId is ("managed" or "server") && provider is LocalProviderClient local
                ? await local.RenderPreparedAsync(captured.Manifest, assets, intent, plan, prepared.PreparedPng, progress, ct).ConfigureAwait(false)
                : await provider.RenderAsync(captured.Manifest, assets, intent, plan, progress, ct).ConfigureAwait(false);
            if (GatewayConnections.IsGateway(choice.ProviderId))
                result = result with { Metadata = result.Metadata with { ConnectionName = choice.ConnectionName } };
            var saved = await Task.Run(() => SaveCompletedImage(directory, captured, result, destination), CancellationToken.None).ConfigureAwait(false);
            await OnUi(() =>
            {
                RememberResult(captured, result, saved);
                SetStatus((result.Metadata.IsUnchangedReference ? result.Metadata.Plan.IsExact ? "Capture test complete. The image is unchanged." : "Capture test complete. The full view was resized for export." : "Render complete.") +
                    (saved.Problems.Count == 0 ? "" : saved.SavedPath is null
                        ? " Save the image before closing Rhino." : " Check the save warning below."));
                return true;
            }).ConfigureAwait(false);
        }
        catch (ProviderException ex)
        {
            // Raw rejection diagnostics stay in the local log.
            PanelTrace.Write($"render: refused {ex.Code}: {ex.Message}");
            ProviderDiagnosticsLog.Record(choice.ProviderId, choice.Model.Capabilities.Id, ex);
            await OnUi(() =>
            {
                CanReconnect = choice.ProviderId == "local" && ex.Code is ("connectionLost" or "cancelUnconfirmed");
                SetRenderFailure(ex, FallbackOffer(choice.ProviderId));
                return true;
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await OnUi(() =>
            {
                SetStatus(CancellationMessage(submissionStarted, ct.IsCancellationRequested, choice.ProviderId));
                return true;
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            PanelTrace.Write($"render: failed {ex.GetType().Name}: {ex.Message}");
            await OnUi(() =>
            {
                SetStatus(ex.Message);
                return true;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PanelTrace.Write($"render: failed {ex.GetType().Name}: {ex.Message}");
            await OnUi(() =>
            {
                SetStatus("The operation failed. Check the connection, image support and available disk space. Accepted generation is never retried automatically.");
                return true;
            }).ConfigureAwait(false);
        }
        finally
        {
            if (usesLocalEngine)
                Interlocked.Decrement(ref activeLocalOperations);
            await OnUi(() =>
            {
                cancellation?.Dispose();
                cancellation = null;
                ActiveProvider = null;
                LiveProgress = null;
                RenderStarted = null;
                jobInFlight = false;
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            }).ConfigureAwait(false);
        }
    }

    // A cloud that refused is answered with the local option already verified
    // on this computer: the offer names it and the Model menu keeps the one
    // deliberate step — nothing switches providers or spends on its own.
    private string FallbackOffer(string providerId) =>
        IsCloud(providerId) && LocalModel is { } local
            ? $" To render this view on this computer instead, choose {local.DisplayName} in the Model menu."
            : "";

    public void Reconnect()
    {
        if (jobInFlight || !CanReconnect || Capture is null || savedPlan is null || HistoryDirectory is null)
            return;
        ActiveProvider = "local";
        jobInFlight = true;
        cancellation = new();
        CanReconnect = false;
        SetStatus("Reconnecting to the captured job…");
        _ = ReconnectAsync(Capture, savedPlan, HistoryDirectory, cancellation.Token);
    }

    private async Task ReconnectAsync(CapturedScene captured, ResolutionPlan plan, string directory, CancellationToken ct)
    {
        Interlocked.Increment(ref activeLocalOperations);
        try
        {
            await RefreshAutomaticConnectionAsync(reconnect: true, ct).ConfigureAwait(false);
            using var provider = new LocalProviderClient(Endpoint, token, images: new RhinoImageProcessor());
            // RenderAsync uses the snapshot UUID and identical request bytes; changed capabilities conflict safely.
            var result = await provider.RenderAsync(captured.Manifest, new Dictionary<string, byte[]> { ["reference.png"] = captured.Png }, new RenderIntent { RequestedOutput = plan.Final }, plan, cancellationToken: ct).ConfigureAwait(false);
            var saved = await Task.Run(() => SaveCompletedImage(directory, captured, result, outputDestination)).ConfigureAwait(false);
            await OnUi(() =>
            {
                RememberResult(captured, result, saved);
                SetStatus((plan.IsExact ? "Capture test complete. The image is unchanged. " : "Capture test complete. The full view was resized for export. ") +
                    (saved.Problems.Count > 0 ? string.Join(" ", saved.Problems) + (saved.SavedPath is null ? " Use Export… before closing Rhino." : "") : "Image saved automatically."));
                return true;
            }).ConfigureAwait(false);
        }
        catch (ProviderException ex)
        {
            await OnUi(() =>
            {
                CanReconnect = ex.Code is "connectionLost" or "cancelUnconfirmed";
                SetRenderFailure(ex);
                return true;
            }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            await OnUi(() =>
            {
                SetStatus("Reconnection failed. The saved capture remains in local history.");
                return true;
            }).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref activeLocalOperations);
            await OnUi(() =>
            {
                cancellation?.Dispose();
                cancellation = null;
                ActiveProvider = null;
                LiveProgress = null;
                RenderStarted = null;
                jobInFlight = false;
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            }).ConfigureAwait(false);
        }
    }

    public void Cancel()
    {
        if (cancellation is null)
            return;
        cancellation?.Cancel();
        SetStatus(IsCloud(ActiveProvider ?? "")
            ? "Stopping local waiting. " + CloudName(ActiveProvider!) + " may still finish and charge this request."
            : "Stopping; awaiting the server's cancellation state…");
    }

    internal void RememberResult(CapturedScene captured, ProviderResult result, ImageSaveReport saved)
    {
        if (closed) return;
        Result = result;
        ImageSave = saved;
        // Hold only a few comparison pairs for this Rhino document session.
        // Native canvas bytes are already written separately to private history.
        recentRenders.RemoveAll(item => item.Output.Metadata.ResultId == result.Metadata.ResultId);
        recentRenders.Insert(0, new(captured, result with { NativePngBytes = null }, saved));
        while (recentRenders.Count > 1 && (recentRenders.Count > 3 || recentRenders.Sum(item => item.Bytes) > 128L * 1024 * 1024))
            recentRenders.RemoveAt(recentRenders.Count - 1);
        // The project's render index keeps this render visible the next time
        // the file opens: the pixels stay on disk, the Rhino file carries the
        // row. A render without a saved file has nothing to reference.
        if (saved.SavedPath is { Length: > 0 } path && result.Metadata.Plan.Final is { Width: > 0, Height: > 0 } frame)
            ProjectRenders = ProjectRenderIndex.Append(RhinoDoc.FromRuntimeSerialNumber(documentSerial),
                new(result.Metadata.ResultId, path, ModelDisplay(result.Metadata), captured.ViewName, captured.DisplayStyle,
                    frame.Width, frame.Height, result.Metadata.CompletedAt, result.Metadata.IsUnchangedReference,
                    saved.Temporary ? null : saved.AutomaticPath, Temporary: saved.Temporary,
                    GatewayModel: GatewayConnections.IsGateway(result.Metadata.ProviderId)
                        ? new(result.Metadata.ProviderId, result.Metadata.ModelId, result.Metadata.ModelVersion) : null),
                ProjectRenders);
    }

    private static string ModelDisplay(RenderResult metadata) => metadata.ProviderId switch
    {
        "openai" => "OpenAI · " + metadata.ModelId,
        "google" => "Google · " + metadata.ModelId,
        "xai" => "xAI · " + metadata.ModelId,
        "bfl" => "BFL · " + metadata.ModelId,
        "managed" => "Local · " + metadata.ModelId,
        "server" => "Your server · " + metadata.ModelId,
        _ when GatewayConnections.IsGateway(metadata.ProviderId) => (metadata.ConnectionName ?? CloudName(metadata.ProviderId)) + " · " + metadata.ModelId,
        _ => metadata.ModelId
    };

    private static ImageSaveReport SaveCompletedImage(string directory, CapturedScene capture, ProviderResult result, RenderDestination? destination)
    {
        var saved = ProjectImageStorage.Save(capture, result, destination);
        if (capture.MapWarning is { } warning)
            saved = saved with { Problems = [.. saved.Problems, warning] };
        try { LocalHistory.SaveResult(directory, result, saved.SavedPath is not null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { saved = saved with { Problems = [.. saved.Problems, "Private result history could not be completed."] }; }
        return saved;
    }

    public async Task<int> KeepTemporaryRendersAsync(RhinoDoc document)
    {
        if (closed || document.RuntimeSerialNumber != documentSerial || ProjectImageStorage.Destination(document) is not { } destination)
            return 0;
        var candidates = ProjectRenders.Where(row => row.Temporary && File.Exists(row.ImagePath)).ToArray();
        int kept = 0;
        foreach (var row in candidates)
        {
            var moved = await Task.Run(() =>
            {
                try { return ProjectImageStorage.Keep(row, destination); }
                catch (Exception ex) when (ProjectImageStorage.StorageFailure(ex)) { return null; }
            });
            if (closed || document.IsReadOnly) break;
            if (moved is null || !ProjectRenders.Contains(row)) continue;
            ProjectRenders = ProjectRenderIndex.Append(document, moved, ProjectRenders);
            if (ProjectImageStorage.IsTemporaryFile(row.ImagePath)) promotedTemporaries[row.ResultId] = row.ImagePath;
            int index = recentRenders.FindIndex(render => render.Output.Metadata.ResultId == row.ResultId);
            if (index >= 0) recentRenders[index] = recentRenders[index] with { Saving = new(null, moved.File, []) };
            kept++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return kept;
    }

    private void ReleasePromotedTemporaries()
    {
        foreach (var row in ProjectRenders.Where(row => !row.Temporary && File.Exists(row.ImagePath)))
        {
            if (!promotedTemporaries.Remove(row.ResultId, out var original)) continue;
            _ = Task.Run(() => RenderComparisonStore.ForBundle(original, row.ResultId)?.RemoveBundle(row.ResultId));
        }
    }

    public void RemoveRender(RhinoDoc document, Guid id)
    {
        if (closed || document.RuntimeSerialNumber != documentSerial || document.IsReadOnly) return;
        ProjectRenderIndex.Remove(document, id);
        ProjectRenders = ProjectRenders.Where(row => row.ResultId != id).ToArray();
        recentRenders.RemoveAll(render => render.Output.Metadata.ResultId == id);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SetRenderFailure(ProviderException failure, string guidance = "")
    {
        string details = failure.Code;
        if (failure.JobId is { } id) details += $"\nJob ID {id:D}";
        if (failure.TechnicalDetails is { Length: > 0 } technical) details += $"\n{technical}";
        SetFeedback(failure.Message + guidance, isGuidance: false, details);
    }

    private void SetStatus(string value, bool isGuidance = false) => SetFeedback(value, isGuidance);

    private void SetFeedback(string value, bool isGuidance, string? details = null)
    {
        FailureDetails = details;
        Status = value;
        StatusIsGuidance = isGuidance;
        if (!closed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Task<T> OnUi<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        RhinoApp.InvokeOnUiThread(new Action(() =>
        {
            try
            {
                completion.SetResult(action());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        }));
        return completion.Task;
    }

    public static void Shutdown()
    {
        foreach (var s in Sessions.Values)
        {
            s.closed = true;
            s.overlay?.TurnOff();
            s.Changed = null;
            s.token = "";
            s.preview = null;
            s.Capture = null;
            s.Result = null;
            s.ImageSave = null;
            s.cancellation?.Cancel();
        }

        Sessions.Clear();
    }

    private sealed record RenderChoice(RenderModelProfile Model, Uri Destination, bool ProjectPinned,
        RepresentationPreset Preset, string UserPrompt, bool IncludeNames, int? SamplingSteps = null, bool UseRhinoMaterials = false, string? ConnectionName = null)
    {
        public string ProviderId => Model.ProviderId;
    }
    private sealed record PreparedCapture(CapturedScene Capture, byte[] PreparedPng, ResolutionPlan Plan,
        RenderIntent Intent, RenderChoice Choice, string Fingerprint, PreviewGuard Guard, string? MaterialGuidanceStatus, CapturedScene LocalScene);

    private sealed class CallbackProgress(Action<ProviderProgress> action) : IProgress<ProviderProgress>
    {
        public void Report(ProviderProgress value) => action(value);
    }
}

internal static class LocalHistory
{
    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisoLoom", "history");

    public static ComparisonRecord? FindComparison(Guid resultId, RenderComparisonStore store)
    {
        if (store.Find(resultId) is { } record)
            return record;
        try
        {
            if (Directory.Exists(Root))
                foreach (string directory in Directory.EnumerateDirectories(Root)
                    .Where(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _)).Take(128))
                    if (store.TryRecover(directory, resultId))
                        return store.Find(resultId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public static string SaveCapture(CapturedScene capture, RenderIntent intent, ResolutionPlan plan, ProjectModelPin model,
        bool projectPinned, byte[] preparedReference)
    {
        DirectoryPrivate(Root);
        foreach (var directory in new DirectoryInfo(Root).EnumerateDirectories().Where(x => Guid.TryParseExact(x.Name, "N", out _)).OrderByDescending(x => x.CreationTimeUtc).Skip(19))
        {
            try
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) == 0 &&
                    (File.Exists(Path.Combine(directory.FullName, "archived")) ||
                    (new RenderImageStore(RenderImageStore.DefaultFolder).PreserveCompletedHistory(directory.FullName) &&
                    RenderComparisonStore.Default.TryRecover(directory.FullName))))
                    directory.Delete(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Cleanup cannot block a new capture.
        }
        string path = Path.Combine(Root, capture.Manifest.SceneId.ToString("N"));
        string staging = Path.Combine(Root, ".pending-" + capture.Manifest.SceneId.ToString("N"));
        DirectoryPrivate(staging);
        try
        {
            Write(staging, "scene.json", JsonSerializer.SerializeToUtf8Bytes(capture.Manifest, WireJson.Options));
            Write(staging, "intent.json", JsonSerializer.SerializeToUtf8Bytes(new
            {
                intent, plan, model, selectionMode = projectPinned ? "projectPin" : "session",
                destination = model.ProviderId switch
                {
                    "openai" => "openaiCloud",
                    "google" => "googleCloud",
                    "xai" => "xaiCloud",
                    "bfl" => "bflCloud",
                    "server" => "yourServer",
                    _ when GatewayConnections.IsGateway(model.ProviderId) => "cloudGateway",
                    _ => "loopbackReferenceServer"
                },
                preparedReferenceSha256 = ContentDigest.Sha256(preparedReference)
            }, WireJson.Options));
            Write(staging, "reference.png", capture.Png);
            Write(staging, "model-reference.png", preparedReference);
            Directory.Move(staging, path);
            return path;
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
        }
    }

    public static void SaveResult(string directory, ProviderResult result, bool archived)
    {
        Write(directory, "result.json", JsonSerializer.SerializeToUtf8Bytes(result.Metadata, WireJson.Options));
        if (archived)
        {
            Write(directory, "archived", []);
            File.Delete(Path.Combine(directory, "reference.png"));
            File.Delete(Path.Combine(directory, "model-reference.png"));
            return;
        }
        if (result.NativePngBytes is { } native)
            Write(directory, "native-result.png", native);
        Write(directory, "result.png", result.PngBytes);
    }

    private static void DirectoryPrivate(string path)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(path);
        else
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("History cannot use symbolic links.");
    }

    private static void Write(string directory, string name, byte[] bytes)
    {
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var file = new FileStream(temporary, options))
            {
                file.Write(bytes);
                file.Flush(true);
            }

            File.Move(temporary, Path.Combine(directory, name), false);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
