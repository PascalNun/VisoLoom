using System.Diagnostics;
using System.Text.Json;
using Rhino;
using VisoLoom.Plugin;

namespace VisoLoom.NativeChecks;

public static class SpatialCheck
{
    public static void Run(string directory)
    {
        var doc = RhinoDoc.ActiveDoc ?? throw new InvalidOperationException("Open a model view first.");
        var view = SceneBuilder.FindView(doc, null);
        var viewport = view.ActiveViewport;
        if (!RhinoMaterialGuidance.ShowsAssignedMaterials(viewport.DisplayMode))
            throw new InvalidOperationException("Choose a Rendered viewport showing assigned materials.");
        var size = SceneBuilder.ViewportSize(view);
        if (size.Pixels > 4_194_304)
            throw new InvalidOperationException("Reduce the viewport to four megapixels or less.");
        var signature = SceneBuilder.ViewSignature(view);
        var revision = SceneBuilder.Revision;
        var capture = SceneBuilder.Capture(doc, viewport.Id, size, "spatial");
        using var probe = new MaterialRayProbe(doc, viewport, capture.Manifest);
        var eye = viewport.CameraLocation;
        var axis = viewport.CameraDirection;
        if (!axis.Unitize()) throw new InvalidOperationException("Invalid camera direction.");
        var ids = new Dictionary<(int Material, bool Section), ushort>();
        var materials = new List<object>();
        var timer = Stopwatch.StartNew();
        using var output = new BinaryWriter(File.Create(Path.Combine(directory, "surfaces.bin")));
        bool cancel = false;
        void Stop(object? sender, EventArgs e) => cancel = true;
        RhinoApp.EscapeKeyPressed += Stop;
        try
        {
            for (int y = 0; y < size.Height; y++)
            {
                if (y % 32 == 0)
                {
                    RhinoApp.Wait();
                    if (doc != RhinoDoc.ActiveDoc || revision != SceneBuilder.Revision || signature != SceneBuilder.ViewSignature(view))
                        throw new InvalidOperationException("The view changed during capture.");
                }
                if (timer.Elapsed.TotalSeconds > 45 || cancel)
                    throw new InvalidOperationException("Capture interrupted. Try a smaller viewport or fewer visible parts.");
                for (int x = 0; x < size.Width; x++)
                {
                    probe.Trace(viewport, x + .5, y + .5, out _, out var hit);
                    ushort id = 0;
                    double depth = 0;
                    if (hit is { } surface)
                    {
                        var key = (surface.Section ? -1 : surface.MaterialIndex, surface.Section);
                        if (!ids.TryGetValue(key, out id))
                        {
                            id = checked((ushort)(ids.Count + 1));
                            ids.Add(key, id);
                            string name = surface.Section ? "Section cut" : string.IsNullOrWhiteSpace(surface.Name)
                                ? $"Material {id}" : surface.Name;
                            materials.Add(new { id, name, materialIndex = key.Item1, glass = surface.Glass, section = surface.Section });
                        }
                        depth = (surface.Point - eye) * axis;
                    }
                    output.Write(id);
                    output.Write(depth);
                }
            }
        }
        finally
        {
            RhinoApp.EscapeKeyPressed -= Stop;
        }
        if (revision != SceneBuilder.Revision || signature != SceneBuilder.ViewSignature(view))
            throw new InvalidOperationException("The view changed during capture.");
        if (ids.Count == 0) throw new InvalidOperationException("No visible material surfaces.");
        File.WriteAllBytes(Path.Combine(directory, "reference.png"), capture.Png);
        File.WriteAllText(Path.Combine(directory, "capture.json"), JsonSerializer.Serialize(new
        {
            width = size.Width, height = size.Height, unit = doc.ModelUnitSystem.ToString(), materials
        }));
    }
}
