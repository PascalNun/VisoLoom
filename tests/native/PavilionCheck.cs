using System.Drawing;
using System.Text.Json;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using VisoLoom.Core;
using VisoLoom.Plugin;
using VisoLoom.Protocol;

namespace VisoLoom.NativeChecks;

// The dimensions and inspection points are defined in examples/pavilion.md.
// Only the disposable copy of the millimetre template may be changed.
public static class PavilionCheck
{
    public static void Run(string directory)
    {
        var doc = RhinoDoc.ActiveDoc;
        if (doc is null || doc.Path != Path.Combine(directory, "fixture.3dm") || doc.Modified ||
            doc.Objects.Count != 0 || doc.ModelUnitSystem != UnitSystem.Millimeters)
            throw new InvalidOperationException("Open a fresh pavilion fixture in its own Rhino session.");

        int slab = Finish("Pale concrete", Color.FromArgb(210, 206, 194));
        int wall = Finish("Warm timber", Color.FromArgb(185, 122, 70));
        int post = Finish("Dark steel", Color.FromArgb(48, 54, 60));
        Part(slab, 0, 0, -150, 6000, 3000, 0);
        Part(wall, 1800, 2700, 0, 6000, 2880, 2700);
        Part(post, 540, 240, 0, 660, 360, 2700);
        Part(post, 4140, 240, 0, 4260, 360, 2700);
        Part(slab, 0, 0, 2700, 6000, 3000, 2880);

        var view = SceneBuilder.ModelViews(doc).First(v => !v.MainViewport.IsParallelProjection);
        doc.Views.ActiveView = view;
        var viewport = view.MainViewport;
        viewport.SetCameraLocations(new(3000, 1500, 1350), new(6800, -12000, 3800));
        viewport.ZoomBoundingBox(new(new Point3d(-250, -250, -400), new(6250, 3250, 3130)));
        viewport.DisplayMode = DisplayModeDescription.GetDisplayMode(DisplayModeDescription.RenderedId);
        view.Redraw();
        RhinoApp.Wait();

        if (!doc.SaveAs(Path.Combine(directory, "Pavilion.3dm")))
            throw new InvalidOperationException("Could not save the pavilion fixture.");

        var capture = SceneBuilder.Capture(doc, viewport.Id, SceneBuilder.ViewportSize(view), "pavilion");
        var scene = capture.Manifest;
        var swatches = scene.Materials.Select(m => m.BaseColorSrgb).Distinct().Order().ToArray();
        if (scene.Objects.Count != 5 || scene.Bindings.Count != 5 ||
            !swatches.SequenceEqual(["#30363C", "#B97A46", "#D2CEC2"]))
            throw new InvalidOperationException("Expected five pavilion parts and three distinct finishes.");

        var model = ManagedModels.KleinFourBNative;
        var profile = new RenderModelProfile("managed", model.Create("fixture"));
        var plan = profile.Plan(scene.Frame, new PixelSize(512, 384));
        var prepared = new RhinoImageProcessor().PrepareReference(capture.Png, plan);
        File.WriteAllBytes(Path.Combine(directory, "capture.png"), capture.Png);
        File.WriteAllBytes(Path.Combine(directory, "reference.png"), prepared);
        var cues = PavilionVisibility.Check(doc, viewport, scene, plan, directory);
        var preset = PromptPresets.All.Single(p => p.Id == "material-study");
        const string wallCue = "Keep the warm timber on the back wall only.";
        string paletteCue = "Approximate material colours in the view: " + string.Join(", ", swatches) + ".";
        string Instructions(string cue, bool forServer = false) =>
            model.Compose(preset, cue, plan.Final, forServer: forServer).EffectivePrompt;
        var cloud = ScenePromptComposer.Compose(scene, preset, "", plan, includeNames: false);
        using var context = JsonDocument.Parse(cloud.EffectivePrompt[(cloud.EffectivePrompt.LastIndexOf('\n') + 1)..]);
        if (context.RootElement.GetProperty("materials").GetArrayLength() != 3)
            throw new InvalidOperationException("Expected a single context row per distinct finish.");
        var report = new
        {
            model.Id, preset = preset.Id, preset.Revision, plan, capture.DisplayStyle, materialRecords = scene.Materials.Count,
            referenceSha256 = ContentDigest.Sha256(prepared),
            baseline = Instructions("", forServer: true),
            palette = Instructions(paletteCue, forServer: true),
            located = Instructions(wallCue, forServer: true),
            neutral = Instructions(""), neutralLocated = Instructions(wallCue),
            automatic = Instructions(cues.All), single = Instructions(cues.Largest),
            cloudContext = cloud.EffectivePrompt
        };
        File.WriteAllBytes(Path.Combine(directory, "study.json"), JsonSerializer.SerializeToUtf8Bytes(report, WireJson.Options));

        int Finish(string name, Color color) => doc.Materials.Add(new Material { Name = name, DiffuseColor = color });

        void Part(int material, int x, int y, int z, int endX, int endY, int endZ)
        {
            using var geometry = new BoundingBox(new Point3d(x, y, z), new(endX, endY, endZ)).ToBrep();
            using var attributes = new ObjectAttributes
            {
                MaterialIndex = material, MaterialSource = ObjectMaterialSource.MaterialFromObject
            };
            doc.Objects.AddBrep(geometry, attributes);
        }
    }
}
