using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VisoLoom.Providers;
using VisoLoom.Tests;
using Xunit;

namespace VisoLoom.Protocol.Tests;

public sealed class LayerSeparationTests
{
    // Only the header is read before handing a layer to the host decoder.
    private static byte[] Overlay()
    {
        var bytes = SceneFixture.Png;
        bytes[25] = 6;
        return bytes;
    }

    private static object GoogleReply(byte[] overlay) => new
    {
        candidates = new[] { new
        {
            finishReason = "STOP",
            content = new
            {
                parts = new object[]
                {
                    new { thought = true, inlineData = new { mimeType = "image/png", data = SceneFixture.Png } },
                    new { inlineData = new { mimeType = "image/png", data = SceneFixture.Png } },
                    new { text = "next layer" },
                    new { inlineData = new { mimeType = "image/png", data = overlay } }
                }
            }
        } }
    };

    private static object SeedReply(int right) => new
    {
        data = new object[]
        {
            new { layer = new { z_index = 1, name = "Timber", bounding_box = new { absolute = new[] { 1, 0, right, 1 } } },
                media_type = "image/png", b64_json = Overlay() },
            new { layer = new { z_index = 0 }, media_type = "image/png", b64_json = SceneFixture.Png }
        }
    };

    [Fact]
    public async Task GoogleRequestsIndependentLayersAndSkipsThoughtImages()
    {
        using var handler = new Reply(GoogleReply(Overlay()));
        var layers = await LayerSeparation.RequestAsync("sample", SceneFixture.Png, true, default, handler);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-nano-banana-3:generateContent", handler.Url);
        Assert.Equal("sample", handler.GoogleKey);
        Assert.Null(handler.RouterKey);
        var parts = handler.Body.GetProperty("contents")[0].GetProperty("parts");
        Assert.Equal(SceneFixture.Png, parts[0].GetProperty("inlineData").GetProperty("data").GetBytesFromBase64());
        Assert.Contains("transparent", parts[1].GetProperty("text").GetString());
        Assert.Equal(2, layers.Count);
        Assert.Equal(Overlay(), layers[1].Data);
        Assert.Equal(0, layers[1].Width);
    }

    [Fact]
    public async Task SeedUsesPinnedRouteAndPlacesScaledCropsInStackOrder()
    {
        using var handler = new Reply(SeedReply(2));
        var layers = await LayerSeparation.RequestAsync("sample", SceneFixture.Png, false, default, handler);
        Assert.Equal("https://openrouter.ai/api/v1/images", handler.Url);
        Assert.Null(handler.GoogleKey);
        Assert.Equal("sample", handler.RouterKey);
        var provider = handler.Body.GetProperty("provider");
        Assert.False(provider.GetProperty("allow_fallbacks").GetBoolean());
        var seed = provider.GetProperty("options").GetProperty("seed");
        Assert.True(seed.GetProperty("layer_decomposition").GetBoolean());
        Assert.Equal(6, seed.GetProperty("layer_decomposition_options").GetProperty("max_images").GetInt32());
        Assert.Equal("Background", layers[0].Name);
        var top = layers[1];
        Assert.Equal(("Timber", 1, 0, 1, 1), (top.Name, top.X, top.Y, top.Width, top.Height));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsOpaqueOverlaysAndOutOfBoundsCropsWithoutRetry(bool google)
    {
        using var handler = new Reply(google ? GoogleReply(SceneFixture.Png) : SeedReply(3));
        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            LayerSeparation.RequestAsync("sample", SceneFixture.Png, google, default, handler));
        Assert.Equal("invalidLayers", error.Code);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task CancelledRequestDoesNotSendImage()
    {
        using var handler = new Reply(SeedReply(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LayerSeparation.RequestAsync("sample", SceneFixture.Png, false, new CancellationToken(true), handler));
        Assert.Equal(0, handler.Calls);
    }

    private sealed class Reply(object data) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Url { get; private set; }
        public string? GoogleKey { get; private set; }
        public string? RouterKey { get; private set; }
        public JsonElement Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Url = request.RequestUri?.AbsoluteUri;
            GoogleKey = request.Headers.TryGetValues("x-goog-api-key", out var keys) ? keys.Single() : null;
            RouterKey = request.Headers.Authorization?.Parameter;
            Body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };
        }
    }
}
