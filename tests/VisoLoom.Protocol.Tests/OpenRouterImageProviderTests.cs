using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Providers;
using VisoLoom.Tests;
using Xunit;

namespace VisoLoom.Protocol.Tests;

public sealed class OpenRouterImageProviderTests
{
    private const string Provider = "gateway-openrouter-test";
    private const string Model = "black-forest-labs/flux-3-1-image";
    private static readonly string Parameters = """
        {"resolution":{"type":"enum","values":["1K","2K","4K"]},
         "aspect_ratio":{"type":"enum","values":["1:1","2:1","16:9","auto"]},
         "output_format":{"type":"enum","values":["jpeg","png"]},
         "n":{"type":"range","min":1,"max":1},"input_references":{"type":"range","min":0,"max":10}}
        """;
    private const string Inputs = """[{"type":"image"},{"type":"text"}]""";
    private static string ModelRow(string id, string inputs, string parameters) => $$"""{"id":"{{id}}","name":"Model name","input_modalities":{{inputs}},"supported_parameters":{{parameters}}}""";
    private static string List(params string[] models) => "{\"data\":[" + string.Join(",", models) + "]}";
    private static string Endpoints(string role = "edit") => $$"""
        {"id":"{{Model}}","endpoints":[{"provider_tag":"black-forest-labs","input_image_role":"{{role}}",
            "input_modalities":{{Inputs}},"supported_parameters":{{Parameters}}}]}
        """;

    [Fact]
    public async Task DiscoveryAuthenticatesAndListsOnlyPromptedReferenceModelsWithPlannableRatios()
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/key" => Json("""{"data":{"label":"fixture"}}"""),
            "/api/v1/images/models" => Json(List(ModelRow(Model, Inputs, Parameters),
                ModelRow("other/text-only", """[{"type":"text"}]""", Parameters),
                ModelRow("other/no-reference", Inputs, "{}"), ModelRow("bad/path/route", Inputs, Parameters),
                ModelRow("other/no-ratio", Inputs, """{"input_references":{"type":"range","min":0,"max":2}}"""))),
            _ => throw new Exception("Unexpected request")
        });
        using var provider = new OpenRouterImageProvider(Provider, "fixture-key", new Codec(), handler: handler);
        var result = await provider.DiscoverAsync();
        Assert.Equal(Provider, result.ProviderId);
        var model = Assert.Single(result.Models);
        Assert.Equal(Model, model.Id);
        Assert.Equal(Model, model.Version);
        Assert.Equal(new PixelSize[] { new(1, 1), new(2, 1), new(16, 9) }, model.Resolution.AllowedRatios);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task RejectedKeyDoesNotUseThePublicListing()
    {
        using var handler = new Handler(request => new(HttpStatusCode.Unauthorized) { Content = new StringContent("fixture-key") });
        using var provider = new OpenRouterImageProvider(Provider, "fixture-key", new Codec(), handler: handler);
        var failure = await Assert.ThrowsAsync<ProviderException>(() => provider.DiscoverAsync());
        Assert.DoesNotContain("fixture-key", failure.Message);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task EditUsesReviewedSourceExactModelAndCompatiblePinnedRoute()
    {
        var scene = SceneFixture.Create();
        using var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Get) return DiscoveryResponse(request);
            Assert.Equal("/api/v1/images", request.RequestUri!.AbsolutePath);
            using var json = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var body = json.RootElement;
            Assert.Equal(Model, body.GetProperty("model").GetString());
            Assert.Equal("b64_json", body.GetProperty("response_format").GetString());
            Assert.Equal("1K", body.GetProperty("resolution").GetString());
            Assert.Equal("2:1", body.GetProperty("aspect_ratio").GetString());
            Assert.Contains(PreservationRules.Objective, body.GetProperty("prompt").GetString());
            var input = Assert.Single(body.GetProperty("input_references").EnumerateArray());
            Assert.Equal("image_url", input.GetProperty("type").GetString());
            var encoded = input.GetProperty("image_url").GetProperty("url").GetString()!;
            Assert.Equal("data:image/png;base64," + Convert.ToBase64String(Prepared(new(512, 256))), encoded);
            Assert.Equal("black-forest-labs", body.GetProperty("provider").GetProperty("only")[0].GetString());
            Assert.False(body.GetProperty("provider").GetProperty("allow_fallbacks").GetBoolean());
            var response = Json(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Convert.ToBase64String(SceneFixture.Png), media_type = "image/png" } }, usage = new { cost = 0.023m } }));
            response.Headers.Add("X-Provider-Name", "Black Forest Labs");
            response.Headers.Add("X-Generation-Id", "gen-fixture");
            return response;
        });
        using var provider = new OpenRouterImageProvider(Provider, "fixture-key", new Codec(), Model, handler);
        var caps = await provider.DiscoverAsync();
        var intent = Intent(scene) with { RequestedOutput = new(512, 256) };
        var plan = ResolutionPlanner.Plan(scene.Frame, intent.RequestedOutput, Assert.Single(caps.Models).Resolution);
        // Supply the same bytes reviewed during preview, without invoking PrepareReference.
        Assert.Equal(new PixelSize(512, 256), plan.Native);
        var result = await provider.RenderPreparedAsync(scene, Assets(), intent, plan, Prepared(plan.Native));
        Assert.Equal(Provider, result.Metadata.ProviderId);
        Assert.Equal(Model, result.Metadata.ModelId);
        Assert.Equal("gen-fixture", result.Metadata.RemoteJobId);
        Assert.Contains(result.Metadata.ProcessingHistory, text => text.Contains("Black Forest Labs"));
        Assert.Contains(result.Metadata.ProcessingHistory, text => text.Contains("USD 0.023"));
        Assert.Equal(4, handler.Calls);
    }

    [Fact]
    public async Task AReferenceOnlyRouteIsRejectedBeforeSendingTheSource()
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath.EndsWith("/endpoints", StringComparison.Ordinal)
            ? Json(Endpoints("style")) : DiscoveryResponse(request));
        using var provider = new OpenRouterImageProvider(Provider, "fixture-key", new Codec(), Model, handler);
        var model = Assert.Single((await provider.DiscoverAsync()).Models);
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, model.Resolution);
        var failure = await Assert.ThrowsAsync<ProviderException>(() => provider.RenderPreparedAsync(scene, Assets(), Intent(scene), plan, Prepared(plan.Native)));
        Assert.Equal("modelUnavailable", failure.Code);
        Assert.Equal(3, handler.Calls);
    }

    [Theory]
    [InlineData(302)]
    [InlineData(402)]
    [InlineData(429)]
    public async Task RejectedSubmissionDoesNotRetryOrFollowResultUrls(int status)
    {
        using var handler = new Handler(request => request.Method == HttpMethod.Post
            ? new((HttpStatusCode)status) { Content = new StringContent("fixture-key"), Headers = { Location = new("https://example.invalid/") } }
            : DiscoveryResponse(request));
        using var provider = new OpenRouterImageProvider(Provider, "fixture-key", new Codec(), Model, handler);
        var model = Assert.Single((await provider.DiscoverAsync()).Models);
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, model.Resolution);
        var failure = await Assert.ThrowsAsync<ProviderException>(() => provider.RenderPreparedAsync(scene, Assets(), Intent(scene), plan, Prepared(plan.Native)));
        Assert.DoesNotContain("fixture-key", failure.Message);
        Assert.Equal(4, handler.Calls);
    }

    [Theory]
    [InlineData("image/png", 1024, 1024, true)]
    [InlineData("image/png", 8192, 8192, false)]
    [InlineData("image/jpeg", 1024, 1024, true)]
    [InlineData("image/jpeg", 8192, 8192, false)]
    [InlineData("image/jpeg", 2048, 1024, false)]
    public async Task ReturnedCanvasIsBoundedAndCheckedBeforeDecoding(string mime, int width, int height, bool accepted)
    {
        byte[] image = mime == "image/png" ? Prepared(new(width, height)) : Jpeg(width, height);
        using var handler = new Handler(request => request.Method == HttpMethod.Post
            ? Json(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Convert.ToBase64String(image), media_type = mime } } }))
            : DiscoveryResponse(request));
        var codec = new Codec();
        using var provider = new OpenRouterImageProvider(Provider, "fixture-key", codec, Model, handler);
        var model = Assert.Single((await provider.DiscoverAsync()).Models);
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, model.Resolution);
        Assert.Equal(new PixelSize(256, 256), plan.Native);
        if (accepted)
        {
            await provider.RenderPreparedAsync(scene, Assets(), Intent(scene), plan, Prepared(plan.Native));
            Assert.Equal(1, codec.NormalizeCalls);
        }
        else
        {
            await Assert.ThrowsAsync<ProviderException>(() => provider.RenderPreparedAsync(scene, Assets(), Intent(scene), plan, Prepared(plan.Native)));
            Assert.Equal(0, codec.NormalizeCalls);
        }
        Assert.Equal(4, handler.Calls);
    }

    private static byte[] Jpeg(int width, int height)
    {
        // SOI, baseline SOF frame header, EOI. Only header parsing is exercised.
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xc0, 0, 11, 8, 0, 0, 0, 0, 1, 1, 0x11, 0, 0xff, 0xd9];
        BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(7), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(9), (ushort)width);
        return jpeg;
    }

    private static HttpResponseMessage DiscoveryResponse(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        "/api/v1/key" => Json("""{"data":{"label":"fixture"}}"""),
        "/api/v1/images/models" => Json(List(ModelRow(Model, Inputs, Parameters))),
        "/api/v1/images/models/" + Model + "/endpoints" => Json(Endpoints()),
        _ => throw new Exception("Unexpected request")
    };
    private static Dictionary<string, byte[]> Assets() => new() { ["reference.png"] = SceneFixture.Png };
    private static RenderIntent Intent(SceneManifest scene) => new() { RequestedOutput = scene.Frame, EffectivePrompt = PreservationRules.Objective };
    private static byte[] Prepared(PixelSize size)
    {
        // The adapter checks headers. The fake host codec provides the image transform.
        byte[] png = SceneFixture.Png;
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), size.Width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), size.Height);
        return png;
    }
    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/json") };
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("openrouter.ai", request.RequestUri!.Host);
            Assert.Equal("fixture-key", request.Headers.Authorization?.Parameter);
            return Task.FromResult(handle(request));
        }
    }
    private sealed class Codec : IImageProcessor
    {
        public byte[] PrepareReference(byte[] png, ResolutionPlan plan) => throw new Exception("RenderPrepared must reuse reviewed input.");
        public int NormalizeCalls { get; private set; }
        public byte[] NormalizeResult(byte[] png, ResolutionPlan plan) { NormalizeCalls++; return Prepared(plan.Final); }
    }
}
