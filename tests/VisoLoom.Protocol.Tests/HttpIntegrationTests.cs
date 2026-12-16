using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using VisoLoom.Core;
using VisoLoom.Protocol;
using VisoLoom.Providers;
using VisoLoom.ReferenceServer;
using VisoLoom.Tests;
using Xunit;

namespace VisoLoom.Protocol.Tests;

public sealed class HttpIntegrationTests
{
    [Fact]
    public async Task CaptureTestVerifiesOriginalBytesBeforeResizingOnlyTheLocalExport()
    {
        await using var host = await RunningServer.Start();
        var codec = new ExportCodec();
        using var provider = new LocalProviderClient(host.Origin, host.Token, images: codec);
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.ReferencePlan(scene.Frame, new(4, 2));
        var result = await provider.RenderAsync(scene, new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png },
            new() { RequestedOutput = plan.Final }, plan);
        Assert.True(codec.SawOriginal);
        Assert.Equal(plan, result.Metadata.Plan);
        Assert.Equal(plan.Final, PngHeader.Read(result.PngBytes));
        Assert.Equal(SceneFixture.Png, result.NativePngBytes);
        Assert.Equal(ContentDigest.Sha256(result.PngBytes), result.Metadata.OutputSha256);
        Assert.Equal(ContentDigest.Sha256(SceneFixture.Png), result.Metadata.NativeOutputSha256);
        Assert.True(result.Metadata.IsUnchangedReference); // Server response; export resize is local.
        var snapshot = ComparisonSnapshot.Create(scene, SceneFixture.Png, result, codec);
        Assert.Equal(plan.Final, snapshot.Frame);
        using var fitted = snapshot.OpenSource();
        using var buffer = new MemoryStream();
        fitted.CopyTo(buffer);
        Assert.Equal(plan.Final, PngHeader.Read(buffer.ToArray()));
    }

    private sealed class ExportCodec : IImageProcessor
    {
        public bool SawOriginal;
        public byte[] PrepareReference(byte[] png, ResolutionPlan plan) => throw new InvalidOperationException("The server must receive the original capture.");
        public byte[] NormalizeResult(byte[] png, ResolutionPlan plan)
        {
            SawOriginal = png.SequenceEqual(SceneFixture.Png);
            return HeaderFixture(plan.Final); // Real pixel processing is covered by the native fixture.
        }
    }

    [Fact]
    public async Task AutomaticConnectionAuthenticatesAndReturnsUnchangedCapture()
    {
        string pipeName = "vl-" + Guid.NewGuid().ToString("N")[..16];
        await using var host = await RunningServer.Start(configure: o => o with { DevelopmentPipeName = pipeName });
        var connection = await LocalDevelopmentConnection.FindAsync(pipeName: pipeName);
        Assert.NotNull(connection);
        Assert.Equal(host.Origin, connection.Endpoint);
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var repeated = await LocalDevelopmentConnection.FindAsync(pipeName: pipeName);
            Assert.NotNull(repeated);
            Assert.Equal(connection.Token, repeated.Token);
        }
        using var provider = new LocalProviderClient(connection.Endpoint, connection.Token);
        Assert.True((await provider.DiscoverAsync()).Models.Single().IsDevelopmentPassthrough);
        var scene = SceneFixture.Create();
        var result = await provider.RenderAsync(scene, new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png },
            new() { RequestedOutput = scene.Frame }, SceneFixture.Plan(scene.Frame));
        Assert.Equal(SceneFixture.Png, result.PngBytes);
        using var anonymous = new HttpClient { BaseAddress = connection.Endpoint };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/capabilities")).StatusCode);
    }

    [Fact]
    public async Task AutomaticConnectionRefreshesRotatedTokenAfterServiceRestart()
    {
        string pipeName = "vl-" + Guid.NewGuid().ToString("N")[..16];
        await using var host = await RunningServer.Start(configure: o => o with { DevelopmentPipeName = pipeName });
        var before = await LocalDevelopmentConnection.FindAsync(pipeName: pipeName);
        Assert.NotNull(before);
        await host.Restart(rotateToken: true);
        var after = await LocalDevelopmentConnection.FindAsync(pipeName: pipeName);
        Assert.NotNull(after);
        Assert.Equal(before.Endpoint, after.Endpoint);
        Assert.NotEqual(before.Token, after.Token);
        using var stale = new LocalProviderClient(before.Endpoint, before.Token);
        await Assert.ThrowsAsync<ProviderException>(() => stale.DiscoverAsync());
        using var fresh = new LocalProviderClient(after.Endpoint, after.Token);
        await fresh.DiscoverAsync();
    }

    [Fact]
    public async Task OfflineLocalDiscoveryReportsEngineUnavailable()
    {
        using var provider = new LocalProviderClient(new Uri("http://127.0.0.1:5179/"),
            new string('a', 64), new Handler(_ => throw new HttpRequestException("Connection refused.")));

        var failure = await Assert.ThrowsAsync<ProviderException>(() => provider.DiscoverAsync());

        Assert.Equal("engineUnavailable", failure.Code);
    }

    [Fact]
    public async Task CompleteProviderRoundTripReturnsIdenticalPng()
    {
        await using var host = await RunningServer.Start();
        using var provider = new LocalProviderClient(host.Origin, host.Token);
        var capabilities = await ((IRenderProvider)provider).DiscoverAsync();
        Assert.Equal("local", capabilities.ProviderId);
        Assert.True(capabilities.Models.Single().IsDevelopmentPassthrough);
        var scene = SceneFixture.Create();
        var result = await provider.RenderAsync(scene, new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png }, new() { RequestedOutput = scene.Frame }, SceneFixture.Plan(scene.Frame));
        Assert.Equal(SceneFixture.Png, result.PngBytes);
        Assert.True(result.Metadata.IsUnchangedReference);
        Assert.Equal("local", result.Metadata.ProviderId);
    }

    [Fact]
    public async Task ReconnectingSameCaptureReusesAcceptedJob()
    {
        await using var host = await RunningServer.Start();
        var scene = SceneFixture.Create();
        var assets = new Dictionary<string, byte[]>
        {
            ["reference.png"] = SceneFixture.Png
        };
        var intent = new RenderIntent
        {
            RequestedOutput = scene.Frame
        };
        using var firstClient = new LocalProviderClient(host.Origin, host.Token);
        var first = await firstClient.RenderAsync(scene, assets, intent, SceneFixture.Plan(scene.Frame));
        using var reconnected = new LocalProviderClient(host.Origin, host.Token);
        var second = await reconnected.RenderAsync(scene, assets, intent, SceneFixture.Plan(scene.Frame));
        Assert.Equal(first.Metadata.ResultId, second.Metadata.ResultId);
        Assert.Equal(first.PngBytes, second.PngBytes);
    }

    [Fact]
    public async Task NullCollectionsAreReportedAsValidationErrors()
    {
        await using var host = await RunningServer.Start();
        using var client = host.Client();
        var upload = Upload.Create();
        using var document = JsonDocument.Parse(upload.Scene);
        var scene = JsonSerializer.Deserialize<SceneManifest>(upload.Scene, WireJson.Options)! with
        {
            Passes = null!
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(scene, new JsonSerializerOptions(WireJson.Options) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never });
        upload = new Upload
        {
            Scene = bytes,
            Request = upload.Request with
            {
                SceneDigest = ContentDigest.Sha256(bytes)
            }
        };
        var response = await upload.Send(client, "null-passes");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task AuthenticationAndBrowserOriginsAreRejected()
    {
        await using var host = await RunningServer.Start();
        using var anonymous = new HttpClient
        {
            BaseAddress = host.Origin
        };
        var response = await anonymous.GetAsync("/api/v1/capabilities");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var error = JsonSerializer.Deserialize<ProblemResponse>(await response.Content.ReadAsByteArrayAsync(), WireJson.Options)!;
        Assert.Equal(401, error.Status);
        Assert.Equal("authenticationRequired", error.Code);
        using var browser = host.Client();
        browser.DefaultRequestHeaders.Add("Origin", "http://127.0.0.1:1234");
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/api/v1/capabilities")).StatusCode);
        using var wrongHost = host.Client();
        wrongHost.DefaultRequestHeaders.Host = "evil.example";
        Assert.Equal(HttpStatusCode.Forbidden, (await wrongHost.GetAsync("/api/v1/capabilities")).StatusCode);
    }

    [Fact]
    public async Task LostSubmissionCanBeReconciledAndConflictingReplayRejected()
    {
        await using var host = await RunningServer.Start(slow: true);
        using var client = host.Client();
        var upload = Upload.Create();
        var first = await Read<JobResponse>(await upload.Send(client, "same-key"));
        var retry = await Read<JobResponse>(await upload.Send(client, "same-key"));
        Assert.Equal(first.Id, retry.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await Upload.Create().Send(client, "same-key")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/jobs/{Guid.NewGuid():D}")).StatusCode);
    }

    [Fact]
    public async Task QueueCancellationIsTerminalAndIdempotent()
    {
        await using var host = await RunningServer.Start(slow: true);
        using var client = host.Client();
        var job = await Read<JobResponse>(await Upload.Create().Send(client, "cancel-me"));
        var cancelled = await Read<JobResponse>(await client.PostAsync($"/api/v1/jobs/{job.Id:D}/cancel", null));
        var again = await Read<JobResponse>(await client.PostAsync($"/api/v1/jobs/{job.Id:D}/cancel", null));
        Assert.Equal(ServerJobState.Cancelled, cancelled.State);
        Assert.True(cancelled.CancelRequested);
        Assert.Equal(cancelled.Revision, again.Revision);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/jobs/{job.Id:D}/outputs/reference")).StatusCode);
    }

    [Fact]
    public async Task RestartMarksUnfinishedJobsFailedAndPreservesIdempotency()
    {
        await using var host = await RunningServer.Start(slow: true);
        var upload = Upload.Create();
        Guid id;
        using (var client = host.Client())
            id = (await Read<JobResponse>(await upload.Send(client, "restart"))).Id;
        await host.Restart();
        using var after = host.Client();
        var job = await Read<JobResponse>(await after.GetAsync($"/api/v1/jobs/{id:D}"));
        Assert.Equal(ServerJobState.Failed, job.State);
        Assert.Equal("serverRestarted", job.Failure?.Code);
        Assert.Equal(id, (await Read<JobResponse>(await upload.Send(after, "restart"))).Id);
    }

    [Fact]
    public async Task CompletedOutputSurvivesRestartAndCancellationDoesNotEraseIt()
    {
        await using var host = await RunningServer.Start();
        using var provider = new LocalProviderClient(host.Origin, host.Token);
        var scene = SceneFixture.Create();
        var result = await provider.RenderAsync(scene, new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png }, new() { RequestedOutput = scene.Frame }, SceneFixture.Plan(scene.Frame));
        await host.Restart();
        using var client = host.Client();
        var job = await Read<JobResponse>(await client.PostAsync($"/api/v1/jobs/{result.Metadata.ResultId:D}/cancel", null));
        Assert.Equal(ServerJobState.Completed, job.State);
        Assert.Equal(SceneFixture.Png, await client.GetByteArrayAsync(job.Result!.Outputs[0].DownloadPath));
    }

    [Fact]
    public async Task UploadValidationRejectsTamperedAndUndeclaredAssets()
    {
        await using var host = await RunningServer.Start();
        using var client = host.Client();
        var tampered = Upload.Create();
        tampered.Reference[33] ^= 1;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await tampered.Send(client, "tampered")).StatusCode);
        var upload = Upload.Create();
        Assert.Equal(HttpStatusCode.BadRequest, (await upload.Send(client, "traversal", fileName: "../reference.png")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await upload.Send(client, "extra", extra: true)).StatusCode);
        var prompt = Upload.Create();
        prompt.Request = prompt.Request with
        {
            Intent = prompt.Request.Intent with
            {
                UserPrompt = "make a sketch"
            }
        };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await prompt.Send(client, "prompt")).StatusCode);
    }

    [Fact]
    public async Task FullQueueAndByteLimitsReturnStructuredErrors()
    {
        await using var host = await RunningServer.Start(slow: true, configure: o => o with
        {
            QueueCapacity = 1,
            MaximumImageBytes = 1024,
            MaximumRequestBytes = 8192
        });
        using var client = host.Client();
        Assert.Equal(HttpStatusCode.Accepted, (await Upload.Create().Send(client, "one")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Upload.Create().Send(client, "two")).StatusCode);
        using var huge = new ByteArrayContent(new byte[9000]);
        huge.Headers.ContentType = new("multipart/form-data");
        var response = await client.PostAsync("/api/v1/jobs", huge); // Key validation precedes body parsing.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/jobs")
        {
            Content = new ByteArrayContent(new byte[9000])
        };
        message.Headers.Add("Idempotency-Key", "large");
        message.Content.Headers.ContentType = new("multipart/form-data");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.SendAsync(message)).StatusCode);
    }

    [Fact]
    public async Task KnownExpiredJobsReturnGone()
    {
        await using var host = await RunningServer.Start(slow: true, configure: o => o with { Retention = TimeSpan.FromMilliseconds(20) });
        using var client = host.Client();
        var job = await Read<JobResponse>(await Upload.Create().Send(client, "expire"));
        await client.PostAsync($"/api/v1/jobs/{job.Id:D}/cancel", null);
        await Task.Delay(60);
        Assert.Equal(HttpStatusCode.Gone, (await client.GetAsync($"/api/v1/jobs/{job.Id:D}")).StatusCode);
    }

    [Fact]
    public async Task ProviderDoesNotFollowRedirects()
    {
        var calls = 0;
        using var handler = new Handler(request =>
        {
            calls++;
            return new(HttpStatusCode.Redirect)
            {
                Headers =
                {
                    Location = new Uri("https://example.invalid/steal")
                },
                Content = new StringContent("")
            };
        });
        using var provider = new LocalProviderClient(new("http://127.0.0.1:5179"), "test-only-token", handler);
        await Assert.ThrowsAsync<ProviderException>(() => provider.DiscoverAsync());
        Assert.Equal(1, calls);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(handle(request));
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<T>(await response.Content.ReadAsByteArrayAsync(), WireJson.Options)!;
    }

    private sealed class Upload
    {
        private string? discoveredRevision;
        public required JobSubmission Request { get; set; }
        public required byte[] Scene { get; init; }
        public byte[] Reference { get; init; } = SceneFixture.Png;

        public static Upload Create()
        {
            var scene = SceneFixture.Create();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(scene, WireJson.Options);
            return new()
            {
                Scene = bytes,
                Request = new()
                {
                    ClientRequestId = Guid.NewGuid(),
                    ModelId = ReferenceCapabilities.ModelId,
                    ModelVersion = ReferenceCapabilities.ModelVersion,
                    CapabilityRevision = ReferenceCapabilities.Revision,
                    SceneDigest = ContentDigest.Sha256(bytes),
                    Intent = new()
                    {
                        RequestedOutput = scene.Frame
                    },
                    Plan = SceneFixture.Plan(scene.Frame)
                }
            };
        }

        public async Task<HttpResponseMessage> Send(HttpClient client, string key, string fileName = "reference.png", bool extra = false)
        {
            discoveredRevision ??= (await Read<CapabilitiesResponse>(await client.GetAsync("/api/v1/capabilities"))).CapabilityRevision;
            Request = Request with
            {
                CapabilityRevision = discoveredRevision
            };
            using var body = new MultipartFormDataContent();
            Add("request", JsonSerializer.SerializeToUtf8Bytes(Request, WireJson.Options), "application/json", "request.json");
            Add("scene", Scene, "application/json", "scene.json");
            Add("reference.png", Reference, "image/png", fileName);
            if (extra)
                Add("geometry", [
                    1,
                2,
                3
                ], "application/octet-stream", "geometry");
            using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/jobs")
            {
                Content = body
            };
            message.Headers.Add("Idempotency-Key", key);
            return await client.SendAsync(message);
            void Add(string name, byte[] bytes, string mime, string file)
            {
                var part = new ByteArrayContent(bytes);
                part.Headers.ContentType = new(mime);
                body.Add(part, name, file);
            }
        }
    }

    [Fact]
    public async Task YourServerRendersReviewedBytesOverAuthenticatedHttps()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        string certificateFile = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pfx");
        try
        {
            File.WriteAllBytes(certificateFile, certificate.Export(X509ContentType.Pfx));
            var engine = new FixtureEngine
            {
                WaitForRelease = true,
                ReportedStep = new JobStepProgress { Phase = "generating", Step = 1, Steps = 4, PreviewPath = "server-preview.png" }
            };
            await using var host = await RunningServer.Start(configure: o => o with
            {
                Office = new(new Uri($"https://127.0.0.1:{o.Port}/"), IPAddress.Loopback, certificateFile),
                LocalEngine = engine
            });
            using var untrusted = LocalProviderClient.ForServer(host.Origin, host.Token);
            await Assert.ThrowsAsync<ProviderException>(() => untrusted.DiscoverAsync());
            using var unauthorized = LocalProviderClient.ForServer(host.Origin, "wrong", handler: TrustFixtureCertificate());
            var denied = await Assert.ThrowsAsync<ProviderException>(() => unauthorized.DiscoverAsync());
            Assert.Equal("authenticationRequired", denied.Code);
            using var discovery = LocalProviderClient.ForServer(host.Origin, host.Token, handler: TrustFixtureCertificate());
            var model = Assert.Single((await discovery.DiscoverAsync()).Models);
            Assert.Equal(engine.Models[0].Id, model.Id);
            Assert.Equal(engine.Models[0].Version, model.Version);
            Assert.Equal(0, engine.Calls);

            using var handler = TrustFixtureCertificate();
            using var unauthorizedHost = new HttpClient(handler, disposeHandler: false) { BaseAddress = host.Origin };
            using var wrongOrigin = new HttpRequestMessage(HttpMethod.Get, "/api/v1/capabilities");
            wrongOrigin.Headers.Host = $"127.0.0.1:{(host.Origin.Port == 65535 ? 65534 : host.Origin.Port + 1)}";
            wrongOrigin.Headers.Authorization = new("Bearer", host.Token);
            using var denial = await unauthorizedHost.SendAsync(wrongOrigin);
            Assert.Equal(HttpStatusCode.Forbidden, denial.StatusCode);

            using var renderer = LocalProviderClient.ForServer(host.Origin, host.Token, model.Id, new FixtureCodec(),
                handler: TrustFixtureCertificate());
            var scene = SceneFixture.Create();
            var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, model.Resolution);
            byte[] prepared = HeaderFixture(plan.Native);
            var intent = new RenderIntent { RequestedOutput = scene.Frame, EffectivePrompt = PreservationRules.Objective };
            var reported = new TaskCompletionSource<ProviderProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
            var render = renderer.RenderPreparedAsync(scene, new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png },
                intent, plan, prepared, new CollectorProgress(progress =>
                {
                    if (progress.Step == 1) reported.TrySetResult(progress);
                }));
            try
            {
                var live = await reported.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(4, live.Steps);
                Assert.Null(live.PreviewPath);
            }
            finally { engine.Release.TrySetResult(); }
            var result = await render;
            Assert.Equal("server", result.Metadata.ProviderId);
            Assert.Equal(model.Version, result.Metadata.ModelVersion);
            Assert.Equal(plan, result.Metadata.Plan);
            Assert.Equal(SceneFixture.Png, result.PngBytes);
            Assert.Equal(ContentDigest.Sha256(prepared), engine.InputHash);
            Assert.Equal(intent.EffectivePrompt, engine.Submission!.Intent.EffectivePrompt);
            Assert.Equal(1, engine.Calls);
        }
        finally { File.Delete(certificateFile); }

        HttpClientHandler TrustFixtureCertificate() => new()
        {
            AllowAutoRedirect = false, UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, offered, _, errors) => offered is not null &&
                (errors & ~System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors) == 0 &&
                offered.RawData.AsSpan().SequenceEqual(certificate.RawData)
        };
    }

    [Fact]
    public void NativeMaterialStudyPreservesVisibleSurfacesWithoutSuggestingNewObjects()
    {
        var definition = ManagedModels.KleinFourBNative;
        var model = definition.Create("fixture");
        var caps = ReferenceCapabilities.Create() with { Models = [model] };
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, model.Resolution);
        byte[] image = HeaderFixture(plan.Native);
        var preset = new RepresentationPreset { Id = "material-study", Name = "Material Study", BaseInstruction = "Study." };
        const string cue = "Keep the warm timber on the back wall only.";
        var intent = definition.Compose(preset, cue, scene.Frame);
        Assert.Equal($"Study.\n\n{intent.PreservationObjective}\n\n{cue}", intent.EffectivePrompt);
        Assert.Contains("material boundaries", intent.EffectivePrompt);
        Assert.DoesNotContain("stairs", intent.EffectivePrompt);
        Assert.Empty(intent.DisclosedContextFields);
        var submission = new JobSubmission
        {
            ClientRequestId = scene.SceneId, ModelId = model.Id, ModelVersion = model.Version,
            CapabilityRevision = caps.CapabilityRevision, SceneDigest = ContentDigest.Sha256(JsonSerializer.SerializeToUtf8Bytes(scene, WireJson.Options)),
            Intent = intent, Plan = plan, PreparedReference = new(plan.Native, image.LongLength, ContentDigest.Sha256(image))
        };
        bool Accepts(RenderIntent candidate) =>
            SubmissionValidator.Validate(submission with { Intent = candidate }, scene, image, caps).Count == 0;
        Assert.True(Accepts(intent));
        Assert.False(Accepts(intent with { EffectivePrompt = cue }));
        Assert.False(Accepts(intent with { PreservationObjective = cue }));
        Assert.False(Accepts(intent with { PresetId = "personal-study" }));
        Assert.False(Accepts(intent with { PresetRevision = "2" }));
        var server = definition.Compose(preset, cue, scene.Frame, forServer: true);
        Assert.True(Accepts(server));
        Assert.Contains(PreservationRules.Objective, server.EffectivePrompt);
        Assert.Contains(preset.VegetationPolicy, server.EffectivePrompt);
        Assert.Equal(server.EffectivePrompt, definition.Compose(preset with { Id = "personal-study" }, cue, scene.Frame).EffectivePrompt);
        Assert.Equal(server.EffectivePrompt, ManagedModels.KleinFourBit.Compose(preset, cue, scene.Frame).EffectivePrompt);
    }

    [Fact]
    public void YourServerAcceptsCompatibleThirdPartyProfilesAndExcludesDiagnostics()
    {
        var author = ManagedModels.KleinFourBit.Create("release-1") with { Id = "studio-edit", DisplayName = "Studio Edit" };
        var duplicate = author with { Id = "ambiguous" };
        var raw = ReferenceCapabilities.Create() with
        {
            Models = [ReferenceCapabilities.Create().Models.Single(), author, duplicate,
                duplicate with { Version = "release-2" }, author with { Id = "missing-input", RequiredPasses = [PassKind.Depth] }]
        };
        var caps = LocalProviderClient.CompatibleServerCapabilities(raw);
        Assert.Equal(author, Assert.Single(caps.Models));
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, author.Resolution);
        byte[] prepared = HeaderFixture(plan.Native);
        var submission = new JobSubmission
        {
            ClientRequestId = scene.SceneId, ModelId = author.Id, ModelVersion = author.Version,
            CapabilityRevision = caps.CapabilityRevision, SceneDigest = ContentDigest.Sha256(JsonSerializer.SerializeToUtf8Bytes(scene, WireJson.Options)),
            Intent = new() { EffectivePrompt = PreservationRules.Objective, RequestedOutput = scene.Frame },
            Plan = plan, PreparedReference = new(plan.Native, prepared.LongLength, ContentDigest.Sha256(prepared))
        };
        Assert.Empty(SubmissionValidator.Validate(submission, scene, prepared, caps, allowServerModels: true));
        Assert.Contains(SubmissionValidator.Validate(submission, scene, prepared, caps), error => error.Code == "unsupportedModel");
    }

    [Theory]
    [InlineData("http://192.0.2.1/")]
    [InlineData("https://192.0.2.1/subpath")]
    [InlineData("https://username@192.0.2.1/")]
    public void YourServerRequiresAnExplicitHttpsOrigin(string address) =>
        Assert.Throws<ArgumentException>(() => LocalProviderClient.ForServer(new Uri(address), "fixture"));

    [Fact]
    public async Task ManagedEditUsesReviewedBytesAndDurableIdentityWithoutRepeatingInference()
    {
        var engine = new FixtureEngine();
        await using var host = await RunningServer.Start(configure: o => o with { LocalEngine = engine });
        using var provider = new LocalProviderClient(host.Origin, host.Token, modelId: ManagedModels.KleinFourBit.Id, images: new FixtureCodec());
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, engine.Models[0].Resolution);
        byte[] prepared = HeaderFixture(plan.Native);
        var intent = new RenderIntent { PresetId = "fixture", RequestedOutput = scene.Frame, EffectivePrompt = PreservationRules.Objective + "\nArchitect's exact words." };
        var assets = new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png };
        var result = await provider.RenderPreparedAsync(scene, assets, intent, plan, prepared);
        Assert.False(result.Metadata.IsUnchangedReference);
        Assert.Equal(ManagedModels.KleinFourBit.Id, result.Metadata.ModelId);
        Assert.Equal(ContentDigest.Sha256(prepared), engine.InputHash);
        Assert.Equal(intent.EffectivePrompt, engine.Submission!.Intent.EffectivePrompt);
        Assert.NotNull(result.NativePngBytes);
        Assert.Equal(SceneFixture.Png, result.PngBytes);
        var recovered = await provider.RenderPreparedAsync(scene, assets, intent, plan, prepared);
        Assert.Equal(result.Metadata.ResultId, recovered.Metadata.ResultId);
        Assert.Equal(1, engine.Calls);
        var conflict = await Assert.ThrowsAsync<ProviderException>(() => provider.RenderPreparedAsync(scene, assets,
            intent with { EffectivePrompt = intent.EffectivePrompt + " changed" }, plan, prepared));
        Assert.Equal("idempotencyConflict", conflict.Code);
        Assert.Equal(1, engine.Calls);
        using var anonymous = new HttpClient { BaseAddress = host.Origin };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/capabilities")).StatusCode);
    }

    [Theory]
    [InlineData("systemMemoryPressure", "This computer is low on memory. Close a large document or app and try again.")]
    [InlineData("memoryMonitorUnavailable", "The engine could not check memory use. Check the local engine in Settings and try again.")]
    [InlineData("modelMemoryFit", "This model needs more memory alongside Rhino. Choose a smaller local model.")]
    [InlineData("memoryBudget", "The render reached the model’s memory limit. Try a smaller output size or a smaller model.")]
    public async Task ManagedRenderFailureOffersAnActionAndKeepsDiagnosticIdentity(string code, string message)
    {
        var engine = new FixtureEngine { Failure = new(code, "Internal engine message") };
        await using var host = await RunningServer.Start(configure: o => o with { LocalEngine = engine });
        var model = engine.Models.Single();
        using var renderer = new LocalProviderClient(host.Origin, host.Token, modelId: model.Id, images: new FixtureCodec());
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, model.Resolution);
        var intent = new RenderIntent { RequestedOutput = scene.Frame, EffectivePrompt = PreservationRules.Objective };
        var failure = await Assert.ThrowsAsync<ProviderException>(() => renderer.RenderPreparedAsync(scene,
            new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png }, intent, plan, HeaderFixture(plan.Native)));
        Assert.Equal(message, failure.Message);
        Assert.Equal(code, failure.Code);
        Assert.Equal(await engine.Started.Task, failure.JobId);
    }

    [Fact]
    public async Task ManagedJobCarriesLiveStepProgressUntilItCompletes()
    {
        var engine = new FixtureEngine
        {
            WaitForRelease = true,
            ReportedStep = new JobStepProgress { Phase = "generating", Step = 1, Steps = 4, EtaSeconds = 202 }
        };
        await using var host = await RunningServer.Start(configure: o => o with { LocalEngine = engine });
        using var provider = new LocalProviderClient(host.Origin, host.Token, modelId: ManagedModels.KleinFourBit.Id, images: new FixtureCodec());
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, engine.Models[0].Resolution);
        var intent = new RenderIntent { RequestedOutput = scene.Frame, EffectivePrompt = PreservationRules.Objective };
        var reported = new List<ProviderProgress>();
        var render = provider.RenderPreparedAsync(scene, new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png },
            intent, plan, HeaderFixture(plan.Native), new CollectorProgress(reported.Add));
        Guid id = await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        bool seen = false;
        for (var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);DateTime.UtcNow < deadline && !seen;await Task.Delay(100))
            lock (reported)
                seen = reported.Any(p => p.Stage == "rendering" && p.Phase == "generating" && p.Step == 1 && p.Steps == 4 && p.EtaSeconds == 202);
        Assert.True(seen);
        using var client = host.Client();
        using var response = await client.GetAsync($"/api/v1/jobs/{id:D}");
        var live = SubmissionValidator.Deserialize<JobResponse>(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(ServerJobState.Running, live.State);
        Assert.Equal("generating", live.StepProgress!.Phase);
        Assert.Equal(1, live.StepProgress.Step);
        Assert.Equal(4, live.StepProgress.Steps);
        Assert.Equal(202, live.StepProgress.EtaSeconds);
        engine.Release.TrySetResult();
        var result = await render;
        Assert.False(result.Metadata.IsUnchangedReference);
        using var done = await client.GetAsync($"/api/v1/jobs/{id:D}");
        var finished = SubmissionValidator.Deserialize<JobResponse>(await done.Content.ReadAsByteArrayAsync());
        Assert.True(finished.IsTerminal);
        Assert.Null(finished.StepProgress);
    }

    private sealed class CollectorProgress(Action<ProviderProgress> sink) : IProgress<ProviderProgress>
    {
        public void Report(ProviderProgress value) => sink(value);
    }

    [Fact]
    public async Task ManagedCancellationRemainsRunningUntilWorkerConfirmsExit()
    {
        var engine = new FixtureEngine { WaitForRelease = true };
        await using var host = await RunningServer.Start(configure: o => o with { LocalEngine = engine });
        using var provider = new LocalProviderClient(host.Origin, host.Token, modelId: ManagedModels.KleinFourBit.Id, images: new FixtureCodec());
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, engine.Models[0].Resolution);
        var render = provider.RenderPreparedAsync(scene, new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png },
            new() { RequestedOutput = scene.Frame, EffectivePrompt = PreservationRules.Objective }, plan, HeaderFixture(plan.Native));
        Guid id = await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var client = host.Client();
        using var cancellation = await client.PostAsync($"/api/v1/jobs/{id:D}/cancel", null);
        var requested = SubmissionValidator.Deserialize<JobResponse>(await cancellation.Content.ReadAsByteArrayAsync());
        Assert.Equal(ServerJobState.Running, requested.State);
        Assert.True(requested.CancelRequested);
        Assert.False(engine.Stopped);
        engine.Release.SetResult();
        var failure = await Assert.ThrowsAsync<ProviderException>(() => render);
        Assert.Equal("cancelled", failure.Code);
        Assert.True(engine.Stopped);
        Assert.Equal(1, engine.Calls);
    }

    [Fact]
    public async Task ManagedInvalidFrameAndPromptOverflowNeverReachWorker()
    {
        var engine = new FixtureEngine();
        await using var host = await RunningServer.Start(configure: o => o with { LocalEngine = engine });
        using var provider = new LocalProviderClient(host.Origin, host.Token, modelId: ManagedModels.KleinFourBit.Id, images: new FixtureCodec());
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, engine.Models[0].Resolution);
        var assets = new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png };
        var intent = new RenderIntent { RequestedOutput = scene.Frame, EffectivePrompt = PreservationRules.Objective };
        await Assert.ThrowsAsync<ProviderException>(() => provider.RenderPreparedAsync(scene, assets, intent, plan, SceneFixture.Png));
        await Assert.ThrowsAsync<ProviderException>(() => provider.RenderPreparedAsync(scene, assets,
            intent with { EffectivePrompt = intent.EffectivePrompt + new string('界', 1000) }, plan, HeaderFixture(plan.Native)));
        Assert.Equal(0, engine.Calls);
    }

    [Fact]
    public async Task DevelopmentHandoffFileCarriesTheSessionTokenAndIsRemovedOnStop()
    {
        string path = Path.Combine(Path.GetTempPath(), "VisoLoom-handoff-" + Guid.NewGuid().ToString("N"), LocalDevelopmentHandshake.HandoffFileName);
        await using (var host = await RunningServer.Start(configure: o => o with
        {
            DevelopmentPipeName = "vl-" + Guid.NewGuid().ToString("N")[..16],
            DevelopmentHandoffPath = path
        }))
        {
            Assert.True(File.Exists(path));
            var connection = LocalDevelopmentHandshake.Decode(File.ReadAllBytes(path));
            Assert.Equal(new Uri($"http://127.0.0.1:{host.Origin.Port}/"), connection.Endpoint);
            Assert.Equal(host.Token, connection.Token);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(path));
        }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task RestartRotatesTheHandoffFileToTheLiveToken()
    {
        string path = Path.Combine(Path.GetTempPath(), "VisoLoom-handoff-" + Guid.NewGuid().ToString("N"), LocalDevelopmentHandshake.HandoffFileName);
        await using var host = await RunningServer.Start(configure: o => o with
        {
            DevelopmentPipeName = "vl-" + Guid.NewGuid().ToString("N")[..16],
            DevelopmentHandoffPath = path
        });
        await host.Restart(rotateToken: true);
        Assert.Equal(host.Token, LocalDevelopmentHandshake.Decode(File.ReadAllBytes(path)).Token);
    }

    [Fact]
    public async Task TestServersNeverPublishTheDevelopmentHandoffToTheRealUserDataDirectory()
    {
        await using var host = await RunningServer.Start(configure: o => o with { DevelopmentPipeName = "vl-" + Guid.NewGuid().ToString("N")[..16] });
        Assert.NotNull(host.DevelopmentHandoffPath);
        Assert.NotEqual(LocalDevelopmentHandshake.HandoffFilePath(), host.DevelopmentHandoffPath);
        Assert.StartsWith(Path.GetTempPath(), host.DevelopmentHandoffPath);
        Assert.True(File.Exists(host.DevelopmentHandoffPath));
    }

    [Fact]
    public async Task ManagedModelIsNotAdvertisedWithoutConfiguredReadyEngine()
    {
        await using var host = await RunningServer.Start();
        using var provider = new LocalProviderClient(host.Origin, host.Token, modelId: ManagedModels.KleinFourBit.Id, images: new FixtureCodec());
        Assert.Equal("modelUnavailable", (await Assert.ThrowsAsync<ProviderException>(() => provider.DiscoverAsync())).Code);
    }

    [Fact]
    public async Task ManagedRetentionRemovesFinishedEngineCopyWithoutRepeatingInference()
    {
        var engine = new FixtureEngine();
        await using var host = await RunningServer.Start(configure: o => o with { LocalEngine = engine });
        using var provider = new LocalProviderClient(host.Origin, host.Token, modelId: ManagedModels.KleinFourBit.Id, images: new FixtureCodec());
        var scene = SceneFixture.Create();
        var plan = ResolutionPlanner.Plan(scene.Frame, scene.Frame, engine.Models[0].Resolution);
        var result = await provider.RenderPreparedAsync(scene, new Dictionary<string, byte[]> { ["reference.png"] = SceneFixture.Png },
            new() { RequestedOutput = scene.Frame, EffectivePrompt = PreservationRules.Objective }, plan, HeaderFixture(plan.Native));
        Assert.True(Directory.Exists(engine.Mirror));
        await host.Restart(beforeStart: root =>
        {
            string path = Path.Combine(root, result.Metadata.ResultId.ToString("N"), "job.json");
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            json["job"]!["createdAt"] = DateTimeOffset.UtcNow.AddDays(-2);
            File.WriteAllText(path, json.ToJsonString());
        });
        Assert.False(Directory.Exists(engine.Mirror));
        Assert.Equal(1, engine.Calls);
        using var client = host.Client();
        Assert.Equal(HttpStatusCode.Gone, (await client.GetAsync($"/api/v1/jobs/{result.Metadata.ResultId:D}")).StatusCode);
    }

    // These are explicitly header-only protocol fixtures, not decoded model outputs.
    private static byte[] HeaderFixture(PixelSize size)
    {
        byte[] png = SceneFixture.Png.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16, 4), size.Width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20, 4), size.Height);
        return png;
    }
    private sealed class FixtureCodec : IImageProcessor
    {
        public byte[] PrepareReference(byte[] png, ResolutionPlan plan) => throw new Exception("Reviewed bytes must be reused.");
        public byte[] NormalizeResult(byte[] png, ResolutionPlan plan) => SceneFixture.Png;
    }
    private sealed class FixtureEngine : ILocalEngine
    {
        public IReadOnlyList<ModelCapabilities> Models => [ManagedModels.KleinFourBit.Create("authored-fixture")];
        public int Calls;
        public string? InputHash;
        public JobSubmission? Submission;
        public string? Mirror;
        public bool WaitForRelease, Stopped;
        public JobStepProgress? ReportedStep;
        public JobFailure? Failure;
        public TaskCompletionSource<Guid> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<LocalEngineOutcome> EditAsync(Guid id, string directory, JobSubmission submission, Func<bool> cancelled, CancellationToken ct,
            Action<JobStepProgress?>? reportProgress = null)
        {
            Interlocked.Increment(ref Calls);
            InputHash = ContentDigest.Sha256(await File.ReadAllBytesAsync(Path.Combine(directory, "reference.png"), ct));
            Submission = submission;
            Started.TrySetResult(id);
            reportProgress?.Invoke(ReportedStep);
            if (WaitForRelease) await Release.Task.WaitAsync(ct);
            Stopped = true;
            if (Failure is not null) return new(Failure: Failure);
            Mirror = Path.Combine(Path.GetDirectoryName(directory)!, "engine-jobs", id.ToString("D"));
            Directory.CreateDirectory(Mirror);
            await File.WriteAllTextAsync(Path.Combine(Mirror, "state.json"), JsonSerializer.Serialize(new { jobId = id.ToString("D"), state = cancelled() ? "cancelled" : "completed" }), ct);
            await File.WriteAllTextAsync(Path.Combine(Mirror, "private-prompt.txt"), "owned fixture", ct);
            return cancelled() ? new(Cancelled: true) : new(HeaderFixture(submission.Plan.Native));
        }
    }

    private sealed class RunningServer : IAsyncDisposable
    {
        private WebApplication app = null!;
        private ReferenceServerOptions options = null!;
        public string Token => options.BearerToken;
        public Uri Origin => options.Office?.Origin ?? new($"http://127.0.0.1:{options.Port}/");
        public string DevelopmentHandoffPath => options.DevelopmentHandoffPath!;

        public static async Task<RunningServer> Start(bool slow = false, Func<ReferenceServerOptions, ReferenceServerOptions>? configure = null)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var options = new ReferenceServerOptions
            {
                Port = port,
                StorageRoot = Path.Combine(Path.GetTempPath(), "VisoLoom-tests-" + Guid.NewGuid().ToString("N")),
                BearerToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                WorkerInterval = slow ? TimeSpan.FromMinutes(5) : TimeSpan.FromMilliseconds(10)
            };
            if (configure is not null)
                options = configure(options);
            if (options.Office is null && options.DevelopmentHandoffPath is null)
                options = options with
                {
                    DevelopmentHandoffPath = Path.Combine(Path.GetTempPath(),
                        "VisoLoom-handoff-" + Guid.NewGuid().ToString("N"), LocalDevelopmentHandshake.HandoffFileName)
                };
            var app = ReferenceApplication.Build([], options);
            await app.StartAsync();
            return new()
            {
                app = app,
                options = options
            };
        }

        public HttpClient Client()
        {
            var client = new HttpClient
            {
                BaseAddress = Origin
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", Token);
            return client;
        }

        public async Task Restart(bool rotateToken = false, Action<string>? beforeStart = null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
            beforeStart?.Invoke(options.StorageRoot);
            if (rotateToken)
                options = options with { BearerToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) };
            app = ReferenceApplication.Build([], options);
            await app.StartAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
            Directory.Delete(options.StorageRoot, true);
        }
    }
}
