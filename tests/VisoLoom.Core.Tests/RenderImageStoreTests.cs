using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;
using VisoLoom.Providers;
using VisoLoom.Tests;
using Xunit;

namespace VisoLoom.Core.Tests;

public sealed class RenderImageStoreTests : IDisposable
{
    // macOS /var is a system symlink; exercise the same materialised-path rule
    // as the real private store rather than accidentally testing a linked root.
    private readonly string root = Path.Combine(PhysicalTemp(), "VisoLoom-image-save-" + Guid.NewGuid().ToString("N"));
    public RenderImageStoreTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, recursive: true);
    private static string PhysicalTemp()
    {
        string temp = Path.GetTempPath();
        return OperatingSystem.IsMacOS() && temp.StartsWith("/var/", StringComparison.Ordinal)
            ? Path.Combine(new DirectoryInfo("/var").ResolveLinkTarget(true)!.FullName, temp[5..]) : temp;
    }

    [Fact]
    public void EveryCompletedImageGetsADurablePngWithoutPromptOrSceneExport()
    {
        string automatic = Path.Combine(root, "automatic"), selected = Path.Combine(root, "chosen");
        Directory.CreateDirectory(selected);
        var output = Output();
        var report = new RenderImageStore(automatic).Save(output, selected);
        Assert.Empty(report.Problems);
        Assert.Equal("Saved automatically.", report.Summary);
        Assert.Equal(output.PngBytes, File.ReadAllBytes(report.AutomaticPath!));
        Assert.Equal(output.PngBytes, File.ReadAllBytes(report.OutputPath!));
        Assert.Equal(report.OutputPath, report.SavedPath);
        Assert.All(Directory.GetFiles(root, "*", SearchOption.AllDirectories), p => Assert.EndsWith(".png", p));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(report.AutomaticPath!));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(automatic));
        }
    }

    [Fact]
    public void RecoveryIsIdempotentAndNeverOverwritesAnExistingDifferentImage()
    {
        var store = new RenderImageStore(Path.Combine(root, "automatic"));
        var output = Output();
        var first = store.Save(output);
        Assert.Equal(first.AutomaticPath, store.Save(output).AutomaticPath);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(first.AutomaticPath!)!));
        File.WriteAllText(first.AutomaticPath!, "Existing image must survive");
        var conflict = store.Save(output);
        Assert.Null(conflict.SavedPath);
        Assert.NotEmpty(conflict.Problems);
        Assert.Equal("Existing image must survive", File.ReadAllText(first.AutomaticPath!));
    }

    [Fact]
    public async Task ConcurrentRecoveryPreservesOneIdenticalFile()
    {
        var store = new RenderImageStore(Path.Combine(root, "automatic"));
        var output = Output();
        var reports = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => store.Save(output))));
        Assert.All(reports, report => Assert.Empty(report.Problems));
        Assert.Single(reports.Select(r => r.AutomaticPath).Distinct());
        Assert.Single(Directory.GetFiles(Path.Combine(root, "automatic")));
    }

    [Fact]
    public void MissingOutputDriveIsNotRecreatedOrSilentlyReplaced()
    {
        string missing = Path.Combine(root, "unmounted-drive", "renders");
        var report = new RenderImageStore(Path.Combine(root, "automatic")).Save(Output(), missing);
        Assert.NotNull(report.AutomaticPath);
        Assert.Null(report.OutputPath);
        Assert.NotEmpty(report.Problems);
        Assert.StartsWith("Saved automatically.\n", report.Summary);
        Assert.Contains(report.Problems[0], report.Summary);
        Assert.False(Directory.Exists(Path.Combine(root, "unmounted-drive")));
    }

    [Fact]
    public void OptionalCopyCanSucceedWhenTheAutomaticDiskCannotBeWritten()
    {
        string blocked = Path.Combine(root, "blocked"), chosen = Path.Combine(root, "chosen");
        File.WriteAllText(blocked, "not a directory");
        Directory.CreateDirectory(chosen);
        var report = new RenderImageStore(blocked).Save(Output(), chosen);
        Assert.Null(report.AutomaticPath);
        Assert.NotNull(report.OutputPath);
        Assert.NotEmpty(report.Problems);
        Assert.StartsWith("Saved to your chosen folder.\n", report.Summary);
        Assert.Contains(report.Problems[0], report.Summary);
    }

    [Fact]
    public void FailedSavingReportsNoSavedPathAndDoesNotChangeReturnedPixels()
    {
        string blocked = Path.Combine(root, "blocked");
        File.WriteAllText(blocked, "not a directory");
        var output = Output();
        var report = new RenderImageStore(blocked).Save(output, Path.Combine(root, "missing"));
        Assert.Null(report.SavedPath);
        Assert.Equal(2, report.Problems.Count);
        Assert.StartsWith("No saved copy.", report.Summary);
        Assert.All(report.Problems, problem => Assert.Contains(problem, report.Summary));
        Assert.Equal(SceneFixture.Png, output.PngBytes);
    }

    [Fact]
    public void MismatchedPixelsOrFrameAreRejectedBeforeAnyWrite()
    {
        string automatic = Path.Combine(root, "automatic");
        var store = new RenderImageStore(automatic);
        var output = Output();
        byte[] changed = output.PngBytes.ToArray(); changed[^1] ^= 1;
        Assert.Throws<ArgumentException>(() => store.Save(output with { PngBytes = changed }));
        Assert.Throws<ArgumentException>(() => store.Save(output with { Metadata = output.Metadata with { Plan = output.Metadata.Plan with { Final = new(4, 2) } } }));
        Assert.False(Directory.Exists(automatic));
    }

    [Fact]
    public void BoundedPrivateHistoryCanBeRemovedOnlyAfterItsImageIsPreserved()
    {
        string history = Path.Combine(root, "history"), automatic = Path.Combine(root, "automatic");
        Directory.CreateDirectory(history);
        var output = Output();
        File.WriteAllBytes(Path.Combine(history, "result.png"), output.PngBytes);
        File.WriteAllBytes(Path.Combine(history, "result.json"), JsonSerializer.SerializeToUtf8Bytes(output.Metadata, WireJson.Options));
        var store = new RenderImageStore(automatic);
        Assert.True(store.PreserveCompletedHistory(history));
        Directory.Delete(history, true);
        Assert.Equal(output.PngBytes, File.ReadAllBytes(Assert.Single(Directory.GetFiles(automatic))));
    }

    [Fact]
    public void IncompleteOrDamagedHistoryMustNotBeEvicted()
    {
        string history = Path.Combine(root, "history");
        Directory.CreateDirectory(history);
        var store = new RenderImageStore(Path.Combine(root, "automatic"));
        Assert.False(store.PreserveCompletedHistory(history));
        File.WriteAllText(Path.Combine(history, "result.json"), "{}");
        File.WriteAllBytes(Path.Combine(history, "result.png"), SceneFixture.Png);
        Assert.False(store.PreserveCompletedHistory(history));
        Assert.True(File.Exists(Path.Combine(history, "result.png")));
        var metadata = Output().Metadata;
        File.WriteAllBytes(Path.Combine(history, "result.json"), JsonSerializer.SerializeToUtf8Bytes(metadata with { Plan = null! }, WireJson.Options));
        Assert.False(store.PreserveCompletedHistory(history));
    }

    [Fact]
    public void AutomaticArchiveRejectsALinkedParentWithoutWritingThroughIt()
    {
        if (OperatingSystem.IsWindows()) return; // Native symlink creation needs developer privileges.
        string real = Path.Combine(root, "real"), link = Path.Combine(root, "link");
        Directory.CreateDirectory(real);
        Directory.CreateSymbolicLink(link, real);
        var report = new RenderImageStore(Path.Combine(link, "archive")).Save(Output());
        Assert.Null(report.AutomaticPath);
        Assert.False(Directory.Exists(Path.Combine(real, "archive")));
    }

    [Fact]
    public async Task SavedComparisonReopensBothImagesAndChecksTheirIdentity()
    {
        var scene = SceneFixture.Create();
        var output = Output(scene);
        string archive = Path.Combine(root, "archive");
        var saved = new RenderImageStore(archive).Save(output);
        string sources = Path.Combine(archive, "sources");
        var store = new RenderComparisonStore(sources);
        bool[] writes = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => store.TrySave(scene, SceneFixture.Png, output))));
        Assert.All(writes, Assert.True);
        Assert.Single(Directory.GetDirectories(sources));

        var reopened = new RenderComparisonStore(sources);
        var record = Assert.IsType<ComparisonRecord>(reopened.Find(output.Metadata.ResultId));
        Assert.Null(reopened.Find(Guid.NewGuid()));
        byte[] original = Assert.IsType<byte[]>(reopened.ReadSource(record));
        byte[] result = File.ReadAllBytes(saved.AutomaticPath!);
        var pair = ComparisonSnapshot.Create(record, original, result);
        Assert.Equal(output.Metadata.ResultId, pair.ResultId);
        Assert.Equal(SceneFixture.Png, original);
        Assert.Throws<ArgumentException>(() => ComparisonSnapshot.Create(record, original, [.. result, 0]));
        File.WriteAllBytes(Path.Combine(sources, record.ResultId.ToString("N"), "source.png"), [.. original, 0]);
        Assert.Null(reopened.ReadSource(record));
    }

    [Fact]
    public void RetainedHistoryRecoversOnlyTheMatchingCaptureAndRender()
    {
        var scene = SceneFixture.Create();
        var output = Output(scene);
        string history = Path.Combine(root, "history");
        Directory.CreateDirectory(history);
        File.WriteAllBytes(Path.Combine(history, "scene.json"), JsonSerializer.SerializeToUtf8Bytes(scene, WireJson.Options));
        File.WriteAllBytes(Path.Combine(history, "result.json"), JsonSerializer.SerializeToUtf8Bytes(output.Metadata, WireJson.Options));
        File.WriteAllBytes(Path.Combine(history, "reference.png"), SceneFixture.Png);
        File.WriteAllBytes(Path.Combine(history, "result.png"), output.PngBytes);
        var store = new RenderComparisonStore(Path.Combine(root, "sources"));

        Assert.False(store.TryRecover(history, Guid.NewGuid()));
        Assert.True(store.TryRecover(history, output.Metadata.ResultId));
        Directory.Delete(history, recursive: true);
        var record = Assert.IsType<ComparisonRecord>(store.Find(output.Metadata.ResultId));
        Assert.Equal(SceneFixture.Png, store.ReadSource(record));
    }

    [Fact]
    public async Task ProjectBundlePublishesOneExactPairAndCanBeKeptElsewhere()
    {
        var scene = SceneFixture.Create();
        var output = Output(scene);
        var temporary = new RenderComparisonStore(Path.Combine(root, "temporary"));
        var paths = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => temporary.SaveBundle(scene, SceneFixture.Png, output, temporary: true))));
        string original = Assert.Single(paths.Distinct());
        Assert.Single(Directory.GetDirectories(Path.Combine(root, "temporary")));
        var project = new RenderComparisonStore(Path.Combine(root, "Project Renders"));
        string kept = project.CopyBundle(original, output.Metadata.ResultId, output.Metadata.CompletedAt);
        var bundle = Assert.IsType<RenderComparisonStore>(RenderComparisonStore.ForBundle(kept, output.Metadata.ResultId));
        var record = Assert.IsType<ComparisonRecord>(bundle.Find(output.Metadata.ResultId));
        Assert.Equal(SceneFixture.Png, bundle.ReadSource(record));
        Assert.Equal(output.PngBytes, File.ReadAllBytes(kept));
        Assert.Equal(3, Directory.GetFiles(Path.GetDirectoryName(kept)!).Length);
        Assert.True(File.Exists(original));
        File.WriteAllBytes(original, [.. output.PngBytes, 0]);
        Assert.Throws<ArgumentException>(() => project.CopyBundle(original, output.Metadata.ResultId, output.Metadata.CompletedAt));
        Assert.Equal(output.PngBytes, File.ReadAllBytes(kept));
    }

    [Fact]
    public void TemporaryCleanupOnlyRemovesExpiredIntactBundles()
    {
        var scene = SceneFixture.Create();
        var store = new RenderComparisonStore(Path.Combine(root, "temporary"));
        string Create(bool old, bool extraFile = false)
        {
            string result = store.SaveBundle(scene, SceneFixture.Png, Output(scene), temporary: true);
            string folder = Path.GetDirectoryName(result)!;
            if (extraFile) File.WriteAllText(Path.Combine(folder, "notes.txt"), "Keep");
            if (old) Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddDays(-31));
            return result;
        }

        string expired = Create(old: true);
        string recent = Create(old: false);
        string withNotes = Create(old: true, extraFile: true);
        string unrelated = Path.Combine(root, "temporary", "Keep");
        Directory.CreateDirectory(unrelated);
        Directory.SetLastWriteTimeUtc(unrelated, DateTime.UtcNow.AddDays(-50));

        store.TrimTemporary(DateTime.UtcNow.AddDays(-30));

        Assert.False(Directory.Exists(Path.GetDirectoryName(expired)));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(withNotes));
        Assert.True(Directory.Exists(unrelated));
    }

    [Fact]
    public void StoredMapsFollowTheRenderAndExportWithoutTheOriginalView()
    {
        var scene = SceneFixture.Create();
        var output = Output(scene);
        var id = output.Metadata.ResultId;
        var maps = new SurfaceSnapshot(scene.Frame, [1, 2], [12.5, 8000], ["Steel", "Concrete"]);
        var temporary = new RenderComparisonStore(Path.Combine(root, "temporary"));
        var data = maps.Encode(scene.SceneId, scene.Frame);
        var original = temporary.SaveBundle(scene, SceneFixture.Png, output, true, data);
        maps.Ids[0] = 2;
        maps.Depths[0] = 999;
        var project = new RenderComparisonStore(Path.Combine(root, "project"));
        var kept = project.CopyBundle(original, id, output.Metadata.CompletedAt);
        Assert.True(RenderComparisonStore.ForBundle(original, id)!.RemoveBundle(id));
        var store = RenderComparisonStore.ForBundle(kept, id)!;
        var record = store.Find(id)!;
        var bytes = store.ReadMaps(record)!;
        var restored = SurfaceSnapshot.Decode(bytes, record.SceneId, record.Frame);
        Assert.Equal(12.5, restored.Depths[0]);
        Assert.Equal(1, restored.Ids[0]);
        Assert.Equal("Steel", restored.Names[0]);
        Assert.Throws<InvalidDataException>(() => SurfaceSnapshot.Decode(bytes, Guid.NewGuid(), record.Frame));
        Assert.Throws<InvalidDataException>(() => SurfaceSnapshot.Decode(bytes, record.SceneId, new(1, 2)));
        var pair = ComparisonSnapshot.Create(record, store.ReadSource(record)!, File.ReadAllBytes(kept));
        using var render = pair.OpenResult();
        using var source = pair.OpenSource();
        var folder = RenderLayers.Write(root, render, source, restored.Size, pair.Frame, restored.Ids,
            restored.Depths, restored.Names, CancellationToken.None);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(folder, "Masks")).Length);
        Assert.Equal(Directory.GetFiles(Path.GetDirectoryName(kept)!).Sum(file => new FileInfo(file).Length), store.BundleSize(id));
        var path = Path.Combine(Path.GetDirectoryName(kept)!, "surfaces.bin");
        bytes[^1] ^= 1;
        File.WriteAllBytes(path, bytes);
        Assert.Throws<IOException>(() => store.ReadMaps(record));
        Assert.False(store.RemoveBundle(id));
        Assert.Equal(SceneFixture.Png, store.ReadSource(record));
        File.WriteAllBytes(path, data);
        Assert.True(store.RemoveBundle(id));
    }

    private static ProviderResult Output(SceneManifest? scene = null)
    {
        scene ??= SceneFixture.Create();
        byte[] png = SceneFixture.Png;
        return new(png, new() { ResultId = Guid.NewGuid(), SceneId = scene.SceneId, SceneDigest = ContentDigest.Sha256(JsonSerializer.SerializeToUtf8Bytes(scene, WireJson.Options)),
            ProviderId = "fixture", ModelId = "fixture", ModelVersion = "1", CompletedAt = DateTimeOffset.UtcNow,
            Plan = SceneFixture.Plan(scene.Frame), OutputSha256 = ContentDigest.Sha256(png), OutputByteCount = png.LongLength });
    }
}
