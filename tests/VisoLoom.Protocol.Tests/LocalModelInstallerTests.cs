using System.Diagnostics;
using System.Text.Json;
using VisoLoom.Protocol;
using VisoLoom.Providers;
using VisoLoom.ReferenceServer;
using Xunit;

namespace VisoLoom.Protocol.Tests;

public sealed class LocalModelInstallerTests
{
    private static string AbsentConnection()
    {
        var path = Path.Combine(Path.GetTempPath(), "visoloom-installer-tests", "absent", "connection.json");
        return Path.GetFullPath(path);
    }

    [Fact]
    public async Task MissingRuntimeConfigurationRefusesWithTheLocalSetupMessage()
    {
        var installer = new LocalModelInstaller(AbsentConnection());
        var failure = await Assert.ThrowsAsync<ProviderException>(() => installer.ListPackagesAsync());
        Assert.Equal("runtimeMissing", failure.Code);
    }

    [Fact]
    public async Task RelativePathsAreRefusedBeforeAnyProcessStarts()
    {
        var installer = new LocalModelInstaller(AbsentConnection());
        await Assert.ThrowsAsync<ArgumentException>(() => installer.PlanAsync("flux2-klein-4b-gguf", "models/flux2"));
        await Assert.ThrowsAsync<ArgumentException>(() => installer.UninstallAsync("models/flux2"));
        await Assert.ThrowsAsync<ArgumentException>(() => installer.InstallAsync("flux2-klein-4b-gguf", "models/flux2"));
    }

    [Fact]
    public void ProgressLinesParseAsOneEventPerCompletedFile()
    {
        var line = """{"event":"fileComplete","name":"flux-2-klein-4b-Q4_0.gguf","index":1,"fileCount":3,"bytes":2460378560}""";
        var progress = LocalModelInstaller.ProgressFromLine(line);
        Assert.NotNull(progress);
        Assert.Equal("flux-2-klein-4b-Q4_0.gguf", progress!.Name);
        Assert.Equal(1, progress.Index);
        Assert.Equal(3, progress.FileCount);
        Assert.Equal(2_460_378_560L, progress.Bytes);
        Assert.Null(progress.BytesDone);
        Assert.Null(progress.PackageBytesDone);
        Assert.Null(LocalModelInstaller.ResultFromLine(line));
    }

    [Fact]
    public void StreamingProgressCarriesTheLiveBytePositionAndItsTotals()
    {
        var line = """{"event":"fileProgress","name":"flux-2-klein-4b-Q4_0.gguf","index":1,"fileCount":3,"bytes":2460378560,"bytesDone":1234567890,"packageBytes":5207177908,"packageBytesDone":1234567890}""";
        var progress = LocalModelInstaller.ProgressFromLine(line);
        Assert.NotNull(progress);
        Assert.Equal(2_460_378_560L, progress!.Bytes);
        Assert.Equal(1_234_567_890L, progress.BytesDone);
        Assert.Equal(5_207_177_908L, progress.PackageBytes);
        Assert.Equal(1_234_567_890L, progress.PackageBytesDone);
        Assert.Null(LocalModelInstaller.ResultFromLine(line));
    }

    [Fact]
    public void TheFinalRecordParsesOnlyWithoutAnEventProperty()
    {
        var line = """{"installed":["a.gguf","b.gguf","c.safetensors"],"destination":"/m/flux","digest":"abc"}""";
        var result = LocalModelInstaller.ResultFromLine(line);
        Assert.NotNull(result);
        Assert.Equal(3, result!.Installed.Length);
        Assert.Equal("/m/flux", result.Destination);
        Assert.Equal("abc", result.Digest);
        Assert.Null(LocalModelInstaller.ProgressFromLine(line));
    }

    [Fact]
    public void AnythingElseIsNotARecognizedReport()
    {
        Assert.Null(LocalModelInstaller.ProgressFromLine("""{"event":"wake"}"""));
        Assert.Null(LocalModelInstaller.ResultFromLine("""{"started":true}"""));
        Assert.ThrowsAny<JsonException>(() => LocalModelInstaller.ProgressFromLine("not json"));
    }

    [Fact]
    public void EngineFailuresCarryTheirHonestReasonAndUnreadableReportsFailClosed()
    {
        var failure = LocalModelInstaller.FailureFromReport(
            "{\"error\":\"packageSpace\",\"message\":\"Not enough free space for the package and working slack.\"}",
            "installerUnavailable", "The model download stopped before finishing. Nothing was kept.");
        Assert.Equal("packageSpace", failure.Code);
        Assert.Equal("Not enough free space for the package and working slack.", failure.Message);
        var fallback = LocalModelInstaller.FailureFromReport("urlopen error noise", "installerUnavailable", "Nothing was kept.");
        Assert.Equal("installerUnavailable", fallback.Code);
        Assert.Equal("Nothing was kept.", fallback.Message);
    }

    [Fact]
    public void GatedModelRecordsRoundTripThroughTheWireNames()
    {
        // The engine reports a gated package as `requiresToken`; catalogue
        // JSON written before the field existed must keep parsing as open.
        var gated = JsonSerializer.Deserialize<ReviewedModelPackage>(
            """{"id":"flux3-pro","display":"Flux 3 Pro","purpose":"Refined renders","terms":"Per-model licence","profile":"flux-klein","totalBytes":2460378560,"fileCount":3,"requiresToken":true}""",
            WireJson.Options);
        Assert.True(gated!.RequiresToken);
        var open = JsonSerializer.Deserialize<ReviewedModelPackage>(
            """{"id":"flux2-klein-4b-gguf","display":"Flux 2 Klein 4B","purpose":"Fast drafts","terms":"Apache-2.0","profile":"flux-klein","totalBytes":5207177908,"fileCount":3}""",
            WireJson.Options);
        Assert.False(open!.RequiresToken);
    }

    [Fact]
    public void EngineAdvertisesEachWorkingModelOnceDespiteBrokenInstallations()
    {
        if (FindPython() is not { } python) return;
        var directory = Directory.CreateTempSubdirectory("visoloom-engine-check-");
        try
        {
            string script = Path.Combine(directory.FullName, "check.py");
            string path = Path.Combine(directory.FullName, "connection.json");
            File.WriteAllText(script, $$"""
                import json, os, sys
                name = os.path.basename(sys.argv[sys.argv.index("--installation") + 1])
                print(json.dumps({"available": True, "modelId": "{{ManagedModels.KleinFourBit.Id}}",
                                  "modelDigest": None if name == "broken" else "a"*64, "backend": name}))
                """);
            ManagedEngineInstallation Entry(string name) => new(Path.Combine(directory.FullName, name), directory.FullName);
            var config = new ManagedEngineConfiguration(python, script,
                [null!, new("relative", directory.FullName), Entry("broken"), Entry("first"), Entry("second")]);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(config, WireJson.Options));
            var engine = ManagedEngine.FromConfiguration(path);
            Assert.NotNull(engine);
            var model = Assert.Single(engine.Models);
            Assert.Equal(ManagedModels.KleinFourBit.Id, model.Id);
            Assert.StartsWith("first-", model.Version);

            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(config with { Script = "relative" }, WireJson.Options));
            Assert.Null(ManagedEngine.FromConfiguration(path));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ABoundedInvocationReturnsTheReviewedCatalogueWhenTheEngineIsPresent()
    {
        // Exercises the real process boundary through the checkout's engine
        // script when python exists here; the engine suite covers machines
        // without one.
        var python = FindPython();
        var engine = FindEngineRoot();
        if (python is null || engine is null) return;
        var root = Path.Combine(Path.GetTempPath(), "visoloom-installer-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var configuration = JsonSerializer.Serialize(new
            { python, script = Path.Combine(engine, "engine.py") });
            var connection = Path.Combine(root, "connection.json");
            await File.WriteAllTextAsync(connection, configuration);
            var installer = new LocalModelInstaller(connection);
            var packages = await installer.ListPackagesAsync();
            Assert.Equal(10, packages.Count);
            var klein = Assert.Single(packages, package => package.Id == "flux2-klein-4b-gguf");
            Assert.Equal(5_207_177_908L, klein.TotalBytes);
            Assert.Equal(3, klein.FileCount);
            Assert.Equal("Apache-2.0", klein.Terms);
            Assert.False(klein.RequiresToken);
            var qwen = Assert.Single(packages, package => package.Id == "qwen-image-edit-2511-gguf");
            Assert.Equal(18_632_828_902L, qwen.TotalBytes);
            Assert.Equal(4, qwen.FileCount);
            Assert.Equal("Apache-2.0", qwen.Terms);
            Assert.False(qwen.RequiresToken);
            var qwen21 = Assert.Single(packages, package => package.Id == "qwen-image-2-1-gguf");
            Assert.Equal(11_059_819_128L, qwen21.TotalBytes);
            Assert.Equal(4, qwen21.FileCount);
            Assert.False(qwen21.RequiresToken);
            var flux3 = Assert.Single(packages, package => package.Id == "flux3-image-klein-gguf");
            Assert.Equal(6_347_516_060L, flux3.TotalBytes);
            Assert.Equal(3, flux3.FileCount);
            Assert.Equal("FLUX Kommunity License v.1.0", flux3.Terms);
            Assert.True(flux3.RequiresToken);
            var flux3Base = Assert.Single(packages, package => package.Id == "flux3-image-klein-base-gguf");
            Assert.Equal(6_327_068_668L, flux3Base.TotalBytes);
            Assert.Equal(3, flux3Base.FileCount);
            Assert.Equal("FLUX Kommunity License v.1.0", flux3Base.Terms);
            Assert.True(flux3Base.RequiresToken);
            var klein9b = Assert.Single(packages, package => package.Id == "flux2-klein-9b-gguf");
            Assert.Equal(10_980_203_836L, klein9b.TotalBytes);
            Assert.Equal(3, klein9b.FileCount);
            Assert.True(klein9b.RequiresToken);
            var longcat = Assert.Single(packages, package => package.Id == "longcat-image-edit-gguf");
            Assert.Equal(9_738_649_348L, longcat.TotalBytes);
            Assert.Equal(4, longcat.FileCount);
            Assert.True(longcat.RequiresToken);
            var dev = Assert.Single(packages, package => package.Id == "flux2-dev-gguf");
            Assert.Equal(33_969_262_428L, dev.TotalBytes);
            Assert.Equal(3, dev.FileCount);
            Assert.True(dev.RequiresToken);
            var ideogram = Assert.Single(packages, package => package.Id == "ideogram-4-6-dev-sdcpp");
            Assert.Equal(14_952_213_398L, ideogram.TotalBytes);
            Assert.Equal(3, ideogram.FileCount);
            Assert.True(ideogram.RequiresToken);
            Assert.Equal("Ideogram 4.6 Non-Commercial Model Agreement", ideogram.Terms);
            Assert.Empty(await installer.InstallsAsync());
            var refusal = await Assert.ThrowsAsync<ProviderException>(() =>
                installer.PlanAsync("no-such-package", Path.Combine(root, "unavailable")));
            Assert.Equal("packageUnknown", refusal.Code);
            Assert.Contains("catalogue", refusal.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WineHostReceivesTokenOnlyOnStdinAndStreamsBeyondOneRecordLimit()
    {
        if (OperatingSystem.IsWindows() || FindPython() is not { } python) return;
        var directory = Directory.CreateTempSubdirectory("VisoLoom's host ");
        try
        {
            string token = Guid.NewGuid().ToString("N");
            string helper = Path.Combine(directory.FullName, "helper.py");
            await File.WriteAllTextAsync(helper, """
                import hashlib, os, pathlib, sys
                token = sys.stdin.readline().rstrip()
                assert token and sys.stdin.read() == ''
                assert token not in str(sys.argv) and token not in str(os.environ)
                for path in pathlib.Path(__file__).parent.glob('.helper-*'):
                    assert token.encode() not in path.read_bytes()
                print(hashlib.sha256(token.encode()).hexdigest(), flush=True)
                for i in range(1000):
                    print(i)
                """);
            var runtime = new EngineRuntime(python, helper, directory.FullName);
            var lines = new List<string>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var run = await WineHelper.RunAsync(runtime, "install", [], 1024, timeout.Token, token, lines.Add);
            Assert.Equal("", run.Error);
            Assert.Equal(0, run.ExitCode);
            Assert.Equal(1001, lines.Count);
            Assert.Equal(ContentDigest.Sha256(System.Text.Encoding.UTF8.GetBytes(token)), lines[0]);
            Assert.Equal("999", lines[^1]);
            Assert.Empty(directory.GetFiles(".helper-*"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task WineHostPropagatesInstallerRefusalsAndRemovesTemporaryFiles()
    {
        if (OperatingSystem.IsWindows() || FindPython() is not { } python || FindEngineRoot() is not { } engine) return;
        var directory = Directory.CreateTempSubdirectory("visoloom-host-");
        try
        {
            var runtime = new EngineRuntime(python, Path.Combine(engine, "model_install.py"), directory.FullName);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var run = await WineHelper.RunAsync(runtime, "plan",
                ["--package", "no-such-package", "--destination", directory.FullName], 4096, timeout.Token);
            Assert.NotEqual(0, run.ExitCode);
            Assert.Equal("packageUnknown", LocalModelInstaller.FailureFromReport(run.Error, "fallback", "").Code);
            Assert.Empty(directory.GetFiles());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task WineCancellationSignalsTheHostAndWaitsForCleanup()
    {
        if (OperatingSystem.IsWindows() || FindPython() is not { } python) return;
        var directory = Directory.CreateTempSubdirectory("visoloom-stop-");
        try
        {
            string helper = Path.Combine(directory.FullName, "helper.py");
            await File.WriteAllTextAsync(helper, """
                import pathlib, sys, time
                staging = pathlib.Path(sys.argv[2])
                staging.mkdir()
                (staging / '.visoloom-staging').touch()
                print('started', flush=True)
                for _ in range(100):
                    if (staging / '.visoloom-stopped').exists():
                        (staging / 'stopped').touch()
                        break
                    time.sleep(.05)
                """);
            string staging = Path.Combine(directory.FullName, "model.partial");
            var runtime = new EngineRuntime(python, helper, directory.FullName);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WineHelper.RunAsync(runtime, "install",
                [staging], 4096, timeout.Token, onLine: _ => timeout.Cancel(), staging: staging));
            Assert.True(File.Exists(Path.Combine(staging, "stopped")));
            Assert.Empty(directory.GetFiles(".helper-*"));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string? FindPython()
    {
        foreach (var name in new[] { "python3", "python" })
        {
            try
            {
                // The engine configuration requires absolute paths, so resolve
                // the interpreter before probing it.
                var resolve = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "where.exe" : "which")
                {
                    ArgumentList = { name }, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                });
                if (resolve is null) continue;
                var located = (resolve.StandardOutput.ReadToEnd() ?? "").Split('\n')[0].Trim();
                resolve.WaitForExit(5000);
                if (resolve.ExitCode != 0 || located.Length == 0 || !File.Exists(located)) continue;
                var probe = Process.Start(new ProcessStartInfo(located)
                {
                    ArgumentList = { "--version" }, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                });
                if (probe is null) continue;
                var output = probe.StandardOutput.ReadToEnd() + probe.StandardError.ReadToEnd();
                probe.WaitForExit(5000);
                if (probe.ExitCode == 0 && output.Contains("Python 3")) return located;
            }
            catch (Exception) { /* no python under this name here */ }
        }
        return null;
    }

    private static string? FindEngineRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "engine", "model_install.py")))
                return Path.Combine(directory.FullName, "engine");
            directory = directory.Parent;
        }
        return null;
    }
}
