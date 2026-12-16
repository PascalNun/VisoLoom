using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.NativeChecks;

// A diagnostic for the five opaque, unclipped pavilion Breps only. Keep the
// object index per cell so the two pale slabs never become one large region.
internal static class PavilionVisibility
{
    public static (string All, string Largest) Check(RhinoDoc doc, RhinoViewport viewport, SceneManifest scene, ResolutionPlan plan, string directory)
    {
        const int width = 128, height = 96;
        using var mesh = new Mesh();
        var owners = new List<byte>();
        var finishes = new List<MaterialMetadata>();
        foreach (var binding in scene.Bindings)
        {
            var obj = doc.Objects.FindId(binding.ObjectId);
            var material = scene.Materials.Single(m => m.Id == binding.MaterialId);
            var parts = obj.GetMeshes(MeshType.Render);
            if (material.Opacity != 1 || parts is not { Length: > 0 })
                throw new InvalidOperationException("Expected opaque pavilion parts with render meshes.");
            finishes.Add(material);
            foreach (var part in parts)
            {
                mesh.Append(part);
                owners.AddRange(Enumerable.Repeat(checked((byte)finishes.Count), part.Faces.Count));
            }
        }

        // Match the exact prepared frame. Cell zero denotes empty space.
        var samples = new byte[height, width];
        var colours = finishes.Select(m => ColorTranslator.FromHtml(m.BaseColorSrgb!)).ToArray();
        using var map = new Bitmap(width, height);
        var direction = viewport.CameraDirection;
        for (int row = 0; row < height; row++)
        for (int column = 0; column < width; column++)
        {
            map.SetPixel(column, row, Color.White);
            if (!plan.TryMapToFullCapture((column + 0.5) * plan.Native.Width / width,
                (row + 0.5) * plan.Native.Height / height, out double x, out double y))
                continue;
            if (!viewport.GetFrustumLine(x, y, out var line))
                throw new InvalidOperationException("Could not project the capture through the Rhino camera.");
            // The Mac viewport can return the far end first. A reversed ray
            // would assign a wall finish to a post in front of it.
            if (line.Direction * direction < 0)
                line.Flip();
            var ray = new Ray3d(line.From, line.UnitTangent);
            double distance = Intersection.MeshRay(mesh, ray, out int[] faces);
            if (distance < 0 || distance > line.Length)
                continue;
            byte owner = owners[faces[0]];
            if (faces.Any(face => owners[face] != owner))
                continue;
            samples[row, column] = owner;
            map.SetPixel(column, row, colours[owner - 1]);
        }
        map.Save(Path.Combine(directory, "visibility.png"), ImageFormat.Png);
        var regions = finishes.Select((material, index) =>
        {
            var bounds = Measure(samples, (byte)(index + 1));
            return new { material.Name, bounds.Count, bounds.X, bounds.Y, bounds.Width, bounds.Height };
        }).OrderByDescending(r => r.Count).ToArray();
        File.WriteAllBytes(Path.Combine(directory, "regions.json"), JsonSerializer.SerializeToUtf8Bytes(regions, WireJson.Options));
        if (regions.Any(r => r.Count == 0))
            throw new InvalidOperationException("A pavilion part is missing from the visibility map.");

        Expect(new(1150, 1500, 1350), null);
        Expect(new(2700, 2700, 1350), "Warm timber");
        Expect(new(4200, 240, 1350), "Dark steel");
        Expect(new(600, 240, 1350), "Dark steel");
        Expect(new(2500, 1000, 0), "Pale concrete");

        // These phrases reproduce the local comparison on authored names.
        // Screen position alone cannot identify a wall or a structural role.
        string[] horizontal = ["left", "centre", "right"];
        string[] vertical = ["top", "middle", "bottom"];
        var cues = regions.Select(r =>
        {
            string x = horizontal[(int)((r.X + r.Width / 2) * 3)];
            string y = vertical[(int)((r.Y + r.Height / 2) * 3)];
            string shape = r.Width > 2 * r.Height ? $"wide horizontal surface at the {y}"
                : r.Height > 2 * r.Width ? $"narrow vertical surface at the {x}"
                : $"large surface at the {y} {x}";
            return $"Keep {r.Name.ToLowerInvariant()} on the {shape}.";
        });
        var largest = regions[0];
        string[] bands = ["left", "centre-left", "central", "centre-right", "right"];
        string location = bands[(int)((largest.X + largest.Width / 2) * bands.Length)];
        return (string.Join(" ", cues), $"Keep {largest.Name.ToLowerInvariant()} on the {location} surface only.");

        void Expect(Point3d landmark, string? expected)
        {
            var point = viewport.WorldToClient(landmark);
            var frame = ResolutionPlanner.KeepsLinkedAspect(plan.Capture, plan.Final)
                ? new SamplingRectangle(0, 0, plan.Capture.Width, plan.Capture.Height)
                : SafeFrame.LargestCentered(plan.Capture, plan.Final);
            var native = plan.ToNative(point.X - frame.X, point.Y - frame.Y);
            int column = (int)Math.Floor(native.X * width / plan.Native.Width);
            int row = (int)Math.Floor(native.Y * height / plan.Native.Height);
            byte id = samples[row, column];
            string? actual = id == 0 ? null : finishes[id - 1].Name;
            if (actual != expected)
                throw new InvalidOperationException($"Cell ({column}, {row}) expected {expected ?? "background"}, found {actual ?? "background"}.");
        }
    }

    // Normalized over the full grid: cell (x, y) spans [x/width, (x+1)/width) by [y/height, (y+1)/height).
    private static (int Count, double X, double Y, double Width, double Height) Measure(byte[,] samples, byte id)
    {
        int height = samples.GetLength(0);
        int width = samples.GetLength(1);

        int count = 0;
        int minX = width, minY = height, maxX = -1, maxY = -1;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (samples[y, x] != id)
                    continue;

                count++;
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
            }
        }

        if (count == 0)
            return default;

        return (count,
            minX / (double)width,
            minY / (double)height,
            (maxX - minX + 1) / (double)width,
            (maxY - minY + 1) / (double)height);
    }
}
