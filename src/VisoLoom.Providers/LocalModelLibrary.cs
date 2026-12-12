using System.Text.Json;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

public sealed record LocalModelFolder
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Directory { get; init; }
    public required string Status { get; init; }
    public required string Message { get; init; }
    public bool Candidate { get; init; }
    public bool Configured { get; init; }
    public string? Readiness { get; init; }
    public string? ReadinessMessage { get; init; }
    public long Bytes { get; init; }
    public int FileCount { get; init; }
}

public sealed record LocalModelSetupStep(string Name, string State, string Message);
public sealed record LocalModelSetupPlan(string Id, string State, string Message, bool ModelAccepted,
    long SourceBytes, long EstimatedPreparedBytes, long MinimumPreparationFreeBytes,
    long? PreparationFreeBytes, LocalModelSetupStep[] Steps);

// This is a local desktop setup tool, not an HTTP operation. Only the user's
// private runtime configuration supplies executable/script paths.
public sealed class LocalModelLibrary
{
    private sealed record Inventory(LocalModelFolder[] Models);
    private readonly string connection;
    public LocalModelLibrary(string? connectionFile = null) => connection = connectionFile ?? EngineRuntime.DefaultConnectionPath();

    public async Task<IReadOnlyList<LocalModelFolder>> ListAsync(CancellationToken ct = default)
        => (await RunAsync<Inventory>("list", [], ct).ConfigureAwait(false)).Models;
    public Task<LocalModelFolder> InspectAsync(string directory, CancellationToken ct = default)
        => RunAsync<LocalModelFolder>("inspect", ["--directory", EngineRuntime.HostPath(directory)], ct);
    public Task<LocalModelFolder> AddAsync(string directory, CancellationToken ct = default)
        => RunAsync<LocalModelFolder>("add", ["--directory", EngineRuntime.HostPath(directory)], ct);
    public Task<LocalModelSetupPlan> PlanAsync(string id, CancellationToken ct = default)
    {
        ValidateId(id);
        return RunAsync<LocalModelSetupPlan>("plan", ["--id", id], ct);
    }
    public async Task RemoveAsync(string id, CancellationToken ct = default)
    {
        ValidateId(id);
        await RunAsync<JsonElement>("remove", ["--id", id], ct).ConfigureAwait(false);
    }

    private static void ValidateId(string id)
    {
        if (id is null || id.Length != 24 || !id.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid model library entry.");
    }

    private async Task<T> RunAsync<T>(string action, string[] arguments, CancellationToken ct)
    {
        var runtime = await EngineRuntime.ResolveAsync(connection, "model_library.py", ct).ConfigureAwait(false);
        // The helper runs on the host: its arguments carry the host form of
        // every path, and the library record joins onto the state directory by
        // hand so the Windows path API cannot rewrite Unix separators.
        var library = runtime.StateDirectory.TrimEnd('/', '\\') + "/models.json";
        var full = new List<string> { "--connection", EngineRuntime.HostPath(connection), "--library", library };
        full.AddRange(arguments);
        var run = await runtime.RunAsync(action, full, 15, 131072, ct).ConfigureAwait(false);
        if (run.Output.Length == 0)
            throw new IOException("Could not read the local model library.");
        using var result = JsonDocument.Parse(run.Output);
        // A failure is the helper's code-and-message object. Under Wine the
        // bridge may not carry the exit code, so that object's own shape is
        // accepted as the same evidence.
        if (run.ExitCode != 0 || (result.RootElement.ValueKind == JsonValueKind.Object &&
                                  result.RootElement.TryGetProperty("code", out _)))
            throw new ProviderException("modelLibraryUnavailable",
                result.RootElement.GetProperty("message").GetString() ?? "Could not inspect this folder.");
        return result.RootElement.Deserialize<T>(WireJson.Options) ?? throw new IOException("Invalid model library response.");
    }
}
