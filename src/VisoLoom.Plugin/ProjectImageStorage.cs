using Rhino;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal sealed record RenderDestination(string Folder, bool Create);

internal static class ProjectImageStorage
{
    private const string FolderKey = "VisoLoom\\RenderFolder";
    private const string ProjectDefault = "project";
    private const int TemporaryDays = 30;
    private static DateTime lastCleanup;
    private static readonly object CleanupLock = new();

    public static string TemporaryFolder => Path.Combine(OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisoLoom", "Temporary renders");

    public static RenderDestination? Destination(RhinoDoc? document)
    {
        if (document is null || document.IsReadOnly || ProjectRenderIndex.DirectoryFor(document.Path) is not { } directory)
            return null;
        string? configured = document.Strings.GetValue(FolderKey);
        if (configured is null && ImageSavingSettings.OutputFolder is { } previous && Path.IsPathFullyQualified(previous))
            return new(previous, Create: false);
        if (configured is { Length: > 2 } && configured.StartsWith("r/", StringComparison.Ordinal) &&
            ProjectRenderIndex.ResolveRelative(document.Path, configured[2..]) is { } relative)
            return new(relative, Create: false);
        if (configured is not null && Path.IsPathFullyQualified(configured)) return new(configured, Create: false);
        return new(Path.Combine(directory, Path.GetFileNameWithoutExtension(document.Path) + " Renders"), Create: true);
    }

    public static void ChooseFolder(RhinoDoc document, string? folder)
    {
        if (document.IsReadOnly) return;
        var relative = folder is null ? null : ProjectRenderIndex.RelativePath(document.Path, folder);
        document.Strings.SetString(FolderKey, relative is null ? folder ?? ProjectDefault : "r/" + relative);
        document.Modified = true;
    }

    public static ImageSaveReport Save(CapturedScene capture, ProviderResult result, RenderDestination? destination)
    {
        List<string> problems = [];
        if (destination is not null)
        {
            try
            {
                RequireDestination(destination);
                return new(null, new RenderComparisonStore(destination.Folder).SaveBundle(capture.Manifest, capture.Png, result, temporary: false, capture.SavedMaps), []);
            }
            catch (Exception ex) when (StorageFailure(ex))
            { problems.Add("The project folder could not be written. Check its location and free space."); }
        }
        try
        {
            TrimTemporary();
            string path = new RenderComparisonStore(TemporaryFolder).SaveBundle(capture.Manifest, capture.Png, result, temporary: true, capture.SavedMaps);
            return new(path, null, problems) { Temporary = true };
        }
        catch (Exception ex) when (StorageFailure(ex))
        {
            return new(null, null, [.. problems, "Temporary storage could not be written. Use Save PNG… to keep this image."]);
        }
    }

    public static ProjectRenderRow Keep(ProjectRenderRow row, RenderDestination destination)
    {
        RequireDestination(destination);
        string path = new RenderComparisonStore(destination.Folder).CopyBundle(row.ImagePath, row.ResultId, row.CompletedAt);
        // Leave the temporary original recoverable if Rhino closes before the updated link is saved.
        return row with { File = path, AutomaticFile = null, Temporary = false };
    }

    public static void TrimTemporary()
    {
        lock (CleanupLock)
        {
            var now = DateTime.UtcNow;
            if (lastCleanup.AddDays(1) > now) return;
            lastCleanup = now;
            new RenderComparisonStore(TemporaryFolder).TrimTemporary(now.AddDays(-TemporaryDays));
        }
    }

    public static bool IsTemporaryFile(string path) => Path.GetDirectoryName(Path.GetDirectoryName(path)) is { } parent &&
        string.Equals(parent, TemporaryFolder, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void RequireDestination(RenderDestination destination)
    {
        string? existing = destination.Create ? Path.GetDirectoryName(destination.Folder) : destination.Folder;
        if (!Directory.Exists(existing)) throw new DirectoryNotFoundException();
    }

    public static bool StorageFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or FormatException or System.Text.Json.JsonException or InvalidOperationException;
}
