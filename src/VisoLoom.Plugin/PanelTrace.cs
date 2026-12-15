namespace VisoLoom.Plugin;

// Captures can contain confidential work. Text tracing never enables image export.
internal static class PanelTrace
{
    private static readonly bool TraceEnabled = Environment.GetEnvironmentVariable("VISOLOOM_TRACE") == "1"
        || Environment.GetEnvironmentVariable("VISOLOOM_SELFTEST") == "1";
    private static readonly bool ImagesEnabled = Environment.GetEnvironmentVariable("VISOLOOM_DIAGNOSTIC_IMAGES") == "1";
    private static readonly object Gate = new();
    internal static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisoLoom", "diagnostics");

    internal static void EnsureFolder()
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(Folder);
        else
            Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public static void Write(string line)
    {
        if (!TraceEnabled) return;
        lock (Gate)
        {
            try
            {
                EnsureFolder();
                string path = Path.Combine(Folder, "panel-trace.log");
                if (File.Exists(path) && new FileInfo(path).Length >= 256 * 1024)
                    File.Move(path, path + ".previous", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss} {line[..Math.Min(line.Length, 2048)]}\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
        }
    }

    public static void SaveImages(byte[] captured, byte[] prepared)
    {
        if (!ImagesEnabled) return;
        try
        {
            EnsureFolder();
            File.WriteAllBytes(Path.Combine(Folder, "preview-captured.png"), captured);
            File.WriteAllBytes(Path.Combine(Folder, "preview-prepared.png"), prepared);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Write($"preview: could not save diagnostic images ({ex.GetType().Name})");
        }
    }
}
