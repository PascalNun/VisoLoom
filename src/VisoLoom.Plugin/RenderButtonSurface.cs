using Eto.Drawing;
using Eto.Forms;

namespace VisoLoom.Plugin;

/// <summary>Shared chrome for VisoLoom's native actions.</summary>
internal sealed class RenderButtonSurface : Panel
{
    private readonly Button button;
    private readonly bool quiet;
    private readonly bool primary;
    private bool hovered;
    private (bool Dark, bool Enabled, bool Selected, bool Focused, bool Hovered)? applied;

    public RenderButtonSurface(Button button, bool alignLeft = false, bool quiet = false, int inset = 6,
        int height = RenderControlStyle.FieldHeight, bool primary = false)
    {
        this.button = button;
        this.quiet = quiet;
        this.primary = primary;
        Padding = 1;
        button.Height = height - 2;
        Content = new Panel { Padding = new Padding(inset, 0), Content = button };
        RenderControlStyle.StyleButton(button, alignLeft);
        Load += (_, _) => RenderControlStyle.RoundSurface(this);
        button.Load += (_, _) =>
        {
            RenderControlStyle.StyleButton(button, alignLeft);
            applied = null;
            Refresh();
        };
        button.MouseEnter += (_, _) => { hovered = true; Refresh(); };
        button.MouseLeave += (_, _) => { hovered = false; Refresh(); };
        button.GotFocus += (_, _) => Refresh();
        button.LostFocus += (_, _) => Refresh();
        if (button is ToggleButton toggle) toggle.CheckedChanged += (_, _) => Refresh();
        Refresh();
    }

    public void Refresh()
    {
        if (Visible != button.Visible) Visible = button.Visible;
        bool dark = RenderControlStyle.IsDark;
        bool enabled = button.Enabled;
        bool selected = button is ToggleButton { Checked: true };
        bool focused = button.HasFocus;
        var state = (dark, enabled, selected, focused, hovered);
        if (applied == state) return;
        applied = state;
        var rest = quiet ? RenderControlStyle.Surface(dark) : RenderControlStyle.Field(dark);
        bool accentFilled = enabled && primary;
        var fill = accentFilled ? Color.FromRgb(hovered ? 0x3775BC : 0x2B65A6) :
            enabled && selected ? RenderControlStyle.Selected(dark) :
            enabled && hovered ? Color.Blend(rest, RenderControlStyle.Focus(dark), 0.10f) : rest;
        BackgroundColor = enabled && focused ? RenderControlStyle.Focus(dark) :
            enabled && selected ? RenderControlStyle.Focus(dark) :
            accentFilled || (quiet && !hovered) ? fill : RenderControlStyle.Divider(dark);
        Content.BackgroundColor = fill;
        button.BackgroundColor = fill;
        button.TextColor = accentFilled ? Colors.White :
            enabled ? RenderControlStyle.Text(dark) : RenderControlStyle.Secondary(dark);
    }
}
