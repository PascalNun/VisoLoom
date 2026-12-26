using System.Net.Http.Json;
using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

public sealed class FalImageProvider : IRenderProvider
{
    public const string ModelId = "fal-ai/flux-general/image-to-image";
    public static Uri Origin { get; } = new("https://fal.run/");
    private const long MaximumInputBytes = 8 * 1024 * 1024;
    private const string PngPrefix = "data:image/png;base64,";
    private readonly string providerId;
    private readonly string? modelId;
    private readonly HttpClient client;
    private readonly IImageProcessor images;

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

    public FalImageProvider(string providerId, string apiKey, IImageProcessor images,
        string? modelId = null, HttpMessageHandler? handler = null)
    {
        if (!ServerModelProfile.IsIdentifier(providerId) || modelId is not (null or ModelId))
            throw new ArgumentException("Choose a supported fal.ai image model.");
        if (string.IsNullOrEmpty(apiKey) || apiKey.Length > 4096 || apiKey.Any(c => c < 33 || c > 126))
            throw new ArgumentException("Enter a valid fal API key.");
        this.providerId = providerId;
        this.modelId = modelId;
        this.images = images;
        client = handler is null ? new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) : new(handler);
        client.Timeout = TimeSpan.FromMinutes(5);
        // fal keys contain a colon. AuthenticationHeaderValue's parameter parser expects a token.
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Key " + apiKey);
    }

    public async Task<ProviderCapabilities> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            // The public model catalogue cannot verify credentials. Pricing requires a key and runs no inference.
            using var response = await client.GetAsync("https://api.fal.ai/v1/models/pricing?endpoint_id=" + ModelId,
                HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            GatewayImageEdit.RequireSuccess(response);
            var body = await GatewayImageEdit.ReadJson(response, 65536, deadline.Token).ConfigureAwait(false);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("prices", out var prices) ||
                prices.ValueKind != JsonValueKind.Array || !prices.EnumerateArray().Any(item =>
                    item.ValueKind == JsonValueKind.Object && item.TryGetProperty("endpoint_id", out var id) &&
                    id.ValueKind == JsonValueKind.String && id.ValueEquals(ModelId)))
                throw new ProviderException("modelUnavailable", "fal.ai did not list pricing for the supported FLUX image editor.");
            return new()
            {
                ProviderId = providerId, CapabilityRevision = "fal-flux-general-v1", Models = [Model],
                MaximumImageBytes = MaximumInputBytes, MaximumDecodedPixels = Model.Resolution.MaxPixels
            };
        }
        catch (JsonException)
        { throw new ProviderException("invalidResponse", "fal.ai returned an invalid pricing response."); }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        { throw new ProviderException("connectionLost", "Could not check the fal.ai connection. Check your network and API key."); }
    }

    public Task<ProviderResult> RenderAsync(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, IProgress<ProviderProgress>? progress = null, CancellationToken cancellationToken = default)
        => RenderPreparedAsync(scene, assets, intent, plan, null, progress, cancellationToken);

    public async Task<ProviderResult> RenderPreparedAsync(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, byte[]? preparedReference, IProgress<ProviderProgress>? progress = null,
        CancellationToken cancellationToken = default, byte[]? preparedDepth = null, int? seed = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (modelId is null) throw new ArgumentException("Choose a fal.ai model first.");
        var prepared = GatewayImageEdit.Prepare(scene, assets, intent, plan, preparedReference,
            Model.Resolution, MaximumInputBytes, images, progress);
        var payload = new Dictionary<string, object>
        {
            ["prompt"] = intent.EffectivePrompt,
            ["image_url"] = PngPrefix + Convert.ToBase64String(prepared),
            ["image_size"] = new { width = plan.Native.Width, height = plan.Native.Height },
            ["strength"] = 0.60, ["num_images"] = 1, ["output_format"] = "png", ["sync_mode"] = true
        };
        if (seed is not null) payload["seed"] = seed.Value;
        // A depth test must supply a separately prepared, aligned RGB map. Saved Rhino layers stay local by default.
        if (preparedDepth is not null)
        {
            if (preparedDepth.LongLength + prepared.LongLength > MaximumInputBytes || PngHeader.Read(preparedDepth) != plan.Native)
                throw new ArgumentException("The prepared depth map must match the image canvas and fit the upload limit.");
            payload["easycontrols"] = new[] { new { control_method_url = "depth", image_control_type = "spatial",
                image_url = PngPrefix + Convert.ToBase64String(preparedDepth) } };
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Origin, ModelId)) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-Fal-Store-IO", "0");
        request.Headers.Add("X-App-Fal-Disable-Fallback", "true");
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new("generating"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            GatewayImageEdit.RequireSuccess(response);
            var body = await GatewayImageEdit.ReadJson(response, 45L * 1024 * 1024, deadline.Token).ConfigureAwait(false);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("images", out var results) ||
                results.ValueKind != JsonValueKind.Array || results.GetArrayLength() != 1 || results[0].ValueKind != JsonValueKind.Object ||
                !results[0].TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String ||
                url.GetString() is not { } value || !value.StartsWith(PngPrefix, StringComparison.OrdinalIgnoreCase))
                throw new ProviderException("invalidResult", "fal.ai did not return one inline PNG. Check usage before retrying.");
            var png = Convert.FromBase64String(value[PngPrefix.Length..]);
            return GatewayImageEdit.Complete(scene, intent, plan, providerId, modelId, png, images, progress,
                preparedDepth is null ? "fal.ai FLUX image edit" : "fal.ai FLUX image edit with depth", preparedDepth is not null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        { throw new ProviderException("generationUnconfirmed", "Stopped waiting for fal.ai. The request may still finish and be charged. No automatic retry was made."); }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        { throw new ProviderException("invalidResult", "fal.ai returned an invalid image. Check usage before retrying."); }
    }

    public void Dispose() => client.Dispose();
}
