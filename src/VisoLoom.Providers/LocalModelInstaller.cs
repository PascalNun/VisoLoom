using System.Diagnostics;
using System.Text;
using System.Text.Json;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

public sealed record ReviewedModelPackage(string Id, string Display, string Purpose, string Terms, string Profile, long TotalBytes, int FileCount, bool RequiresToken = false);
public sealed record ReviewedInstallPlan(string Id, long TotalBytes, long FreeBytes, bool Ready, string Reason);
// Progress travels in one record for both engine events: fileComplete carries
// the finished file's size; fileProgress carries the streaming byte position
// (BytesDone) with the package totals so a multi-gigabyte file always shows
// live movement instead of minutes of silence per completed file.
public sealed record ReviewedModelProgress(string Name, int Index, int FileCount, long Bytes,
    long? BytesDone = null, long? PackageBytes = null, long? PackageBytesDone = null);
public sealed record RegisteredInstallation(string Id, string Profile, string Destination, string Receipt, string Digest, long TotalBytes, int Files, string InstalledAt)
{
    // Keep host paths intact for inventory matching. Only the filesystem check needs Wine's drive mapping.
    public bool FolderExists() => Directory.Exists(EngineRuntime.LocalPath(Destination));
}
public sealed record ReviewedInstallResult(string[] Installed, string Destination, string Digest);
public sealed record ReviewedUninstall(string Removed, string Destination);
public sealed record EngineRegistrationResult(bool Registered, string Profile, string ModelId, bool Unchanged);
public sealed record VerifyAndRegisterResult(bool Registered, string Profile, string ModelId, bool Unchanged, string ModelDigest, string Receipt);

// Reviewed downloads run through the engine's pinned installer: pinned HTTPS
// sources, streamed SHA-256 verification, register-only-complete packages. The
// bridge starts the process and relays its reports; it never invents packages,
// paths or progress, and cancellation leaves staging cleanup engine-owned.
public sealed class LocalModelInstaller
{
    private const int BoundedSeconds = 15;
    internal const int MaximumReportedBytes = 131072;
    internal const int MaximumMessageBytes = 512;
    private readonly string connection;

    public LocalModelInstaller(string? connectionFile = null) => connection = connectionFile ?? EngineRuntime.DefaultConnectionPath();

    // Installation state lives in the engine's own per-user root beside the library.
    public string StateDirectory => EngineRuntime.HostDirectory(connection);
    public string ReceiptPath(string packageId) => Path.Combine(StateDirectory, "installs", packageId + ".json");

    // Where downloads land when the owner never chose a folder: with the
    // host's own data directory, so the engine and the plug-in read the same
    // files on every host - under Wine that is the share behind the Z: drive,
    // not the prefix's private profile.
    public static string DefaultDownloadRoot() => Path.Combine(EngineRuntime.HostShareDirectory(), "models");

    public async Task<IReadOnlyList<ReviewedModelPackage>> ListPackagesAsync(CancellationToken ct = default)
        => await RunBoundedAsync<ReviewedModelPackage[]>("list", [], ct).ConfigureAwait(false) ?? [];
    public Task<ReviewedInstallPlan> PlanAsync(string packageId, string destination, CancellationToken ct = default)
        => RunBoundedAsync<ReviewedInstallPlan>("plan",
            ["--package", packageId, "--destination", EngineRuntime.HostPath(destination)], ct);
    public async Task<IReadOnlyList<RegisteredInstallation>> InstallsAsync(CancellationToken ct = default)
        => await RunBoundedAsync<RegisteredInstallation[]>("installs", ["--state-directory", StateDirectory], ct)
            .ConfigureAwait(false) ?? [];
    public Task<ReviewedUninstall> UninstallAsync(string destination, CancellationToken ct = default)
        => RunBoundedAsync<ReviewedUninstall>("uninstall",
            ["--destination", EngineRuntime.HostPath(destination), "--state-directory", StateDirectory], ct);

    // Registration adds a verified receipt and its model directory to the
    // desktop-owned engine configuration, making the installation visible to
    // the running service without editing JSON by hand (expansion plan A2).
    // The same operation serves both the download path and Use existing
    // files…; the engine validates the receipt, preserves unrelated entries
    // and refuses a second copy of an already-registered profile. These
    // commands live on engine.py, not model_install.py.
    public Task<EngineRegistrationResult> RegisterAsync(string receipt, string modelDirectory, CancellationToken ct = default)
        => RunEngineBoundedAsync<EngineRegistrationResult>("register",
            ["--configuration", EngineRuntime.HostPath(connection),
             "--installation", EngineRuntime.HostPath(receipt),
             "--model-directory", EngineRuntime.HostPath(modelDirectory)], ct);

    public async Task UnregisterAsync(string receipt, CancellationToken ct = default)
    {
        await RunEngineBoundedAsync<JsonElement>("unregister",
            ["--configuration", EngineRuntime.HostPath(connection),
             "--installation", EngineRuntime.HostPath(receipt)], ct).ConfigureAwait(false);
    }

    // Forget location: remove a linked folder's engine registration and its
    // auto-generated receipt. Managed download receipts stay for the ledger.
    public async Task ForgetDirectoryAsync(string modelDirectory, CancellationToken ct = default)
    {
        await RunEngineBoundedAsync<JsonElement>("forget-directory",
            ["--configuration", EngineRuntime.HostPath(connection),
             "--model-directory", EngineRuntime.HostPath(modelDirectory),
             "--state-directory", StateDirectory], ct).ConfigureAwait(false);
    }

    // The Use existing files… path: verify a linked folder against its
    // reviewed manifest and register it with the engine in one operation.
    // Gated package components read their digest live with the user's token,
    // piped through stdin exactly like the download path (ADR 0032).
    public async Task<VerifyAndRegisterResult> VerifyAndRegisterAsync(string modelDirectory,
        CancellationToken ct = default, string? bearerToken = null)
    {
        EngineRuntime.LocalPath(modelDirectory);
        var runtime = await EngineRuntime.ResolveAsync(connection, "engine.py", ct).ConfigureAwait(false);
        var start = runtime.Start();
        start.RedirectStandardInput = true;
        foreach (string item in new[] { "-I", runtime.Helper, "verify-and-register",
                   "--configuration", EngineRuntime.HostPath(connection),
                   "--model-directory", EngineRuntime.HostPath(modelDirectory),
                   "--state-directory", StateDirectory })
            start.ArgumentList.Add(item);
        using var process = Process.Start(start) ?? throw new IOException("Could not start the model verifier.");
        var reported = new StringBuilder();
        void Collect(string line)
        {
            if (reported.Length + line.Length <= MaximumReportedBytes) reported.AppendLine(line);
        }
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) Collect(line); };
        process.BeginErrorReadLine();
        try
        {
            using (var input = process.StandardInput)
            {
                if (!string.IsNullOrEmpty(bearerToken))
                    await input.WriteLineAsync(bearerToken.AsMemory(), ct).ConfigureAwait(false);
            }
            string? line;
            string output = "";
            while ((line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                if (line.Length > MaximumReportedBytes) throw new IOException("The verifier report exceeded its limit.");
                output += line;
            }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw FailureFromReport(reported.ToString(), "installerUnavailable",
                    "The folder could not be verified and registered. Check the model files and try again.");
            using var result = JsonDocument.Parse(output);
            return result.RootElement.Deserialize<VerifyAndRegisterResult>(WireJson.Options)
                ?? throw new IOException("Invalid verifier response.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<T> RunEngineBoundedAsync<T>(string command, string[] arguments, CancellationToken ct)
    {
        var runtime = await EngineRuntime.ResolveAsync(connection, "engine.py", ct).ConfigureAwait(false);
        var run = await runtime.RunAsync(command, arguments, BoundedSeconds, MaximumReportedBytes, ct).ConfigureAwait(false);
        if (run.ExitCode != 0 || string.IsNullOrWhiteSpace(run.Output))
            throw FailureFromReport(run.Error, "installerUnavailable", "Could not update the engine registration.");
        using var result = JsonDocument.Parse(run.Output);
        return result.RootElement.Deserialize<T>(WireJson.Options) ?? throw new IOException("Invalid engine response.");
    }

    // The engine owns staging cleanup. Both launch paths pass a gated
    // download token exactly once through standard input (ADR 0032).
    public async Task<ReviewedInstallResult> InstallAsync(string packageId, string destination, string? receipt = null,
        Action<ReviewedModelProgress>? onProgress = null, CancellationToken ct = default, string? bearerToken = null)
    {
        EngineRuntime.LocalPath(destination);
        var receiptPath = EngineRuntime.LocalPath(receipt ?? ReceiptPath(packageId));
        var runtime = await EngineRuntime.ResolveAsync(connection, "model_install.py", ct).ConfigureAwait(false);
        if (runtime.UsesWine)
            return await InstallThroughWineAsync(runtime, packageId, destination,
                EngineRuntime.HostPath(receipt ?? ReceiptPath(packageId)), onProgress, ct, bearerToken).ConfigureAwait(false);
        var start = runtime.Start();
        start.RedirectStandardInput = true;
        foreach (string item in new[] { "-I", runtime.Helper, "install", "--progress", "--package", packageId,
                   "--destination", destination, "--receipt", receiptPath, "--state-directory", StateDirectory })
            start.ArgumentList.Add(item);
        using var process = Process.Start(start) ?? throw new IOException("Could not start the model installer.");
        var reported = new StringBuilder();
        void Collect(string line)
        {
            if (reported.Length + line.Length <= MaximumReportedBytes) reported.AppendLine(line);
        }
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) Collect(line); };
        process.BeginErrorReadLine();
        ReviewedInstallResult? final = null;
        try
        {
            using (var input = process.StandardInput)
            {
                if (!string.IsNullOrEmpty(bearerToken))
                    await input.WriteLineAsync(bearerToken.AsMemory(), ct).ConfigureAwait(false);
            }
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                if (line.Length == 0) continue;
                if (line.Length > MaximumReportedBytes) throw new IOException("The installer report exceeded its limit.");
                if (ProgressFromLine(line) is { } progress) { onProgress?.Invoke(progress); continue; }
                if (ResultFromLine(line) is { } done) { final = done; continue; }
                throw new IOException("The installer reported an unrecognized result. The run stopped before anything is kept.");
            }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw FailureFromReport(reported.ToString(), "installerUnavailable",
                    "The model download stopped before finishing. Nothing was kept.");
            return final ?? throw new IOException("The model download finished without its result record. Check the model list before retrying.");
        }
        finally
        {
            if (!process.HasExited)
            {
                // A cancelled download stops gracefully first: the stop
                // marker tells the engine to delete its own staging, so the
                // models folder is left byte-clean; a hard kill is only the
                // backstop for an engine that never noticed the marker.
                try
                {
                    var staging = new DirectoryInfo(destination + ".partial");
                    if (File.Exists(Path.Combine(staging.FullName, ".visoloom-staging")))
                        File.WriteAllText(Path.Combine(staging.FullName, ".visoloom-stopped"), "stop");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
                var graceful = Task.Run(() => process.WaitForExitAsync(CancellationToken.None));
                if (await Task.WhenAny(graceful, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false) != graceful
                    && !process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    // The two fixed progress shapes the engine emits, parsed fail-closed so the
    // bridge is a relay, not an interpreter.
    internal static ReviewedModelProgress? ProgressFromLine(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("event", out var kind))
            return null;
        return kind.GetString() is "fileComplete" or "fileProgress"
            ? root.Deserialize<ReviewedModelProgress>(WireJson.Options) : null;
    }

    internal static ReviewedInstallResult? ResultFromLine(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        return root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("event", out _)
            && root.TryGetProperty("installed", out _)
            ? root.Deserialize<ReviewedInstallResult>(WireJson.Options) : null;
    }

    // Engine failures carry their own honest reason; an unreadable report gets
    // the fail-closed fallback instead of a guessed diagnosis.
    internal static ProviderException FailureFromReport(string? reported, string fallbackCode, string fallbackMessage)
    {
        try
        {
            using var doc = JsonDocument.Parse(reported?.Trim() ?? "");
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var code)
                && root.TryGetProperty("message", out var message)
                && code.ValueKind == JsonValueKind.String && message.ValueKind == JsonValueKind.String
                && code.GetString() is { Length: > 0 } error && message.GetString() is { } text)
                return new ProviderException(error, text.Length > MaximumMessageBytes ? text[..MaximumMessageBytes] : text);
        }
        catch (JsonException) { }
        return new ProviderException(fallbackCode, fallbackMessage);
    }

    private async Task<ReviewedInstallResult> InstallThroughWineAsync(EngineRuntime runtime, string packageId, string destination,
        string receiptArgument, Action<ReviewedModelProgress>? onProgress, CancellationToken ct, string? bearerToken)
    {
        ReviewedInstallResult? final = null;
        var run = await WineHelper.RunAsync(runtime, "install",
            new[] { "--progress", "--package", packageId, "--destination", EngineRuntime.HostPath(destination),
                "--receipt", receiptArgument, "--state-directory", StateDirectory },
            MaximumReportedBytes, ct, bearerToken,
            line =>
            {
                if (ProgressFromLine(line) is { } progress) { onProgress?.Invoke(progress); return; }
                if (ResultFromLine(line) is { } done) { final = done; return; }
                throw new IOException("The installer reported an unrecognized result. The run stopped before anything is kept.");
            },
            EngineRuntime.HostPath(destination) + ".partial").ConfigureAwait(false);
        if (run.ExitCode != 0)
            throw FailureFromReport(run.Error, "installerUnavailable",
                "The model download stopped before finishing. Nothing was kept.");
        return final ?? throw new IOException("The model download finished without its result record. Check the model list before retrying.");
    }

    private async Task<T> RunBoundedAsync<T>(string command, string[] arguments, CancellationToken ct)
    {
        var runtime = await EngineRuntime.ResolveAsync(connection, "model_install.py", ct).ConfigureAwait(false);
        var run = await runtime.RunAsync(command, arguments, BoundedSeconds, MaximumReportedBytes, ct).ConfigureAwait(false);
        if (run.ExitCode != 0 || string.IsNullOrWhiteSpace(run.Output))
            throw FailureFromReport(run.Error, "installerUnavailable", command switch
            {
                "plan" => "Could not check the download. Check the destination folder and try again.",
                "uninstall" => "Could not remove the model. Check the installed files and try again.",
                "installs" => "Could not read the installed models. Check the local engine setup.",
                _ => "Could not read the model catalogue. Check the local engine setup."
            });
        using var result = JsonDocument.Parse(run.Output);
        return result.RootElement.Deserialize<T>(WireJson.Options) ?? throw new IOException("Invalid installer response.");
    }
}
