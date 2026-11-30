using Eto.Drawing;
using Eto.Forms;

namespace VisoLoom.Plugin;

internal sealed class RenderSizePicker : StackLayout
{
    private readonly ToggleButton[] choices;
    private readonly RenderButtonSurface[] surfaces;
    private int selectedIndex;

    public RenderSizePicker()
    {
        Orientation = Orientation.Horizontal;
        Spacing = RenderControlStyle.Gap;
        VerticalContentAlignment = VerticalAlignment.Center;
        choices =
        [
            new() { Text = "Viewport", ToolTip = "Use the Rhino viewport size" },
            new() { Text = "2×", ToolTip = "Twice the viewport width and height" },
            new() { Text = "4×", ToolTip = "Four times the viewport width and height" },
            new() { Text = "Custom", ToolTip = "Enter an output width and height" }
        ];
        surfaces = choices.Select(button => new RenderButtonSurface(button)).ToArray();
        for (int i = 0; i < choices.Length; i++)
        {
            int index = i;
            Items.Add(surfaces[i]);
            choices[i].Click += (_, _) => SelectedIndex = index;
            choices[i].KeyDown += (_, e) =>
            {
                if (e.Key is not (Keys.Left or Keys.Right)) return;
                int next = (index + (e.Key == Keys.Left ? choices.Length - 1 : 1)) % choices.Length;
                SelectedIndex = next;
                choices[next].Focus();
                e.Handled = true;
            };
        }
        choices[0].Checked = true;
    }

    public event EventHandler? SelectedIndexChanged;

    public int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            if ((uint)value >= (uint)choices.Length) return;
            int previous = selectedIndex;
            selectedIndex = value;
            choices[previous].Checked = previous == value;
            choices[value].Checked = true;
            if (previous != value) SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RefreshAppearance()
    {
        foreach (var surface in surfaces) surface.Refresh();
    }

    public void SetDockWidth(int width)
    {
        // The size labels fit on one row above this width. Wrap into pairs on
        // a very narrow dock rather than clipping the Custom choice.
        bool narrow = width < 224;
        if (narrow == (Orientation == Orientation.Vertical)) return;
        var previousRows = Items.Select(item => item.Control).OfType<StackLayout>().ToArray();
        foreach (var row in previousRows) row.Items.Clear();
        Items.Clear();
        foreach (var row in previousRows) row.Dispose();
        Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
        HorizontalContentAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        if (!narrow)
        {
            foreach (var surface in surfaces) Items.Add(surface);
            return;
        }
        foreach (var pair in surfaces.Chunk(2))
        {
            var row = SettingsLayout.Actions(pair);
            foreach (var item in row.Items) item.Expand = true;
            Items.Add(row);
        }
    }
}
