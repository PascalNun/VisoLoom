using System.Diagnostics;
using System.Text;
using System.Text.Json;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

internal sealed record HelperResult(int ExitCode, string Output, string Error = "");

internal sealed record EngineRuntime(string Python, string Helper, string StateDirectory)
{
    private sealed record Configuration(string Python, string Script);

    // The Windows-side form of the host's per-user VisoLoom data directory.
    // Under Wine the Unix root maps onto its Z: drive and the data lives with
    // the engine on the host; a native Windows profile only serves a native
    // Windows host. The explicit override comes first, as everywhere.
    public static string HostShareDirectory()
    {
        if (!OperatingSystem.IsWindows())
            return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"), "VisoLoom");
        var explicitHome = Environment.GetEnvironmentVariable("VISOLOOM_DEVELOPMENT_HOME");
        if (explicitHome is { Length: > 1 } && explicitHome.StartsWith('/') &&
            explicitHome.All(c => c == '/' || char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            return $"Z:\\{explicitHome.TrimStart('/').Replace('/', '\\')}\\VisoLoom";
        var user = Environment.UserName;
        if (!string.IsNullOrWhiteSpace(user) && user.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') &&
            Directory.Exists($"Z:\\home\\{user}"))
            return $"Z:\\home\\{user}\\.local\\share\\VisoLoom";
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisoLoom");
    }

    public static string DefaultConnectionPath()
        => Path.Combine(HostShareDirectory(), "engine-prototype", "connection.json");

    internal static string HostFolder =>
        Path.Combine(Path.GetDirectoryName(typeof(EngineRuntime).Assembly.Location)!, "engine-host");

    internal static string? BundledHostPath
    {
        get
        {
            if (!OperatingSystem.IsMacOS() ||
                System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.Arm64)
                return null;
            var host = Path.Combine(HostFolder, "VisoLoom.ReferenceServer");
            var python = Path.Combine(HostFolder, "python", "bin", "python3");
            var coordinator = Path.Combine(HostFolder, "engine", "engine.py");
            var runner = Path.Combine(HostFolder, "engine", "bin", "darwin-arm64", "sd-cli");
            return File.Exists(host) && File.Exists(python) && File.Exists(coordinator) && File.Exists(runner)
                ? host : null;
        }
    }

    internal static EngineRuntime? TryBundledRuntime(string connection, string helperName)
    {
        if (BundledHostPath is null ||
            Environment.GetEnvironmentVariable("VISOLOOM_ENGINE_CONFIG") is not null ||
            LocalPath(connection) != DefaultConnectionPath())
            return null;
        var helper = Path.Combine(HostFolder, "engine", helperName);
        if (!File.Exists(helper))
            return null;
        return new EngineRuntime(Path.Combine(HostFolder, "python", "bin", "python3"), helper, HostDirectory(connection));
    }

    public static async Task<EngineRuntime> ResolveAsync(string connection, string helperName, CancellationToken ct)
    {
        if (TryBundledRuntime(connection, helperName) is { } bundled) return bundled;
        var path = LocalPath(connection);
        if (!File.Exists(path) || new FileInfo(path).Length > 65536)
            throw new ProviderException("runtimeMissing", "Install the local engine to check model files. See Local models in Settings.");
        var config = JsonSerializer.Deserialize<Configuration>(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false), WireJson.Options)
            ?? throw new IOException("Invalid local runtime configuration.");
        // The record keeps the configuration's own paths: the engine process
        // and its arguments must carry the form that process understands. On a
        // native host that is the platform's own path, and under Wine the
        // engine runs on the host, so the Unix paths are used verbatim. The
        // helper's directory join is done by hand for those paths: the Windows
        // path API rewrites their separators into a form its own validation
        // then rejects.
        string python = config.Python;
        string helper = config.Script.StartsWith('/') && OperatingSystem.IsWindows()
            ? config.Script[..config.Script.LastIndexOf('/')] + "/" + helperName
            : Path.Combine(Path.GetDirectoryName(config.Script)!, helperName);
        if (!File.Exists(LocalPath(python)) || !File.Exists(LocalPath(helper)))
            throw new ProviderException("runtimeMissing", "The local setup tools are missing. Check Local models in Settings.");
        return new EngineRuntime(python, helper, HostDirectory(connection));
    }

    // The engine's own view of a directory the plug-in holds in Windows form:
    // under Wine the engine is a host-side process, so a Z: path becomes the
    // Unix path it already was. That form is split by hand - the Windows path
    // API rewrites its separators and drops its root.
    public static string HostDirectory(string path)
    {
        path = HostPath(path);
        if (path.StartsWith('/'))
        {
            int end = path.LastIndexOf('/');
            return end == 0 ? "/" : path[..end];
        }
        return Path.GetDirectoryName(path)!;
    }

    // The engine's own view of a file path the plug-in holds in Windows
    // form: under Wine the engine is a host-side process, so a Z: path
    // becomes the Unix path it already was.
    public static string HostPath(string path)
    {
        path = LocalPath(path);
        if (OperatingSystem.IsWindows() && path.StartsWith(@"Z:\", StringComparison.Ordinal))
            return "/" + path[3..].Replace('\\', '/');
        return path;
    }

    public ProcessStartInfo Start()
    {
        var start = new ProcessStartInfo(LocalPath(Python))
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        ScrapeEnvironment(start);
        return start;
    }

    internal static void ScrapeEnvironment(ProcessStartInfo start)
    {
        // Only the platform's core variables travel to the isolated helper;
        // the user's private environment does not.
        var permitted = start.Environment.Where(p => p.Key.ToUpperInvariant() is "PATH" or "SYSTEMROOT" or "WINDIR"
            or "TEMP" or "TMP" or "LOCALAPPDATA" or "USERPROFILE" or "LANG").ToArray();
        start.Environment.Clear();
        foreach (var pair in permitted) start.Environment[pair.Key] = pair.Value;
    }

    public bool UsesWine => OperatingSystem.IsWindows() && Python.StartsWith('/');

    public async Task<HelperResult> RunAsync(string action, IReadOnlyList<string> arguments, int timeoutSeconds,
        int maximumBytes, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            if (UsesWine)
                return await WineHelper.RunAsync(this, action, arguments, maximumBytes, deadline.Token).ConfigureAwait(false);

            var start = Start();
            foreach (string item in new[] { "-I", Helper, action }.Concat(arguments))
                start.ArgumentList.Add(item);
            using var process = Process.Start(start) ?? throw new IOException("Could not start the local helper.");
            try
            {
                // Both pipes must drain while the process runs, even on a refusal.
                var output = ReadBoundedAsync(process.StandardOutput.BaseStream, maximumBytes, deadline.Token);
                var error = ReadBoundedAsync(process.StandardError.BaseStream, maximumBytes, deadline.Token);
                await Task.WhenAll(output, error, process.WaitForExitAsync(deadline.Token)).ConfigureAwait(false);
                return new HelperResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ProviderException("helperTimeout", "The local setup tool did not respond. Check the engine and try again.");
        }
    }

    internal static async Task<string> ReadBoundedAsync(Stream stream, int maximumBytes, CancellationToken ct)
    {
        var buffer = new byte[maximumBytes + 1];
        int length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        if (length > maximumBytes)
        {
            await stream.CopyToAsync(Stream.Null, ct).ConfigureAwait(false);
            throw new IOException("The helper response exceeded its limit.");
        }
        return Encoding.UTF8.GetString(buffer, 0, length);
    }

    public static string LocalPath(string path)
    {
        // The native configuration names Unix paths, which a Windows host does
        // not consider fully qualified; under Wine they live on the drive it
        // maps over the Unix root, so map first and validate the result.
        if (OperatingSystem.IsWindows() && path.StartsWith('/') && Directory.Exists("Z:\\"))
            path = $"Z:\\{path.TrimStart('/').Replace('/', '\\')}";
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("Choose an absolute path on a local disk.");
        return path;
    }
}
