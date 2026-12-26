using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

public sealed record ComparisonRecord(Guid SceneId, Guid ResultId, DateTimeOffset CapturedAt,
    PixelSize Capture, PixelSize Frame, PixelSize ModelCanvas, string SourceSha256, string OutputSha256,
    bool IsUnchangedReference, string? MapsSha256 = null);

// Owns the captured pair. The viewer must never fetch a new viewport image or
// borrow bitmaps that a refreshed panel could dispose or replace underneath it.
public sealed class ComparisonSnapshot
{
    private readonly byte[] source, result;
    public Guid SceneId { get; }
    public Guid ResultId { get; }
    public DateTimeOffset CapturedAt { get; }
    public PixelSize Frame { get; }
    public PixelSize ModelCanvas { get; }
    public bool IsUnchangedReference { get; }
    private ComparisonSnapshot(ComparisonRecord record, byte[] source, byte[] result)
    {
        SceneId = record.SceneId;
        ResultId = record.ResultId;
        CapturedAt = record.CapturedAt;
        Frame = record.Frame;
        ModelCanvas = record.ModelCanvas;
        IsUnchangedReference = record.IsUnchangedReference;
        this.source = source;
        this.result = result;
    }
    public Stream OpenSource() => new MemoryStream(source, writable: false);
    public Stream OpenResult() => new MemoryStream(result, writable: false);

    private static ResolutionPlan SourcePlan(PixelSize capture, PixelSize final)
    {
        if (ResolutionPlanner.KeepsLinkedAspect(capture, final))
            return ResolutionPlanner.ReferencePlan(capture, final);

        // Use the same centered safe frame as the original prepared input.
        var frame = SafeFrame.LargestCentered(capture, final);
        int left = (int)Math.Floor(frame.X), top = (int)Math.Floor(frame.Y);
        return new()
        {
            Capture = capture, Native = capture, Final = final, Scale = 1,
            Sampling = frame,
            ContentRectangle = new(left, top, (int)Math.Ceiling(frame.X + frame.Width) - left,
                (int)Math.Ceiling(frame.Y + frame.Height) - top)
        };
    }

    public static ComparisonSnapshot Create(SceneManifest scene, byte[] reference, ProviderResult output, IImageProcessor? images = null) =>
        Create(Describe(scene, reference, output), reference, output.PngBytes, images);

    internal static ComparisonRecord Describe(SceneManifest scene, byte[] reference, ProviderResult output)
    {
        var pass = scene.Passes?.SingleOrDefault(p => p.Kind == PassKind.Reference && p.Status == PassStatus.Available);
        var result = output.Metadata;
        if (result.SceneId != scene.SceneId || result.ResultId == Guid.Empty || result.Plan is null || pass is null ||
            result.SceneDigest != ContentDigest.Sha256(JsonSerializer.SerializeToUtf8Bytes(scene, WireJson.Options)) ||
            result.Plan.Capture != scene.Frame || pass.ByteCount != reference.LongLength ||
            result.OutputByteCount != output.PngBytes.LongLength)
            throw new ArgumentException("The result and source do not belong to the same captured frame.");
        return new(scene.SceneId, result.ResultId, scene.CapturedAt, scene.Frame, result.Plan.Final,
            result.Plan.Native, pass.Sha256!, result.OutputSha256, result.IsUnchangedReference);
    }

    public static ComparisonSnapshot Create(ComparisonRecord record, byte[] reference, byte[] output, IImageProcessor? images = null)
    {
        CheckSize(reference);
        CheckSize(output);
        byte[] source = reference.ToArray(), result = output.ToArray();
        ValidateSource(record, source);
        ValidateOutput(record, result);
        if (record.Capture != record.Frame)
        {
            if (images is null)
                throw new ArgumentException("The source must be fitted to the recorded export frame before comparison.");
            source = images.NormalizeResult(source, SourcePlan(record.Capture, record.Frame));
            CheckSize(source);
            if (PngHeader.ReadExport(source) != record.Frame)
                throw new ArgumentException("The fitted comparison source has unexpected dimensions.");
        }
        return new(record, source, result);
    }

    internal const int MaximumBytes = 67_108_864;

    internal static void ValidateSource(ComparisonRecord record, byte[] source)
    {
        CheckSize(source);
        ResolutionPlanner.ValidateSize(record.Capture);
        if (record.SceneId == Guid.Empty || record.ResultId == Guid.Empty ||
            PngHeader.Read(source) != record.Capture || ContentDigest.Sha256(source) != record.SourceSha256)
            throw new ArgumentException("The source does not match the saved capture.");
    }

    internal static void ValidateOutput(ComparisonRecord record, byte[] output)
    {
        CheckSize(output);
        ResolutionPlanner.ValidateSize(record.ModelCanvas);
        ResolutionPlanner.ValidateSize(record.Frame, ResolutionPlanner.ExportPixelLimit);
        if (PngHeader.ReadExport(output) != record.Frame || ContentDigest.Sha256(output) != record.OutputSha256)
            throw new ArgumentException("The output does not match the saved render.");
    }

    private static void CheckSize(byte[] png)
    {
        if (png.Length > MaximumBytes)
            throw new ArgumentException("The comparison images exceed the inspection limit.");
    }
}
