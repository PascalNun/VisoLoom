using VisoLoom.Core;

namespace VisoLoom.Providers;

/// The stage names the render path; the optional fields add a local worker's
/// live sampling state when it is known, best-effort and never a promise.
public sealed record ProviderProgress(string Stage, Guid? JobId = null, string? Phase = null, int? Step = null,
    int? Steps = null, double? EtaSeconds = null, string? PreviewPath = null);
public sealed record ProviderResult(byte[] PngBytes, RenderResult Metadata)
{
    public byte[]? NativePngBytes { get; init; }
}
public sealed record ProviderDescriptor(string Id, string DisplayName, bool Available, string Status);
public static class ProviderCatalogue
{
    // A name disclosure belongs to the connection that offered the choice.
    public static bool OffersSceneNames(string providerId) => providerId == "openai";

    public static IReadOnlyList<ProviderDescriptor> All { get; } = [
        new("local", "Local reference server", true, "Unchanged reference only"),
        new("bfl", "Black Forest Labs", true, "Requires an API key and cloud opt-in"),
        new("openai", "OpenAI", true, "Requires an API key and cloud opt-in"),
        new("google", "Google", true, "Requires an API key and cloud opt-in"),
        new("xai", "xAI", true, "Requires an API key and cloud opt-in")
    ];
}

public interface IRenderProvider : IDisposable
{
    Task<ProviderCapabilities> DiscoverAsync(CancellationToken cancellationToken = default);
    Task<ProviderResult> RenderAsync(
        SceneManifest scene,
        IReadOnlyDictionary<string, byte[]> assets,
        RenderIntent intent,
        ResolutionPlan plan,
        IProgress<ProviderProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

// Encoded images cross this boundary; implementations use their host's image codec.
public interface IImageProcessor
{
    byte[] PrepareReference(byte[] png, ResolutionPlan plan);
    byte[] NormalizeResult(byte[] png, ResolutionPlan plan);
}

// Credentials never enter scene records or ordinary settings.
public interface ICredentialStore
{
    string? Read(string origin);
    void Set(string origin, string token);
    void Forget(string origin);
}

public sealed class SessionCredentialStore : ICredentialStore
{
    private readonly Dictionary<string, string> tokens = new(StringComparer.Ordinal);
    public string? Read(string origin) => tokens.GetValueOrDefault(origin);
    public void Set(string origin, string token) => tokens[origin] = token;
    public void Forget(string origin) => tokens.Remove(origin);
}

public sealed class ProviderException(string code, string safeMessage, Guid? jobId = null) : Exception(safeMessage)
{
    public string Code { get; } = code;
    public Guid? JobId { get; } = jobId;
    // Bounded, user-facing details selected by the provider, separate from raw diagnostics.
    public string? TechnicalDetails { get; init; }
    // The provider's own bounded rejection JSON, carried for the machine-local
    // diagnostics log. It is record material, never message material: the safe
    // sentence above stays everything a user-facing surface may echo.
    public string? RejectionDiagnostics { get; init; }
    // An accepted reply that missed the documented result shape carries its
    // bounded shape here — the same log, the same rule: strings are truncated
    // to labels, bulk (inline image data) never rides along.
    public string? ResponseShapeDiagnostics { get; init; }
}
