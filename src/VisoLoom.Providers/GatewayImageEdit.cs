using System.Net;
using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

internal static class GatewayImageEdit
{
    private const long MaximumOutputBytes = 32L * 1024 * 1024;
    private const long MaximumExportBytes = 64L * 1024 * 1024;

    internal static byte[] Prepare(SceneManifest scene, IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent, ResolutionPlan plan, byte[]? preparedReference, ResolutionConstraints limits,
        long maximumInputBytes, IImageProcessor images, IProgress<ProviderProgress>? progress)
    {
        if (SceneValidator.Validate(scene).Count != 0 || assets.Count != 1 || !assets.TryGetValue("reference.png", out var source))
            throw new ArgumentException("A valid scene and one reference PNG are required.");
        var reference = scene.Passes.Single(p => p.Kind == PassKind.Reference && p.Status == PassStatus.Available);
        if (source.LongLength > MaximumOutputBytes || reference.ByteCount != source.LongLength ||
            reference.Sha256 != ContentDigest.Sha256(source) || PngHeader.Read(source) != scene.Frame)
            throw new ArgumentException("The reference image does not match the captured scene.");
        var expected = ResolutionPlanner.KeepsLinkedAspect(scene.Frame, intent.RequestedOutput)
            ? ResolutionPlanner.Plan(scene.Frame, intent.RequestedOutput, limits)
            : ResolutionPlanner.PlanFreeFrame(scene.Frame, intent.RequestedOutput, limits);
        if (plan != expected)
            throw new ArgumentException("The image plan differs from the supported frame plan.");
        if (intent.PreservationObjective != PreservationRules.Objective ||
            !intent.EffectivePrompt.Contains(PreservationRules.Objective, StringComparison.Ordinal) || intent.EffectivePrompt.Length > 32_000)
            throw new ArgumentException("The composed prompt must retain the geometry-preservation objective and fit the model's limit.");
        progress?.Report(new("preparing"));
        byte[] prepared;
        try
        {
            prepared = preparedReference ?? images.PrepareReference(source, plan);
            if (prepared.LongLength > maximumInputBytes || PngHeader.Read(prepared) != plan.Native)
                throw new ArgumentException("The prepared reference exceeds the upload limit or has unexpected dimensions.");
        }
        catch (Exception ex) when (IsImageProcessingFailure(ex))
        {
            throw new ProviderException("imagePreparationFailed", "The reference could not be prepared for this connection. Update the preview or choose a smaller size.");
        }
        return prepared;
    }

    internal static ProviderResult Complete(SceneManifest scene, RenderIntent intent, ResolutionPlan plan,
        string providerId, string modelId, byte[] png, IImageProcessor images, IProgress<ProviderProgress>? progress,
        string operation, bool usedDepth = false)
    {
        PassKind[] consumed = usedDepth ? [PassKind.Reference, PassKind.Depth] : [PassKind.Reference];
        if (png.LongLength > MaximumOutputBytes || ResolutionPlanner.ProviderCanvasScale(plan.Native, PngHeader.Read(png)) is null)
            throw new ProviderException("invalidResult", "The returned PNG exceeds the byte limit or has unexpected proportions.");
        progress?.Report(new("processing"));
        byte[] final;
        try
        {
            final = images.NormalizeResult(png, plan);
            if (final.LongLength > MaximumExportBytes || PngHeader.ReadExport(final) != plan.Final)
                throw new ArgumentException("The generated image could not be restored to the Rhino frame.");
        }
        catch (Exception ex) when (IsImageProcessingFailure(ex))
        {
            throw new ProviderException("imageNormalizationFailed", "The service returned an image, but Rhino could not restore its frame. The request may have been charged.");
        }
        return new(final, new()
        {
            ResultId = Guid.NewGuid(), SceneId = scene.SceneId,
            SceneDigest = ContentDigest.Sha256(JsonSerializer.SerializeToUtf8Bytes(scene, WireJson.Options)),
            ProviderId = providerId, ModelId = modelId, ModelVersion = modelId,
            Plan = plan, CompletedAt = DateTimeOffset.UtcNow,
            OutputSha256 = ContentDigest.Sha256(final), OutputByteCount = final.LongLength,
            NativeOutputSha256 = ContentDigest.Sha256(png), NativeOutputByteCount = png.LongLength,
            ConsumedPasses = consumed,
            OmittedPasses = scene.Passes.Where(p => !consumed.Contains(p.Kind)).Select(p => p.Kind).ToArray(),
            DisclosedContextFields = intent.DisclosedContextFields,
            ProcessingHistory = [operation + "; one output; no automatic retries",
                $"Requested canvas {plan.Native.Width}x{plan.Native.Height}; final {plan.Final.Width}x{plan.Final.Height}"],
            Warnings = [new("generativeGeometry", "Compare the generated image with the source to check geometry preservation.")]
        }) { NativePngBytes = png };
    }

    private static bool IsImageProcessingFailure(Exception ex) => ex is ArgumentException or InvalidOperationException or
        NotSupportedException or MissingMethodException or TypeLoadException or System.Runtime.InteropServices.ExternalException or IOException;

    internal static void RequireSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new ProviderException("gatewayRejected", RejectionMessage(response.StatusCode));
    }

    internal static string RejectionMessage(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => "The service rejected the API key. Check it in Settings.",
        HttpStatusCode.Forbidden => "The API key cannot access this operation. Check your account permissions.",
        HttpStatusCode.TooManyRequests => "The service reported a rate or account limit. Check your account before retrying.",
        HttpStatusCode.NotFound => "The endpoint or selected model was not found. Check the connection in Settings.",
        _ => $"The service rejected the request (HTTP {(int)status}). No automatic retry was made."
    };

    internal static async Task<JsonElement> ReadJson(HttpResponseMessage response, long maximum, CancellationToken ct)
    {
        if (response.Content.Headers.ContentType?.MediaType != "application/json" || response.Content.Headers.ContentLength > maximum)
            throw new ProviderException("invalidResponse", "The service returned an unsupported or oversized response.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var bytes = new MemoryStream();
        byte[] buffer = new byte[81920];
        int count;
        while ((count = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            if (bytes.Length + count > maximum)
                throw new ProviderException("invalidResponse", "The service returned an oversized response.");
            bytes.Write(buffer, 0, count);
        }
        return SubmissionValidator.Deserialize<JsonElement>(bytes.ToArray());
    }
}
