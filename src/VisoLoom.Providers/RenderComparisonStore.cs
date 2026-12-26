using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

/// <summary>Stores the original capture beside the durable render archive without duplicating its output.</summary>
public sealed class RenderComparisonStore(string folder)
{
    public static RenderComparisonStore Default => new(Path.Combine(RenderImageStore.DefaultFolder, "sources"));
    public const string ResultName = "Render.png";
    private const string MapsName = "surfaces.bin";
    private const string SourceName = "source.png";
    private const string RecordName = "comparison.json";

    // A portable bundle has a readable date and a stable result ID as its directory name.
    private string? bundleEntry;

    public static RenderComparisonStore? ForBundle(string? path, Guid id)
    {
        if (path is null || !Path.IsPathFullyQualified(path) || Path.GetFileName(path) != ResultName ||
            Path.GetDirectoryName(path) is not { } entry || !IsBundleName(Path.GetFileName(entry), id) ||
            Path.GetDirectoryName(entry) is not { } parent)
            return null;
        return new RenderComparisonStore(parent) { bundleEntry = entry };
    }

    public string SaveBundle(SceneManifest scene, byte[] source, ProviderResult output, bool temporary, byte[]? maps = null)
    {
        var record = ComparisonSnapshot.Describe(scene, source, output);
        if (maps is not null) record = record with { MapsSha256 = ContentDigest.Sha256(maps) };
        return PublishBundle(record, source, output.PngBytes, output.Metadata.CompletedAt, temporary, maps);
    }

    public string CopyBundle(string sourcePath, Guid id, DateTimeOffset completedAt)
    {
        var origin = ForBundle(sourcePath, id);
        var record = origin?.Find(id) ?? throw new IOException("The original capture is missing.");
        var source = origin!.ReadSource(record) ?? throw new IOException("The original capture could not be read.");
        var output = ReadBounded(sourcePath, ComparisonSnapshot.MaximumBytes) ?? throw new IOException("The render could not be read.");
        return PublishBundle(record, source, output, completedAt, temporary: false, origin.ReadMaps(record));
    }

    private string PublishBundle(ComparisonRecord record, byte[] source, byte[] output, DateTimeOffset completedAt, bool temporary, byte[]? maps)
    {
        string timestamp = completedAt.UtcDateTime.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
        string name = $"{timestamp} - {record.ResultId:N}";
        string target = Path.Combine(folder, name);
        var bundle = new RenderComparisonStore(folder) { bundleEntry = target };
        bundle.Publish(record, source, output, privateFiles: temporary, maps);
        return Path.Combine(target, ResultName);
    }

    public bool TrySave(SceneManifest scene, byte[] source, ProviderResult output)
    {
        try
        {
            var record = ComparisonSnapshot.Describe(scene, source, output);
            ComparisonSnapshot.ValidateOutput(record, output.PngBytes);
            Publish(record, source, null, privateFiles: true);
            return true;
        }
        catch (Exception ex) when (StorageFailure(ex) || ex is InvalidOperationException) { return false; }
    }

    private void Publish(ComparisonRecord record, byte[] source, byte[]? result, bool privateFiles, byte[]? maps = null)
    {
        ComparisonSnapshot.ValidateSource(record, source);
        if (result is not null) ComparisonSnapshot.ValidateOutput(record, result);
        if (!Path.IsPathFullyQualified(folder) || !HasOrdinaryParents(folder))
            throw new IOException("The render folder is unavailable.");
        string final = Entry(record.ResultId);
        if (Directory.Exists(final))
        {
            if (Matches(record, result is not null)) return;
            throw new IOException("A different render already occupies this location.");
        }
        CreateDirectory(folder, privateFiles);
        string staging = Path.Combine(folder, ".pending-" + Guid.NewGuid().ToString("N"));
        CreateDirectory(staging, privateFiles);
        try
        {
            Write(Path.Combine(staging, SourceName), source, privateFiles);
            if (maps is not null) Write(Path.Combine(staging, MapsName), maps, privateFiles);
            Write(Path.Combine(staging, RecordName), JsonSerializer.SerializeToUtf8Bytes(record, WireJson.Options), privateFiles);
            if (result is not null) Write(Path.Combine(staging, ResultName), result, privateFiles);
            try { Directory.Move(staging, final); }
            catch (IOException) when (Matches(record, result is not null)) { }
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    public ComparisonRecord? Find(Guid resultId)
    {
        try
        {
            string entry = Entry(resultId);
            if (!HasOrdinaryParents(entry) ||
                !RegularFile(Path.Combine(entry, SourceName), ComparisonSnapshot.MaximumBytes))
                return null;
            var json = ReadBounded(Path.Combine(entry, RecordName), 8192);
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
            var bytes = ReadBounded(Path.Combine(Entry(record.ResultId), SourceName), ComparisonSnapshot.MaximumBytes);
            if (bytes is not null)
                ComparisonSnapshot.ValidateSource(record, bytes);
            return bytes;
        }
        catch (Exception ex) when (StorageFailure(ex)) { return null; }
    }

    public byte[]? ReadMaps(ComparisonRecord record)
    {
        if (record.MapsSha256 is null) return null;
        if (Find(record.ResultId) != record ||
            ReadBounded(Path.Combine(Entry(record.ResultId), MapsName), SurfaceSnapshot.MaximumBytes) is not { } bytes ||
            ContentDigest.Sha256(bytes) != record.MapsSha256)
            throw new IOException("The saved surface maps are missing or damaged. Restore the original render folder.");
        return bytes;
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

    private string Entry(Guid id) => bundleEntry ?? Path.Combine(folder, id.ToString("N"));

    private static bool IsBundleName(string name, Guid id) => name.Length == 54 &&
        name.EndsWith(" - " + id.ToString("N"), StringComparison.Ordinal) &&
        DateTime.TryParseExact(name[..19], "yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _);

    private bool Matches(ComparisonRecord record, bool hasResult)
    {
        if (ReadSource(record) is null) return false;
        if (record.MapsSha256 is not null) ReadMaps(record);
        if (!hasResult) return true;
        if (ReadBounded(Path.Combine(Entry(record.ResultId), ResultName), ComparisonSnapshot.MaximumBytes) is not { } output)
            return false;
        ComparisonSnapshot.ValidateOutput(record, output);
        return true;
    }

    // Only a complete, recognized bundle can be removed. Other folder contents stay intact.
    public bool RemoveBundle(Guid id)
    {
        try
        {
            if (bundleEntry is not { } entry || Find(id) is not { } record ||
                Directory.EnumerateFileSystemEntries(entry).Count() != (record.MapsSha256 is null ? 3 : 4) || !Matches(record, hasResult: true))
                return false;
            string discarded = Path.Combine(folder, ".discarded-" + Guid.NewGuid().ToString("N"));
            Directory.Move(entry, discarded);
            if (record.MapsSha256 is not null) File.Delete(Path.Combine(discarded, MapsName));
            foreach (string name in new[] { ResultName, SourceName, RecordName })
                File.Delete(Path.Combine(discarded, name));
            Directory.Delete(discarded);
            return true;
        }
        catch (Exception ex) when (StorageFailure(ex)) { return false; }
    }

    public long BundleSize(Guid id)
    {
        try
        {
            if (!HasOrdinaryParents(Entry(id))) return 0;
            return new[] { ResultName, SourceName, RecordName, MapsName }.Sum(name =>
                new FileInfo(Path.Combine(Entry(id), name)) is { Exists: true } file &&
                (file.Attributes & FileAttributes.ReparsePoint) == 0 ? file.Length : 0);
        }
        catch (Exception ex) when (StorageFailure(ex)) { return 0; }
    }

    public void TrimTemporary(DateTime olderThanUtc)
    {
        try
        {
            if (!Directory.Exists(folder) || !HasOrdinaryParents(folder)) return;
            foreach (var path in Directory.EnumerateDirectories(folder))
            {
                string name = Path.GetFileName(path);
                if (name.Length == 54 && Guid.TryParseExact(name[22..], "N", out var id) &&
                    Directory.GetLastWriteTimeUtc(path) < olderThanUtc)
                    ForBundle(Path.Combine(path, ResultName), id)?.RemoveBundle(id);
            }
        }
        catch (Exception ex) when (StorageFailure(ex)) { }
    }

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

    private static void CreateDirectory(string path, bool privateFiles)
    {
        if (OperatingSystem.IsWindows() || !privateFiles) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void Write(string path, byte[] bytes, bool privateFiles)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (privateFiles && !OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = File.Open(path, options);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }
}
