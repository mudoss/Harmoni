using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using WF = System.Windows.Forms;

namespace Harmoni.App;

/// <summary>Tray menu and submenu drawing: light or dark, sharp (Windows 10) or rounded (Windows 11).</summary>
internal sealed class ThemedMenuRenderer : WF.ToolStripProfessionalRenderer
{
    private readonly Palette _c;
    private readonly bool _rounded;

    public ThemedMenuRenderer(bool dark, bool rounded) : this(new Palette(dark), rounded) { }
    private ThemedMenuRenderer(Palette c, bool rounded) : base(c) { _c = c; _rounded = rounded; RoundedEdges = false; }

    private static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath(); float d = radius * 2;
        p.AddArc(r.Left, r.Top, d, d, 180, 90); p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
    private static float Scale(WF.ToolStrip t) => t.DeviceDpi / 96f;

    protected override void OnRenderToolStripBackground(WF.ToolStripRenderEventArgs e)
    {
        var t = e.ToolStrip;
        if (t is WF.ToolStripDropDown && t.IsHandleCreated)
        {
            if (Environment.OSVersion.Version.Build >= 22000) DwmHelper.Corners(t.Handle, _rounded);
            else if (!_rounded) { if (t.Region != null) { t.Region = null; t.Tag = null; } }
            else if (t.Tag is not Size last || last != t.Size)       // Windows 10 has no system rounding: clip the menu
            {
                t.Tag = t.Size;
                using var path = Round(new RectangleF(0, 0, t.Width, t.Height), 8 * Scale(t));
                t.Region = new Region(path);
            }
        }
        base.OnRenderToolStripBackground(e);
    }

    protected override void OnRenderToolStripBorder(WF.ToolStripRenderEventArgs e)
    {
        if (!_rounded) { base.OnRenderToolStripBorder(e); return; }
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Round(new RectangleF(0.5f, 0.5f, e.ToolStrip.Width - 1.5f, e.ToolStrip.Height - 1.5f), 8 * Scale(e.ToolStrip));
        using var pen = new Pen(_c.Line);
        e.Graphics.DrawPath(pen, path);
    }

    protected override void OnRenderMenuItemBackground(WF.ToolStripItemRenderEventArgs e)
    {
        var item = e.Item;
        if (!item.Enabled || (!item.Selected && !item.Pressed)) return;
        var r = new RectangleF(4, 1, item.Width - 8, item.Height - 2);
        using var brush = new SolidBrush(_c.Hover);
        if (!_rounded) { e.Graphics.FillRectangle(brush, r); return; }
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Round(r, 4 * item.Owner!.DeviceDpi / 96f);
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderItemText(WF.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? _c.Text : _c.Dim;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(WF.ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = _c.Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(WF.ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        float s = r.Width / 16f, cx = r.Left + r.Width / 2f, cy = r.Top + r.Height / 2f;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(_c.Text, 2f * s);
        e.Graphics.DrawLines(pen, new[] { new PointF(cx - 5 * s, cy), new PointF(cx - 1.5f * s, cy + 3.5f * s), new PointF(cx + 5 * s, cy - 3.5f * s) });
    }

    private sealed class Palette : WF.ProfessionalColorTable
    {
        public readonly Color Bg, Hover, Line, Text, Dim;
        public Palette(bool dark)
        {
            Bg = dark ? Color.FromArgb(0x2B, 0x2B, 0x2B) : Color.White;
            Hover = dark ? Color.FromArgb(0x3E, 0x3E, 0x3E) : Color.FromArgb(0xE6, 0xE6, 0xE6);
            Line = dark ? Color.FromArgb(0x48, 0x48, 0x48) : Color.FromArgb(0xD8, 0xD8, 0xD8);
            Text = dark ? Color.FromArgb(0xF2, 0xF2, 0xF2) : Color.FromArgb(0x1B, 0x1B, 0x1B);
            Dim = Color.FromArgb(0x80, 0x80, 0x80);
        }
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => Line;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Bg;
    }
}
