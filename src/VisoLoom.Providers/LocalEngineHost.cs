using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

/// <summary>The loopback service started by this Rhino session. Engine weights stay on disk until a render.</summary>
public static class LocalEngineHost
{
    private const int Port = LocalDevelopmentHandshake.DefaultPort;
    private static readonly SemaphoreSlim Startup = new(1, 1);
    private static readonly string HostFolder = Path.Combine(
        Path.GetDirectoryName(typeof(LocalEngineHost).Assembly.Location) ?? "", "engine-host");
    private static Session? current;
    private sealed record Session(Process Process, LocalDevelopmentCredentials Credentials);
    private static string ConfigurationPath => Environment.GetEnvironmentVariable("VISOLOOM_ENGINE_CONFIG") ?? EngineRuntime.DefaultConnectionPath();

    public static bool CanStart => File.Exists(Path.Combine(HostFolder, "dotnet-path")) &&
        File.Exists(Path.Combine(HostFolder, "VisoLoom.ReferenceServer.dll"));

    public static bool Owns(LocalDevelopmentCredentials connection) =>
        ReferenceEquals(Volatile.Read(ref current)?.Credentials, connection);

    public static bool IsRunning(LocalDevelopmentCredentials connection) =>
        Volatile.Read(ref current) is { } session && ReferenceEquals(session.Credentials, connection) && IsRunning(session.Process);

    public static Task<LocalDevelopmentCredentials?> FindAsync(CancellationToken ct) =>
        Volatile.Read(ref current) is { } session && IsRunning(session.Process)
            ? Task.FromResult<LocalDevelopmentCredentials?>(session.Credentials)
            : LocalDevelopmentConnection.FindAsync(ct);

    public static async Task<IReadOnlyList<ManagedModelDefinition>> InstalledModelsAsync()
    {
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ct = deadline.Token;
            string config = ConfigurationPath;
            var runtime = await EngineRuntime.ResolveAsync(config, "engine.py", ct).ConfigureAwait(false);
            // The bounded helper run carries the Wine bridge; the helper reads
            // the configuration itself, so its argument holds the host form.
            var run = await runtime.RunAsync("installed-models",
                new[] { "--configuration", EngineRuntime.HostPath(config) }, 10, 4096, ct).ConfigureAwait(false);
            if (run.ExitCode != 0 || run.Output.Length == 0 || run.Output.Length > 4096) return [];
            return (JsonSerializer.Deserialize<string[]>(run.Output, WireJson.Options) ?? [])
                .Select(ManagedModels.Find).OfType<ManagedModelDefinition>().Distinct().ToArray();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ProviderException or IOException or
            UnauthorizedAccessException or InvalidOperationException or JsonException or ArgumentException or System.ComponentModel.Win32Exception)
        { return []; }
    }

    public static async Task<LocalDevelopmentCredentials> StartAsync(CancellationToken ct)
    {
        await Startup.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref current) is { } running && IsRunning(running.Process))
            {
                // A refresh was deferred because a render was in flight. Now
                // that StartAsync is called again, perform the restart so the
                // service picks up the updated configuration.
                if (refreshPending)
                {
                    refreshPending = false;
                    await StopOwnedSessionAsync(running).ConfigureAwait(false);
                }
                else
                {
                    return running.Credentials;
                }
            }
            Interlocked.Exchange(ref current, null)?.Process.Dispose();

            if (!CanStart)
                throw new ProviderException("runtimeMissing", "Local engine setup is required. Install the engine or start an existing local service.");
            string connection = ConfigurationPath;
            if (!File.Exists(connection))
                throw new ProviderException("modelSetupRequired", "Set up an installed model in Local models first.");

            string dotnet = EngineRuntime.LocalPath((await File.ReadAllTextAsync(Path.Combine(HostFolder, "dotnet-path"), ct)
                .ConfigureAwait(false)).Trim());
            if (!File.Exists(dotnet))
                throw new ProviderException("runtimeMissing", "The local engine runtime is missing. Reinstall the engine to continue.");

            byte[] payload = LocalDevelopmentHandshake.Encode(Port, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
            var credentials = LocalDevelopmentHandshake.Decode(payload);
            Array.Clear(payload);
            var launch = new ProcessStartInfo(dotnet)
            {
                WorkingDirectory = HostFolder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            launch.ArgumentList.Add(Path.Combine(HostFolder, "VisoLoom.ReferenceServer.dll"));
            foreach (string key in launch.Environment.Keys.ToArray())
                if (key.ToUpperInvariant() is not ("SYSTEMROOT" or "WINDIR" or "PATH" or "TEMP" or "TMP" or "TMPDIR" or "HOME" or "USERPROFILE" or "LOCALAPPDATA" or "LANG"))
                    launch.Environment.Remove(key);
            launch.Environment["VISOLOOM_REFERENCE_TOKEN"] = credentials.Token;
            launch.Environment["VISOLOOM_REFERENCE_PARENT_PIPE"] = "1";
            launch.Environment["VISOLOOM_ENGINE_CONFIG"] = connection;
            launch.Environment["VISOLOOM_REFERENCE_STORAGE"] = Path.Combine(LocalDevelopmentHandshake.DevelopmentDataDirectory(), "rhino-session");

            var process = Process.Start(launch) ?? throw new ProviderException("engineUnavailable", "Could not start the local engine.");
            _ = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            bool ready = false;
            try
            {
                using var provider = new LocalProviderClient(credentials.Endpoint, credentials.Token);
                while (!process.HasExited)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var capabilities = await provider.DiscoverAsync(ct).ConfigureAwait(false);
                        if (LocalProviderClient.ActiveManagedModels(capabilities).Count == 0)
                            throw new ProviderException("modelUnavailable", "The engine found no usable local models. Check the runtime and model files in Settings.");
                        Volatile.Write(ref current, new Session(process, credentials));
                        ready = true;
                        return credentials;
                    }
                    catch (ProviderException ex) when (ex.Code is "engineUnavailable" or "authenticationRequired")
                    {
                        await Task.Delay(250, ct).ConfigureAwait(false);
                    }
                }
                throw new ProviderException("engineUnavailable", "The local engine stopped during startup. Close any other local service and try again.");
            }
            finally
            {
                if (!ready)
                {
                    try
                    {
                        await process.StandardInput.DisposeAsync().ConfigureAwait(false);
                        using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // An installation check can still be starting. It has no render jobs.
                        if (IsRunning(process)) process.Kill(entireProcessTree: true);
                    }
                    finally { process.Dispose(); }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            throw new ProviderException("engineUnavailable", "Could not start the local engine. Check its installation and try again.");
        }
        finally { Startup.Release(); }
    }

    private static bool IsRunning(Process process)
    {
        try { return !process.HasExited; }
        catch (InvalidOperationException) { return false; }
    }

    // Set when a refresh was requested while a render was in flight. The next
    // StartAsync call performs the restart before returning the session, so
    // the updated configuration is picked up without interrupting the job.
    private static bool refreshPending;

    // After a model is registered or deregistered, the running service holds
    // the old configuration in memory. A controlled restart of the owned idle
    // service picks up the new inventory without loading weights (expansion
    // plan A2.5). An externally owned process is never stopped. When a render
    // is in flight (isBusy returns true), the restart is deferred: the next
    // StartAsync call performs it before handing out the session. Simultaneous
    // refreshes coalesce on the startup semaphore.
    public static async Task RefreshAsync(Func<bool> isBusy, CancellationToken ct)
    {
        await Startup.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref current) is not { } session || !IsRunning(session.Process))
                return; // Not running or not owned; nothing to refresh.
            if (isBusy())
            {
                refreshPending = true;
                return; // Defer: never interrupt a running render.
            }
            refreshPending = false;
            await StopOwnedSessionAsync(session).ConfigureAwait(false);
        }
        finally { Startup.Release(); }
    }

    private static async Task StopOwnedSessionAsync(Session session)
    {
        Interlocked.Exchange(ref current, null);
        try
        {
            await session.Process.StandardInput.DisposeAsync().ConfigureAwait(false);
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await session.Process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (IsRunning(session.Process)) session.Process.Kill(entireProcessTree: true);
        }
        finally { session.Process.Dispose(); }
    }
}
