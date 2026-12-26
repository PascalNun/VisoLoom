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
        var capture = session.CaptureSurfaces(doc).Source;
        var size = capture.Manifest.Frame;
        var hash = ContentDigest.Sha256(capture.Png);
        var record = new ComparisonRecord(capture.Manifest.SceneId, Guid.NewGuid(), capture.Manifest.CapturedAt,
            size, size, size, hash, hash, true);
        var pair = ComparisonSnapshot.Create(record, capture.Png, capture.Png);
        var maps = session.CaptureLayers(doc, size, capture.Png, null);
        using var dialog = new LayerExportDialog(maps, pair, directory);
        dialog.ShowModal(Rhino.UI.RhinoEtoApp.MainWindow);
        if (dialog.Folder is null || Directory.GetFiles(Path.Combine(dialog.Folder, "Masks")).Length != maps.Finishes.Count)
            throw new InvalidOperationException("Incomplete layer export.");
        if (!dialog.PngOnly && (!File.Exists(Path.Combine(dialog.Folder, "Layers.psd")) ||
            !File.Exists(Path.Combine(dialog.Folder, "Layers.ora"))))
            throw new InvalidOperationException("Missing layered documents.");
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
