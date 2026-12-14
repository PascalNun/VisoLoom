using Rhino;
using Rhino.Commands;
using Rhino.UI;
using System.IO;
using System.Linq;
using System.Threading;

namespace VisoLoom.Plugin;

public sealed class VisoLoomCommand : Command
{
    public override string EnglishName => "VisoLoom";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        Panels.OpenPanel(typeof(VisoLoomPanel));
        return Result.Success;
    }
}

public sealed class VisoLoomRenderCommand : Command
{
    public override string EnglishName => "VisoLoomRender";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        Panels.OpenPanel(typeof(VisoLoomPanel));
        var session = CaptureCoordinator.ForDocument(doc.RuntimeSerialNumber);
        if (!session.IsConfigured)
        {
            RhinoApp.WriteLine("Connect the selected model in VisoLoom Settings, or start Test VisoLoom for the automatic local capture test.");
            return Result.Nothing;
        }

        if (!session.PreviewIsCurrent(doc))
        {
            RhinoApp.WriteLine("Use Preview view in the VisoLoom panel and review it before rendering.");
            return Result.Nothing;
        }
        session.Start(doc);
        return Result.Success;
    }
}

// Headless diagnosis for hosts where the panel cannot be watched: runs the
// real connection, Settings model-library and capture paths, and records every
// step, including full exceptions and a capture blackness measurement, under
// the local application data folder. Read the written log to see what the
// panel environment actually did.
public sealed class VisoLoomSelfTestCommand : Command
{
    public override string EnglishName => "VisoLoomSelfTest";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        SelfTest.Run(doc);
        return Result.Success;
    }
}

internal static class SelfTest
{
    public static void Run(RhinoDoc doc)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisoLoom");
        Directory.CreateDirectory(folder);
        string logPath = Path.Combine(folder, "selftest.log");
        try { File.Delete(logPath); } catch (IOException) { }
        // Every line is written the moment it exists: a step that never returns
        // still leaves the log ending at the line that blocked.
        List<string> log = new();
        void Write(string line)
        {
            log.Add(line);
            try { File.AppendAllText(logPath, line + "\r\n"); } catch (IOException) { }
        }
        void Step(string name, Action body)
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                Write($"{name}: EXCEPTION {ex.GetType().Name}: {ex.Message}");
                foreach (string frame in ex.StackTrace?.Split('\n') ?? [])
                    Write($"{name}: STACK {frame.Trim()}");
                var inner = ex.InnerException;
                while (inner is not null)
                {
                    Write($"{name}: INNER {inner.GetType().Name}: {inner.Message}");
                    inner = inner.InnerException;
                }
            }
        }
        Write($"selftest: started {DateTime.Now:HH:mm:ss}");

        Step("environment", () =>
        {
            Write($"os={Environment.OSVersion.VersionString} 64bit={Environment.Is64BitProcess}");
            Write($"localAppData={Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}");
        });

        VisoLoom.Protocol.LocalDevelopmentCredentials? connection = null;
        Step("connect", () =>
        {
            connection = VisoLoom.Providers.LocalDevelopmentConnection.FindAsync(CancellationToken.None).GetAwaiter().GetResult();
            Write(connection is null
                ? "connect: NO CONNECTION (handoff/pipe both failed)"
                : $"connect: {connection.Endpoint}");
        });

        Step("discover", () =>
        {
            if (connection is null) { Write("discover: skipped, no connection"); return; }
            using var probe = new VisoLoom.Providers.LocalProviderClient(connection.Endpoint, connection.Token);
            var capabilities = probe.DiscoverAsync(CancellationToken.None).GetAwaiter().GetResult();
            foreach (var model in capabilities.Models)
                Write($"discover: model {model.Id} '{model.DisplayName}' version={model.Version}");
        });

        Step("paths", () =>
        {
            Write($"paths: stateDirectory={new VisoLoom.Providers.LocalModelInstaller().StateDirectory}");
            Write($"paths: Z-exists={System.IO.Directory.Exists(@"Z:\")}");
            Write($"paths: unix-fully-qualified={System.IO.Path.IsPathFullyQualified("/home/nun/x")}");
            Write($"paths: GetDirectoryName(unix)={System.IO.Path.GetDirectoryName("/home/nun/a/b/c.txt")}");
        });

        Step("settings-installer", () =>
        {
            var installer = new VisoLoom.Providers.LocalModelInstaller();
            var packages = installer.ListPackagesAsync(CancellationToken.None).GetAwaiter().GetResult();
            Write($"settings-installer: {packages.Count} packages: {string.Join(", ", packages.Select(p => p.Id))}");
            var installs = installer.InstallsAsync(CancellationToken.None).GetAwaiter().GetResult();
            foreach (var install in installs)
                Write($"settings-installer: installed {install.Id} at {install.Destination}");
        });

        Step("settings-library", () =>
        {
            var library = new VisoLoom.Providers.LocalModelLibrary();
            var models = library.ListAsync(CancellationToken.None).GetAwaiter().GetResult();
            foreach (var model in models)
                Write($"settings-library: {model.Name} files={model.FileCount} configured={model.Configured} readiness={model.Readiness}");
            Write($"settings-library: {models.Count} folders listed");
        });

        Step("catalogue", () =>
        {
            foreach (var entry in VisoLoom.Providers.ModelCatalogue.Choices)
                Write($"catalogue: {entry.Id} '{entry.Name}' profile={entry.EngineProfileId} package={entry.DownloadPackageId}");
        });

        Step("capture", () =>
        {
            var view = SceneBuilder.ModelViews(doc).FirstOrDefault() ?? throw new InvalidOperationException("No model view.");
            view.Redraw();
            var size = SceneBuilder.ViewportSize(view);
            Write($"capture: view={view.ActiveViewport.Name} mode={view.ActiveViewport.DisplayMode.EnglishName} size={size.Width}x{size.Height}");
            var captured = SceneBuilder.Capture(doc, view.ActiveViewportID, size, "selftest");
            Write($"capture: png={captured.Png.LongLength} bytes frame={captured.Manifest.Frame.Width}x{captured.Manifest.Frame.Height}");
            File.WriteAllBytes(Path.Combine(folder, "selftest-capture.png"), captured.Png);
            using var bitmap = new System.Drawing.Bitmap(new MemoryStream(captured.Png));
            long black = 0, total = 0;
            for (int y = 0; y < bitmap.Height; y += 7)
                for (int x = 0; x < bitmap.Width; x += 7)
                {
                    var c = bitmap.GetPixel(x, y);
                    total++;
                    if (c.R < 8 && c.G < 8 && c.B < 8) black++;
                }
            Write($"capture: black={black}/{total} ({100 * black / Math.Max(1, total)}%)");
        });

        Step("panel", () =>
        {
            // The owner's report was "click Preview, nothing happens". Walk the
            // exact button path with the real panel and name every gate that
            // could return silently, so the log explains a dead click. The
            // engine check runs exactly as the button's handler runs it - as
            // an awaited task on the UI thread, never blocked on - because a
            // blocked wait on the UI thread deadlocks its own continuations
            // under Wine and turns the whole panel unresponsive.
            var session = CaptureCoordinator.ForDocument(doc.RuntimeSerialNumber);
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            bool jobInFlight = (bool)typeof(CaptureCoordinator).GetField("jobInFlight",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
            bool closed = (bool)typeof(CaptureCoordinator).GetField("closed", flags)!.GetValue(session)!;
            Write($"panel: provider={session.SelectedProvider} model={session.SelectedModel?.Capabilities.Id ?? "none"} busy={session.IsBusy} " +
                $"connecting={session.IsConnecting} jobInFlight={jobInFlight} closed={closed} managed={session.ManagedModels.Count}");
            async Task RunPanelCheckAsync()
            {
                try
                {
                    var model = await session.CheckLocalEngineAsync();
                    Write($"panel: engine model={model.Id} managed={session.ManagedModels.Count} endpoint={session.Endpoint}");
                    using var panel = new VisoLoomPanel(doc, session, connectAutomatically: false);
                    var primary = (Eto.Forms.Button)typeof(VisoLoomPanel).GetField("primary", flags)!.GetValue(panel)!;
                    bool needsEngine = (bool)typeof(VisoLoomPanel).GetMethod("NeedsLocalEngine", flags)!.Invoke(panel, null)!;
                    Write($"panel: button enabled={primary.Enabled} text='{primary.Text}' needsLocalEngine={needsEngine} busy={session.IsBusy}");
                    session.Preview(doc);
                    Write($"panel: previewPng={session.PreviewPng?.LongLength ?? -1} current={session.PreviewIsCurrent(doc)} " +
                        $"plan={(session.PreviewPlan is null ? "none" : $"{session.PreviewPlan.Final.Width}x{session.PreviewPlan.Final.Height}")} " +
                        $"buttonText='{primary.Text}' buttonEnabled={primary.Enabled}");
                    // The owner's own clicks selected a cloud model, and the
                    // preview produced nothing without reaching the click's
                    // error path. Walk that exact flow and probe the prepared-
                    // image step directly so the log names the real failure.
                    session.ChooseModel(doc, "bfl");
                    session.Preview(doc);
                    Write($"panel: cloud previewPng={session.PreviewPng?.LongLength ?? -1} status='{session.Status}'");
                    var view = SceneBuilder.ModelViews(doc).FirstOrDefault() ?? throw new InvalidOperationException("No model view.");
                    // A scene with real geometry: the owner sees a preview of
                    // grey with white borders, so the prepared pixels must be
                    // judged, not just the sizes.
                    doc.Objects.AddBrep(new Rhino.Geometry.BoundingBox(
                        new Rhino.Geometry.Point3d(-2, -2, 0), new Rhino.Geometry.Point3d(2, 2, 3)).ToBrep());
                    doc.Views.Redraw();
                    view.ActiveViewport.ZoomExtents();
                    doc.Views.Redraw();
                    view.Redraw();
                    // The guarded capture refuses a view whose zoom is still
                    // settling, which would hide the actual question: does the
                    // offscreen draw put geometry into the bitmap under Wine?
                    // Call the same pipeline directly, without the guard.
                    var probeSize = SceneBuilder.ViewportSize(view);
                    var probe = new Rhino.Display.ViewCapture
                    {
                        Width = probeSize.Width, Height = probeSize.Height,
                        DrawAxes = false, DrawGrid = false, DrawGridAxes = false,
                        ScaleScreenItems = false, TransparentBackground = false
                    };
                    using (var bitmap = probe.CaptureToBitmap(view))
                    {
                        using var encoded = new MemoryStream();
                        bitmap.Save(encoded, System.Drawing.Imaging.ImageFormat.Png);
                        File.WriteAllBytes(Path.Combine(folder, "selftest-source.png"), encoded.ToArray());
                        Write($"panel: probe capture {encoded.Length} bytes");
                    }
                    var processedSource = File.ReadAllBytes(Path.Combine(folder, "selftest-source.png"));
                    File.WriteAllBytes(Path.Combine(folder, "selftest-source.png"), processedSource);
                    var plan = VisoLoom.Core.ResolutionPlanner.Plan(new VisoLoom.Core.PixelSize(probeSize.Width, probeSize.Height),
                        new VisoLoom.Core.PixelSize(probeSize.Width, probeSize.Height),
                        VisoLoom.Protocol.ManagedModels.KleinFourBit.Resolution);
                    var processed = new RhinoImageProcessor().PrepareReference(processedSource, plan);
                    File.WriteAllBytes(Path.Combine(folder, "selftest-prepared.png"), processed);
                    Write($"panel: preparedReference={processed.LongLength} bytes header={VisoLoom.Protocol.PngHeader.Read(processed)}");
                    // The free-frame path (aspect mismatch) draws through the
                    // float overload on hosts where it works; a known pattern
                    // makes any misdraw visible in the saved pixels.
                    using (var pattern = new System.Drawing.Bitmap(1001, 733))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(pattern))
                        {
                            g.Clear(System.Drawing.Color.White);
                            g.FillRectangle(System.Drawing.Brushes.Red, 220, 340, 60, 60);
                            g.FillRectangle(System.Drawing.Brushes.Blue, 720, 340, 60, 60);
                        }
                        using var patternStream = new MemoryStream();
                        pattern.Save(patternStream, System.Drawing.Imaging.ImageFormat.Png);
                        var patternPng = patternStream.ToArray();
                        File.WriteAllBytes(Path.Combine(folder, "selftest-pattern.png"), patternPng);
                        var freePlan = VisoLoom.Core.ResolutionPlanner.PlanFreeFrame(
                            new VisoLoom.Core.PixelSize(1001, 733), new VisoLoom.Core.PixelSize(1001, 400),
                            VisoLoom.Protocol.ManagedModels.KleinFourBit.Resolution);
                        Write($"panel: freePlan native={freePlan.Native.Width}x{freePlan.Native.Height} " +
                            $"sampling={freePlan.Sampling?.X},{freePlan.Sampling?.Y},{freePlan.Sampling?.Width},{freePlan.Sampling?.Height} " +
                            $"content={freePlan.ContentRectangle.X},{freePlan.ContentRectangle.Y},{freePlan.ContentRectangle.Width},{freePlan.ContentRectangle.Height}");
                        var freeProcessed = new RhinoImageProcessor().PrepareReference(patternPng, freePlan);
                        File.WriteAllBytes(Path.Combine(folder, "selftest-freeframe.png"), freeProcessed);
                        Write($"panel: freeframe {freeProcessed.LongLength} bytes header={VisoLoom.Protocol.PngHeader.Read(freeProcessed)}");
                    }
                    using (var shown = new Eto.Drawing.Bitmap(new MemoryStream(processed)))
                    {
                        double scale = Math.Min(1, 640d / Math.Max(shown.Width, shown.Height));
                        using var scaled = new Eto.Drawing.Bitmap(shown,
                            Math.Max(1, (int)Math.Round(shown.Width * scale)),
                            Math.Max(1, (int)Math.Round(shown.Height * scale)), Eto.Drawing.ImageInterpolation.High);
                        using var encoded = new MemoryStream();
                        scaled.Save(encoded, Eto.Drawing.ImageFormat.Png);
                        File.WriteAllBytes(Path.Combine(folder, "selftest-display.png"), encoded.ToArray());
                        Write($"panel: displayScale shown={shown.Width}x{shown.Height} saved={encoded.Length} bytes");
                    }
                }
                catch (Exception ex)
                {
                    Write($"panel: ASYNC EXCEPTION {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    Write("panel: async done");
                }
            }
            _ = RunPanelCheckAsync();
        });

        Step("settings-page", () =>
        {
            // The owner's report was "no models in Settings". The page's own
            // refresh decides what renders, so run it exactly as the page's
            // load event does and read back the lists it filled.
            async Task RunSettingsPageCheckAsync()
            {
                try
                {
                    var flags2 = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    using var control = new LocalModelsControl(CancellationToken.None);
                    var refresh = (Task)typeof(LocalModelsControl).GetMethod("RefreshAsync", flags2)!.Invoke(control, [null])!;
                    await refresh;
                    object Field(string name) => typeof(LocalModelsControl).GetField(name, flags2)!.GetValue(control)!;
                    var buttons = (System.Collections.Generic.Dictionary<string, Eto.Forms.Button>)Field("installButtons");
                    var installed = (System.Collections.Generic.Dictionary<string, string>)Field("installedDestinations");
                    var models = (System.Collections.Generic.IReadOnlyList<VisoLoom.Providers.LocalModelFolder>)Field("models");
                    var note = (WrappingLabel)Field("inventoryNote");
                    var detailsText = (WrappingLabel)Field("details");
                    Write($"settings-page: downloadButtons={buttons.Count} installed={installed.Count} " +
                        $"libraryFolders={models.Count} inventoryNote='{note.Text}' details='{detailsText.Text.Split('\n')[0]}'");
                }
                catch (Exception ex)
                {
                    Write($"settings-page: ASYNC EXCEPTION {ex.GetType().Name}: {ex.Message}");
                    foreach (string frame in ex.StackTrace?.Split('\n') ?? [])
                        Write($"settings-page: STACK {frame.Trim()}");
                }
                finally
                {
                    Write("settings-page: async done");
                }
            }
            _ = RunSettingsPageCheckAsync();
        });

        Step("download-bridge", () =>
        {
            // The streaming download bridge, exercised end to end without a
            // download: an unknown package fails fast in the engine, and the
            // whole protocol still runs - token to standard input, script,
            // streamed lines, exit marker, standard-error report.
            var installer = new VisoLoom.Providers.LocalModelInstaller();
            try
            {
                var result = installer.InstallAsync("selftest-no-such-package",
                    VisoLoom.Providers.LocalModelInstaller.DefaultDownloadRoot(),
                    installer.ReceiptPath("selftest-no-such-package"),
                    progress => Write($"download-bridge: progress {progress.Name} {progress.Bytes}"),
                    CancellationToken.None, "selftest-token").GetAwaiter().GetResult();
                Write($"download-bridge: UNEXPECTED SUCCESS {result.Destination}");
            }
            catch (VisoLoom.Providers.ProviderException failure)
            {
                Write($"download-bridge: honest refusal {failure.Code}: {failure.Message}");
            }
        });

        Step("wipe", () =>
        {
            // The compare wipe draws through Eto's Graphics, not the host
            // codec path the prepared-image probe covers. A red reference
            // and a blue result must land on their own sides of the split.
            using var canvas = new Eto.Drawing.Bitmap(300, 200, Eto.Drawing.PixelFormat.Format24bppRgb);
            using (var graphics = new Eto.Drawing.Graphics(canvas))
            {
                using var reference = new Eto.Drawing.Bitmap(300, 200, Eto.Drawing.PixelFormat.Format24bppRgb);
                using var output = new Eto.Drawing.Bitmap(300, 200, Eto.Drawing.PixelFormat.Format24bppRgb);
                using (var red = new Eto.Drawing.Graphics(reference)) red.Clear(Eto.Drawing.Colors.Red);
                using (var blue = new Eto.Drawing.Graphics(output)) blue.Clear(Eto.Drawing.Colors.Blue);
                ImageInspectionWindow.DrawWipe(graphics, reference, output,
                    new Eto.Drawing.RectangleF(0, 0, 300, 200), 150);
            }
            using var encoded = new MemoryStream();
            canvas.Save(encoded, Eto.Drawing.ImageFormat.Png);
            File.WriteAllBytes(Path.Combine(folder, "selftest-wipe.png"), encoded.ToArray());
            using var decoded = new System.Drawing.Bitmap(new MemoryStream(encoded.ToArray()));
            System.Drawing.Color left = decoded.GetPixel(70, 100), right = decoded.GetPixel(230, 100);
            Write($"wipe: left=({left.R},{left.G},{left.B}) right=({right.R},{right.G},{right.B}) " +
                $"leftRed={left.R > 150 && left.G < 100 && left.B < 100} rightBlue={right.B > 150 && right.R < 100 && right.G < 100}");
        });

        Step("cloud-https", () =>
        {
            // The owner's BFL render died with an HTTP-level failure seconds
            // after submission. A plain reachability probe without any key
            // names whether the endpoint itself is reachable from inside
            // Rhino under Wine; the known-working OpenAI origin is the
            // control.
            async Task ProbeAsync(string name, string url)
            {
                try
                {
                    using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                    using var response = await client.GetAsync(url).ConfigureAwait(false);
                    Write($"cloud-https: {name} reachable status={(int)response.StatusCode}");
                }
                catch (Exception ex)
                {
                    Write($"cloud-https: {name} FAILED {ex.GetType().Name}: {ex.Message}");
                }
            }
            ProbeAsync("openai", "https://api.openai.com/v1/models").GetAwaiter().GetResult();
            ProbeAsync("bfl", "https://api.bfl.ai/").GetAwaiter().GetResult();
        });

        Step("pin", () =>
        {
            // The owner's project should remember its chosen model across
            // open and close. Choose one, prove it landed in the document,
            // then rebuild the session exactly as a reopened project does.
            var session = CaptureCoordinator.ForDocument(doc.RuntimeSerialNumber);
            session.ChooseModel(doc, "bfl:flux-3-image-klein");
            Write($"pin: chosen ProjectPin={session.ProjectPin?.ModelId ?? "none"} provider={session.ProjectPin?.ProviderId ?? "none"} " +
                $"model={session.SelectedModel?.Capabilities.Id ?? "none"} usingPin={session.UsingProjectPin}");
            Write($"pin: document value='{doc.Strings.GetValue(ProjectModelPin.DocumentKey)}'");
            var sessions = (System.Collections.Generic.Dictionary<uint, CaptureCoordinator>)typeof(CaptureCoordinator)
                .GetField("Sessions", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
            sessions.Remove(doc.RuntimeSerialNumber);
            var fresh = CaptureCoordinator.ForDocument(doc.RuntimeSerialNumber);
            Write($"pin: restored usingPin={fresh.UsingProjectPin} provider={fresh.SelectedProvider} " +
                $"model={fresh.SelectedModel?.Capabilities.Id ?? "none"} status='{fresh.Status}'");
        });

        Write($"selftest: finished {DateTime.Now:HH:mm:ss} with {log.Count} lines");
        RhinoApp.WriteLine($"VisoLoomSelfTest wrote {logPath} with {log.Count} lines.");
    }
}
