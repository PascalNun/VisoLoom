using Eto.Drawing;
using Eto.Forms;

namespace VisoLoom.Plugin;

internal static class RenderControlStyle
{
    internal const int FieldHeight = 27;
    internal const int Gutter = 12;
    internal const int Gap = 5;

    internal static bool IsDark
    {
        get
        {
            var text = SystemColors.ControlText;
            return text.R + text.G + text.B > 1.5f;
        }
    }

    internal static Color Secondary(bool dark) => Color.FromRgb(dark ? 0xC2C2C2 : 0x505050);
    internal static Color Text(bool dark) => Color.FromRgb(dark ? 0xECECEC : 0x242424);
    internal static Color Field(bool dark) => Color.FromRgb(dark ? 0x383838 : 0xFCFCFC);
    internal static Color Divider(bool dark) => Color.FromRgb(dark ? 0x5C5C5C : 0xC6C6C6);
    internal static Color Focus(bool dark) => Color.FromRgb(dark ? 0x9FC2F7 : 0x275C9A);
    internal static Color Surface(bool dark) => Color.FromRgb(dark ? 0x2D3032 : 0xF1F4F4);
    internal static Color Header(bool dark) => Color.FromRgb(dark ? 0x34383A : 0xE9EEEE);
    internal static Color Selected(bool dark) => Color.FromRgb(dark ? 0x344962 : 0xDFEAF7);

    internal static Panel Rule() => new() { Height = 1, BackgroundColor = Divider(IsDark) };

    internal static void StyleButton(Button button, bool alignLeft)
    {
        // Keep native activation and accessibility. The surrounding surface
        // supplies the border and focus indicator for these dock controls.
        var native = button.ControlObject;
        if (native is null) return;
        var type = native.GetType();
        if (OperatingSystem.IsMacOS())
        {
            SetEnum(native, "Alignment", alignLeft ? "Left" : "Center");
            SetEnum(native, "FocusRingType", "None");
            type.GetProperty("Bordered")?.SetValue(native, false);
        }
        else
        {
            SetEnum(native, "HorizontalContentAlignment", alignLeft ? "Left" : "Center");
            SetEnum(native, "TextAlign", alignLeft ? "MiddleLeft" : "MiddleCenter");
            type.GetProperty("FocusVisualStyle")?.SetValue(native, null);
            if (type.GetProperty("BorderThickness") is { CanWrite: true } border)
                border.SetValue(native, Activator.CreateInstance(border.PropertyType));
        }
    }

    internal static void StyleDropDown(DropDown control)
    {
        control.Height = FieldHeight;
        if (!OperatingSystem.IsMacOS() || control.ControlObject is not { } native) return;
        // Keep the native menu and indicator behavior on macOS, with a
        // disclosure arrow instead of the stacked arrows of the default bezel.
        // The Eto subclass and AppKit base class can expose Cell with
        // different return types. Either getter refers to the same cell.
        var cellProperty = native.GetType().GetProperties().FirstOrDefault(property => property.Name == "Cell" && property.CanRead);
        if (cellProperty?.GetValue(native) is { } cell)
            SetEnum(cell, "ArrowPosition", "ArrowAtCenter");
    }

    internal static void RoundSurface(Panel panel, double radius = 4)
    {
        if (panel.ControlObject is not { } native) return;
        var type = native.GetType();
        if (OperatingSystem.IsMacOS())
        {
            type.GetProperty("WantsLayer")?.SetValue(native, true);
            if (type.GetProperty("Layer")?.GetValue(native) is not { } layer) return;
            var layerType = layer.GetType();
            if (layerType.GetProperty("CornerRadius") is { CanWrite: true } corner)
                corner.SetValue(layer, corner.PropertyType == typeof(double) ? radius : Activator.CreateInstance(corner.PropertyType, radius));
            layerType.GetProperty("MasksToBounds")?.SetValue(layer, true);
        }
        else if (type.GetProperty("CornerRadius") is { CanWrite: true } corner)
            corner.SetValue(native, Activator.CreateInstance(corner.PropertyType, radius));
    }

    internal static void UseFullWidthRows(GridView grid)
    {
        if (!OperatingSystem.IsMacOS() || grid.ControlObject is not { } native) return;
        // The default inset style on macOS introduces side gutters and splits
        // the apparent highlight away from the bounds of neighboring controls.
        var table = native.GetType().GetProperty("DocumentView")?.GetValue(native) ?? native;
        SetEnum(table, "Style", "Plain");
    }

    private static void SetEnum(object native, string name, string value)
    {
        var property = native.GetType().GetProperty(name);
        if (property?.CanWrite == true && property.PropertyType.IsEnum &&
            Enum.TryParse(property.PropertyType, value, false, out var result))
            property.SetValue(native, result);
    }
}
