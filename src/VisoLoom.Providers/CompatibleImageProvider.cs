using System.Net.Http.Headers;
using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

/// <summary>Single-reference multipart edits against an explicitly configured OpenAI-compatible API.</summary>
public sealed class CompatibleImageProvider : IRenderProvider
{
    public static Uri LangdockBase { get; } = new("https://gateway.langdock.com/v1/");
    public static Uri LangdockUsBase { get; } = new("https://gateway.langdock.com/us/v1/");
    public const long MaximumInputBytes = OpenAiImageProvider.MaximumInputBytes;
    private readonly string providerId;
    private readonly string? modelId;
    private readonly string? manualModelId;
    private readonly bool langdock;
    private readonly HttpClient client;
    private readonly IImageProcessor images;
    private readonly string serviceName;

    public static Uri NormalizeBase(Uri apiBase)
    {
        if (!apiBase.IsAbsoluteUri || apiBase.Scheme != Uri.UriSchemeHttps || apiBase.Host.Length == 0 ||
            apiBase.UserInfo.Length != 0 || apiBase.Query.Length != 0 || apiBase.Fragment.Length != 0)
            throw new ArgumentException("Enter an HTTPS API base URL without credentials, a query or a fragment.");
        return new Uri(apiBase.AbsoluteUri.TrimEnd('/') + "/");
    }

    public static bool IsModelId(string? id) => id is { Length: > 0 and < 128 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':' or '+' or '@' or '/');

    public CompatibleImageProvider(string providerId, Uri apiBase, string apiKey, IImageProcessor images,
        string? modelId = null, string? manualModelId = null, HttpMessageHandler? handler = null)
    {
        if (manualModelId == "") manualModelId = null;
        if (!ServerModelProfile.IsIdentifier(providerId) || modelId is not null && !IsModelId(modelId) ||
            manualModelId is not null && !IsModelId(manualModelId))
            throw new ArgumentException("Enter a valid model identifier.");
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length > 4096 || apiKey.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new ArgumentException("Enter a valid API key in Settings.");
        this.providerId = providerId;
        this.modelId = modelId;
        this.manualModelId = manualModelId;
        this.images = images;
        Uri normalized = NormalizeBase(apiBase);
        langdock = normalized == LangdockBase || normalized == LangdockUsBase;
        serviceName = langdock ? "Langdock" : "The connected service";
        client = handler is null ? new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) : new(handler);
        client.BaseAddress = normalized;
        client.Timeout = TimeSpan.FromMinutes(5);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
    }

    public static ModelCapabilities EditModel(string id) => new()
    {
        Id = id,
        Version = id,
        DisplayName = id,
        SupportsPrompt = true,
        SupportsPadding = true,
        SupportsResampling = true,
        Resolution = OpenAiImageProvider.FamilyResolution
    };

    // A gateway with explicit operation metadata must advertise image edits.
    // Otherwise the standard GPT Image contract or a user-selected alias is
    // the only evidence for the multipart route.
    private static bool AdvertisesEdits(JsonElement operations) => operations.ValueKind == JsonValueKind.Array &&
        operations.EnumerateArray().Any(operation => operation.ValueKind == JsonValueKind.String &&
            operation.GetString() is "image_edit" or "image_edits" or "image_editing" or "images_edits" or "images/edits" or "images.edit" or "/v1/images/edits");

    private bool CanEdit(JsonElement entry, string id)
    {
        if (entry.TryGetProperty("operations", out var operations))
            return AdvertisesEdits(operations);
        return id == manualModelId || OpenAiImageProvider.IsFamilyModel(id) || id == "chatgpt-image-latest";
    }

    public async Task<ProviderCapabilities> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var response = await client.GetAsync("models", HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            GatewayImageEdit.RequireSuccess(response);
            var body = await GatewayImageEdit.ReadJson(response, 2_097_152, deadline.Token).ConfigureAwait(false);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("data", out var listed) ||
                listed.ValueKind != JsonValueKind.Array || listed.GetArrayLength() > 4096)
                throw new ProviderException("invalidResponse", "The service returned an invalid model list.");
            var available = new List<ModelCapabilities>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in listed.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("id", out var identifier) ||
                    identifier.ValueKind != JsonValueKind.String || identifier.GetString() is not { } id || !IsModelId(id) ||
                    !CanEdit(entry, id) || !seen.Add(id))
                    continue;
                available.Add(EditModel(id));
            }
            if (available.Count == 0)
                throw new ProviderException("modelUnavailable", "No compatible image-editing model was found. Check the models enabled for this connection.");
            return new()
            {
                ProviderId = providerId,
                CapabilityRevision = langdock ? "langdock-image-edits-v1" : "compatible-image-edits-v1",
                Models = available,
                MaximumImageBytes = MaximumInputBytes,
                MaximumDecodedPixels = OpenAiImageProvider.FamilyResolution.MaxPixels
            };
        }
        catch (JsonException)
        {
            throw new ProviderException("invalidResponse", "The service returned an invalid model list.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException("connectionLost", "The service did not respond to the model check. Check the connection in Settings.");
        }
    }

    public Task<ProviderResult> RenderAsync(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, IProgress<ProviderProgress>? progress = null, CancellationToken cancellationToken = default)
        => RenderCoreAsync(scene, assets, intent, plan, null, progress, cancellationToken);

    public Task<ProviderResult> RenderPreparedAsync(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, byte[] preparedReference,
        IProgress<ProviderProgress>? progress = null, CancellationToken cancellationToken = default)
        => RenderCoreAsync(scene, assets, intent, plan, preparedReference, progress, cancellationToken);

    private async Task<ProviderResult> RenderCoreAsync(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, byte[]? preparedReference, IProgress<ProviderProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (modelId is null)
            throw new ArgumentException("Choose an image-editing model first.");
        var prepared = GatewayImageEdit.Prepare(scene, assets, intent, plan, preparedReference,
            EditModel(modelId).Resolution, MaximumInputBytes, images, progress);
        cancellationToken.ThrowIfCancellationRequested();
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(modelId), "model");
        form.Add(new StringContent(intent.EffectivePrompt), "prompt");
        form.Add(new StringContent($"{plan.Native.Width}x{plan.Native.Height}"), "size");
        form.Add(new StringContent("1"), "n");
        if (langdock) form.Add(new StringContent("b64_json"), "response_format");
        var image = new ByteArrayContent(prepared);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(image, "image", "reference.png");
        progress?.Report(new("generating"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "images/edits") { Content = form };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            GatewayImageEdit.RequireSuccess(response);
            var body = await GatewayImageEdit.ReadJson(response, 45L * 1024 * 1024, deadline.Token).ConfigureAwait(false);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Array || data.GetArrayLength() != 1 || data[0].ValueKind != JsonValueKind.Object ||
                !data[0].TryGetProperty("b64_json", out var encoded) || encoded.ValueKind != JsonValueKind.String)
                throw new ProviderException("invalidResult", serviceName + " did not return a single base64 image. Check the model's image-edit support.");
            if (langdock && response.Headers.TryGetValues("ld-model-id", out var returnedModels) &&
                !returnedModels.SequenceEqual([modelId], StringComparer.Ordinal))
                throw new ProviderException("invalidResult", "Langdock returned a different model identifier than the one requested.");
            byte[] png = encoded.GetBytesFromBase64();
            return GatewayImageEdit.Complete(scene, intent, plan, providerId, modelId, png, images, progress,
                langdock ? "Langdock reference-image edit" : "OpenAI-compatible reference-image edit");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new ProviderException("generationUnconfirmed", "Stopped waiting for the connected service. The request may still finish and be charged. No automatic retry was made.");
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            throw new ProviderException("invalidResult", "The service returned an invalid or unsupported image response. No automatic retry was made.");
        }
    }

    public void Dispose() => client.Dispose();
}
