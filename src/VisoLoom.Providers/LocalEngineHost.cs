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
    private static string HostFolder => EngineRuntime.HostFolder;
    private static Session? current;
    private sealed record Session(Process Process, LocalDevelopmentCredentials Credentials);
    private static string ConfigurationPath => Environment.GetEnvironmentVariable("VISOLOOM_ENGINE_CONFIG") ?? EngineRuntime.DefaultConnectionPath();

    public static bool CanStart => EngineRuntime.TryBundledRuntime(ConfigurationPath, "engine.py") is not null ||
        (File.Exists(Path.Combine(HostFolder, "dotnet-path")) && File.Exists(Path.Combine(HostFolder, "VisoLoom.ReferenceServer.dll")));

    public static bool Owns(LocalDevelopmentCredentials connection) =>
        ReferenceEquals(Volatile.Read(ref current)?.Credentials, connection);

    public static bool IsRunning(LocalDevelopmentCredentials connection) =>
        Volatile.Read(ref current) is { } session && ReferenceEquals(session.Credentials, connection) && IsRunning(session.Process);

    private static Session? deferredRefresh;

    public static async Task<LocalDevelopmentCredentials?> FindAsync(CancellationToken ct) =>
        await ConnectOwnedAsync(startIfNeeded: false, ct).ConfigureAwait(false)
        ?? await LocalDevelopmentConnection.FindAsync(ct).ConfigureAwait(false);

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

    public static async Task<LocalDevelopmentCredentials> StartAsync(CancellationToken ct) =>
        (await ConnectOwnedAsync(startIfNeeded: true, ct).ConfigureAwait(false))!;

    private static async Task<LocalDevelopmentCredentials?> ConnectOwnedAsync(bool startIfNeeded, CancellationToken ct)
    {
        // Even a lookup must wait until an immediate or deferred stop releases
        // the gate. The caller can then start a replacement for an owned session.
        await Startup.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref current) is { } running && IsRunning(running.Process))
                return running.Credentials;
            if (!startIfNeeded)
                return null;

            deferredRefresh = null;
            Interlocked.Exchange(ref current, null)?.Process.Dispose();
            return await StartLockedAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            throw new ProviderException("engineUnavailable", "Could not start the local engine. Check its installation and try again.");
        }
        finally { Startup.Release(); }
    }

    // Starts a fresh service with the current configuration. The caller must
    // hold the startup lock and must have cleared any existing session.
    private static async Task<LocalDevelopmentCredentials> StartLockedAsync(CancellationToken ct)
    {
        if (!CanStart)
            throw new ProviderException("runtimeMissing", "Local engine setup is required. Install the engine or start an existing local service.");
        string connection = ConfigurationPath;
        if (!File.Exists(connection))
            throw new ProviderException("modelSetupRequired", "Set up an installed model in Local models first.");

        var bundled = EngineRuntime.TryBundledRuntime(connection, "engine.py");
        string executable;
        if (bundled is not null)
        {
            executable = Path.Combine(HostFolder, "VisoLoom.ReferenceServer");
        }
        else
        {
            executable = EngineRuntime.LocalPath((await File.ReadAllTextAsync(Path.Combine(HostFolder, "dotnet-path"), ct)
                .ConfigureAwait(false)).Trim());
            if (!File.Exists(executable))
                throw new ProviderException("runtimeMissing", "The local engine runtime is missing. Reinstall the engine to continue.");
        }

        byte[] payload = LocalDevelopmentHandshake.Encode(Port, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        var credentials = LocalDevelopmentHandshake.Decode(payload);
        Array.Clear(payload);

        var launch = new ProcessStartInfo(executable)
        {
            WorkingDirectory = HostFolder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (bundled is null)
            launch.ArgumentList.Add(Path.Combine(HostFolder, "VisoLoom.ReferenceServer.dll"));
        foreach (string key in launch.Environment.Keys.ToArray())
            if (key.ToUpperInvariant() is not ("SYSTEMROOT" or "WINDIR" or "PATH" or "TEMP" or "TMP" or "TMPDIR" or "HOME" or "USERPROFILE" or "LOCALAPPDATA" or "LANG"))
                launch.Environment.Remove(key);
        if (bundled is not null)
        {
            launch.Environment["VISOLOOM_BUNDLED_ENGINE_PYTHON"] = bundled.Python;
            launch.Environment["VISOLOOM_BUNDLED_ENGINE_SCRIPT"] = bundled.Helper;
        }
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

    private static bool IsRunning(Process process)
    {
        try { return !process.HasExited; }
        catch (InvalidOperationException) { return false; }
    }

    public static async Task RefreshAsync(Func<bool> isBusy, CancellationToken ct)
    {
        await Startup.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref current) is not { } session)
                return;
            if (await RefreshIfIdleLockedAsync(session, isBusy).ConfigureAwait(false))
                return;
            if (ReferenceEquals(deferredRefresh, session))
                return;

            deferredRefresh = session;
            _ = RefreshWhenIdleAsync(session, isBusy);
        }
        finally { Startup.Release(); }
    }

    private static async Task RefreshWhenIdleAsync(Session session, Func<bool> isBusy)
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            await Startup.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!ReferenceEquals(deferredRefresh, session) ||
                    await RefreshIfIdleLockedAsync(session, isBusy).ConfigureAwait(false))
                    return;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
            {
                Trace.TraceWarning("Could not reload the local engine after a model change: {0}", ex.Message);
                return;
            }
            finally { Startup.Release(); }
        }
    }

    private static async Task<bool> RefreshIfIdleLockedAsync(Session session, Func<bool> isBusy)
    {
        // The deferred check belongs to this process. A replacement already
        // read the latest configuration and must not be stopped by that check.
        if (IsRunning(session.Process) && isBusy())
            return false;
        deferredRefresh = null;
        if (IsRunning(session.Process))
            await StopOwnedSessionAsync(session).ConfigureAwait(false);
        return true;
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
            if (IsRunning(session.Process))
            {
                session.Process.Kill(entireProcessTree: true);
                using var killed = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await session.Process.WaitForExitAsync(killed.Token).ConfigureAwait(false);
            }
        }
        finally { session.Process.Dispose(); }
    }
}
