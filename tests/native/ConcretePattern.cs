using System.Drawing;
using System.Drawing.Imaging;

namespace VisoLoom.NativeChecks;

public static partial class MaterialSurfaceCheck
{
    private static void WriteConcretePattern(string path)
    {
        const int Size = 256, Half = 128, Cells = 16;
        var rng = new Random(0xC0FFEE);

        // Mottle field: one random value per coarse cell, bilinear-blended so the
        // surface varies smoothly instead of in visible blocks.
        var mottle = new float[Cells + 1, Cells + 1];
        for (int i = 0; i <= Cells; i++)
            for (int j = 0; j <= Cells; j++)
                mottle[i, j] = (float)rng.NextDouble();

        // Each formwork panel carries a slightly different base tone.
        var panelTone = new[,] { { 0f, 5f }, { -6f, -3f } };

        using (var bmp = new Bitmap(Size, Size))
        {
            for (int y = 0; y < Size; y++)
            {
                float fy = y * Cells / (float)Size;
                int iy = (int)fy;
                float ty = fy - iy, wy = ty * ty * (3 - 2 * ty);
                for (int x = 0; x < Size; x++)
                {
                    float fx = x * Cells / (float)Size;
                    int ix = (int)fx;
                    float tx = fx - ix, wx = tx * tx * (3 - 2 * tx);
                    float n = mottle[ix, iy] * (1 - wx) * (1 - wy)
                            + mottle[ix + 1, iy] * wx * (1 - wy)
                            + mottle[ix, iy + 1] * (1 - wx) * wy
                            + mottle[ix + 1, iy + 1] * wx * wy;
                    int v = (int)(205f + panelTone[x / Half, y / Half]
                                + (n - 0.5f) * 22f
                                + ((float)rng.NextDouble() - 0.5f) * 7f);
                    bmp.SetPixel(x, y, Color.FromArgb(v, v, v));
                }
            }

            // Thin joints on the midlines separate the 2x2 panels.
            var joint = Color.FromArgb(138, 138, 138);
            for (int i = 0; i < Size; i++)
            {
                bmp.SetPixel(Half - 1, i, joint);
                bmp.SetPixel(Half, i, joint);
                bmp.SetPixel(i, Half - 1, joint);
                bmp.SetPixel(i, Half, joint);
            }

            // Four tie holes per panel: darker rim ring around a dark core.
            var rim = Color.FromArgb(168, 168, 168);
            var core = Color.FromArgb(96, 96, 96);
            for (int p = 0; p < 4; p++)
            {
                int ox = (p % 2) * Half, oy = (p / 2) * Half;
                for (int hx = 0; hx < 2; hx++)
                    for (int hy = 0; hy < 2; hy++)
                    {
                        int cx = ox + 32 + hx * 64, cy = oy + 32 + hy * 64;
                        for (int dy = -8; dy <= 8; dy++)
                            for (int dx = -8; dx <= 8; dx++)
                            {
                                int r2 = dx * dx + dy * dy;
                                if (r2 <= 64)
                                    bmp.SetPixel(cx + dx, cy + dy, r2 > 36 ? rim : core);
                            }
                    }
            }

            bmp.Save(path, ImageFormat.Png);
        }
    }
}
