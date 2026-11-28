using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

/// <summary>Stores the original capture beside the durable render archive without duplicating its output.</summary>
public sealed class RenderComparisonStore(string folder)
{
    public static RenderComparisonStore Default => new(Path.Combine(RenderImageStore.DefaultFolder, "sources"));

    public bool TrySave(SceneManifest scene, byte[] source, ProviderResult output)
    {
        try
        {
            var record = ComparisonSnapshot.Describe(scene, source, output);
            ComparisonSnapshot.ValidateSource(record, source);
            ComparisonSnapshot.ValidateOutput(record, output.PngBytes);
            string final = Entry(record.ResultId);
            if (Directory.Exists(final))
                return Matches(record);
            if (!Path.IsPathFullyQualified(folder) || !HasOrdinaryParents(folder))
                return false;
            CreateDirectory(folder);
            string staging = Path.Combine(folder, ".pending-" + Guid.NewGuid().ToString("N"));
            CreateDirectory(staging);
            try
            {
                Write(Path.Combine(staging, "source.png"), source);
                Write(Path.Combine(staging, "comparison.json"), JsonSerializer.SerializeToUtf8Bytes(record, WireJson.Options));
                try { Directory.Move(staging, final); }
                catch (IOException) when (Matches(record)) { }
                return true;
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
        }
        catch (Exception ex) when (StorageFailure(ex) || ex is InvalidOperationException) { return false; }
    }

    public ComparisonRecord? Find(Guid resultId)
    {
        try
        {
            string entry = Entry(resultId);
            if (!HasOrdinaryParents(entry) ||
                !RegularFile(Path.Combine(entry, "source.png"), ComparisonSnapshot.MaximumBytes))
                return null;
            var json = ReadBounded(Path.Combine(entry, "comparison.json"), 8192);
            var record = json is null ? null : JsonSerializer.Deserialize<ComparisonRecord>(json, WireJson.Options);
            return record?.ResultId == resultId ? record : null;
        }
        catch (Exception ex) when (StorageFailure(ex)) { return null; }
    }

    public byte[]? ReadSource(ComparisonRecord record)
    {
        try
        {
            if (Find(record.ResultId) != record)
                return null;
            var bytes = ReadBounded(Path.Combine(Entry(record.ResultId), "source.png"), ComparisonSnapshot.MaximumBytes);
            if (bytes is not null)
                ComparisonSnapshot.ValidateSource(record, bytes);
            return bytes;
        }
        catch (Exception ex) when (StorageFailure(ex)) { return null; }
    }

    // Legacy history matches by exact output ID and the scene and image digests.
    public bool TryRecover(string history, Guid? expectedResult = null)
    {
        try
        {
            if (!HasOrdinaryParents(history))
                return false;
            var metadata = ReadBounded(Path.Combine(history, "result.json"), 262_144);
            var result = metadata is null ? null : JsonSerializer.Deserialize<RenderResult>(metadata, WireJson.Options);
            if (result is null || result.Plan is null || (expectedResult is { } id && result.ResultId != id))
                return false;
            var sceneJson = ReadBounded(Path.Combine(history, "scene.json"), 2_097_152);
            var scene = sceneJson is null ? null : JsonSerializer.Deserialize<SceneManifest>(sceneJson, WireJson.Options);
            var source = ReadBounded(Path.Combine(history, "reference.png"), ComparisonSnapshot.MaximumBytes);
            var output = ReadBounded(Path.Combine(history, "result.png"), ComparisonSnapshot.MaximumBytes);
            return scene is not null && source is not null && output is not null && TrySave(scene, source, new(output, result));
        }
        catch (Exception ex) when (StorageFailure(ex)) { return false; }
    }

    private string Entry(Guid id) => Path.Combine(folder, id.ToString("N"));
    private bool Matches(ComparisonRecord record) => ReadSource(record) is not null;

    private static bool StorageFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or
        ArgumentException or FormatException or JsonException or NotSupportedException;

    private static bool HasOrdinaryParents(string path)
    {
        for (var parent = new DirectoryInfo(path); parent is not null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;
        return true;
    }

    private static bool RegularFile(string path, int limit) =>
        new FileInfo(path) is { Exists: true, Length: > 0 } info && info.Length <= limit &&
        (info.Attributes & FileAttributes.ReparsePoint) == 0;

    private static byte[]? ReadBounded(string path, int limit)
    {
        if (!RegularFile(path, limit)) return null;
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 || stream.Length > limit) return null;
        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return stream.ReadByte() == -1 ? bytes : null;
    }

    private static void CreateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void Write(string path, byte[] bytes)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = File.Open(path, options);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }
}
