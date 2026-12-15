using Rhino;
using VisoLoom.Core;
using VisoLoom.Protocol;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

// Read the viewport once on Rhino's thread. No live panel, project session,
// geometry, model selection or camera is needed for the remaining probes.
internal static class SelfTest
{
    private static int running;

    public static void Start(RhinoDoc doc)
    {
        if (Interlocked.Exchange(ref running, 1) != 0)
        {
            RhinoApp.WriteLine("VisoLoom diagnostics are already running.");
            return;
        }
        _ = RunAsync(doc);
    }

    private static async Task RunAsync(RhinoDoc doc)
    {
        try
        {
            PanelTrace.EnsureFolder();
            string path = Path.Combine(PanelTrace.Folder, "selftest.log");
            using var log = new StreamWriter(path, append: false) { AutoFlush = true };
            int failures = 0;
            async Task Check(string name, Func<Task<string>> probe)
            {
                log.WriteLine($"{name}: started");
                try { log.WriteLine($"{name}: {await probe()}"); }
                catch (Exception ex)
                {
                    failures++;
                    log.WriteLine($"{name}: {ex.GetType().Name}: {ex.Message}");
                }
            }

            log.WriteLine($"VisoLoom diagnostics {DateTimeOffset.Now:u} {Environment.OSVersion}");
            await Check("capture", () => Task.FromResult(CheckCapture(doc)));
            await Check("wipe", () => Task.FromResult(CheckWipe()));
            await Check("connection", async () =>
            {
                var connection = await LocalEngineHost.FindAsync(CancellationToken.None);
                if (connection is null) return "No running local service.";
                using var client = new LocalProviderClient(connection.Endpoint, connection.Token);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var capabilities = await client.DiscoverAsync(timeout.Token);
                return string.Join(", ", capabilities.Models.Select(model => model.Id));
            });
            var installer = new LocalModelInstaller();
            await Check("catalogue", async () => $"{(await installer.ListPackagesAsync()).Count} packages");
            await Check("installs", async () => $"{(await installer.InstallsAsync()).Count} installations");
            await Check("library", async () => $"{(await new LocalModelLibrary().ListAsync()).Count} folders");
            await Check("download-bridge", async () =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    await installer.InstallAsync("selftest-no-such-package", LocalModelInstaller.DefaultDownloadRoot(),
                        ct: timeout.Token, bearerToken: "selftest-placeholder");
                    throw new InvalidOperationException("The installer accepted an unknown package.");
                }
                catch (ProviderException ex) when (ex.Code == "packageUnknown") { return ex.Code; }
            });
            // External probes are separate from local diagnosis. No credentials or scene data.
            if (Environment.GetEnvironmentVariable("VISOLOOM_SELFTEST_HTTPS") == "1")
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                async Task<string> Probe(string url)
                {
                    using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                    return $"HTTP {(int)response.StatusCode}";
                }
                await Check("openai", () => Probe("https://api.openai.com/v1/models"));
                await Check("bfl", () => Probe("https://api.bfl.ai/"));
            }
            log.WriteLine($"Finished with {failures} failed checks.");
            RhinoApp.WriteLine($"VisoLoom diagnostics finished with {failures} failed checks. See {path}");
        }
        catch (Exception ex)
        {
            RhinoApp.WriteLine($"VisoLoom diagnostics stopped. {ex.Message}");
        }
        finally { Interlocked.Exchange(ref running, 0); }
    }

    private static string CheckCapture(RhinoDoc doc)
    {
        var view = SceneBuilder.FindView(doc, null);
        var size = SceneBuilder.ViewportSize(view);
        var captured = SceneBuilder.Capture(doc, view.ActiveViewportID, size, "selftest");
        var plan = ResolutionPlanner.Plan(size, size, ManagedModels.KleinFourBit.Resolution);
        byte[] prepared = new RhinoImageProcessor().PrepareReference(captured.Png, plan);
        PanelTrace.SaveImages(captured.Png, prepared);
        using var stream = new MemoryStream(captured.Png);
        using var bitmap = new System.Drawing.Bitmap(stream);
        long black = 0, total = 0;
        for (int y = 0; y < bitmap.Height; y += 7)
            for (int x = 0; x < bitmap.Width; x += 7)
            {
                var c = bitmap.GetPixel(x, y);
                total++;
                if (c.R < 8 && c.G < 8 && c.B < 8) black++;
            }
        return $"{size.Width}x{size.Height}, black samples={black}/{total}, prepared={PngHeader.Read(prepared)}";
    }

    private static string CheckWipe()
    {
        using var canvas = new Eto.Drawing.Bitmap(300, 200, Eto.Drawing.PixelFormat.Format24bppRgb);
        using (var graphics = new Eto.Drawing.Graphics(canvas))
        {
            using var reference = new Eto.Drawing.Bitmap(300, 200, Eto.Drawing.PixelFormat.Format24bppRgb);
            using var output = new Eto.Drawing.Bitmap(300, 200, Eto.Drawing.PixelFormat.Format24bppRgb);
            using (var red = new Eto.Drawing.Graphics(reference)) red.Clear(Eto.Drawing.Colors.Red);
            using (var blue = new Eto.Drawing.Graphics(output)) blue.Clear(Eto.Drawing.Colors.Blue);
            ImageInspectionWindow.DrawWipe(graphics, reference, output, new Eto.Drawing.RectangleF(0, 0, 300, 200), 150);
        }
        using var encoded = new MemoryStream();
        canvas.Save(encoded, Eto.Drawing.ImageFormat.Png);
        encoded.Position = 0;
        using var decoded = new System.Drawing.Bitmap(encoded);
        var left = decoded.GetPixel(70, 100);
        var right = decoded.GetPixel(230, 100);
        if (left.R <= 150 || left.B >= 100 || right.B <= 150 || right.R >= 100)
            throw new InvalidOperationException("The comparison did not draw both images.");
        return "Both sides visible.";
    }
}
