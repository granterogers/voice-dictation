using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace VoiceDictation;

// ============================================================================
// Interface palette
//
// The WinForms half of the palette: the tray menu and the dictation overlay. The
// Settings and Guide windows are WPF and read Ui\Tokens.xaml instead — both sides
// come from Ui\Palette.cs, so there is still only one set of colours.
//
// Mutable rather than const so Light/Dark can be switched at runtime. Custom
// controls (GradientPanel, CloseCircle, the menu renderer) read these at paint
// time, so they follow a change on the next Invalidate.
// ============================================================================
static class Theme
{
    public static bool IsDark { get; private set; } = true;

    public static Color Bg { get; private set; }
    public static Color Card { get; private set; }
    public static Color CardHover { get; private set; }
    public static Color CardEdge { get; private set; }
    public static Color Field { get; private set; }
    public static Color Text { get; private set; }
    public static Color Muted { get; private set; }
    public static Color Accent { get; private set; }

    static Theme() => Apply(true);

    public static void Apply(bool dark)
    {
        IsDark = dark;

        // One palette for the whole app: these come from Ui\Palette.cs, which
        // docs\UI-STYLE.md §2 defines and Ui\Tokens.xaml mirrors for the WPF windows.
        // No colour is named twice, so the tray menu cannot drift away from Settings.
        var m = Ui.Palette.For(dark);
        Bg        = Ui.Palette.ToWinForms(m.SurfaceBase);
        Card      = Ui.Palette.ToWinForms(m.SurfaceCard);
        CardEdge  = Ui.Palette.ToWinForms(m.BorderSoft);
        Text      = Ui.Palette.ToWinForms(m.TextPrimary);
        Muted     = Ui.Palette.ToWinForms(m.TextSecondary);
        Accent    = Ui.Palette.ToWinForms(Ui.Palette.AccentPrimary);

        // Two shades the palette does not define, because WPF gets them from WPF-UI's
        // own control templates and only the WinForms menu still needs them. Derived
        // from the tokens rather than being new colours.
        CardHover = Blend(Card, Text, dark ? 0.06 : 0.05);
        Field     = Blend(Card, Text, dark ? 0.10 : 0.04);
    }

    private static Color Blend(Color a, Color b, double t) => Color.FromArgb(
        (int)Math.Round(a.R + (b.R - a.R) * t),
        (int)Math.Round(a.G + (b.G - a.G) * t),
        (int)Math.Round(a.B + (b.B - a.B) * t));

    // Overlay colours that go with each theme. Switching the theme adopts these,
    // since the overlay is the most visible surface and leaving it dark under a
    // light interface looks like a bug rather than a preference.
    //
    // These are deliberately NOT taken from the palette above. The dictation overlay
    // was tuned by the user — size, transparency, colours — and was explicitly left
    // out of the Fluent restyle, so it keeps its own values rather than shifting to
    // the Settings window's surfaces.
    public static (Color Bg, Color Text, Color Status) OverlayDefaults(bool dark) => dark
        ? (Color.FromArgb(24, 24, 28), Color.FromArgb(230, 230, 230), Color.FromArgb(120, 180, 255))
        : (Color.FromArgb(248, 249, 252), Color.FromArgb(28, 30, 36), Color.FromArgb(36, 106, 205));

    public static Font UI(float size = 9f, FontStyle style = FontStyle.Regular)
        => new Font("Segoe UI", size, style);

    // The Settings window's body type (docs\UI-STYLE.md §2: Segoe UI Variable Text,
    // 14 device-independent pixels, which is 10.5pt). Constructed by name with a
    // fallback, because Segoe UI Variable only exists from Windows 11 and GDI+
    // silently substitutes a default rather than throwing when a family is absent.
    public static Font MenuFont()
    {
        try { return new Font("Segoe UI Variable Text", 10.5f); }
        catch (ArgumentException) { return new Font("Segoe UI", 10.5f); }
    }

    public static GraphicsPath RoundRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var p = new GraphicsPath();
        if (r.Width <= d || r.Height <= d) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

// ============================================================================
// The tray menu, painted to match the Settings window (docs\UI-STYLE.md).
//
// Built on ToolStripRenderer rather than ToolStripProfessionalRenderer: the
// Professional renderer insists on gradients, a full-bleed selection bar and
// square corners, all of which had to be fought rather than configured. Every
// surface here is drawn from scratch instead.
//
// Differences from the stock menu, each one from the guide:
//   * 8px rounded corners on the menu, 4px on the hovered item (§2 corners).
//   * SurfaceCard fill with a 1px BorderSoft outline, no shadow gradient.
//   * Segoe UI Variable Text at body size, as the Settings pages use.
//   * A quiet neutral hover rather than a full-width accent bar. §1 keeps the
//     accent for what is on or selected; a menu item being pointed at is
//     neither, and Windows 11's own menus hover neutrally too.
//   * Segoe Fluent Icons glyphs in a left gutter, so the menu reads like the
//     navigation rail it sits beside.
// ============================================================================
// Segoe Fluent Icons glyphs, by code point.
//
// These characters sit in the Unicode Private Use Area. Written literally in source
// they are an invisible box that renders as a wrong letter in any editor without the
// font, and that survives only as long as every tool in the chain preserves the
// file's encoding. Built from their numbers instead, they stay readable and cannot
// be mangled.
//
// Code points are from Microsoft's Segoe Fluent Icons list.
static class FluentGlyph
{
    private static string Of(int codePoint) => char.ConvertFromUtf32(codePoint);

    public static string Help => Of(0xE897);        // question mark in a circle
    public static string Settings => Of(0xE713);    // gear
    public static string Power => Of(0xE7E8);       // power button
}

sealed class FluentMenuRenderer : ToolStripRenderer
{
    private const int MenuRadius = 8;
    private const int ItemRadius = 4;
    private const int GlyphGutter = 30;   // 12 left pad + 18 glyph box

    /// <summary>
    /// The horizontal gap between the hover pill and the menu's edge. It is applied as
    /// the ContextMenuStrip's own Padding (see MenuPadding), not subtracted from the
    /// item's width here: an item is wider than the area it may paint, so insetting by
    /// hand produced a gap on the left and none on the right.
    /// </summary>
    public const int SidePad = 4;

    /// <summary>Padding every menu using this renderer must set.</summary>
    public static Padding MenuPadding => new(SidePad, SidePad, SidePad, SidePad);

    /// <summary>The Segoe Fluent Icons glyph to draw, set as a menu item's Tag.</summary>
    public static ToolStripMenuItem WithGlyph(ToolStripMenuItem item, string glyph)
    {
        item.Tag = glyph;
        return item;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Card);

        var r = new Rectangle(Point.Empty, e.ToolStrip.Size);

        // Clipping the window to the rounded path is what actually removes the
        // square corners: painting rounded inside a square window just leaves the
        // old corners showing through.
        using (var path = Theme.RoundRect(r, MenuRadius))
            e.ToolStrip.Region = new Region(path);

        using var fill = new SolidBrush(Theme.Card);
        using var body = Theme.RoundRect(r, MenuRadius);
        g.FillPath(fill, body);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        using var pen = new Pen(Theme.CardEdge);
        using var path = Theme.RoundRect(r, MenuRadius);
        g.DrawPath(pen, path);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        if (e.Item.Selected && e.Item.Enabled)
        {
            var r = PillBounds(e.Item);
            using var fill = new SolidBrush(Theme.CardHover);
            using var path = Theme.RoundRect(r, ItemRadius);
            g.FillPath(fill, path);
        }

        if (e.Item.Tag is string glyph && glyph.Length > 0)
            DrawGlyph(g, glyph, e.Item);
    }

    /// <summary>
    /// The hover pill, in the item's own coordinates.
    ///
    /// Measured from the OWNING STRIP's client width, not the item's. An item in a
    /// dropdown is laid out wider than the area it may paint, so insetting its own
    /// width left a gap on one side and none on the other; and a ToolStripDropDownMenu
    /// computes its horizontal layout itself, so setting Padding on the strip does not
    /// move the items either. Both were measured pixel by pixel before landing here.
    /// </summary>
    private static Rectangle PillBounds(ToolStripItem item)
    {
        int itemX = item.Bounds.X;
        int stripW = item.Owner?.ClientSize.Width ?? item.Width;
        int width = Math.Max(1, stripW - SidePad * 2);
        // Graphics is translated to the item's origin, so convert from strip space.
        return new Rectangle(SidePad - itemX, 1, width, item.Height - 2);
    }

    private static void DrawGlyph(Graphics g, string glyph, ToolStripItem item)
    {
        // Segoe Fluent Icons ships with Windows 11. If it is ever missing the
        // fallback renders a blank box rather than a wrong letter, so the menu
        // degrades to text-only instead of looking broken.
        using var font = new Font("Segoe Fluent Icons", 11f, FontStyle.Regular,
                                  GraphicsUnit.Point, 0, false);
        using var brush = new SolidBrush(item.Enabled ? Theme.Text : Theme.Muted);
        var box = new Rectangle(12, 0, 18, item.Height);
        using var fmt = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.DrawString(glyph, font, brush, box, fmt);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Muted;
        e.TextFont = Theme.MenuFont();
        // Leave room for the glyph gutter; the base renderer would centre on the
        // whole item and overlap it.
        e.TextRectangle = new Rectangle(
            GlyphGutter, e.TextRectangle.Y,
            Math.Max(0, e.Item.Width - GlyphGutter - 16), e.TextRectangle.Height);
        e.TextFormat |= TextFormatFlags.VerticalCenter | TextFormatFlags.Left;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        // Inset to the text column rather than edge to edge, as Fluent menus do.
        // Aligned to the hover pill, inset a little further, as Fluent menus do.
        var pill = PillBounds(e.Item);
        int y = e.Item.Height / 2;
        using var pen = new Pen(Theme.CardEdge);
        e.Graphics.DrawLine(pen, pill.Left + 8, y, pill.Right - 8, y);
    }
}
