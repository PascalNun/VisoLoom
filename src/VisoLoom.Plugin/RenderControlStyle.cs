using Eto.Drawing;
using Eto.Forms;

namespace VisoLoom.Plugin;

internal static class RenderControlStyle
{
    internal const int FieldHeight = 24;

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

    internal static Panel Rule() => new() { Height = 1, BackgroundColor = Divider(IsDark) };

    internal static void AlignPicker(Button button)
    {
        // Eto does not expose button alignment. Keep the host button and its
        // focus/click behavior, using the platform alignment where available.
        var native = button.ControlObject;
        if (native is null) return;
        if (OperatingSystem.IsMacOS())
        {
            SetEnum(native, "Alignment", "Left");
            SetEnum(native, "FocusRingType", "None");
            native.GetType().GetProperty("Bordered")?.SetValue(native, false);
        }
        else
        {
            SetEnum(native, "HorizontalContentAlignment", "Left");
            native.GetType().GetProperty("FocusVisualStyle")?.SetValue(native, null);
            SetEnum(native, "TextAlign", "MiddleLeft");
        }
    }

    internal static void UseFullWidthRows(GridView grid)
    {
        if (!OperatingSystem.IsMacOS() || grid.ControlObject is not { } native) return;
        // The default inset style on macOS introduces side gutters and splits
        // the apparent highlight away from the bounds of neighboring controls.
        var table = native.GetType().GetProperty("DocumentView")?.GetValue(native) ?? native;
        SetEnum(table, "Style", "Plain");
    }

    internal static void ApplyPrimary(Button button, Color? fill, Color text)
    {
        // macOS paints an opaque native bezel over Eto's background. Use the
        // borderless native button in the colored surface for the ready state.
        var native = button.ControlObject;
        if (OperatingSystem.IsMacOS() && native != null)
            native.GetType().GetProperty("Bordered")?.SetValue(native, fill is null);
        button.BackgroundColor = fill ?? SystemColors.ControlBackground;
        button.TextColor = fill is null ? text : Colors.White;
    }

    private static void SetEnum(object native, string name, string value)
    {
        var property = native.GetType().GetProperty(name);
        if (property?.CanWrite == true && property.PropertyType.IsEnum &&
            Enum.TryParse(property.PropertyType, value, false, out var result))
            property.SetValue(native, result);
    }
}
