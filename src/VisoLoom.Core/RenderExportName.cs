using System.Globalization;

namespace VisoLoom.Core;

public static class RenderExportName
{
    private const string InvalidCharacters = "<>:\"/\\|?*";

    public static string Suggest(string? viewName, DateTimeOffset exportedAt)
    {
        var view = new string((viewName ?? "").Select(c =>
            InvalidCharacters.Contains(c) || char.IsControl(c) ? '-' : c).ToArray()).Trim(' ', '.');
        if (view.Length > 64)
        {
            int length = char.IsHighSurrogate(view[63]) ? 63 : 64;
            view = view[..length].TrimEnd(' ', '.');
        }
        if (string.IsNullOrWhiteSpace(view.Trim('-', ' ', '.')))
            view = "Rhino view";

        // Windows also reserves names such as CON and COM1 before a dot.
        int dot = view.IndexOf('.');
        if (dot >= 0 && IsDeviceName(view[..dot].TrimEnd()))
            view = "View " + view;
        return view + " - " + exportedAt.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
    }

    public static string ForFormat(string path, string extension)
    {
        string suffix = Path.GetExtension(path).ToLowerInvariant();
        if (suffix == extension) return path;
        return suffix is ".png" or ".psd" or ".ora" ? Path.ChangeExtension(path, extension) : path + extension;
    }

    private static bool IsDeviceName(string name)
    {
        string upper = name.ToUpperInvariant();
        return upper is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)) &&
            "123456789¹²³".Contains(upper[3]);
    }
}
