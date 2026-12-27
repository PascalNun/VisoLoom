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

    // Deferred refresh state. refreshPending stays true for the entire
    // refresh — from deferral through the stop — so FindAsync always
    // coordinates through the startup lock while a refresh is active. The
    // busy check is stored so StartAsync, FindAsync and the background
    // poller can re-check under the lock: another document may have started
    // a render since the deferral.
    private static volatile bool refreshPending;
    private static Func<bool>? refreshBusyCheck;
    private static CancellationTokenSource? refreshPoller;

    // When a refresh is pending, FindAsync coordinates through the same
    // startup lock as the poller and StartAsync. The poller holds the lock
    // for the entire stop, so acquiring it means any in-progress stop has
    // completed. Under the lock: if the service is running and a render is
    // in flight, return the existing credentials and let the poller finish
    // the restart when the engine becomes idle. Otherwise, stop any stale
    // service and start a fresh one with the updated configuration, so a
    // render never fails with "service unavailable" during a refresh.
    public static async Task<LocalDevelopmentCredentials?> FindAsync(CancellationToken ct)
    {
        if (refreshPending)
        {
            await Startup.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref current) is { } session && IsRunning(session.Process))
                {
                    if (refreshBusyCheck?.Invoke() == true)
                        return session.Credentials; // Render in flight; poller defers.
                    refreshPoller?.Cancel();
                    await StopOwnedSessionAsync(session).ConfigureAwait(false);
                }
                refreshPending = false;
                refreshPoller?.Cancel();
                // The service is stopped or was never running. Start a fresh
                // one with the updated configuration rather than returning
                // null and failing the render.
                return await StartLockedAsync(ct).ConfigureAwait(false);
            }
            finally { Startup.Release(); }
        }
        return Volatile.Read(ref current) is { } s && IsRunning(s.Process)
            ? s.Credentials
            : await LocalDevelopmentConnection.FindAsync(ct).ConfigureAwait(false);
    }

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
                // A refresh was deferred because a render was in flight.
                // Re-check under the lock: another document may have started
                // a render since the deferral. If still busy, return the
                // existing session and let the background poller finish the
                // restart when the engine becomes idle.
                if (refreshPending)
                {
                    if (refreshBusyCheck?.Invoke() == true)
                        return running.Credentials;
                    refreshPoller?.Cancel();
                    await StopOwnedSessionAsync(running).ConfigureAwait(false);
                    refreshPending = false;
                }
                else
                {
                    return running.Credentials;
                }
            }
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

    private static bool IsRunning(Process process)
    {
        try { return !process.HasExited; }
        catch (InvalidOperationException) { return false; }
    }

    // After a model is registered or deregistered, the running service holds
    // the old configuration in memory. A controlled restart of the owned idle
    // service picks up the new inventory without loading weights (expansion
    // plan A2.5). An externally owned process is never stopped. When any
    // document has a render in flight, the restart is deferred and a
    // background poller performs it once the engine is idle, so a healthy
    // existing connection does not leave the refresh pending indefinitely.
    public static async Task RefreshAsync(Func<bool> isBusy, CancellationToken ct)
    {
        await Startup.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref current) is not { } session || !IsRunning(session.Process))
                return; // Not running or not owned; nothing to refresh.
            refreshBusyCheck = isBusy;
            if (isBusy())
            {
                refreshPending = true;
                StartRefreshPoller();
                return; // Defer: never interrupt a running render.
            }
            refreshPoller?.Cancel();
            await StopOwnedSessionAsync(session).ConfigureAwait(false);
            refreshPending = false;
        }
        finally { Startup.Release(); }
    }

    // Polls until no document has a render in flight, then performs the
    // deferred restart under the startup lock. The busy check is re-evaluated
    // under the lock so a render that starts between polls is never
    // interrupted. refreshPending stays true for the entire stop so FindAsync
    // keeps coordinating through the lock until the stop completes. The
    // poller exits when the refresh completes, is cancelled by a newer
    // refresh, or the service stops.
    private static void StartRefreshPoller()
    {
        refreshPoller?.Cancel();
        refreshPoller = new CancellationTokenSource();
        var token = refreshPoller.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(2000, token).ConfigureAwait(false);
                    await Startup.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        if (!refreshPending) return;
                        if (Volatile.Read(ref current) is not { } session || !IsRunning(session.Process))
                        {
                            refreshPending = false;
                            return;
                        }
                        // Re-check under the lock: a render may have started
                        // on another document since the last poll.
                        if (refreshBusyCheck?.Invoke() == true)
                            continue; // Still busy; keep polling.
                        refreshPoller?.Cancel();
                        await StopOwnedSessionAsync(session).ConfigureAwait(false);
                        refreshPending = false;
                        return;
                    }
                    finally { Startup.Release(); }
                }
            }
            catch (OperationCanceledException) { }
        });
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
