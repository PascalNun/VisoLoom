using System.Net;
using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

// Bottom to top. Zero width and height mean the full background canvas.
public sealed record LayerImage(string Name, byte[] Data, int X, int Y, int Width, int Height);

public static class LayerSeparation
{
    private const int MaxLayers = 6;
    private const string Prompt = "Decompose this existing image into up to six separate raster images, back to front. " +
        "First return an opaque clean background with ground shadows. Then separate the main visible elements " +
        "as individual transparent PNG layers. Preserve their original appearance, framing, shadows and position. " +
        "Keep overlapping objects separate. No labels or contact sheets.";

    public static Task<IReadOnlyList<LayerImage>> GoogleAsync(string key, byte[] png, CancellationToken token) =>
        RequestAsync(key, png, true, token);

    public static Task<IReadOnlyList<LayerImage>> OpenRouterAsync(string key, byte[] png, CancellationToken token) =>
        RequestAsync(key, png, false, token);

    internal static async Task<IReadOnlyList<LayerImage>> RequestAsync(string key, byte[] png, bool google,
        CancellationToken token, HttpMessageHandler? handler = null)
    {
        token.ThrowIfCancellationRequested();
        string provider = google ? "Google" : "OpenRouter";
        if (string.IsNullOrWhiteSpace(key) || key.Length > 4096 || key.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new ArgumentException($"Check the {provider} API key in Settings.");
        if (png.Length > (google ? GoogleImageProvider.MaximumInputBytes : OpenRouterImageProvider.MaximumInputBytes))
            throw new ArgumentException($"The image exceeds the {provider} upload limit. Choose a smaller render.");
        var size = PngHeader.ReadExport(png);
        using var client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = google ? GoogleImageProvider.Origin : OpenRouterImageProvider.Origin,
            Timeout = TimeSpan.FromMinutes(6),
            MaxResponseContentBufferSize = 64 * 1024 * 1024
        };
        if (google) client.DefaultRequestHeaders.Add("x-goog-api-key", key);
        else client.DefaultRequestHeaders.Authorization = new("Bearer", key);

        string path = google ? "v1beta/models/gemini-nano-banana-3:generateContent" : "images";
        using var content = new ByteArrayContent(google ? GoogleContent(png, size) : OpenRouterContent(png));
        content.Headers.ContentType = new("application/json");
        try
        {
            using var response = await client.PostAsync(path, content, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string message = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"Check the {provider} API key and model access in Settings.",
                    HttpStatusCode.PaymentRequired or HttpStatusCode.TooManyRequests => $"Check your {provider} credits and usage limits.",
                    _ => $"{provider} rejected layer separation (HTTP {(int)response.StatusCode})."
                };
                throw new ProviderException("separationRejected", message);
            }
            var body = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            return google ? GoogleLayers(doc.RootElement, token) : SeedLayers(doc.RootElement, token);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            throw new ProviderException("connectionLost", $"{provider} did not complete the transfer.");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw InvalidLayers();
        }
    }

    private static byte[] GoogleContent(byte[] png, PixelSize size)
    {
        var config = new Dictionary<string, string> { ["imageSize"] = "1K" };
        foreach (var (ratio, value) in GoogleImageProvider.DocumentedRatios)
            if (ResolutionPlanner.KeepsLinkedAspect(ratio, size)) config["aspectRatio"] = value;
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            contents = new[] { new { role = "user", parts = new object[]
            {
                new { inlineData = new { mimeType = "image/png", data = png } },
                new { text = Prompt + " Return all layers at the same canvas size, aligned at the origin." }
            } } },
            generationConfig = new { responseModalities = new[] { "TEXT", "IMAGE" }, imageConfig = config }
        });
    }

    private static byte[] OpenRouterContent(byte[] png) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        model = "bytedance-seed/seedream-5-5", prompt = Prompt, resolution = "1K", response_format = "b64_json",
        input_references = new[] { new { type = "image_url", image_url = new { url = "data:image/png;base64," + Convert.ToBase64String(png) } } },
        provider = new
        {
            only = new[] { "seed" }, allow_fallbacks = false,
            options = new { seed = new { layer_decomposition = true, layer_decomposition_options = new { max_images = MaxLayers } } }
        }
    });

    private static List<LayerImage> GoogleLayers(JsonElement root, CancellationToken token)
    {
        var candidate = root.GetProperty("candidates").EnumerateArray().Single();
        if (candidate.GetProperty("finishReason").GetString() != "STOP") throw InvalidLayers();
        var layers = new List<LayerImage>();
        PixelSize canvas = default;
        foreach (var part in candidate.GetProperty("content").GetProperty("parts").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (part.TryGetProperty("thought", out var thought) && thought.GetBoolean()) continue;
            if (!part.TryGetProperty("inlineData", out var image)) continue;
            if (layers.Count == MaxLayers) throw InvalidLayers();
            var bytes = image.GetProperty("data").GetBytesFromBase64();
            var size = CheckImage(bytes, image.GetProperty("mimeType").GetString(), layers.Count == 0);
            if (layers.Count == 0) canvas = size;
            if (size != canvas) throw InvalidLayers();
            layers.Add(new(layers.Count == 0 ? "Background" : $"Layer {layers.Count}", bytes, 0, 0, 0, 0));
        }
        return layers.Count >= 2 ? layers : throw InvalidLayers();
    }

    private static List<LayerImage> SeedLayers(JsonElement root, CancellationToken token)
    {
        var data = root.GetProperty("data");
        if (data.GetArrayLength() is < 2 or > MaxLayers) throw InvalidLayers();
        var layers = new List<LayerImage>();
        PixelSize canvas = default;
        foreach (var row in data.EnumerateArray().OrderBy(item => item.GetProperty("layer").GetProperty("z_index").GetInt32()))
        {
            token.ThrowIfCancellationRequested();
            var layer = row.GetProperty("layer");
            if (layer.GetProperty("z_index").GetInt32() != layers.Count) throw InvalidLayers();
            var bytes = row.GetProperty("b64_json").GetBytesFromBase64();
            var size = CheckImage(bytes, row.GetProperty("media_type").GetString(), layers.Count == 0);
            if (layers.Count == 0)
            {
                canvas = size;
                layers.Add(new("Background", bytes, 0, 0, 0, 0));
                continue;
            }
            // Seed returns separately scaled crops. The absolute edges refer to the base image.
            var bounds = layer.GetProperty("bounding_box").GetProperty("absolute");
            if (bounds.GetArrayLength() != 4) throw InvalidLayers();
            int x = bounds[0].GetInt32(), y = bounds[1].GetInt32(), right = bounds[2].GetInt32(), bottom = bounds[3].GetInt32();
            if (x < 0 || y < 0 || right <= x || bottom <= y || right > canvas.Width || bottom > canvas.Height)
                throw InvalidLayers();
            string? name = layer.TryGetProperty("name", out var label) ? label.GetString()?.Trim() : null;
            if (name is not { Length: > 0 and <= 100 } || name.Any(char.IsControl)) name = $"Layer {layers.Count}";
            layers.Add(new(name, bytes, x, y, right - x, bottom - y));
        }
        return layers;
    }

    private static PixelSize CheckImage(byte[] bytes, string? mime, bool background)
    {
        if (mime != "image/png" && !(background && mime == "image/jpeg")) throw InvalidLayers();
        var size = OpenRouterImageProvider.ReadNativeSize(bytes, mime);
        if (size.Pixels > 4_194_304 || !background && bytes[25] != 6) throw InvalidLayers();
        return size;
    }

    private static ProviderException InvalidLayers() => new("invalidLayers",
        "The provider did not return a usable stack of transparent layers.");
}
