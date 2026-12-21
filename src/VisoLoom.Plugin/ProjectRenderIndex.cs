using System.Text.Json;
using Rhino;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Plugin;

internal sealed record ProjectRenderRow(Guid ResultId, string File, string Model, string ViewName,
    string DisplayStyle, int Width, int Height, DateTimeOffset CompletedAt, bool IsCaptureTest, string? AutomaticFile = null,
    bool ProjectRelative = false, bool Temporary = false, ProjectModelPin? GatewayModel = null)
{
    public PixelSize Frame => new(Width, Height);
    public string ImagePath => Path.IsPathFullyQualified(File) && (System.IO.File.Exists(File) || AutomaticFile is null)
        ? File : AutomaticFile is { } fallback && Path.IsPathFullyQualified(fallback) ? fallback : "";
}

internal static class ProjectRenderIndex
{
    private const string LegacyKey = "VisoLoom\\RenderIndexV1";
    private const string Section = "VisoLoom.RenderHistoryV2";
    private const string RemovedSection = "VisoLoom.RemovedRenders";
    private const int MaximumLegacyLength = 8192;
    private const int MaximumEntryLength = 8192;

    // Each output has its own bounded entry. Reading history uses only Rhino
    // user text. PNGs are decoded on demand by the viewer.
    public static IReadOnlyList<ProjectRenderRow> Read(RhinoDoc? doc)
    {
        if (doc is null)
            return [];

        var rows = new Dictionary<Guid, ProjectRenderRow>();
        string? legacy = doc.Strings.GetValue(LegacyKey);
        if (legacy is { Length: > 0 and <= MaximumLegacyLength })
        {
            foreach (var row in ReadJson<ProjectRenderRow[]>(legacy) ?? [])
                if (IsValid(row))
                    rows[row.ResultId] = row;
        }

        foreach (string entry in doc.Strings.GetEntryNames(Section))
        {
            if (!Guid.TryParseExact(entry, "N", out var id))
                continue;
            string? json = doc.Strings.GetValue(Section, entry);
            if (json is not { Length: > 0 and <= MaximumEntryLength })
                continue;
            var row = ReadJson<ProjectRenderRow>(json);
            if (IsValid(row) && row.ResultId == id)
                rows[id] = row;
        }
        foreach (string entry in doc.Strings.GetEntryNames(RemovedSection))
            if (Guid.TryParseExact(entry, "N", out var id)) rows.Remove(id);
        return rows.Values.Select(row => row.ProjectRelative
            ? row with { File = ResolveRelative(doc.Path, row.File) ?? "", ProjectRelative = false }
            : row).OrderByDescending(row => row.CompletedAt).ToArray();
    }

    public static IReadOnlyList<ProjectRenderRow> Append(RhinoDoc? doc, ProjectRenderRow row,
        IReadOnlyList<ProjectRenderRow> existing)
    {
        var rows = new List<ProjectRenderRow>(existing.Count + 1) { row };
        rows.AddRange(existing.Where(item => item.ResultId != row.ResultId));
        if (doc is null || doc.IsReadOnly || !IsValid(row))
            return rows;

        var saved = !row.Temporary && RelativePath(doc.Path, row.File) is { } relative
            ? row with { File = relative, ProjectRelative = true, AutomaticFile = null }
            : row;
        string json = JsonSerializer.Serialize(saved, WireJson.Options);
        if (json.Length > MaximumEntryLength)
            return rows;
        string entry = row.ResultId.ToString("N");
        doc.Strings.SetString(Section, entry, json);
        if (doc.Strings.GetValue(Section, entry) == json)
        {
            doc.Strings.Delete(RemovedSection, entry);
            doc.Modified = true;
        }
        return rows;
    }

    public static void Remove(RhinoDoc doc, Guid resultId)
    {
        if (doc.IsReadOnly) return;
        string entry = resultId.ToString("N");
        doc.Strings.Delete(Section, entry);
        if (doc.Strings.GetValue(LegacyKey) is { Length: > 0 and <= MaximumLegacyLength } legacy &&
            ReadJson<ProjectRenderRow[]>(legacy)?.Any(row => row?.ResultId == resultId) == true)
            doc.Strings.SetString(RemovedSection, entry, "1");
        doc.Modified = true;
    }

    public static string? DirectoryFor(string? documentPath) =>
        documentPath is { Length: > 0 } && Path.IsPathFullyQualified(documentPath) ? Path.GetDirectoryName(documentPath) : null;

    public static string? RelativePath(string? documentPath, string file)
    {
        if (DirectoryFor(documentPath) is not { } directory || !Path.IsPathFullyQualified(file)) return null;
        string relative = Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/');
        return IsRelativePath(relative) ? relative : null;
    }

    public static string? ResolveRelative(string? documentPath, string relative) =>
        DirectoryFor(documentPath) is { } directory && IsRelativePath(relative)
            ? Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar)) : null;

    private static bool IsRelativePath(string path) => path is { Length: > 0 and <= 1024 } &&
        !path.Contains('\\') && !path.Contains(':') && !path.Any(char.IsControl) &&
        path.Split('/').All(part => part is not ("" or "." or ".."));

    private static T? ReadJson<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, WireJson.Options); }
        catch (JsonException) { return null; }
    }

    private static bool IsValid([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] ProjectRenderRow? row) =>
        row is not null && row.ResultId != Guid.Empty &&
        (row.ProjectRelative ? IsRelativePath(row.File) && row.File.EndsWith(".png", StringComparison.OrdinalIgnoreCase) : IsImagePath(row.File)) &&
        (row.AutomaticFile is null || IsImagePath(row.AutomaticFile)) &&
        row.Model is { Length: > 0 and <= 384 } &&
        row.ViewName is { Length: <= 256 } &&
        row.DisplayStyle is { Length: <= 256 } &&
        row.Width is > 0 and <= 32768 && row.Height is > 0 and <= 32768 &&
        row.CompletedAt != default;

    private static bool IsImagePath(string path) =>
        path is { Length: > 0 and <= 1024 } && (Path.IsPathFullyQualified(path) || path.StartsWith('/') ||
            path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '/' or '\\' ||
            path.StartsWith("\\\\", StringComparison.Ordinal)) &&
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
}
