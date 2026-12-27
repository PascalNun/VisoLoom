using System.Text.Json;
using Rhino;
using VisoLoom.Core;
using VisoLoom.Protocol;
using VisoLoom.Providers;
using VisoLoom.Plugin;

namespace VisoLoom.NativeChecks;

public static class SpatialCheck
{
    public static void ExportLayers(string directory)
    {
        var doc = RhinoDoc.ActiveDoc ?? throw new InvalidOperationException("Open a model view first.");
        var session = CaptureCoordinator.ForDocument(doc.RuntimeSerialNumber);
        var capture = session.CaptureSurfaces(doc);
        var source = capture.Source;
        var size = source.Manifest.Frame;
        var hash = ContentDigest.Sha256(source.Png);
        var record = new ComparisonRecord(source.Manifest.SceneId, Guid.NewGuid(), source.Manifest.CapturedAt,
            size, size, size, hash, hash, true);
        var pair = ComparisonSnapshot.Create(record, source.Png, source.Png);
        foreach (int _ in capture.Scan()) RhinoApp.Wait();
        var maps = capture.Snapshot();
        using var rendered = pair.OpenResult();
        using var original = pair.OpenSource();
        var folder = RenderLayers.WriteFolder(directory, rendered, original, size, maps, default);
        if (Directory.GetFiles(Path.Combine(folder, "Masks")).Length != maps.Names.Length)
            throw new InvalidOperationException("Incomplete PNG folder.");

        string psd = Path.Combine(directory, "Render.psd");
        string ora = Path.Combine(directory, "Render.ora");
        LayerFiles.RenderDocument(psd, pair, maps, includeMaps: true, saveDepth: false, default);
        LayerFiles.RenderDocument(ora, pair, maps, includeMaps: false, saveDepth: true, default);
        if (!File.Exists(psd) || !File.Exists(ora) || Directory.GetFiles(directory).Length != 3)
            throw new InvalidOperationException("Expected one Photoshop file, one OpenRaster file and one depth PNG.");
        var depth = File.ReadAllBytes(Path.Combine(directory, "Render-depth.png"));
        if (depth.Length < 26 || depth[24] != 16 || depth[25] != 0)
            throw new InvalidOperationException("Expected a 16-bit grayscale depth PNG.");
    }

    public static void Inspect()
    {
        var doc = RhinoDoc.ActiveDoc ?? throw new InvalidOperationException("Open a model view first.");
        using var dialog = new SurfaceWindow(new SurfaceCapture(doc, SceneBuilder.FindView(doc, null)));
        dialog.ShowModal(Rhino.UI.RhinoEtoApp.MainWindow);
    }

    public static void Run(string directory)
    {
        var doc = RhinoDoc.ActiveDoc ?? throw new InvalidOperationException("Open a model view first.");
        var capture = new SurfaceCapture(doc, SceneBuilder.FindView(doc, null));
        bool cancel = false;
        void Stop(object? sender, EventArgs e) => cancel = true;
        RhinoApp.EscapeKeyPressed += Stop;
        try
        {
            foreach (int progress in capture.Scan())
            {
                RhinoApp.Wait();
                if (cancel) throw new OperationCanceledException("Capture cancelled.");
            }
        }
        finally { RhinoApp.EscapeKeyPressed -= Stop; }
        using (var output = new BinaryWriter(File.Create(Path.Combine(directory, "surfaces.bin"))))
        {
            for (int i = 0; i < capture.Ids.Length; i++)
            {
                output.Write(capture.Ids[i]);
                output.Write(capture.Depths[i]);
            }
        }
        foreach (var mode in Enum.GetValues<DepthMode>())
        {
            var depth = SurfaceMaps.Depth(capture.Size, capture.Ids, capture.Depths, mode);
            File.WriteAllBytes(Path.Combine(directory, $"native-{mode}.png"), depth.Export);
        }
        var ids = SurfaceMaps.Materials(capture.Size, capture.Ids);
        File.WriteAllBytes(Path.Combine(directory, "native-materials.png"), ids.Export);
        File.WriteAllBytes(Path.Combine(directory, "reference.png"), capture.Source.Png);
        File.WriteAllText(Path.Combine(directory, "capture.json"), JsonSerializer.Serialize(new
        {
            width = capture.Size.Width, height = capture.Size.Height, unit = capture.Units, materials = capture.Finishes
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
    }
}
