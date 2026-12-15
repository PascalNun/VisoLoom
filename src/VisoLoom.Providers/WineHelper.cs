using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace VisoLoom.Providers;

// Wine's start.exe accepts a script path but neither waits for the Unix
// process nor passes its redirected streams. Publish the exit marker last.
internal static class WineHelper
{
    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    public static async Task<HelperResult> RunAsync(EngineRuntime runtime, string action, IReadOnlyList<string> arguments,
        int maximumBytes, CancellationToken ct, string? token = null, Action<string>? onLine = null, string? staging = null)
    {
        string stem = runtime.StateDirectory.TrimEnd('/') + "/.helper-" + Guid.NewGuid().ToString("N");
        string Local(string suffix) => EngineRuntime.LocalPath(stem + suffix);
        string exit = Local(".exit");
        string output = Local(".out");
        ct.ThrowIfCancellationRequested();
        try
        {
            using var listener = string.IsNullOrEmpty(token) ? null : new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            listener?.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            listener?.Listen(1);
            string command = string.Join(" ", new[] { runtime.Python, "-I", runtime.Helper, action }.Concat(arguments).Select(Quote));
            string redirect = $" > {Quote(stem + ".out")} 2> {Quote(stem + ".err")}";
            string run = listener is null
                ? command + " < /dev/null" + redirect
                : $"{Quote(runtime.Python)} -I - {Quote(stem + ".proof")} {((IPEndPoint)listener.LocalEndPoint!).Port} {command}" +
                  redirect + " <<'PY'\n" + ConnectInput + "\nPY";
            string script = "umask 077\n" + run + "\nprintf '%s' \"$?\" > " + Quote(stem + ".tmp") +
                " && /bin/mv " + Quote(stem + ".tmp") + " " + Quote(stem + ".exit") + "\n";
            await File.WriteAllTextAsync(Local(".sh"), script, ct).ConfigureAwait(false);
            var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, CreateNoWindow = true };
            if (OperatingSystem.IsWindows())
            {
                start.FileName = @"C:\windows\system32\start.exe";
                start.ArgumentList.Add("/unix");
                start.ArgumentList.Add("/bin/sh");
            }
            EngineRuntime.ScrapeEnvironment(start);
            start.ArgumentList.Add(stem + ".sh");
            ct.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw new IOException("Could not start the local helper.");
            if (listener is not null)
            {
                await SendInputAsync(listener, Local(".proof"), token!, ct).ConfigureAwait(false);
                listener.Close();
            }

            // Large packages emit many small progress records. Bound each
            // record, not the sum, and read only bytes added since the last poll.
            var startup = Stopwatch.StartNew();
            using var pending = new MemoryStream();
            long position = 0;
            while (true)
            {
                bool finished = File.Exists(exit);
                if (onLine is not null && File.Exists(output))
                    position = await DeliverAsync(output, position, pending, maximumBytes, onLine, ct).ConfigureAwait(false);
                if (finished) break;
                if (!File.Exists(output) && startup.Elapsed > TimeSpan.FromSeconds(15))
                    throw new ProviderException("helperTimeout", "The host did not start the local setup tool. Check the engine installation.");
                await Task.Delay(onLine is null ? 100 : 250, ct).ConfigureAwait(false);
            }
            if (pending.Length != 0) throw new IOException("The installer returned an incomplete record.");
            if (!int.TryParse(await ReadFileAsync(exit, 8, ct).ConfigureAwait(false), out int code))
                throw new IOException("The local setup tool returned an invalid exit status.");
            return new HelperResult(code,
                onLine is null ? await ReadFileAsync(output, maximumBytes, ct).ConfigureAwait(false) : "",
                await ReadFileAsync(Local(".err"), maximumBytes, ct).ConfigureAwait(false));
        }
        catch (SocketException)
        {
            throw InputFailure();
        }
        finally
        {
            if (staging is not null && !File.Exists(exit) && File.Exists(output))
                await StopAsync(EngineRuntime.LocalPath(staging), exit).ConfigureAwait(false);
            foreach (string suffix in new[] { ".proof", ".sh", ".out", ".err", ".tmp", ".exit" })
            {
                try { File.Delete(Local(suffix)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine(ex.Message);
                }
            }
        }
    }

    // Only a gated download opens a one-use loopback connection. The host
    // creates a private random proof before connecting. Only the matching
    // peer receives the token, directly on the installer's standard input.
    private const string ConnectInput = """
        import os, socket, sys
        proof = os.urandom(32)
        with open(sys.argv[1], 'xb') as f:
            f.write(proof)
        with socket.create_connection(('127.0.0.1', int(sys.argv[2])), timeout=10) as channel:
            channel.sendall(proof)
            if channel.recv(1) != b'1':
                sys.exit(1)
            channel.setblocking(True)
            os.dup2(channel.fileno(), 0)
        os.execv(sys.argv[3], sys.argv[3:])
        """;

    private static ProviderException InputFailure() => new("helperInput",
        "Could not connect to the local download tool. Check the engine installation and try again.");

    private static async Task SendInputAsync(Socket listener, string path, string token, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var peer = await listener.AcceptAsync(timeout.Token).ConfigureAwait(false);
            using var stream = new NetworkStream(peer);
            var supplied = new byte[32];
            await stream.ReadExactlyAsync(supplied, timeout.Token).ConfigureAwait(false);
            if (new FileInfo(path).Length != supplied.Length) throw InputFailure();
            byte[] expected = await File.ReadAllBytesAsync(path, timeout.Token).ConfigureAwait(false);
            File.Delete(path);
            if (!CryptographicOperations.FixedTimeEquals(supplied, expected)) throw InputFailure();
            // The first byte permits exec only after the handshake succeeds.
            byte[] input = Encoding.UTF8.GetBytes("1" + token + "\n");
            try { await stream.WriteAsync(input, timeout.Token).ConfigureAwait(false); }
            finally { CryptographicOperations.ZeroMemory(input); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw InputFailure(); }
        catch (IOException) { throw InputFailure(); }
    }

    private static async Task<string> ReadFileAsync(string path, int maximumBytes, CancellationToken ct)
    {
        using var stream = File.OpenRead(path);
        return await EngineRuntime.ReadBoundedAsync(stream, maximumBytes, ct).ConfigureAwait(false);
    }

    private static async Task<long> DeliverAsync(string path, long position, MemoryStream pending, int limit,
        Action<string> onLine, CancellationToken ct)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (file.Length == position) return position;
        file.Position = position;
        var buffer = new byte[4096];
        int count;
        while ((count = await file.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] == '\n')
                {
                    string line = Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length).TrimEnd('\r');
                    if (line.Length > 0) onLine(line);
                    pending.SetLength(0);
                }
                else if (pending.Length >= limit) throw new IOException("The installer report exceeded its limit.");
                else pending.WriteByte(buffer[i]);
            }
        }
        return file.Position;
    }

    private static async Task StopAsync(string staging, string exit)
    {
        for (int wait = 0; wait < 40 && !File.Exists(exit); wait++)
        {
            try
            {
                if (File.Exists(Path.Combine(staging, ".visoloom-staging")))
                    File.WriteAllText(Path.Combine(staging, ".visoloom-stopped"), "stop");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine(ex.Message);
            }
            await Task.Delay(250).ConfigureAwait(false);
        }
    }
}
