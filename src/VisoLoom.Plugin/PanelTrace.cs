namespace VisoLoom.Plugin;

// Every primary-button click and engine start leaves a line in this log, so a
// click that appears to do nothing under Wine can be explained from the
// machine instead of from memory. No tokens, prompts or image data are ever
// written; each line names the branch the click took.
internal static class PanelTrace
{
    public static void Write(string line)
    {
        try
        {
            var folder = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisoLoom");
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "panel-trace.log"),
                $"{DateTime.Now:HH:mm:ss} {line}\r\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
