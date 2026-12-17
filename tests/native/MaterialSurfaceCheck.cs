using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Text.Json;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using VisoLoom.Core;
using VisoLoom.Plugin;
using VisoLoom.Protocol;

namespace VisoLoom.NativeChecks;

public static partial class MaterialSurfaceCheck
{
    public static void Run(string directory)
    {
        var doc = RhinoDoc.ActiveDoc;
        if (doc is null || doc.Path != Path.Combine(directory, "fixture.3dm") || doc.Modified ||
            doc.Objects.Count != 0 || doc.ModelUnitSystem != UnitSystem.Millimeters)
            throw new InvalidOperationException("Open a fresh material fixture in its own Rhino session.");

        int concrete = Finish("Pale concrete", Color.FromArgb(179, 179, 179));
        int glazing = Finish("Glazing", Color.LightBlue, 0.75);
        int blue = Finish("Blue paint", Color.RoyalBlue);
        int accent = Finish("Dark steel", Color.FromArgb(45, 54, 60));
        int cut = Finish("Section block", Color.DarkOrange);

        Add(concrete, 0, 1000, 0, 4200, 1200, 2400);
        Add(glazing, 150, 500, 300, 1150, 525, 2050);
        Add(blue, 1250, -150, 400, 2050, 0, 1900);
        Add(cut, 2250, 100, 400, 2750, 700, 1900);

        using var member = Box(0, 0, 0, 390, 160, 1400);
        using var inherit = new ObjectAttributes { MaterialSource = ObjectMaterialSource.MaterialFromParent };
        int leaf = doc.InstanceDefinitions.Add("Post", "", Point3d.Origin, [member], [inherit]);
        using var nested = new InstanceReferenceGeometry(doc.InstanceDefinitions[leaf].Id, Transform.Translation(120, 0, 0));
        int group = doc.InstanceDefinitions.Add("Frame", "", Point3d.Origin, [nested], [inherit]);
        using var finish = Attributes(accent);
        var placement = Transform.Translation(3060, 450, 450);
        if (doc.Objects.AddInstanceObject(group, placement, finish) == Guid.Empty)
            throw new InvalidOperationException("Could not place the nested block.");

        var view = SceneBuilder.ModelViews(doc).First(v => !v.MainViewport.IsParallelProjection);
        doc.Views.ActiveView = view;
        var viewport = view.MainViewport;
        viewport.SetCameraLocations(new(2100, 650, 1200), new(2100, -11000, 1210));
        viewport.ZoomBoundingBox(new(new Point3d(-250, -150, -250), new(4450, 1200, 2650)));
        viewport.DisplayMode = DisplayModeDescription.GetDisplayMode(DisplayModeDescription.RenderedId);
        var plane = new Plane(new Point3d(0, 300, 0), Vector3d.YAxis);
        Guid clipId = doc.Objects.AddClippingPlane(plane, 1, 1, viewport.Id);
        if (clipId == Guid.Empty || !doc.Objects.Hide(clipId, true))
            throw new InvalidOperationException("Could not make the viewport clipping plane.");

        var plain = Capture();
        var model = ManagedModels.KleinFourBNative;
        var plan = new RenderModelProfile("managed", model.Create("fixture")).Plan(plain.Manifest.Frame, new PixelSize(512, 384));
        var processor = new RhinoImageProcessor();
        byte[] plainReference = processor.PrepareReference(plain.Png, plan);
        File.WriteAllBytes(Path.Combine(directory, "plain.png"), plainReference);

        string texturePath = Path.Combine(directory, "concrete.png");
        WriteConcretePattern(texturePath);
        using var texturedMaterial = new Material(doc.Materials[concrete]);
        if (!texturedMaterial.SetBitmapTexture(texturePath) || !doc.Materials.Modify(texturedMaterial, concrete, true))
            throw new InvalidOperationException("Could not assign the concrete bitmap.");
        var textured = Capture();
        byte[] reference = processor.PrepareReference(textured.Png, plan);
        File.WriteAllBytes(Path.Combine(directory, "reference.png"), reference);
        if (reference.AsSpan().SequenceEqual(plainReference))
            throw new InvalidOperationException("The rendered capture did not change after assigning the texture.");

        using var probe = new MaterialRayProbe(doc, viewport, textured.Manifest);
        var checks = new[]
        {
            Check("Concrete behind glazing", new(650, 500, 1100), new("Glazing", "Pale concrete", false)),
            Check("Concrete revealed by clipping", new(1650, 0, 1100), new(null, "Pale concrete", false)),
            Check("Section face", new(2500, 300, 1100), new(null, null, true)),
            Check("Nested block inherits steel", new(3380, 450, 1100), new(null, "Dark steel", false)),
            Check("Concrete in the open", new(3950, 1000, 1100), new(null, "Pale concrete", false))
        };

        using var map = new Bitmap(128, 96);
        for (int row = 0; row < map.Height; row++)
        for (int column = 0; column < map.Width; column++)
        {
            var colour = Color.White;
            if (plan.TryMapToFullCapture((column + 0.5) * plan.Native.Width / map.Width,
                (row + 0.5) * plan.Native.Height / map.Height, out double x, out double y))
            {
                var hit = probe.Trace(viewport, x, y);
                colour = hit.Section ? Color.Orange : hit.Glazing != null ? Color.LightBlue :
                    hit.Opaque == "Dark steel" ? Color.DarkSlateGray : hit.Opaque != null ? Color.LightGray : Color.White;
            }
            map.SetPixel(column, row, colour);
        }
        map.Save(Path.Combine(directory, "visibility.png"), ImageFormat.Png);
        var preset = PromptPresets.All.Single(p => p.Id == "material-study");
        var panelCheck = CheckPanel(doc, viewport, model, preset, directory);
        var report = new
        {
            model.Id, checks, panelCheck, plan, clips = textured.Manifest.Clipping.Count,
            referenceSha256 = ContentDigest.Sha256(reference), plainSha256 = ContentDigest.Sha256(plainReference),
            preserve = model.Compose(preset, "Keep the visible finishes and surface patterns as shown, including their scale and direction.", plan.Final).EffectivePrompt
        };
        File.WriteAllBytes(Path.Combine(directory, "study.json"), JsonSerializer.SerializeToUtf8Bytes(report, WireJson.Options));

        CapturedScene Capture()
        {
            view.Redraw();
            RhinoApp.Wait();
            return SceneBuilder.Capture(doc, viewport.Id, SceneBuilder.ViewportSize(view), "materials");
        }

        object Check(string label, Point3d point, MaterialRayProbe.Sample expected)
        {
            var screen = viewport.WorldToClient(point);
            var sample = probe.Trace(viewport, screen.X, screen.Y);
            if (sample != expected)
                throw new InvalidOperationException($"{label}: got {sample}, expected {expected}.");
            return new { label, sample };
        }

        int Finish(string name, Color colour, double transparency = 0)
        {
            using var material = new Material { Name = name, DiffuseColor = colour, Transparency = transparency };
            return doc.Materials.Add(material);
        }

        void Add(int material, int x, int y, int z, int endX, int endY, int endZ)
        {
            using var geometry = Box(x, y, z, endX, endY, endZ);
            using var attributes = Attributes(material);
            if (doc.Objects.AddBrep(geometry, attributes) == Guid.Empty)
                throw new InvalidOperationException("Could not add a fixture part.");
        }
    }

    private static object CheckPanel(RhinoDoc doc, RhinoViewport viewport, ManagedModelDefinition model, RepresentationPreset preset, string directory)
    {
        var session = CaptureCoordinator.ForDocument(doc.RuntimeSerialNumber);
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var ready = model.Create("material-fixture");
        typeof(CaptureCoordinator).GetProperty(nameof(CaptureCoordinator.ManagedModels))!.SetValue(session, new[] { ready });
        session.SelectedManagedModelId = model.Id;
        session.SelectedPreset = preset;
        session.UserPrompt = "Keep the glazing as shown.";

        using var panel = new VisoLoomPanel(doc, session, connectAutomatically: false);
        var option = (Eto.Forms.CheckBox)typeof(VisoLoomPanel).GetField("rhinoMaterials", fields)!.GetValue(panel)!;
        session.Preview(doc);
        var without = session.Intent;
        byte[] source = session.PreviewPng ?? throw new InvalidOperationException(session.Status);
        if (!option.Visible || option.Checked != false || session.MaterialGuidanceStatus is not null)
            throw new InvalidOperationException("Expected an opt-in material control for the local fixture.");

        option.Checked = true;
        if (session.PreviewIsCurrent(doc))
            throw new InvalidOperationException("Changing material guidance must require a new preview.");
        session.Preview(doc);
        var with = session.Intent;
        if (!session.PreviewIsCurrent(doc) || with is null || without is null || with.UserPrompt != without.UserPrompt ||
            with.EffectivePrompt == without.EffectivePrompt || !with.EffectivePrompt.Contains("Keep concrete on", StringComparison.Ordinal) ||
            !with.EffectivePrompt.Contains("Keep steel on", StringComparison.Ordinal) ||
            !with.EffectivePrompt.EndsWith(with.UserPrompt, StringComparison.Ordinal) ||
            with.DisclosedContextFields.Count != 0 || !source.AsSpan().SequenceEqual(session.PreviewPng))
            throw new InvalidOperationException($"Current={session.PreviewIsCurrent(doc)}. " +
                $"Same image={source.AsSpan().SequenceEqual(session.PreviewPng)}. {session.MaterialGuidanceStatus} {with?.EffectivePrompt}");

        File.WriteAllBytes(Path.Combine(directory, "panel-reference.png"), source);
        viewport.DisplayMode = DisplayModeDescription.GetDisplayMode(DisplayModeDescription.ShadedId);
        session.Preview(doc);
        if (!session.PreviewIsCurrent(doc) || session.MaterialGuidanceStatus?.Contains("Rendered", StringComparison.Ordinal) != true ||
            session.Intent?.EffectivePrompt != without.EffectivePrompt)
            throw new InvalidOperationException("An unsupported display mode should keep the standard prompt and explain the fallback.");
        viewport.DisplayMode = DisplayModeDescription.GetDisplayMode(DisplayModeDescription.RenderedId);

        session.SelectedModelKey = "openai";
        if (option.Visible || session.OffersRhinoMaterials)
            throw new InvalidOperationException("The local material option must disappear for a cloud model.");
        return new
        {
            sourceUnchanged = true, with.EffectivePrompt, baseline = without.EffectivePrompt,
            referenceSha256 = ContentDigest.Sha256(source), session.UseRhinoMaterials
        };
    }

    private static Brep Box(int x, int y, int z, int endX, int endY, int endZ) =>
        new BoundingBox(new Point3d(x, y, z), new Point3d(endX, endY, endZ)).ToBrep();

    private static ObjectAttributes Attributes(int material) =>
        new() { MaterialIndex = material, MaterialSource = ObjectMaterialSource.MaterialFromObject };
}
