using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

public sealed class FalImageProvider : IRenderProvider
{
    public const string ModelId = "fal-ai/flux-general/image-to-image";
    public static Uri Origin { get; } = new("https://fal.run/");
    public const string CapabilityRevision = "fal-discovery-v1";
    internal const long MaximumInputBytes = 8 * 1024 * 1024;
    private const string PngPrefix = "data:image/png;base64,";
    private const int MaximumTrackedRejections = 64;
    private readonly string providerId;
    private readonly string apiKey;
    private readonly string? selected;
    private readonly HttpClient client;
    private readonly HttpClient publicClient;
    private readonly IImageProcessor images;
    private FalBinding? binding;

    // Keep FLUX near its native megapixel scale. Larger exports use Rhino's normal frame restoration.
    public static ModelCapabilities Model { get; } = new()
    {
        Id = ModelId, Version = ModelId, DisplayName = "FLUX.1 dev · Image to image",
        SupportsPrompt = true, SupportsPadding = true, SupportsResampling = true,
        AcceptedPasses = [PassKind.Reference, PassKind.Depth],
        Resolution = new()
        {
            IsKnown = true, MinEdge = 256, MaxEdge = 1536, MinPixels = 65536, MaxPixels = 1048576,
            DimensionMultiple = 16, AllowUpscaling = true, AllowFractionalSampling = true
        }
    };

    // Reviewed profiles keep their exact limits and ID-based versions; the
    // discovery matcher derives every other endpoint's contract from its schema.
    internal static readonly IReadOnlyList<ModelCapabilities> ReviewedProfiles =
    [
        Seedream("v5.5", "Seedream 5.5", 8294400),
        Seedream("v5/pro", "Seedream 5 Pro", 4624220),
        Seedream("v5/flash", "Seedream 5 Flash", 4624220),
        Model
    ];

    public static IReadOnlyList<string> RecommendedIds => ReviewedProfiles.Select(profile => profile.Id).ToArray();

    private static ModelCapabilities Seedream(string version, string name, int maximumPixels)
    {
        var id = $"bytedance/seedream/{version}/edit";
        return Model with
        {
            Id = id, Version = id, DisplayName = name, AcceptedPasses = [PassKind.Reference],
            Resolution = Model.Resolution with
            {
                MinPixels = 921600, MaxPixels = maximumPixels, MaxEdge = 4096, MaximumAspectRatio = 16
            }
        };
    }

    public static ModelCapabilities? ReviewedProfile(string? modelId) =>
        ReviewedProfiles.FirstOrDefault(profile => profile.Id == modelId);

    // Endpoint IDs travel as path segments to fal.run, so every segment must be
    // a plain identifier: no dot segments, escaped separators, queries or fragments.
    public static bool IsEndpointId(string? value) => value is { Length: > 0 and <= 256 } &&
        value.Split('/').All(segment => segment is not "." and not ".." && ServerModelProfile.IsIdentifier(segment));

    internal static ModelCapabilities Capabilities(FalBinding binding)
    {
        if (ReviewedProfile(binding.EndpointId) is { } reviewed)
            return reviewed;
        return new()
        {
            Id = binding.EndpointId,
            Version = binding.Version,
            DisplayName = binding.DisplayName,
            SupportsPrompt = true,
            SupportsPadding = true,
            SupportsResampling = true,
            AcceptedPasses = [PassKind.Reference],
            Resolution = binding.Limits
        };
    }

    // Bounded diagnostics from the last full discovery: endpoint IDs with their rejection reasons.
    internal IReadOnlyList<FalRejection> LastRejections { get; private set; } = [];

    public FalImageProvider(string providerId, string apiKey, IImageProcessor images,
        string? modelId = null, HttpMessageHandler? handler = null)
    {
        if (!ServerModelProfile.IsIdentifier(providerId) || (modelId is not null && !IsEndpointId(modelId)))
            throw new ArgumentException("Choose a supported fal.ai image model.");
        if (string.IsNullOrEmpty(apiKey) || apiKey.Length > 4096 || apiKey.Any(c => c < 33 || c > 126))
            throw new ArgumentException("Enter a valid fal API key.");
        this.providerId = providerId;
        this.apiKey = apiKey;
        selected = modelId;
        this.images = images;
        client = handler is null ? new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) : new(handler);
        client.Timeout = TimeSpan.FromMinutes(5);
        // fal keys contain a colon. AuthenticationHeaderValue's parameter parser expects a token.
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Key " + apiKey);
        // The public catalogue is queried without credentials.
        publicClient = handler is null ? new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) : new(handler);
        publicClient.Timeout = TimeSpan.FromMinutes(5);
    }

    public async Task<ProviderCapabilities> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (selected is { } endpointId)
            {
                // A selected endpoint resolves just that ID for a render
                // preflight; the connection's full list comes from Settings' refresh.
                binding = await FalCatalogue.ResolveAsync(publicClient, client, endpointId, cancellationToken).ConfigureAwait(false);
                return SingleModelCapabilities(binding);
            }
            var discovery = await FalCatalogue.DiscoverAsync(publicClient, client, cancellationToken).ConfigureAwait(false);
            LastRejections = discovery.Rejections.Take(MaximumTrackedRejections).ToArray();
            if (discovery.Models.Count == 0)
                throw new ProviderException("modelUnavailable", "fal.ai did not list any supported image editors.");
            return new()
            {
                ProviderId = providerId, CapabilityRevision = CapabilityRevision, Models = discovery.Models,
                MaximumImageBytes = MaximumInputBytes, MaximumDecodedPixels = discovery.Models.Max(model => model.Resolution.MaxPixels)
            };
        }
        catch (ProviderException)
        {
            throw;
        }
        catch (JsonException)
        {
            throw new ProviderException("invalidResponse", "fal.ai returned an invalid response.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException("connectionLost", "Could not check the fal.ai connection. Check your network and API key.");
        }
    }

    private ProviderCapabilities SingleModelCapabilities(FalBinding resolved)
    {
        var model = Capabilities(resolved);
        return new()
        {
            ProviderId = providerId, CapabilityRevision = CapabilityRevision, Models = [model],
            MaximumImageBytes = MaximumInputBytes, MaximumDecodedPixels = model.Resolution.MaxPixels
        };
    }

    public Task<ProviderResult> RenderAsync(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, IProgress<ProviderProgress>? progress = null, CancellationToken cancellationToken = default)
        => RenderPreparedAsync(scene, assets, intent, plan, null, progress, cancellationToken);

    public async Task<ProviderResult> RenderPreparedAsync(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, byte[]? preparedReference, IProgress<ProviderProgress>? progress = null,
        CancellationToken cancellationToken = default, byte[]? preparedDepth = null, int? seed = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (selected is null) throw new ArgumentException("Choose a fal.ai model first.");
        var active = binding ?? LegacyBinding(selected);
        if (active is null)
            throw new ProviderException("modelUnavailable", "The selected fal.ai image model was not verified for this connection. Preview again before rendering.");
        if (!active.UseDepth && (preparedDepth is not null || seed is not null))
            throw new ArgumentException("This fal.ai model does not accept depth guidance or a fixed seed.");
        var prepared = GatewayImageEdit.Prepare(scene, assets, intent, plan, preparedReference,
            active.Limits, MaximumInputBytes, images, progress);
        var payload = new Dictionary<string, object> { ["prompt"] = intent.EffectivePrompt };
        if (active.SendImageSize)
            payload["image_size"] = new { width = plan.Native.Width, height = plan.Native.Height };
        if (active.SendNumImages)
        {
            payload["num_images"] = 1;
            payload["output_format"] = "png";
            payload["sync_mode"] = true;
        }
        var image = PngPrefix + Convert.ToBase64String(prepared);
        if (active.Kind == FalAdapterKind.SingleReference)
        {
            payload["image_url"] = image;
            if (active.UseStrength)
                payload["strength"] = 0.60;
        }
        else
            payload["image_urls"] = new[] { image };
        if (seed is not null) payload["seed"] = seed.Value;
        // A depth test must supply a separately prepared, aligned RGB map. Saved Rhino layers stay local by default.
        if (preparedDepth is not null)
        {
            if (preparedDepth.LongLength + prepared.LongLength > MaximumInputBytes || PngHeader.Read(preparedDepth) != plan.Native)
                throw new ArgumentException("The prepared depth map must match the image canvas and fit the upload limit.");
            payload["easycontrols"] = new[] { new { control_method_url = "depth", image_control_type = "spatial",
                image_url = PngPrefix + Convert.ToBase64String(preparedDepth) } };
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Origin, active.EndpointId)) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-Fal-Store-IO", "0");
        request.Headers.Add("X-App-Fal-Disable-Fallback", "true");
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new("generating"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw await ReadRenderRejectionAsync(response, intent.EffectivePrompt, deadline.Token).ConfigureAwait(false);
            var body = await GatewayImageEdit.ReadJson(response, 45L * 1024 * 1024, deadline.Token).ConfigureAwait(false);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("images", out var results) ||
                results.ValueKind != JsonValueKind.Array || results.GetArrayLength() != 1 || results[0].ValueKind != JsonValueKind.Object ||
                !results[0].TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String ||
                url.GetString() is not { } value || !value.StartsWith(PngPrefix, StringComparison.OrdinalIgnoreCase))
                throw new ProviderException("invalidResult", "fal.ai did not return one inline PNG. Check usage before retrying.");
            var png = Convert.FromBase64String(value[PngPrefix.Length..]);
            return GatewayImageEdit.Complete(scene, intent, plan, providerId, active.EndpointId, png, images, progress,
                preparedDepth is null ? $"fal.ai {active.DisplayName} edit" : "fal.ai FLUX image edit with depth", preparedDepth is not null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        { throw new ProviderException("generationUnconfirmed", "Stopped waiting for fal.ai. The request may still finish and be charged. No automatic retry was made."); }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        { throw new ProviderException("invalidResult", "fal.ai returned an invalid image. Check usage before retrying."); }
    }

    private async Task<ProviderException> ReadRenderRejectionAsync(HttpResponseMessage response, string prompt, CancellationToken ct)
    {
        string? errorType = ErrorHeader(response, "X-Fal-Error-Type");
        string? requestId = ErrorHeader(response, "X-Fal-Request-Id");
        string? detail = null;
        // The status and headers are useful even when the error body is missing or slow.
        using var bodyDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bodyDeadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var body = await GatewayImageEdit.ReadJson(response, 8 * 1024, bodyDeadline.Token).ConfigureAwait(false);
            errorType ??= Identifier(ErrorString(body, "error_type")) ?? Identifier(ErrorString(body, "type"));
            detail = ErrorString(body, "detail");
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("detail", out var validation)
                && validation.ValueKind == JsonValueKind.Array && validation.GetArrayLength() > 0)
            {
                errorType ??= Identifier(ErrorString(validation[0], "type"));
                detail = ErrorString(validation[0], "msg");
            }
        }
        catch (Exception ex) when (ex is ProviderException or JsonException or IOException or HttpRequestException or OperationCanceledException)
        {
            // A malformed or unavailable body must not hide the HTTP refusal.
        }

        var lines = new List<string> { $"fal.ai HTTP {(int)response.StatusCode}" };
        if (errorType is not null) lines.Add($"Error type: {errorType}");
        if (requestId is not null) lines.Add($"Request ID: {requestId}");
        // Only fal's documented message fields reach the panel. Keep echoed
        // request content and the full response out of the technical disclosure.
        if (detail is not null && !detail.Contains(apiKey, StringComparison.Ordinal)
            && !detail.Contains("data:", StringComparison.OrdinalIgnoreCase)
            && (prompt.Length == 0 || !detail.Contains(prompt, StringComparison.Ordinal)))
        {
            string safeDetail = new string(detail.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            if (safeDetail.Length != 0)
                lines.Add(safeDetail.Length <= 512 ? safeDetail : safeDetail[..512] + "…");
        }

        string message = response.StatusCode == HttpStatusCode.TooManyRequests
            ? "fal.ai limited this request. See Technical details for its response."
            : GatewayImageEdit.RejectionMessage(response.StatusCode);
        return new ProviderException("gatewayRejected", message) { TechnicalDetails = string.Join("\n", lines) };
    }

    private string? ErrorHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? Identifier(values.FirstOrDefault()) : null;

    private string? Identifier(string? value) =>
        value is { Length: > 0 and <= 128 } && !value.Contains(apiKey, StringComparison.Ordinal)
            && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ? value : null;

    private static string? ErrorString(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    // Reviewed profiles render from their compiled capabilities without a
    // discovery request; every other endpoint must resolve through discovery first.
    private static FalBinding? LegacyBinding(string endpointId)
    {
        if (ReviewedProfile(endpointId) is not { } profile)
            return null;
        bool flux = endpointId == ModelId;
        return new(endpointId, profile.DisplayName,
            flux ? FalAdapterKind.SingleReference : FalAdapterKind.ReferenceList,
            profile.Resolution, UseStrength: flux, UseDepth: flux, SendImageSize: true, SendNumImages: true, Version: profile.Version);
    }

    public void Dispose()
    {
        client.Dispose();
        publicClient.Dispose();
    }
}
