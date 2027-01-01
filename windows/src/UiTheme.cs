using System;
using System.Drawing;
using System.Windows.Forms;

namespace Aegis.Windows
{
    /// <summary>
    /// Restrained dark navy / graphite / blue theme applied recursively. No animation or decorative effects.
    /// </summary>
    public static class UiTheme
    {
        public static readonly Color Bg = Color.FromArgb(0x0B, 0x12, 0x20);
        public static readonly Color Surface = Color.FromArgb(0x12, 0x1B, 0x2E);
        public static readonly Color SurfaceAlt = Color.FromArgb(0x17, 0x22, 0x38);
        public static readonly Color Border = Color.FromArgb(0x22, 0x31, 0x4C);
        public static readonly Color Primary = Color.FromArgb(0x60, 0xDF, 0xED);
        public static readonly Color PrimarySoft = Color.FromArgb(0x13, 0x2D, 0x3C);
        public static readonly Color Text = Color.FromArgb(0xE8, 0xEE, 0xF8);
        public static readonly Color Muted = Color.FromArgb(0x95, 0xA6, 0xC2);
        public static readonly Color Success = Color.FromArgb(0x5E, 0xE3, 0x9A);
        public static readonly Color Warn = Color.FromArgb(0xF6, 0xC4, 0x53);
        public static readonly Color Danger = Color.FromArgb(0xF8, 0x71, 0x71);

        public static void Apply(Control root)
        {
            if (root == null) return;
            root.BackColor = Bg;
            root.ForeColor = Text;
            ApplyRecursive(root);
        }

        private static void ApplyRecursive(Control control)
        {
            if (control == null) return;
            if (control is Form || control is TabPage || control is Panel || control is TableLayoutPanel ||
                control is FlowLayoutPanel || control is SplitContainer)
            {
                control.BackColor = control is Form ? Bg : SurfaceFor(control);
                control.ForeColor = Text;
            }
            else if (control is TextBox || control is RichTextBox)
            {
                control.BackColor = control is TextBox && ((TextBox)control).BorderStyle == BorderStyle.None ? SurfaceAlt : Surface;
                control.ForeColor = Text;
            }
            else if (control is ListView)
            {
                control.BackColor = Surface;
                control.ForeColor = Text;
            }
            else if (control is TabControl)
            {
                control.BackColor = Bg;
                control.ForeColor = Text;
            }
            else if (control is Button)
            {
                Button button = (Button)control;
                button.FlatStyle = FlatStyle.Flat;
                bool accent = button.Tag is Color;
                button.BackColor = accent ? (Color)button.Tag : PrimarySoft;
                button.ForeColor = accent ? Bg : Text;
                button.FlatAppearance.BorderColor = Border;
                button.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(127, 230, 240) : SurfaceAlt;
            }
            else if (control is CheckBox || control is RadioButton || control is Label)
            {
                control.BackColor = Color.Transparent;
                if (control.ForeColor.IsSystemColor || control.ForeColor == Color.DimGray) control.ForeColor = Muted;
            }
            else if (control is NumericUpDown || control is ComboBox || control is DateTimePicker)
            {
                control.BackColor = SurfaceAlt;
                control.ForeColor = Text;
            }
            else if (control is ToolStrip || control is StatusStrip)
            {
                ToolStrip strip = (ToolStrip)control;
                strip.BackColor = Surface;
                strip.ForeColor = Text;
                strip.Renderer = new DarkToolStripRenderer();
            }
            else if (control is TextBoxBase)
            {
                control.BackColor = Surface;
                control.ForeColor = Text;
            }
            foreach (Control child in control.Controls) ApplyRecursive(child);
            if (control is ToolStrip) ApplyToolItems((ToolStrip)control);
        }

        private static Color SurfaceFor(Control control)
        {
            if (control.Tag is Color) return (Color)control.Tag;
            if (control is FlowLayoutPanel) return Color.Transparent;
            return Surface;
        }

        private static void ApplyToolItems(ToolStrip strip)
        {
            foreach (ToolStripItem item in strip.Items)
            {
                item.ForeColor = item is ToolStripLabel ? Primary : Text;
                item.BackColor = Surface;
                var menu = item as ToolStripMenuItem;
                if (menu != null && menu.HasDropDownItems)
                {
                    menu.DropDown.BackColor = Surface;
                    menu.DropDown.Renderer = strip.Renderer;
                    ApplyToolItems(menu.DropDown);
                }
            }
        }

        private sealed class DarkToolStripRenderer : ToolStripProfessionalRenderer
        {
            public DarkToolStripRenderer() : base(new DarkColorTable()) { }
        }

        private sealed class DarkColorTable : ProfessionalColorTable
        {
            public override Color ToolStripGradientBegin { get { return Surface; } }
            public override Color ToolStripGradientMiddle { get { return Surface; } }
            public override Color ToolStripGradientEnd { get { return Surface; } }
            public override Color ToolStripBorder { get { return Border; } }
            public override Color ButtonSelectedHighlight { get { return Primary; } }
            public override Color ButtonSelectedHighlightBorder { get { return Primary; } }
            public override Color ButtonPressedHighlight { get { return PrimarySoft; } }
            public override Color MenuItemSelected { get { return PrimarySoft; } }
            public override Color MenuStripGradientBegin { get { return Surface; } }
            public override Color MenuStripGradientEnd { get { return Surface; } }
            public override Color ToolStripDropDownBackground { get { return Surface; } }
            public override Color ImageMarginGradientBegin { get { return Surface; } }
            public override Color ImageMarginGradientMiddle { get { return Surface; } }
            public override Color ImageMarginGradientEnd { get { return Surface; } }
            public override Color StatusStripGradientBegin { get { return Surface; } }
            public override Color StatusStripGradientEnd { get { return Surface; } }
        }
    }
}
