using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

// One bounded helper run: its exit code and the stdout it produced. Under
// Wine the bridge cannot always carry the exit code, so callers that need
// the distinction also accept the response's own shape as evidence. The
// error text is the run's captured standard error, which the streaming
// download needs for its honest failure report.
internal sealed record HelperResult(int ExitCode, string Output, string Error = "");

// The engine prototype's private runtime configuration is the only supplier of
// executable and script paths. Nothing here installs or downloads a runtime.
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

    public static async Task<EngineRuntime> ResolveAsync(string connection, string helperName, CancellationToken ct)
    {
        var path = LocalPath(connection);
        if (!File.Exists(path) || new FileInfo(path).Length > 16384)
            throw new ProviderException("runtimeMissing", "Local setup is required to check model files. See Connections in Settings. Automatic installation is planned.");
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
            throw new ProviderException("runtimeMissing", "The local setup tools are unavailable. See Local setup in Connections.");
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

    private static void ScrapeEnvironment(ProcessStartInfo start)
    {
        // Only the platform's core variables travel to the isolated helper;
        // the user's private environment does not.
        var permitted = start.Environment.Where(p => p.Key.ToUpperInvariant() is "PATH" or "SYSTEMROOT" or "WINDIR"
            or "TEMP" or "TMP" or "LOCALAPPDATA" or "USERPROFILE" or "LANG").ToArray();
        start.Environment.Clear();
        foreach (var pair in permitted) start.Environment[pair.Key] = pair.Value;
    }

    // One bounded helper run: on a native host the process's own stdout is the
    // response. Under Wine the host helper cannot inherit the redirected
    // handles, so start.exe only launches a script beside the engine state;
    // the script redirects the helper's output to private files and reports
    // its exit code in a marker this runner polls for. The response stays
    // bounded in both worlds and the helper's exit code travels with it.
    public async Task<HelperResult> RunAsync(string action, IReadOnlyList<string> arguments, int timeoutSeconds,
        int maximumBytes, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !Python.StartsWith('/'))
        {
            var start = Start();
            foreach (string item in new[] { "-I", Helper, action }.Concat(arguments))
                start.ArgumentList.Add(item);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            using var process = Process.Start(start) ?? throw new IOException("Could not start the local helper.");
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            var output = new StringBuilder();
            var buffer = new char[4096];
            int count;
            while ((count = await process.StandardOutput.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > maximumBytes) throw new IOException("The helper response exceeded its limit.");
                output.Append(buffer, 0, count);
            }
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return new HelperResult(process.ExitCode, output.ToString());
        }
        // The stem joins by hand: under Wine the state directory is a Unix
        // path, and the Windows path API would rewrite its separators into a
        // file name the shell never created.
        string stem = StateDirectory.TrimEnd('/', '\\') + "/.helper-" + Guid.NewGuid().ToString("N");
        // start.exe mangles command strings it takes for shell syntax - one
        // semicolon or error redirect and the whole payload is dropped - and
        // it never waits for a Unix child. The bridge therefore hands it only
        // a script path; the script carries the command, redirects its own
        // output beside the engine state, and writes the helper's exit code
        // to a marker once that output is complete.
        await File.WriteAllTextAsync(LocalPath(stem + ".sh"),
            ShellQuote(Python) + " -I " + ShellQuote(Helper) + " " + ShellQuote(action) + " " +
            string.Join(" ", arguments.Select(ShellQuote)) +
            " > " + ShellQuote(stem + ".out") + " 2> " + ShellQuote(stem + ".err") + "\n" +
            "printf '%s' \"$?\" > " + ShellQuote(stem + ".exit") + "\n", ct).ConfigureAwait(false);
        var bridge = new ProcessStartInfo(@"C:\windows\system32\start.exe")
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        ScrapeEnvironment(bridge);
        bridge.ArgumentList.Add("/unix");
        bridge.ArgumentList.Add("/bin/sh");
        bridge.ArgumentList.Add(stem + ".sh");
        using var unix = CancellationTokenSource.CreateLinkedTokenSource(ct);
        unix.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        using var process2 = Process.Start(bridge) ?? throw new IOException("Could not start the local helper.");
        process2.ErrorDataReceived += (_, _) => { };
        process2.BeginErrorReadLine();
        try
        {
            string exitPath = LocalPath(stem + ".exit");
            while (!File.Exists(exitPath))
                await Task.Delay(TimeSpan.FromMilliseconds(100), unix.Token).ConfigureAwait(false);
            string outputPath = LocalPath(stem + ".out");
            if (!File.Exists(outputPath)) return new HelperResult(0, "");
            var info = new FileInfo(outputPath);
            if (info.Length > maximumBytes) throw new IOException("The helper response exceeded its limit.");
            int.TryParse((await File.ReadAllTextAsync(exitPath, ct).ConfigureAwait(false)).Trim(), out var exitCode);
            return new HelperResult(exitCode, await File.ReadAllTextAsync(outputPath, ct).ConfigureAwait(false));
        }
        finally
        {
            foreach (string suffix in new[] { ".sh", ".out", ".err", ".exit" })
            {
                try { File.Delete(LocalPath(stem + suffix)); } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    // The streaming variant of the bridged helper run, for the one
    // long-running action that reports live: the model download. Standard
    // input becomes a private file beside the engine state (it holds the
    // download token once and argv, the environment and the script stay free
    // of it), complete output lines are handed to the caller as they appear,
    // and the exit marker ends the run as everywhere. There is no overall
    // deadline: a download takes as long as it takes, and only the caller's
    // token can stop it. When it stops, the engine's own staging folder, if
    // one was given, receives its stop marker and a short grace period to
    // delete its own partial files - a bridged child cannot be killed from
    // here.
    public async Task<HelperResult> RunStreamAsync(string action, IReadOnlyList<string> arguments, string? standardInput,
        Action<string>? onLine, string? stopFolder, int maximumBytes, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !Python.StartsWith('/'))
            throw new IOException("The streaming helper run needs the bridged environment.");
        string stem = StateDirectory.TrimEnd('/', '\\') + "/.helper-" + Guid.NewGuid().ToString("N");
        if (standardInput is { Length: > 0 })
            await File.WriteAllTextAsync(LocalPath(stem + ".in"), standardInput + "\n", ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(LocalPath(stem + ".sh"),
            ShellQuote(Python) + " -I " + ShellQuote(Helper) + " " + ShellQuote(action) + " " +
            string.Join(" ", arguments.Select(ShellQuote)) +
            " < " + ShellQuote(standardInput is { Length: > 0 } ? stem + ".in" : "/dev/null") +
            " > " + ShellQuote(stem + ".out") + " 2> " + ShellQuote(stem + ".err") + "\n" +
            "printf '%s' \"$?\" > " + ShellQuote(stem + ".exit") + "\n", ct).ConfigureAwait(false);
        var bridge = new ProcessStartInfo(@"C:\windows\system32\start.exe")
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        ScrapeEnvironment(bridge);
        bridge.ArgumentList.Add("/unix");
        bridge.ArgumentList.Add("/bin/sh");
        bridge.ArgumentList.Add(stem + ".sh");
        using var process = Process.Start(bridge) ?? throw new IOException("Could not start the local helper.");
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        string outputPath = LocalPath(stem + ".out");
        string exitPath = LocalPath(stem + ".exit");
        try
        {
            string seen = "", pending = "";
            async Task DeliverAsync()
            {
                if (!File.Exists(outputPath)) return;
                var info = new FileInfo(outputPath);
                if (info.Length > maximumBytes) throw new IOException("The helper response exceeded its limit.");
                if (info.Length < seen.Length) seen = "";
                var current = await File.ReadAllTextAsync(outputPath, ct).ConfigureAwait(false);
                if (current.Length <= seen.Length) return;
                pending += current[seen.Length..];
                seen = current;
                while (pending.IndexOf('\n') is int end && end >= 0)
                {
                    string line = pending[..end].TrimEnd('\r');
                    pending = pending[(end + 1)..];
                    if (line.Length != 0) onLine?.Invoke(line);
                }
            }
            bool cancelled = false;
            try
            {
                while (!File.Exists(exitPath))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);
                    await DeliverAsync().ConfigureAwait(false);
                }
                await DeliverAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { cancelled = true; throw; }
            finally
            {
                if (cancelled && stopFolder is { Length: > 0 } folder && Directory.Exists(LocalPath(folder)))
                {
                    try { File.WriteAllText(LocalPath(Path.Combine(folder, ".visoloom-stopped")), "stop"); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    for (int wait = 0; wait < 40 && !File.Exists(exitPath); wait++)
                        await Task.Delay(TimeSpan.FromMilliseconds(250), CancellationToken.None).ConfigureAwait(false);
                }
            }
            int exitCode = 0;
            if (File.Exists(exitPath))
                int.TryParse((await File.ReadAllTextAsync(exitPath, CancellationToken.None).ConfigureAwait(false)).Trim(), out exitCode);
            string output = File.Exists(outputPath) ? await File.ReadAllTextAsync(outputPath, CancellationToken.None).ConfigureAwait(false) : "";
            string error = File.Exists(LocalPath(stem + ".err")) ? await File.ReadAllTextAsync(LocalPath(stem + ".err"), CancellationToken.None).ConfigureAwait(false) : "";
            return new HelperResult(exitCode, output, error);
        }
        finally
        {
            foreach (string suffix in new[] { ".sh", ".in", ".out", ".err", ".exit" })
            {
                try { File.Delete(LocalPath(stem + suffix)); } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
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
