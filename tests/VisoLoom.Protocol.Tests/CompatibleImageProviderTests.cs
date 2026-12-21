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

public sealed class CompatibleImageProviderTests
{
    private const string ProviderId = "gateway-abcd";
    private const string ApiKey = "fixture-key";
    private static readonly Uri Base = new("https://studio.example/proxy/v1");

    [Theory]
    [InlineData("http://studio.example/v1")]
    [InlineData("https://user:secret@studio.example/v1")]
    [InlineData("https://studio.example/v1?key=secret")]
    [InlineData("https://studio.example/v1#fragment")]
    public void RejectsUnsafeApiBase(string address)
    {
        Assert.Throws<ArgumentException>(() => CompatibleImageProvider.NormalizeBase(new Uri(address)));
    }

    [Fact]
    public async Task DiscoveryPreservesBasePathAndIncludesOnlySupportedIdsAndListedAlias()
    {
        using var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://studio.example/proxy/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal(ApiKey, request.Headers.Authorization!.Parameter);
            Assert.Null(request.Content);
            return Json(new { data = new[] { new { id = "chat-only" }, new { id = "gpt-image-2" },
                new { id = "gpt-image-2" }, new { id = "studio/renderer" }, new { id = "unrelated-image-model" } } });
        });
        using var provider = new CompatibleImageProvider(ProviderId, Base, ApiKey, new Codec(), manualModelId: "studio/renderer", handler: handler);
        var discovered = await provider.DiscoverAsync();
        Assert.Equal(ProviderId, discovered.ProviderId);
        Assert.Equal(new[] { "gpt-image-2", "studio/renderer" }, discovered.Models.Select(m => m.Id));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task LangdockDiscoversExplicitImageEditOperationWithoutChatModels()
    {
        using var handler = new Handler(request =>
        {
            Assert.Equal("https://gateway.langdock.com/us/v1/models", request.RequestUri!.AbsoluteUri);
            return Json(new { data = new[] {
                new { id = "workspace-image", operations = new[] { "image_edits" } },
                new { id = "workspace-chat", operations = new[] { "chat/completions" } },
                new { id = "generate-only", operations = new[] { "images/generations" } },
                new { id = "gpt-image-2", operations = new[] { "images/generations" } } } });
        });
        using var provider = new CompatibleImageProvider(ProviderId, CompatibleImageProvider.LangdockUsBase, ApiKey, new Codec(), handler: handler);
        Assert.Equal("workspace-image", (await provider.DiscoverAsync()).Models.Single().Id);
    }

    [Fact]
    public async Task DiscoveryDoesNotOfferUnlistedManualAliases()
    {
        using var handler = new Handler(_ => Json(new { data = new[] { new { id = "text-only" } } }));
        using var provider = new CompatibleImageProvider(ProviderId, Base, ApiKey, new Codec(), manualModelId: "missing", handler: handler);
        Assert.Equal("modelUnavailable", (await Assert.ThrowsAsync<ProviderException>(() => provider.DiscoverAsync())).Code);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SendsReviewedReferenceWithExactModelAndRestoresFrame(bool langdock, bool freeFrame)
    {
        var scene = SceneFixture.Create();
        var output = freeFrame ? new PixelSize(2, 2) : scene.Frame;
        var model = CompatibleImageProvider.EditModel("studio/edit-model");
        var plan = freeFrame ? ResolutionPlanner.PlanFreeFrame(scene.Frame, output, model.Resolution)
            : ResolutionPlanner.Plan(scene.Frame, output, model.Resolution);
        var prepared = SizedPng(plan.Native);
        var final = SizedPng(output);
        using var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(langdock ? "https://gateway.langdock.com/v1/images/edits" : "https://studio.example/proxy/v1/images/edits",
                request.RequestUri!.AbsoluteUri);
            Assert.Equal(ApiKey, request.Headers.Authorization!.Parameter);
            var form = Assert.IsType<MultipartFormDataContent>(request.Content).ToDictionary(part => part.Headers.ContentDisposition!.Name!.Trim('"'));
            Assert.Equal(model.Id, form["model"].ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.Equal(PreservationRules.Objective, form["prompt"].ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.Equal($"{plan.Native.Width}x{plan.Native.Height}", form["size"].ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.Equal("1", form["n"].ReadAsStringAsync().GetAwaiter().GetResult());
            Assert.Equal(prepared, form["image"].ReadAsByteArrayAsync().GetAwaiter().GetResult());
            Assert.Equal(langdock, form.ContainsKey("response_format"));
            if (langdock) Assert.Equal("b64_json", form["response_format"].ReadAsStringAsync().GetAwaiter().GetResult());
            return Json(new { data = new[] { new { b64_json = Convert.ToBase64String(prepared) } } });
        });
        using var provider = new CompatibleImageProvider(ProviderId, langdock ? CompatibleImageProvider.LangdockBase : Base,
            ApiKey, new Codec(final), modelId: model.Id, manualModelId: model.Id, handler: handler);
        var result = await provider.RenderPreparedAsync(scene, Assets(), Intent(output), plan, prepared);
        Assert.Equal(ProviderId, result.Metadata.ProviderId);
        Assert.Equal(model.Id, result.Metadata.ModelId);
        Assert.Equal(plan, result.Metadata.Plan);
        Assert.Equal(final, result.PngBytes);
        Assert.Equal(prepared, result.NativePngBytes);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NeverFollowsDeliveryUrlOrRetriesRedirect(bool redirect)
    {
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, OpenAiImageProvider.FamilyResolution);
        using var handler = new Handler(_ =>
        {
            if (!redirect) return Json(new { data = new[] { new { url = "https://untrusted.example/result.png" } } });
            var response = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
            response.Headers.Location = new Uri("https://untrusted.example/collect");
            return response;
        });
        using var provider = new CompatibleImageProvider(ProviderId, Base, ApiKey, new Codec(), "gpt-image-2", handler: handler);
        await Assert.ThrowsAsync<ProviderException>(() => provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame), plan, SizedPng(plan.Native)));
        Assert.Equal(1, handler.Calls);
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
        public byte[] PrepareReference(byte[] png, ResolutionPlan plan) => throw new InvalidOperationException("The reviewed reference must be reused.");
        public byte[] NormalizeResult(byte[] png, ResolutionPlan plan) => final ?? png;
    }
}
