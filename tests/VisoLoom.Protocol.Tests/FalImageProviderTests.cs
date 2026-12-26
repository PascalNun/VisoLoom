using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;
using VisoLoom.Providers;
using VisoLoom.Tests;
using Xunit;

namespace VisoLoom.Protocol.Tests;

public sealed class FalImageProviderTests
{
    private const string ProviderId = "fal-abcd";
    private const string ApiKey = "fixture:key";
    private const string PngPrefix = "data:image/png;base64,";

    private const string SeedreamEditId = "bytedance/seedream/v5.5/edit";
    private const string SeedreamProId = "bytedance/seedream/v5/pro/edit";
    private const string SeedreamFlashId = "bytedance/seedream/v5/flash/edit";

    [Fact]
    public async Task DiscoverySendsKeyHeaderToExactRouteAndReturnsAvailableModelsSeedreamFirst()
    {
        using var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.fal.ai/v1/models/pricing?endpoint_id=" + SeedreamEditId +
                "&endpoint_id=" + SeedreamProId + "&endpoint_id=" + SeedreamFlashId +
                "&endpoint_id=" + FalImageProvider.ModelId, request.RequestUri!.AbsoluteUri);
            // The key contains a colon, so only the raw header value can be asserted.
            Assert.Equal("Key " + ApiKey, Assert.Single(request.Headers.GetValues("Authorization")));
            Assert.Null(request.Content);
            // FLUX is listed first, flash has no price and one endpoint is unsupported; the result is Seedream first.
            return Json(new
            {
                prices = new[]
                {
                    new { endpoint_id = FalImageProvider.ModelId },
                    new { endpoint_id = "acme/unsupported/model" },
                    new { endpoint_id = SeedreamProId },
                    new { endpoint_id = SeedreamEditId }
                }
            });
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), handler: handler);
        var discovered = await provider.DiscoverAsync();
        Assert.Equal(ProviderId, discovered.ProviderId);
        Assert.Equal("fal-editors-v2", discovered.CapabilityRevision);
        Assert.Equal(new[] { SeedreamEditId, SeedreamProId, FalImageProvider.ModelId },
            discovered.Models.Select(model => model.Id).ToArray());
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(SeedreamEditId, 8294400)]
    [InlineData(SeedreamProId, 4624220)]
    [InlineData(SeedreamFlashId, 4624220)]
    public async Task SeedreamUsesOneReferenceAndRejectsFluxControls(string endpoint, int maxPixels)
    {
        var scene = SceneFixture.Create();
        using var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get)
                return Json(new { prices = new[] { new { endpoint_id = endpoint } } });
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://fal.run/" + endpoint, request.RequestUri!.AbsoluteUri);
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var payload = body.RootElement;
            Assert.False(payload.TryGetProperty("image_url", out _));
            Assert.False(payload.TryGetProperty("strength", out _));
            var url = Assert.Single(payload.GetProperty("image_urls").EnumerateArray()).GetString();
            Assert.StartsWith(PngPrefix, url);
            return Json(new { images = new[] { new { url } } });
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(SizedPng(scene.Frame)), endpoint, handler);
        var model = Assert.Single((await provider.DiscoverAsync()).Models);
        Assert.Equal(maxPixels, model.Resolution.MaxPixels);
        Assert.DoesNotContain(PassKind.Depth, model.AcceptedPasses);
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, model.Resolution);
        Assert.True(plan.Native.Pixels >= 921600);
        var prepared = SizedPng(plan.Native);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame),
            plan, prepared, preparedDepth: prepared));
        var result = await provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame), plan, prepared);
        Assert.Equal(endpoint, result.Metadata.ModelId);
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenderPostsToExactRouteWithHeadersAndDepthOptIn(bool depth)
    {
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, FalImageProvider.Model.Resolution);
        var prepared = SizedPng(plan.Native);
        var depthMap = SizedPng(plan.Native);
        var final = SizedPng(scene.Frame);
        using var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://fal.run/" + FalImageProvider.ModelId, request.RequestUri!.AbsoluteUri);
            Assert.Equal("Key " + ApiKey, Assert.Single(request.Headers.GetValues("Authorization")));
            Assert.Equal("0", Assert.Single(request.Headers.GetValues("X-Fal-Store-IO")));
            Assert.Equal("true", Assert.Single(request.Headers.GetValues("X-App-Fal-Disable-Fallback")));
            var payload = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()).RootElement;
            Assert.Equal(PreservationRules.Objective, payload.GetProperty("prompt").GetString());
            Assert.Equal(PngPrefix + Convert.ToBase64String(prepared), payload.GetProperty("image_url").GetString());
            Assert.Equal(plan.Native.Width, payload.GetProperty("image_size").GetProperty("width").GetInt32());
            Assert.Equal(plan.Native.Height, payload.GetProperty("image_size").GetProperty("height").GetInt32());
            Assert.Equal(0.60, payload.GetProperty("strength").GetDouble());
            Assert.Equal(1, payload.GetProperty("num_images").GetInt32());
            Assert.Equal("png", payload.GetProperty("output_format").GetString());
            Assert.True(payload.GetProperty("sync_mode").GetBoolean());
            Assert.Equal(depth, payload.TryGetProperty("easycontrols", out var controls));
            if (depth)
            {
                Assert.Equal("depth", controls[0].GetProperty("control_method_url").GetString());
                Assert.Equal("spatial", controls[0].GetProperty("image_control_type").GetString());
                Assert.Equal(PngPrefix + Convert.ToBase64String(depthMap), controls[0].GetProperty("image_url").GetString());
            }
            return Json(new { images = new[] { new { url = PngPrefix + Convert.ToBase64String(prepared) } } });
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(final), FalImageProvider.ModelId, handler);
        var result = await provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame), plan, prepared,
            preparedDepth: depth ? depthMap : null);
        Assert.Equal(ProviderId, result.Metadata.ProviderId);
        Assert.Equal(FalImageProvider.ModelId, result.Metadata.ModelId);
        Assert.Equal(final, result.PngBytes);
        Assert.Equal(prepared, result.NativePngBytes);
        Assert.Equal(depth, result.Metadata.ConsumedPasses.Contains(PassKind.Depth));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task MalformedResultIsRejectedWithoutFetchingRemoteImage()
    {
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, FalImageProvider.Model.Resolution);
        using var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            return Json(new { images = new[] { new { url = "https://untrusted.example/result.png" } } });
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), FalImageProvider.ModelId, handler);
        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame), plan, SizedPng(plan.Native)));
        Assert.Equal("invalidResult", error.Code);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task InvalidDepthMapThrowsBeforeAnyPost()
    {
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, FalImageProvider.Model.Resolution);
        using var handler = new Handler(_ => Json(new { }));
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), FalImageProvider.ModelId, handler);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame), plan,
            SizedPng(plan.Native), preparedDepth: SizedPng(new PixelSize(plan.Native.Width + 16, plan.Native.Height))));
        Assert.Equal(0, handler.Calls);
    }

    private static Dictionary<string, byte[]> Assets() => new() { ["reference.png"] = SceneFixture.Png };
    private static RenderIntent Intent(PixelSize output) => new() { RequestedOutput = output, EffectivePrompt = PreservationRules.Objective };
    // The host codec is replaced by a test double. Only metadata is read here.
    private static byte[] SizedPng(PixelSize size)
    {
        byte[] png = SceneFixture.Png;
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), size.Width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), size.Height);
        return png;
    }
    private static HttpResponseMessage Json(object payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
    };
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(handle(request));
        }
    }
    private sealed class Codec(byte[]? final = null) : IImageProcessor
    {
        public byte[] PrepareReference(byte[] png, ResolutionPlan plan) => throw new InvalidOperationException("The prepared reference must be reused.");
        public byte[] NormalizeResult(byte[] png, ResolutionPlan plan) => final ?? png;
    }
}
