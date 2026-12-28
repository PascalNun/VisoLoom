using System.Net;

namespace VisoLoom.ReferenceServer;
/// <summary>Configuration and limits for the local engine and opt-in HTTPS server.</summary>
public sealed record ReferenceServerOptions
{
    public string StorageRoot { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisoLoom", "reference-server");
    public string BearerToken { get; init; } = "";
    public int Port { get; init; } = VisoLoom.Protocol.LocalDevelopmentHandshake.DefaultPort;
    public string? DevelopmentPipeName { get; init; }
    public string? DevelopmentHandoffPath { get; init; }
    public ILocalEngine? LocalEngine { get; init; }
    public OfficeServerOptions? Office { get; init; }
    public long MaximumRequestBytes { get; init; } = 36L * 1024 * 1024;
    public int MaximumJsonBytes { get; init; } = 1024 * 1024;
    public long MaximumImageBytes { get; init; } = 32L * 1024 * 1024;
    public long MaximumPixels { get; init; } = 16_777_216;
    public int MaximumEdge { get; init; } = 8192;
    public int QueueCapacity { get; init; } = 4;
    public TimeSpan WorkerInterval { get; init; } = TimeSpan.FromMilliseconds(100);
    public TimeSpan Retention { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan ExpiredIdRetention { get; init; } = TimeSpan.FromHours(24);

    public static ReferenceServerOptions FromEnvironment() => new()
    {
        BearerToken = Environment.GetEnvironmentVariable("VISOLOOM_REFERENCE_TOKEN") ?? "",
        Office = OfficeServerOptions.FromEnvironment(),
        LocalEngine = ManagedEngine.FromConfiguration(Environment.GetEnvironmentVariable("VISOLOOM_ENGINE_CONFIG"),
            BundledEngineOverride("VISOLOOM_BUNDLED_ENGINE_PYTHON"), BundledEngineOverride("VISOLOOM_BUNDLED_ENGINE_SCRIPT")),
        StorageRoot = Environment.GetEnvironmentVariable("VISOLOOM_REFERENCE_STORAGE") ?? new ReferenceServerOptions().StorageRoot,
        DevelopmentPipeName = Environment.GetEnvironmentVariable("VISOLOOM_REFERENCE_AUTOCONNECT") == "1"
            ? VisoLoom.Protocol.LocalDevelopmentHandshake.PipeName : null
    };

    // Only a parent pipe host may override the configured engine paths.
    private static string? BundledEngineOverride(string variable) =>
        Environment.GetEnvironmentVariable("VISOLOOM_REFERENCE_PARENT_PIPE") == "1" &&
        Environment.GetEnvironmentVariable("VISOLOOM_SERVER_ORIGIN") is null
            ? Environment.GetEnvironmentVariable(variable)
            : null;

    public void Validate()
    {
        if (BearerToken.Length is < 32 or > 4089 || BearerToken.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new InvalidOperationException("Set VISOLOOM_REFERENCE_TOKEN to a cryptographically random token of at least 32 characters. The token is session-only and is never logged or saved.");
        if (Port is < 1 or > 65535 || MaximumRequestBytes <= 0 || MaximumJsonBytes <= 0 || MaximumImageBytes <= 0 || MaximumPixels <= 0 || MaximumEdge <= 0 || QueueCapacity <= 0 || WorkerInterval <= TimeSpan.Zero || Retention <= TimeSpan.Zero || ExpiredIdRetention <= TimeSpan.Zero)
            throw new InvalidOperationException("Reference server limits must be positive and its port must be valid.");
        if (!Path.IsPathFullyQualified(StorageRoot))
            throw new InvalidOperationException("The reference storage root must be an absolute directory.");
        if (Office is not null)
        {
            Office.Validate();
            if (DevelopmentPipeName is not null || DevelopmentHandoffPath is not null)
                throw new InvalidOperationException("An HTTPS server cannot publish local development credentials.");
        }
        if (DevelopmentPipeName is not null)
        {
            VisoLoom.Protocol.LocalDevelopmentHandshake.ValidatePipeName(DevelopmentPipeName);
            Array.Clear(VisoLoom.Protocol.LocalDevelopmentHandshake.Encode(Port, BearerToken));
        }
        if (DevelopmentHandoffPath is not null && !Path.IsPathFullyQualified(DevelopmentHandoffPath))
            throw new InvalidOperationException("The development handoff file must be an absolute path.");
    }
}


public sealed record OfficeServerOptions(Uri Origin, IPAddress BindAddress, string CertificateFile, string? CertificatePassword = null)
{
    internal static OfficeServerOptions? FromEnvironment()
    {
        string? origin = Environment.GetEnvironmentVariable("VISOLOOM_SERVER_ORIGIN");
        if (string.IsNullOrEmpty(origin)) return null;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var parsed) ||
            !IPAddress.TryParse(Environment.GetEnvironmentVariable("VISOLOOM_SERVER_BIND_ADDRESS"), out var address))
            throw new InvalidOperationException("Set an HTTPS server origin and a specific local bind address.");
        return new(parsed, address, Environment.GetEnvironmentVariable("VISOLOOM_SERVER_CERTIFICATE") ?? "",
            Environment.GetEnvironmentVariable("VISOLOOM_SERVER_CERTIFICATE_PASSWORD"));
    }

    internal void Validate()
    {
        if (!Origin.IsAbsoluteUri || Origin.Scheme != Uri.UriSchemeHttps || Origin.Host.Length == 0 ||
            Origin.UserInfo.Length != 0 || Origin.AbsolutePath != "/" || Origin.Query.Length != 0 || Origin.Fragment.Length != 0 ||
            Origin.Port <= 0 || BindAddress.Equals(IPAddress.Any) || BindAddress.Equals(IPAddress.IPv6Any) ||
            !Path.IsPathFullyQualified(CertificateFile))
            throw new InvalidOperationException("Set an HTTPS origin, a specific local bind address and an absolute path to a PKCS#12 certificate.");
    }

    internal bool Accepts(HostString host) => (host.Port ?? 443) == Origin.Port &&
        string.Equals(host.Host.Trim('[', ']'), Origin.IdnHost.Trim('[', ']'), StringComparison.OrdinalIgnoreCase);
}
