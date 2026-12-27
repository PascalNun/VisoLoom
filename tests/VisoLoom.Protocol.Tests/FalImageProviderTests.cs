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
    private const string SearchFirstPage =
        "https://api.fal.ai/v1/models?category=image-to-image&status=active&limit=50&sort=recent";

    private const string SeedreamEditId = "bytedance/seedream/v5.5/edit";
    private const string SeedreamProId = "bytedance/seedream/v5/pro/edit";
    private const string SeedreamFlashId = "bytedance/seedream/v5/flash/edit";
    private const string SeedreamSixId = "bytedance/seedream/v6/edit";
    private const string StyleToolId = "acme/style-transfer";
    private const string UpscalerId = "acme/upscale-tool";
    private const string DerivedVersion = "fal-m1/reference-list/p921600-8294400/e64-14142/a16/png";

    [Fact]
    public void ConstructorRejectsInvalidEndpointIdsWithoutAnyNetworkOperation()
    {
        using var handler = new Handler(_ => throw new Exception("Network must not run."));
        Assert.Throws<ArgumentException>(() => new FalImageProvider(ProviderId, ApiKey, new Codec(), "a/../b"));
        Assert.Throws<ArgumentException>(() => new FalImageProvider(ProviderId, ApiKey, new Codec(), "https://example.invalid"));
        Assert.Throws<ArgumentException>(() => new FalImageProvider(ProviderId, ApiKey, new Codec(), ""));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DiscoveryListsRecommendedEditorsFirstAndFindsNewSeedreamVersionsWithoutAnIdList()
    {
        using var handler = new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == SearchFirstPage)
                return Json(new
                {
                    models = new object[]
                    {
                        SearchEntry(SeedreamSixId, "Seedream 6 Edit", "2026-12-01T10:00:00Z"),
                        SearchEntry(StyleToolId, "Acme Style Transfer", "2026-11-20T10:00:00Z"),
                        SearchEntry(UpscalerId, "Acme Upscaler", "2026-11-21T10:00:00Z"),
                        SearchEntry(SeedreamEditId, "Seedream 5.5 Edit", "2026-11-11T10:00:51Z")
                    },
                    has_more = false,
                    next_cursor = (string?)null
                });
            if (url.StartsWith("https://api.fal.ai/v1/models?endpoint_id=", StringComparison.Ordinal))
            {
                Assert.Contains("expand=openapi-3.0", url);
                // A shuffled order with one unrequested entry must not affect the association by ID.
                return Definitions(
                    Definition(SeedreamProId, "Seedream 5 Pro"),
                    Definition(SeedreamSixId, "Seedream 6 Edit", date: "2026-12-01T10:00:00Z"),
                    Definition(StyleToolId, "Acme Style Transfer", date: "2026-11-20T10:00:00Z",
                        input: StyleOnlyInput(), tags: "\"image-editing\""),
                    Definition("acme/unrequested/model", "Unrequested"),
                    Definition(SeedreamEditId, "Seedream 5.5 Edit", date: "2026-11-11T10:00:51Z"),
                    Definition(SeedreamFlashId, "Seedream 5 Flash"),
                    Definition(UpscalerId, "Acme Upscaler", date: "2026-11-21T10:00:00Z", tags: "\"upscale\""),
                    Definition(FalImageProvider.ModelId, "FLUX.1 [dev] with Controlnets and Loras",
                        input: SingleReferenceInput(), tags: "\"controlnet\"", date: "2024-08-14T00:00:00Z")
                );
            }
            if (url.StartsWith("https://api.fal.ai/v1/models/pricing?", StringComparison.Ordinal))
                return Json(new
                {
                    prices = new[]
                    {
                        new { endpoint_id = SeedreamEditId }, new { endpoint_id = SeedreamProId },
                        new { endpoint_id = SeedreamFlashId }, new { endpoint_id = FalImageProvider.ModelId },
                        new { endpoint_id = SeedreamSixId }
                    }
                });
            throw new InvalidOperationException("Unexpected request: " + url);
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), handler: handler);
        var discovered = await provider.DiscoverAsync();
        Assert.Equal(ProviderId, discovered.ProviderId);
        Assert.Equal(FalImageProvider.CapabilityRevision, discovered.CapabilityRevision);
        Assert.Equal(new[] { SeedreamEditId, SeedreamProId, SeedreamFlashId, FalImageProvider.ModelId, SeedreamSixId },
            discovered.Models.Select(model => model.Id).ToArray());
        // Reviewed profiles keep their ID-based versions; the new version gets a derived contract revision.
        Assert.Equal(SeedreamEditId, discovered.Models[0].Version);
        Assert.Equal("Seedream 5.5", discovered.Models[0].DisplayName);
        Assert.Equal(8294400, discovered.Models[0].Resolution.MaxPixels);
        Assert.Equal(DerivedVersion, discovered.Models[4].Version);
        Assert.Equal("Seedream 6 Edit", discovered.Models[4].DisplayName);
        // Rejections are recorded by endpoint with a reason.
        Assert.Contains(provider.LastRejections, rejection => rejection.EndpointId == StyleToolId && rejection.Reason == "noReferenceInput");
        Assert.Contains(provider.LastRejections, rejection => rejection.EndpointId == UpscalerId && rejection.Reason == "excludedTask");
    }

    [Fact]
    public async Task DiscoveryNeverSendsCredentialsToThePublicCatalogue()
    {
        using var handler = new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://api.fal.ai/v1/models/pricing", StringComparison.Ordinal))
                return Json(new { prices = new[] { new { endpoint_id = SeedreamEditId } } });
            Assert.False(request.Headers.Contains("Authorization"), "The public catalogue must be queried without a key.");
            if (url == SearchFirstPage)
                return Json(new { models = new object[] { SearchEntry(SeedreamEditId, "Seedream 5.5 Edit", "2026-11-11T10:00:51Z") }, has_more = false });
            return Definitions(Definition(SeedreamEditId, "Seedream 5.5 Edit"));
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), handler: handler);
        var discovered = await provider.DiscoverAsync();
        Assert.Equal(SeedreamEditId, discovered.Models.Single().Id);
        // Pricing still requires the key and runs no inference.
        Assert.Equal("Key " + ApiKey, Assert.Single(handler.Requests.Last(request =>
            request.RequestUri!.AbsoluteUri.StartsWith("https://api.fal.ai/v1/models/pricing", StringComparison.Ordinal))
            .Headers.GetValues("Authorization")));
    }

    [Fact]
    public async Task DiscoveryFollowsEncodedCursorsAndRejectsContradictoryPagination()
    {
        using var provider = BuildPagedProvider(out var handler, lastPageHasMore: false, cursor: null);
        _ = await provider.DiscoverAsync();
        Assert.Equal(new[] { SearchFirstPage, SearchFirstPage + "&cursor=next%20page" },
            handler.Requests.Select(request => request.RequestUri!.AbsoluteUri).Where(url =>
                url.StartsWith(SearchFirstPage, StringComparison.Ordinal)).ToArray());

        using var provider2 = BuildPagedProvider(out var handler2, lastPageHasMore: true, cursor: null);
        var error = await Assert.ThrowsAsync<ProviderException>(() => provider2.DiscoverAsync());
        Assert.Equal("invalidResponse", error.Code);

        static FalImageProvider BuildPagedProvider(out Handler handler, bool lastPageHasMore, string? cursor)
        {
            string? page = null;
            handler = new Handler(request =>
            {
                var url = request.RequestUri!.AbsoluteUri;
                if (!url.StartsWith(SearchFirstPage, StringComparison.Ordinal))
                {
                    if (url.StartsWith("https://api.fal.ai/v1/models?endpoint_id=", StringComparison.Ordinal))
                        return Definitions(Definition(SeedreamEditId, "Seedream 5.5 Edit"));
                    if (url.StartsWith("https://api.fal.ai/v1/models/pricing", StringComparison.Ordinal))
                        return Json(new { prices = new[] { new { endpoint_id = SeedreamEditId } } });
                    throw new InvalidOperationException("Unexpected request: " + url);
                }
                if (page is null)
                {
                    page = "first";
                    return Json(new { models = new object[] { SearchEntry(SeedreamEditId, "Seedream 5.5 Edit", "2026-11-11T10:00:51Z") },
                        has_more = true, next_cursor = "next page" });
                }
                return Json(new { models = Array.Empty<object>(), has_more = lastPageHasMore, next_cursor = cursor });
            });
            return new FalImageProvider(ProviderId, ApiKey, new Codec(), handler: handler);
        }
    }

    [Fact]
    public async Task ConflictingDuplicateEntriesFailTheRefreshSafely()
    {
        using var handler = new Handler(request => Json(new
        {
            models = new object[]
            {
                SearchEntry(SeedreamEditId, "Seedream 5.5 Edit", "2026-11-11T10:00:51Z"),
                SearchEntry(SeedreamEditId, "A contradictory name", "2026-11-11T10:00:51Z")
            },
            has_more = false
        }));
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), handler: handler);
        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.DiscoverAsync());
        Assert.Equal("invalidResponse", error.Code);
        Assert.Single(handler.Requests, request => request.RequestUri!.AbsoluteUri == SearchFirstPage);
    }

    [Fact]
    public async Task DiscoveryFetchesDefinitionsInBatchesOfTenAssociatedById()
    {
        string[] ids = Enumerable.Range(1, 12).Select(index => $"acme/batch-{index:00}").ToArray();
        using var handler = new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == SearchFirstPage)
                return Json(new { models = ids.Select(id => SearchEntry(id, id, "2026-11-01T10:00:00Z")).ToArray(), has_more = false });
            if (url.StartsWith("https://api.fal.ai/v1/models?endpoint_id=", StringComparison.Ordinal))
            {
                int requested = url.Split("endpoint_id=", StringSplitOptions.RemoveEmptyEntries).Length - 1;
                Assert.True(requested is 10 or 6, "Definitions are fetched in batches of ten.");
                return Json(new { models = Array.Empty<object>() });
            }
            throw new InvalidOperationException("Unexpected request: " + url);
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), handler: handler);
        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.DiscoverAsync());
        // No candidate qualified, so the refresh ends with no supported editors rather than a partial list.
        Assert.Equal("modelUnavailable", error.Code);
    }

    [Fact]
    public async Task DiscoveryBudgetsActualBytesWhenContentLengthIsMissing()
    {
        string[] ids = Enumerable.Range(1, 79).Select(index => $"acme/budget-{index:00}")
            .Concat([SeedreamSixId]).ToArray();
        static HttpResponseMessage WithoutLength(HttpResponseMessage response)
        {
            response.Content.Headers.ContentLength = null;
            return response;
        }
        using var handler = new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == SearchFirstPage)
                return WithoutLength(Json(new
                {
                    models = ids.Select(id => SearchEntry(id, id, "2026-11-01T10:00:00Z")).ToArray(),
                    has_more = false
                }));
            if (url.StartsWith("https://api.fal.ai/v1/models?endpoint_id=", StringComparison.Ordinal))
                return WithoutLength(url.Contains(Uri.EscapeDataString(SeedreamSixId), StringComparison.Ordinal)
                    ? Definitions(Definition(SeedreamSixId, "Seedream 6 Edit"))
                    : Definitions());
            if (url.StartsWith("https://api.fal.ai/v1/models/pricing", StringComparison.Ordinal))
                return WithoutLength(Json(new { prices = new[] { new { endpoint_id = SeedreamSixId } } }));
            throw new InvalidOperationException("Unexpected request: " + url);
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), handler: handler);
        var discovered = await provider.DiscoverAsync();
        Assert.Equal(SeedreamSixId, Assert.Single(discovered.Models).Id);
        Assert.Equal(11, handler.Calls);
    }

    [Fact]
    public async Task MissingPricingIsRecordedSeparatelyFromAnUnsupportedSchema()
    {
        using var handler = new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == SearchFirstPage)
                return Json(new { models = new object[] { SearchEntry(SeedreamEditId, "Seedream 5.5 Edit", "2026-11-11T10:00:51Z") }, has_more = false });
            if (url.StartsWith("https://api.fal.ai/v1/models?endpoint_id=", StringComparison.Ordinal))
                return Definitions(Definition(SeedreamEditId, "Seedream 5.5 Edit"));
            if (url.StartsWith("https://api.fal.ai/v1/models/pricing", StringComparison.Ordinal))
                return Json(new { prices = new[] { new { endpoint_id = "acme/other/model" } } });
            throw new InvalidOperationException("Unexpected request: " + url);
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), handler: handler);
        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.DiscoverAsync());
        Assert.Equal("modelUnavailable", error.Code);
        Assert.Contains(provider.LastRejections, rejection => rejection.EndpointId == SeedreamEditId && rejection.Reason == "pricingUnavailable");
    }

    [Fact]
    public async Task ThrottledMetadataRetriesOnceRespectingRetryAfter()
    {
        int calls = 0;
        using var handler = new Handler(request =>
        {
            calls++;
            if (calls == 1)
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.Zero) } };
            var url = request.RequestUri!.AbsoluteUri;
            if (url == SearchFirstPage)
                return Json(new { models = new object[] { SearchEntry(SeedreamEditId, "Seedream 5.5 Edit", "2026-11-11T10:00:51Z") }, has_more = false });
            if (url.StartsWith("https://api.fal.ai/v1/models?endpoint_id=", StringComparison.Ordinal))
                return Definitions(Definition(SeedreamEditId, "Seedream 5.5 Edit"));
            if (url.StartsWith("https://api.fal.ai/v1/models/pricing", StringComparison.Ordinal))
                return Json(new { prices = new[] { new { endpoint_id = SeedreamEditId } } });
            throw new InvalidOperationException("Unexpected request: " + url);
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), handler: handler);
        var discovered = await provider.DiscoverAsync();
        Assert.Equal(SeedreamEditId, discovered.Models.Single().Id);
        Assert.Equal(4, handler.Calls);
    }

    [Fact]
    public async Task SelectedModelPreflightResolvesJustThatEndpointAndNeverPublishesAConnectionList()
    {
        using var handler = new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == "https://api.fal.ai/v1/models?endpoint_id=" + Uri.EscapeDataString(SeedreamSixId) + "&expand=openapi-3.0")
                return Definitions(Definition(SeedreamSixId, "Seedream 6 Edit"));
            if (url == "https://api.fal.ai/v1/models/pricing?endpoint_id=" + Uri.EscapeDataString(SeedreamSixId))
                return Json(new { prices = new[] { new { endpoint_id = SeedreamSixId } } });
            throw new InvalidOperationException("Unexpected request: " + url);
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), SeedreamSixId, handler);
        var capabilities = await provider.DiscoverAsync();
        var model = Assert.Single(capabilities.Models);
        Assert.Equal(SeedreamSixId, model.Id);
        Assert.Equal(DerivedVersion, model.Version);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task SelectedModelPreflightStopsBeforeUploadWhenTheEndpointChangedOrIsUnverifiable()
    {
        using var handler = new Handler(_ => Json(new { models = Array.Empty<object>() }));
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), SeedreamSixId, handler);
        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.DiscoverAsync());
        Assert.Equal("modelUnavailable", error.Code);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DiscoveredFluxUsesTheSameReviewedPlanForPreviewAndSubmission()
    {
        var frame = new PixelSize(2048, 1536);
        byte[] source = SizedPng(frame);
        var fixture = SceneFixture.Create();
        var scene = fixture with
        {
            Frame = frame,
            Camera = fixture.Camera with { ViewportPixels = frame },
            Passes = [fixture.Passes[0] with { Size = frame, ByteCount = source.LongLength, Sha256 = ContentDigest.Sha256(source) }]
        };
        PixelSize submitted = default;
        using var handler = new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://api.fal.ai/v1/models?endpoint_id=", StringComparison.Ordinal))
                return Definitions(Definition(FalImageProvider.ModelId, "FLUX",
                    input: SingleReferenceInput(), tags: "\"controlnet\""));
            if (url.StartsWith("https://api.fal.ai/v1/models/pricing", StringComparison.Ordinal))
                return Json(new { prices = new[] { new { endpoint_id = FalImageProvider.ModelId } } });
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://fal.run/" + FalImageProvider.ModelId, url);
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            submitted = new(
                body.RootElement.GetProperty("image_size").GetProperty("width").GetInt32(),
                body.RootElement.GetProperty("image_size").GetProperty("height").GetInt32());
            return Json(new { images = new[] { new { url = PngPrefix + Convert.ToBase64String(source) } } });
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(source), FalImageProvider.ModelId, handler);
        var capabilities = await provider.DiscoverAsync();
        var model = Assert.Single(capabilities.Models);
        Assert.Equal(FalImageProvider.Model.Resolution, model.Resolution);
        var plan = ResolutionPlanner.Plan(frame, frame, model.Resolution);
        Assert.NotEqual(frame, plan.Native);
        var result = await provider.RenderPreparedAsync(scene, new Dictionary<string, byte[]> { ["reference.png"] = source },
            Intent(frame), plan, SizedPng(plan.Native));
        Assert.Equal(plan.Native, submitted);
        Assert.Equal(source, result.PngBytes);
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
        var model = FalImageProvider.ReviewedProfile(endpoint);
        Assert.NotNull(model);
        Assert.Equal(maxPixels, model!.Resolution.MaxPixels);
        Assert.DoesNotContain(PassKind.Depth, model.AcceptedPasses);
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, model.Resolution);
        Assert.True(plan.Native.Pixels >= 921600);
        var prepared = SizedPng(plan.Native);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame),
            plan, prepared, preparedDepth: prepared));
        var result = await provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame), plan, prepared);
        Assert.Equal(endpoint, result.Metadata.ModelId);
        Assert.Single(handler.Requests);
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
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task NewlyDiscoveredModelRendersThroughItsResolvedBinding()
    {
        var scene = SceneFixture.Create();
        using var handler = new Handler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://api.fal.ai/v1/models?endpoint_id=", StringComparison.Ordinal))
                return Definitions(Definition(SeedreamSixId, "Seedream 6 Edit"));
            if (url.StartsWith("https://api.fal.ai/v1/models/pricing", StringComparison.Ordinal))
                return Json(new { prices = new[] { new { endpoint_id = SeedreamSixId } } });
            Assert.Equal("https://fal.run/" + SeedreamSixId, url);
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var payload = body.RootElement;
            Assert.False(payload.TryGetProperty("image_url", out _));
            Assert.False(payload.TryGetProperty("strength", out _));
            var reference = Assert.Single(payload.GetProperty("image_urls").EnumerateArray()).GetString();
            return Json(new { images = new[] { new { url = reference } } });
        });
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(SizedPng(scene.Frame)), SeedreamSixId, handler);
        var capabilities = await provider.DiscoverAsync();
        var model = Assert.Single(capabilities.Models);
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, model.Resolution);
        var prepared = SizedPng(plan.Native);
        var result = await provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame), plan, prepared);
        Assert.Equal(SeedreamSixId, result.Metadata.ModelId);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task UnverifiedNewModelCannotRenderWithoutADiscoveryCheck()
    {
        var scene = SceneFixture.Create();
        var plan = SceneFixture.Plan(scene.Frame);
        using var handler = new Handler(_ => throw new Exception("Network must not run."));
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), "acme/compatible/edit", handler);
        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame), plan, SizedPng(plan.Native)));
        Assert.Equal("modelUnavailable", error.Code);
        Assert.Empty(handler.Requests);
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
        Assert.Single(handler.Requests);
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
        Assert.Empty(handler.Requests);
    }




    [Fact]
    public void MatcherQualifiesCompatibleSchemasAndHoldsLookalikesForReview()
    {
        var empty = new Dictionary<string, string>(StringComparer.Ordinal);
        var none = new Dictionary<string, ResolutionConstraints>();
        // A fictitious new compatible Seedream version qualifies without editing an ID list.
        bool seedreamMatched = FalModelMatcher.TryMatch(Parse(Definition(SeedreamSixId, "Seedream 6 Edit")), empty, none, out var compatible, out var rejection);
        Assert.True(seedreamMatched, "seedream: " + rejection);
        Assert.NotNull(compatible);
        Assert.Equal(FalAdapterKind.ReferenceList, compatible!.Kind);
        Assert.Equal(921600, compatible.Limits.MinPixels);
        Assert.Equal(8294400, compatible.Limits.MaxPixels);
        Assert.Equal(14142, compatible.Limits.MaxEdge);
        Assert.Equal(16d, compatible.Limits.MaximumAspectRatio!.Value);
        Assert.Equal(DerivedVersion, compatible.Version);

        // The reviewed single-reference FLUX contract matches its recorded definition.
        bool fluxMatched = FalModelMatcher.TryMatch(Parse(Definition(FalImageProvider.ModelId, "FLUX",
            input: SingleReferenceInput(), tags: "\"controlnet\"")), empty, none, out var single, out rejection);
        Assert.True(fluxMatched, "flux: " + rejection);
        Assert.NotNull(single);
        Assert.Equal(FalAdapterKind.SingleReference, single!.Kind);

        // A required mask, a URL-only result and an unknown mandatory field are held.
        Assert.False(FalModelMatcher.TryMatch(Parse(Definition(SeedreamSixId, "M",
            input: ReferenceListInput(requiredMask: true))), empty, none, out _, out rejection));
        Assert.Equal("maskRequired", rejection);
        Assert.False(FalModelMatcher.TryMatch(Parse(Definition(SeedreamSixId, "M",
            input: ReferenceListInput(syncMode: false))), empty, none, out _, out rejection));
        Assert.Equal("urlOnlyResult", rejection);
        Assert.False(FalModelMatcher.TryMatch(Parse(Definition(SeedreamSixId, "M",
            input: ReferenceListInput(extraRequired: "controlnets"))), empty, none, out _, out rejection));
        Assert.Equal("unknownMandatoryField", rejection);
        Assert.False(FalModelMatcher.TryMatch(Parse(Definition(SeedreamSixId, "M",
            input: ReferenceListInput(extraRequired: "seed"))), empty, none, out _, out rejection));
        Assert.Equal("unknownMandatoryField", rejection);

        // An unfamiliar task without editing evidence is held for review.
        Assert.False(FalModelMatcher.TryMatch(Parse(Definition("acme/mystery/edit", "Mystery",
            tags: "\"photo\"")), empty, none, out _, out rejection));
        Assert.Equal("unverifiedTask", rejection);

        // Exclusions win over a fully compatible schema, and narrowed limits replace derived ones.
        var excluded = new Dictionary<string, string>(StringComparer.Ordinal) { [SeedreamSixId] = "reviewed problem" };
        Assert.False(FalModelMatcher.TryMatch(Parse(Definition(SeedreamSixId, "M")), excluded, none, out _, out rejection));
        Assert.Equal("excluded:reviewed problem", rejection);
        var narrowed = new Dictionary<string, ResolutionConstraints>
        {
            [SeedreamSixId] = FalImageProvider.ReviewedProfile(SeedreamEditId)!.Resolution
        };
        Assert.True(FalModelMatcher.TryMatch(Parse(Definition(SeedreamSixId, "M")), empty, narrowed, out var limited, out _));
        Assert.Equal(4096, limited!.Limits.MaxEdge);
    }

    [Fact]
    public async Task RenderRateLimitExposesFalReasonAndRequestIdWithoutRetrying()
    {
        using var handler = new Handler(_ =>
        {
            var response = Json(new
            {
                type = "concurrent_requests_limit",
                detail = "This endpoint has reached its concurrent request limit.",
                data = new { image_url = "data:image/png;base64,private-image" }
            });
            response.StatusCode = HttpStatusCode.TooManyRequests;
            response.Headers.Add("X-Fal-Request-Id", "fal-request-123");
            return response;
        });

        var error = await RejectedRenderAsync(handler);
        Assert.Equal("gatewayRejected", error.Code);
        Assert.Contains("Technical details", error.Message);
        Assert.DoesNotContain("concurrent_requests_limit", error.Message);
        Assert.Equal("fal.ai HTTP 429\nError type: concurrent_requests_limit\nRequest ID: fal-request-123\n" +
            "This endpoint has reached its concurrent request limit.", error.TechnicalDetails);
        Assert.Null(error.RejectionDiagnostics);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("invalid JSON")]
    [InlineData("{\"detail\":\"data:image/png;base64,private-image\"}")]
    [InlineData("{\"detail\":\"rejected fixture:key\"}")]
    public async Task RenderRejectionKeepsSafeHeadersWhenBodyCannotBeShown(string content)
    {
        using var handler = new Handler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(content, System.Text.Encoding.UTF8, "application/json")
            };
            response.Headers.Add("X-Fal-Error-Type", "invalid_request");
            return response;
        });

        var error = await RejectedRenderAsync(handler);
        Assert.Equal("fal.ai HTTP 400\nError type: invalid_request", error.TechnicalDetails);
        Assert.Single(handler.Requests);
    }

    private static async Task<ProviderException> RejectedRenderAsync(Handler handler)
    {
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, FalImageProvider.Model.Resolution);
        using var provider = new FalImageProvider(ProviderId, ApiKey, new Codec(), FalImageProvider.ModelId, handler);
        return await Assert.ThrowsAsync<ProviderException>(() =>
            provider.RenderPreparedAsync(scene, Assets(), Intent(scene.Frame), plan, SizedPng(plan.Native)));
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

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

    private static object SearchEntry(string id, string name, string date) => new
    {
        endpoint_id = id,
        metadata = new
        {
            display_name = name,
            category = "image-to-image",
            status = "active",
            tags = new[] { "image-editing", "multi-reference" },
            date = date
        }
    };

    private static HttpResponseMessage Definitions(params string[] entries) => new(HttpStatusCode.OK)
    {
        Content = new StringContent("{\"models\":[" + string.Join(",", entries) + "]}", Encoding.UTF8, "application/json")
    };

    // Sanitised shapes recorded from fal.ai's published catalogue on 2026-11-26:
    // a queue-style definition whose generation POST resolves locally and whose
    // result GET describes one inline image.
    private static string Definition(string id, string name, string tags = "\"image-editing\",\"multi-reference\"",
        string? input = null, string date = "2026-11-11T10:00:51Z", string status = "active") =>
        $$"""
        {
          "endpoint_id": "{{id}}",
          "metadata": { "display_name": "{{name}}", "category": "image-to-image", "status": "{{status}}", "tags": [{{tags}}], "date": "{{date}}" },
          "openapi": {
            "openapi": "3.1.0",
            "components": { "schemas": {
              "QueueStatus": { "type": "object", "required": [ "status", "request_id" ], "properties": {
                "status": { "type": "string" }, "request_id": { "type": "string" } } },
              "EditInput": {{input ?? ReferenceListInput()}},
              "EditOutput": { "type": "object", "required": [ "images" ], "properties": {
                "images": { "type": "array", "items": { "$ref": "#/components/schemas/Image" } } } },
              "ImageSize": { "type": "object", "properties": {
                "width": { "type": "integer", "maximum": 14142, "exclusiveMinimum": 0 },
                "height": { "type": "integer", "maximum": 14142, "exclusiveMinimum": 0 } } },
              "Image": { "type": "object", "required": [ "url" ], "properties": { "url": { "type": "string" } } }
            } },
            "paths": {
              "/internal/edit": { "post": {
                "requestBody": { "required": true, "content": { "application/json": { "schema": { "$ref": "#/components/schemas/EditInput" } } } },
                "responses": { "200": { "description": "queued", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/QueueStatus" } } } } } } },
              "/internal/edit/requests/{request_id}": { "get": {
                "responses": { "200": { "description": "result", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/EditOutput" } } } } } } },
              "/internal/edit/requests/{request_id}/status": { "get": {
                "responses": { "200": { "description": "status", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/QueueStatus" } } } } } } }
            }
          }
        }
        """;

    private static string ReferenceListInput(bool requiredMask = false, bool syncMode = true, string? extraRequired = null)
    {
        string required = "[ \"prompt\", \"image_urls\"" +
            (requiredMask ? ", \"mask_image_url\"" : "") +
            (extraRequired is null ? "" : ", \"" + extraRequired + "\"") + " ]";
        string properties = "\"prompt\": { \"type\": \"string\" }, " +
            "\"image_urls\": { \"type\": \"array\", \"items\": { \"type\": \"string\" } }," +
            (requiredMask ? " \"mask_image_url\": { \"type\": \"string\" }," : "") +
            (extraRequired is null ? "" : " \"" + extraRequired + "\": { \"type\": \"string\" },") +
            " \"image_size\": { \"anyOf\": [ { \"$ref\": \"#/components/schemas/ImageSize\" }, { \"enum\": [ \"square_hd\", \"auto_2K\" ], \"type\": \"string\" } ]," +
            " \"x-fal\": { \"min_area\": 921600, \"max_area\": 8294400, \"max_aspect_ratio\": 16 } }," +
            " \"num_images\": { \"type\": \"integer\", \"minimum\": 1, \"maximum\": 6, \"default\": 1 }," +
            " \"output_format\": { \"enum\": [ \"jpeg\", \"png\" ], \"type\": \"string\", \"default\": \"png\" }" +
            (syncMode ? ", \"sync_mode\": { \"type\": \"boolean\", \"default\": false }" : "");
        return "{ \"type\": \"object\", \"required\": " + required + ", \"properties\": { " + properties + " } }";
    }

    private static string SingleReferenceInput() =>
        """
        { "type": "object", "required": [ "prompt", "image_url" ], "properties": {
            "prompt": { "type": "string" },
            "image_url": { "type": "string" },
            "strength": { "type": "number", "minimum": 0.01, "maximum": 1, "default": 0.85 },
            "image_size": { "anyOf": [ { "$ref": "#/components/schemas/ImageSize" }, { "enum": [ "square_hd" ], "type": "string" } ] },
            "num_images": { "type": "integer", "minimum": 1, "maximum": 10, "default": 1 },
            "output_format": { "enum": [ "jpeg", "png" ], "type": "string", "default": "png" },
            "sync_mode": { "type": "boolean", "default": false },
            "easycontrols": { "type": "array", "items": { "$ref": "#/components/schemas/EasyControlWeight" }, "default": [] }
          } }
        """;

    private static string StyleOnlyInput() =>
        """
        { "type": "object", "required": [ "prompt" ], "properties": {
            "prompt": { "type": "string" },
            "image_size": { "anyOf": [ { "$ref": "#/components/schemas/ImageSize" }, { "enum": [ "square_hd" ], "type": "string" } ] },
            "num_images": { "type": "integer", "minimum": 1, "maximum": 10, "default": 1 },
            "output_format": { "enum": [ "jpeg", "png" ], "type": "string", "default": "png" },
            "sync_mode": { "type": "boolean", "default": false }
          } }
        """;

    private static HttpResponseMessage Json(object payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
    };
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public int Calls => Requests.Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(handle(request));
        }
    }
    private sealed class Codec(byte[]? final = null) : IImageProcessor
    {
        public byte[] PrepareReference(byte[] png, ResolutionPlan plan) => throw new InvalidOperationException("The prepared reference must be reused.");
        public byte[] NormalizeResult(byte[] png, ResolutionPlan plan) => final ?? png;
    }
}
