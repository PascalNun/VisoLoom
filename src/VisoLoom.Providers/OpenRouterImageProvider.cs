using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

/// <summary>One image-reference edit through OpenRouter's dedicated Image API.</summary>
public sealed class OpenRouterImageProvider : IRenderProvider
{
    public static Uri Origin { get; } = new("https://openrouter.ai/api/v1/");
    public const long MaximumInputBytes = 14L * 1024 * 1024;
    private const long MaximumOutputBytes = 32L * 1024 * 1024;
    private const long MaximumExportBytes = 64L * 1024 * 1024;
    private readonly string providerId;
    private readonly string? modelId;
    private readonly IImageProcessor images;
    private readonly HttpClient client;
    private ProviderCapabilities? discovered;

    public OpenRouterImageProvider(string providerId, string apiKey, IImageProcessor images,
        string? modelId = null, HttpMessageHandler? handler = null)
    {
        if (!ServerModelProfile.IsIdentifier(providerId) || modelId is not null && !IsModelId(modelId))
            throw new ArgumentException("Choose a valid OpenRouter model.");
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length > 4096 || apiKey.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new ArgumentException("Enter a valid OpenRouter API key in Settings.");
        this.providerId = providerId;
        this.modelId = modelId;
        this.images = images;
        client = handler is null ? new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) : new(handler);
        client.BaseAddress = Origin;
        client.Timeout = TimeSpan.FromMinutes(10);
        client.DefaultRequestHeaders.Authorization = new("Bearer", apiKey);
    }

    public static bool IsModelId(string? value) => value is { Length: > 2 and < 128 } &&
        value.Split('/') is [var author, var slug] && ServerModelProfile.IsIdentifier(author) &&
        ServerModelProfile.IsIdentifier(slug) && author is not ("." or "..") && slug is not ("." or "..");

    public async Task<ProviderCapabilities> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            // The image catalogue is public; authenticate the actual inference key first.
            var key = await GetJsonAsync("key", 128 * 1024, timeout.Token).ConfigureAwait(false);
            if (Property(key, "data").ValueKind != JsonValueKind.Object)
                throw new ProviderException("invalidResponse", "OpenRouter returned an invalid key check.");
            var body = await GetJsonAsync("images/models", 4 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
            var rows = Property(body, "data");
            if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 1024)
                throw new ProviderException("invalidResponse", "OpenRouter returned an invalid model list.");
            var available = new List<ModelCapabilities>();
            foreach (var row in rows.EnumerateArray())
            {
                string? id = String(row, "id");
                var parameters = Property(row, "supported_parameters");
                if (!IsModelId(id) || !HasModality(row, "text") || !HasModality(row, "image") ||
                    !AcceptsReference(parameters) || !AcceptsRaster(parameters) || !AcceptsOneOutput(parameters))
                    continue;
                var ratios = Ratios(parameters).Select(r => r.Size).Distinct().ToArray();
                if (ratios.Length == 0) continue;
                string? name = String(row, "name");
                available.Add(new()
                {
                    Id = id!, Version = id!,
                    DisplayName = name is { Length: > 0 and <= 128 } && !name.Any(char.IsControl) ? name : id!,
                    SupportsPrompt = true, SupportsPadding = true, SupportsResampling = true,
                    // The plan preserves a provider-supported aspect; the actual pixel count
                    // follows the model's 1K tier (or documented default) and is checked on return.
                    Resolution = new() { IsKnown = true, MinEdge = 256, MaxEdge = 1536, MinPixels = 65_536,
                        MaxPixels = 2_359_296, DimensionMultiple = 16, AllowUpscaling = true,
                        AllowFractionalSampling = true, AllowedRatios = ratios }
                });
            }
            var models = available.DistinctBy(m => m.Id).ToArray();
            if (models.Length == 0)
                throw new ProviderException("modelUnavailable", "OpenRouter did not list an image-reference model with a supported canvas.");
            return discovered = new() { ProviderId = providerId, CapabilityRevision = "openrouter-images-1",
                Models = models, MaximumImageBytes = MaximumInputBytes, MaximumDecodedPixels = 2_359_296 };
        }
        catch (JsonException)
        {
            throw new ProviderException("invalidResponse", "OpenRouter returned invalid model or key information.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new ProviderException("connectionLost", "Could not reach OpenRouter. Check the connection and try again.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException("connectionLost", "OpenRouter did not respond to the connection check.");
        }
    }

    public Task<ProviderResult> RenderAsync(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, IProgress<ProviderProgress>? progress = null, CancellationToken cancellationToken = default)
        => RenderCoreAsync(scene, assets, intent, plan, null, progress, cancellationToken);

    public Task<ProviderResult> RenderPreparedAsync(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, byte[] preparedReference, IProgress<ProviderProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => RenderCoreAsync(scene, assets, intent, plan, preparedReference, progress, cancellationToken);

    private async Task<ProviderResult> RenderCoreAsync(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, byte[]? preparedReference, IProgress<ProviderProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (modelId is null) throw new ArgumentException("Select an OpenRouter image model before rendering.");
        var caps = discovered ?? await DiscoverAsync(cancellationToken).ConfigureAwait(false);
        var model = caps.Models.SingleOrDefault(m => m.Id == modelId)
            ?? throw new ProviderException("modelUnavailable", "The selected OpenRouter model is no longer available. Refresh models in Settings.");
        if (SceneValidator.Validate(scene).Count != 0 || assets.Count != 1 || !assets.TryGetValue("reference.png", out var source))
            throw new ArgumentException("A valid scene and one reference PNG are required.");
        var reference = scene.Passes.Single(p => p.Kind == PassKind.Reference && p.Status == PassStatus.Available);
        if (source.LongLength > MaximumOutputBytes || reference.ByteCount != source.LongLength ||
            reference.Sha256 != ContentDigest.Sha256(source) || PngHeader.Read(source) != scene.Frame)
            throw new ArgumentException("The reference image does not match the captured scene.");
        var expected = ResolutionPlanner.KeepsLinkedAspect(scene.Frame, intent.RequestedOutput)
            ? ResolutionPlanner.Plan(scene.Frame, intent.RequestedOutput, model.Resolution)
            : ResolutionPlanner.PlanFreeFrame(scene.Frame, intent.RequestedOutput, model.Resolution);
        if (plan != expected) throw new ArgumentException("The image plan differs from the model's supported frame plan.");
        if (intent.PreservationObjective != PreservationRules.Objective || !intent.EffectivePrompt.Contains(PreservationRules.Objective, StringComparison.Ordinal) ||
            intent.EffectivePrompt.Length > 32_000)
            throw new ArgumentException("The composed prompt must retain the geometry-preservation objective and fit the model's limit.");
        progress?.Report(new("preparing"));
        byte[] prepared;
        try { prepared = preparedReference ?? images.PrepareReference(source, plan); }
        catch (Exception ex) when (IsImageProcessingFailure(ex))
        { throw new ProviderException("imagePreparationFailed", "Rhino could not prepare the reference image. No image was sent."); }
        if (prepared.LongLength > MaximumInputBytes || PngHeader.Read(prepared) != plan.Native)
            throw new ArgumentException("The prepared reference exceeds the upload limit or has unexpected dimensions.");

        // The catalogue is a union of parameter support across routes. Check the
        // definitive route before sending the source, so no route without edit support is used.
        Route route;
        using (var routeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            routeTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            try { route = await FindRouteAsync(modelId, plan.Native, routeTimeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { throw new ProviderException("connectionLost", "OpenRouter did not respond to the image-route check. No image was sent."); }
        }
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var ct = timeout.Token;
        var payload = new Dictionary<string, object>
        {
            ["model"] = modelId,
            ["prompt"] = intent.EffectivePrompt,
            ["input_references"] = new[] { new { type = "image_url", image_url = new { url = "data:image/png;base64," + Convert.ToBase64String(prepared) } } },
            ["aspect_ratio"] = route.Ratio,
            ["response_format"] = "b64_json",
            ["provider"] = route.Provider is null ? new { allow_fallbacks = false } : (object)new { only = new[] { route.Provider }, allow_fallbacks = false }
        };
        if (route.Format is not null) payload["output_format"] = route.Format;
        if (route.Has1K) payload["resolution"] = "1K";
        if (route.HasCount) payload["n"] = 1;
        byte[] requestBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, "images") { Content = new ByteArrayContent(requestBytes) };
        request.Content.Headers.ContentType = new("application/json");
        progress?.Report(new("generating"));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            RequireSuccess(response);
            var body = await ReadJsonAsync(response, 45L * 1024 * 1024, ct).ConfigureAwait(false);
            var data = Property(body, "data");
            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() != 1 ||
                String(data[0], "b64_json") is not { Length: > 0 } encoded ||
                String(data[0], "media_type") is { } mime && mime is not ("image/png" or "image/jpeg"))
                throw new ProviderException("invalidResult", "OpenRouter did not return one inline raster image. No automatic retry was made.");
            byte[] native = Convert.FromBase64String(encoded);
            if (native.LongLength > MaximumOutputBytes)
                throw new ProviderException("invalidResult", "OpenRouter returned an oversized image.");
            var nativeSize = ReadNativeSize(native, String(data[0], "media_type"));
            if (ResolutionPlanner.ProviderCanvasScale(plan.Native, nativeSize) is null)
                throw new ProviderException("invalidResult", "OpenRouter returned a different image aspect ratio. The frame could not be restored.");
            progress?.Report(new("processing"));
            byte[] final;
            try { final = images.NormalizeResult(native, plan); }
            catch (Exception ex) when (IsImageProcessingFailure(ex))
            { throw new ProviderException("imageNormalizationFailed", "OpenRouter returned an image, but Rhino could not restore its frame. The request may have been charged."); }
            if (final.LongLength > MaximumExportBytes || PngHeader.ReadExport(final) != plan.Final)
                throw new ProviderException("invalidResult", "The generated image could not be restored to the complete Rhino frame.");
            string? servingProvider = SafeHeader(response, "X-Provider-Name");
            var history = new List<string> {
                $"OpenRouter image edit; serving provider {servingProvider ?? route.Provider ?? "unspecified"}; aspect {route.Ratio}; one output",
                $"Prepared canvas {plan.Native.Width}x{plan.Native.Height}; generated {nativeSize.Width}x{nativeSize.Height}; final {plan.Final.Width}x{plan.Final.Height}"
            };
            var cost = Property(Property(body, "usage"), "cost");
            if (cost.ValueKind == JsonValueKind.Number && cost.TryGetDecimal(out decimal dollars) && dollars >= 0)
                history.Add("OpenRouter reported cost: USD " + dollars.ToString(CultureInfo.InvariantCulture));
            return new(final, new()
            {
                ResultId = Guid.NewGuid(), SceneId = scene.SceneId,
                SceneDigest = ContentDigest.Sha256(JsonSerializer.SerializeToUtf8Bytes(scene, WireJson.Options)),
                ProviderId = providerId, ModelId = model.Id, ModelVersion = model.Version, Plan = plan,
                CompletedAt = DateTimeOffset.UtcNow, OutputSha256 = ContentDigest.Sha256(final), OutputByteCount = final.Length,
                NativeOutputSha256 = ContentDigest.Sha256(native), NativeOutputByteCount = native.Length,
                RemoteJobId = SafeHeader(response, "X-Generation-Id"), ConsumedPasses = [PassKind.Reference],
                OmittedPasses = scene.Passes.Where(p => p.Kind != PassKind.Reference).Select(p => p.Kind).ToArray(),
                DisclosedContextFields = intent.DisclosedContextFields,
                ProcessingHistory = history,
                Warnings = [new("generativeGeometry", "Compare the generated image with the source to check geometry preservation.")]
            }) { NativePngBytes = native };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        { throw new ProviderException("generationUnconfirmed", "Stopped waiting for OpenRouter. The request may still finish and be charged. No automatic retry was made."); }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        { throw new ProviderException("invalidResult", "OpenRouter returned an unsupported image response. No automatic retry was made."); }
        finally { Array.Clear(requestBytes); }
    }

    private sealed record Route(string? Provider, string Ratio, string? Format, bool Has1K, bool HasCount);

    private async Task<Route> FindRouteAsync(string id, PixelSize canvas, CancellationToken ct)
    {
        try
        {
            var body = await GetJsonAsync("images/models/" + id + "/endpoints", 1024 * 1024, ct).ConfigureAwait(false);
            var endpoints = Property(body, "endpoints");
            if (String(body, "id") != id || endpoints.ValueKind != JsonValueKind.Array || endpoints.GetArrayLength() > 128)
                throw new ProviderException("invalidResponse", "OpenRouter returned invalid image-route information. No image was sent.");
            foreach (var endpoint in endpoints.EnumerateArray())
            {
                var p = Property(endpoint, "supported_parameters");
                if (String(endpoint, "input_image_role") is { } role && role != "edit" || !HasModality(endpoint, "text") ||
                    !HasModality(endpoint, "image") || !AcceptsReference(p) || !AcceptsRaster(p) || !AcceptsOneOutput(p)) continue;
                var input = Property(p, "input_references");
                if (Int(input, "min_edge", 1) > Math.Min(canvas.Width, canvas.Height) ||
                    Int(input, "max_edge", int.MaxValue) < Math.Max(canvas.Width, canvas.Height) ||
                    Int(input, "max_pixels", int.MaxValue) < canvas.Pixels) continue;
                var ratio = Ratios(p).FirstOrDefault(r => (long)canvas.Width * r.Size.Height == (long)canvas.Height * r.Size.Width);
                if (ratio.Name is null) continue;
                string? tag = String(endpoint, "provider_tag");
                if (tag is null && endpoints.GetArrayLength() != 1 || tag is { } &&
                    (tag.Length > 128 || tag.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.')))) continue;
                var formats = EnumValues(p, "output_format");
                string? format = formats.Contains("png") ? "png" : formats.Contains("jpeg") ? "jpeg" : null;
                return new(tag, ratio.Name, format, EnumValues(p, "resolution").Contains("1K"), Property(p, "n").ValueKind == JsonValueKind.Object);
            }
            throw new ProviderException("modelUnavailable", "No OpenRouter image-edit route supports the selected model and canvas. Refresh the model list in Settings.");
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException)
        { throw new ProviderException("connectionLost", "Could not check the OpenRouter image-edit route. No image was sent."); }
    }

    internal static PixelSize ReadNativeSize(ReadOnlySpan<byte> bytes, string? mime)
    {
        if (mime != "image/jpeg" && bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return PngHeader.Read(bytes);
        if (mime == "image/png" || bytes.Length < 4 || bytes[0] != 0xff || bytes[1] != 0xd8)
            throw new ProviderException("invalidResult", "The provider returned an unsupported image encoding.");
        // Bound the decoded allocation before Rhino's codec sees a JPEG. The
        // frame dimensions are stored in the SOF segment, before scan data.
        int offset = 2;
        while (offset < bytes.Length && bytes[offset++] == 0xff)
        {
            while (offset < bytes.Length && bytes[offset] == 0xff) offset++;
            if (offset >= bytes.Length) break;
            byte marker = bytes[offset++];
            if (marker is 0xd9 or 0xda || offset + 2 > bytes.Length) break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
            if (length < 2 || length > bytes.Length - offset) break;
            if (marker is 0xc0 or 0xc1 or 0xc2 or 0xc3 or 0xc5 or 0xc6 or 0xc7 or 0xc9 or 0xca or 0xcb or 0xcd or 0xce or 0xcf)
            {
                if (length < 8 || bytes[offset + 2] != 8) break;
                var size = new PixelSize(BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 3)..]));
                ResolutionPlanner.ValidateSize(size);
                return size;
            }
            offset += length;
        }
        throw new ProviderException("invalidResult", "The provider returned an invalid JPEG image.");
    }

    private static bool AcceptsReference(JsonElement p)
    {
        var r = Property(p, "input_references");
        return String(r, "type") == "range" && Int(r, "min", int.MaxValue) <= 1 && Int(r, "max", 0) >= 1;
    }
    private static bool AcceptsOneOutput(JsonElement p)
    {
        var n = Property(p, "n");
        return n.ValueKind == JsonValueKind.Undefined ||
            String(n, "type") == "range" && Int(n, "min", int.MaxValue) <= 1 && Int(n, "max", 0) >= 1;
    }
    private static bool AcceptsRaster(JsonElement p) => Property(p, "output_format").ValueKind == JsonValueKind.Undefined ||
        EnumValues(p, "output_format").Any(v => v is "png" or "jpeg");
    private static bool HasModality(JsonElement row, string modality)
    {
        var values = Property(row, "input_modalities");
        return values.ValueKind == JsonValueKind.Array && values.EnumerateArray().Any(v => String(v, "type") == modality);
    }
    private static string[] EnumValues(JsonElement p, string name)
    {
        var descriptor = Property(p, name);
        var values = Property(descriptor, "values");
        return String(descriptor, "type") == "enum" && values.ValueKind == JsonValueKind.Array && values.GetArrayLength() <= 64
            ? values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToArray() : [];
    }
    private static IEnumerable<(PixelSize Size, string Name)> Ratios(JsonElement p)
    {
        foreach (string value in EnumValues(p, "aspect_ratio"))
        {
            if (value.Split(':') is not [var horizontal, var vertical] ||
                !decimal.TryParse(horizontal, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal w) ||
                !decimal.TryParse(vertical, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal h) ||
                w is < 1 or > 32 || h is < 1 or > 32 || w / h is < 0.25m or > 4 ||
                w * 100 != decimal.Truncate(w * 100) || h * 100 != decimal.Truncate(h * 100)) continue;
            int x = (int)(w * 100), y = (int)(h * 100), a = x, b = y;
            while (b != 0) (a, b) = (b, a % b);
            // Keep the 16-pixel grid usable within the preparation budget.
            if (Math.Max(x / a, y / a) <= 32) yield return (new(x / a, y / a), value);
        }
    }
    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;
    private static string? String(JsonElement value, string name) => Property(value, name) is { ValueKind: JsonValueKind.String } p ? p.GetString() : null;
    private static int Int(JsonElement value, string name, int fallback) =>
        Property(value, name) is { ValueKind: JsonValueKind.Number } p && p.TryGetInt32(out int n) ? n : fallback;
    private static string? SafeHeader(HttpResponseMessage response, string name) => response.Headers.TryGetValues(name, out var values) &&
        values.FirstOrDefault() is { Length: > 0 and <= 128 } value && !value.Any(char.IsControl) ? value : null;
    private async Task<JsonElement> GetJsonAsync(string path, long limit, CancellationToken ct)
    {
        using var response = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        RequireSuccess(response);
        return await ReadJsonAsync(response, limit, ct).ConfigureAwait(false);
    }
    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, long limit, CancellationToken ct)
    {
        if (response.Content.Headers.ContentType?.MediaType != "application/json" || response.Content.Headers.ContentLength > limit)
            throw new ProviderException("invalidResponse", "OpenRouter returned an unsupported or oversized response.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var bytes = new MemoryStream();
        byte[] buffer = new byte[81920];
        int count;
        while ((count = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            if (bytes.Length + count > limit) throw new ProviderException("invalidResponse", "OpenRouter returned an oversized response.");
            bytes.Write(buffer, 0, count);
        }
        return SubmissionValidator.Deserialize<JsonElement>(bytes.ToArray());
    }
    private static void RequireSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        string message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "OpenRouter rejected the API key. Check it in Settings.",
            HttpStatusCode.PaymentRequired => "OpenRouter reported insufficient credits or an account budget limit. Check your account.",
            HttpStatusCode.Forbidden => "The OpenRouter account cannot access this route. Check account permissions.",
            HttpStatusCode.TooManyRequests => "OpenRouter reported a rate limit. Check your account before retrying.",
            _ => $"OpenRouter rejected the request (HTTP {(int)response.StatusCode}). No automatic retry was made."
        };
        throw new ProviderException("openrouterRejected", message);
    }
    private static bool IsImageProcessingFailure(Exception ex) => ex is ArgumentException or FormatException or
        InvalidOperationException or NotSupportedException or MissingMethodException or TypeLoadException or
        System.Runtime.InteropServices.ExternalException or IOException;
    public void Dispose() => client.Dispose();
}
