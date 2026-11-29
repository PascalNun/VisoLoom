using Eto.Drawing;
using Eto.Forms;

namespace VisoLoom.Plugin;

internal static class RenderControlStyle
{
    internal const int FieldHeight = 24;

    internal static void AlignPicker(Button button)
    {
        // Eto does not expose button alignment. Keep the host button and its
        // focus/click behavior, using the platform alignment where available.
        var native = button.ControlObject;
        if (native is null) return;
        if (OperatingSystem.IsMacOS())
        {
            SetEnum(native, "Alignment", "Left");
            native.GetType().GetProperty("Bordered")?.SetValue(native, false);
        }
        else
        {
            SetEnum(native, "HorizontalContentAlignment", "Left");
            SetEnum(native, "TextAlign", "MiddleLeft");
        }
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
