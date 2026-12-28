using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace VoiceDictation;

// ============================================================================
// The transcript surface in the dictation overlay: words fade in as they arrive
// rather than appearing all at once.
//
// A Label cannot do this. It draws one string in one colour, so every preview
// update repaints the whole transcript identically and new words simply pop into
// existence - which is what made the preview feel abrupt even once it had stopped
// resizing and stopped flickering.
//
// Painting word by word also fixes a subtler problem. The preview re-transcribes
// its live edge each pass, so a trailing word is routinely replaced by a better
// reading of the same audio. Tracking words individually means an unchanged word
// keeps its place and its opacity, and only what actually changed animates. The
// settled part of the transcript is therefore visually still while the edge moves,
// which is the behaviour that reads as "keeping up" rather than "redrawing".
// ============================================================================
internal sealed class FadeTextLabel : Control
{
    private sealed class Word
    {
        public string Text;
        public long Appeared;      // Environment.TickCount64 when it first appeared
    }

    private readonly List<Word> _words = new();
    private readonly System.Windows.Forms.Timer _fade;

    /// <summary>How long a new word takes to reach full opacity.</summary>
    private const int FadeMs = 320;

    /// <summary>
    /// Words still fade in when they arrive in a burst, but a burst staggers them
    /// slightly so the line assembles left to right instead of blinking in as a
    /// block. Small enough not to feel like a delay, large enough to read as flow.
    /// </summary>
    private const int StaggerMs = 45;

    /// <summary>
    /// The longest a whole burst may take to finish arriving.
    ///
    /// Without this cap the stagger is per word, so a large update schedules its last
    /// word StaggerMs * count into the future - a 140-word preview put its tail six
    /// seconds away and the overlay rendered almost empty until it caught up. Bursts
    /// that big are normal: the first preview after speaking for a while delivers the
    /// whole transcript at once.
    ///
    /// Capping the total means a few new words still arrive one after another, while
    /// a flood simply fades in together.
    /// </summary>
    private const int MaxBurstMs = 240;

    public FadeTextLabel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw
                 | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;

        // Only runs while something is actually fading; StepFade stops it otherwise.
        _fade = new System.Windows.Forms.Timer { Interval = 16 };   // ~60fps
        _fade.Tick += (_, _) => StepFade();
    }

    /// <summary>Top padding, so the transcript is not crowded against the title.</summary>
    public int TopGap { get; set; }

    /// <summary>Space reserved at the bottom for the hint line.</summary>
    public int BottomGap { get; set; }

    /// <summary>
    /// Replaces the transcript, preserving the age of every word that has not
    /// changed.
    ///
    /// Compared from the START rather than the end: dictation grows at the end, so a
    /// common prefix is the stable part and anything past it is new or revised. The
    /// previous approach of replacing the string wholesale restarted every word's
    /// animation on every update, which is a flicker rather than a fade.
    /// </summary>
    public void SetText(string text)
    {
        var incoming = Tokenise(text ?? "");
        long now = Environment.TickCount64;

        int shared = 0;
        while (shared < incoming.Count && shared < _words.Count
               && string.Equals(_words[shared].Text, incoming[shared], StringComparison.Ordinal))
            shared++;

        // Everything past the common prefix is re-made, so a revised word animates.
        if (_words.Count > shared) _words.RemoveRange(shared, _words.Count - shared);

        int incomingNew = incoming.Count - shared;
        double perWord = incomingNew > 0
            ? Math.Min(StaggerMs, MaxBurstMs / (double)incomingNew)
            : 0;

        int fresh = 0;
        for (int i = shared; i < incoming.Count; i++)
        {
            _words.Add(new Word
            {
                Text = incoming[i],
                Appeared = now + (long)(fresh * perWord),
            });
            fresh++;
        }

        if (fresh > 0 && !_fade.Enabled) _fade.Start();
        Invalidate();
    }

    public void Clear()
    {
        _words.Clear();
        _fade.Stop();
        Invalidate();
    }

    /// <summary>The whole transcript, for measurement by the owning form.</summary>
    public string FullText => string.Join(" ", _words.Select(w => w.Text));

    private static List<string> Tokenise(string text) =>
        text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).ToList();

    private void StepFade()
    {
        long now = Environment.TickCount64;
        bool busy = _words.Any(w => now - w.Appeared < FadeMs);
        Invalidate();
        if (!busy) _fade.Stop();
    }

    // ------------------------------------------------------------------ layout

    private readonly struct Placed
    {
        public readonly Word Word;
        public readonly float X, Y;
        public Placed(Word w, float x, float y) { Word = w; X = x; Y = y; }
    }

    /// <summary>
    /// Wraps the words to <paramref name="width"/> and returns their positions.
    ///
    /// When the result is taller than <paramref name="maxHeight"/> the EARLIEST lines
    /// are dropped: during dictation what the speaker just said matters more than how
    /// they opened, and the full text still reaches the clipboard regardless.
    /// </summary>
    private List<Placed> Layout(Graphics g, int width, int maxHeight, out int neededHeight)
    {
        var placed = new List<Placed>();
        neededHeight = 0;
        if (_words.Count == 0 || width <= 10) return placed;

        float lineH = Font.GetHeight(g);

        // The width of a space, measured by DIFFERENCE.
        //
        // GenericTypographic strips trailing whitespace by design, so measuring " "
        // on its own returns zero and every word is drawn hard against the next:
        // "HiChris,hopeyouhada...". It is invisible in the code and obvious the
        // instant the control is rendered.
        //
        // Measuring a space BETWEEN two glyphs and subtracting them is immune to
        // that, and to any kerning the font applies either side.
        float spaceW = g.MeasureString("i i", Font, int.MaxValue, StringFormat.GenericTypographic).Width
                     - g.MeasureString("ii", Font, int.MaxValue, StringFormat.GenericTypographic).Width;
        if (spaceW <= 0.5f) spaceW = Font.Size * 0.3f;   // last resort, never zero

        float x = 0, y = 0;
        var lineStarts = new List<int> { 0 };

        foreach (var w in _words)
        {
            float ww = g.MeasureString(w.Text, Font, int.MaxValue, StringFormat.GenericTypographic).Width;

            if (x > 0 && x + ww > width)
            {
                x = 0;
                y += lineH;
                lineStarts.Add(placed.Count);
            }

            placed.Add(new Placed(w, x, y));
            x += ww + spaceW;
        }

        neededHeight = (int)Math.Ceiling(y + lineH);

        // Drop whole lines from the top until it fits, then shift the rest up.
        if (maxHeight > 0 && neededHeight > maxHeight)
        {
            int dropLines = (int)Math.Ceiling((neededHeight - maxHeight) / lineH);
            dropLines = Math.Min(dropLines, Math.Max(0, lineStarts.Count - 1));
            if (dropLines > 0)
            {
                int from = lineStarts[dropLines];
                float shift = dropLines * lineH;
                placed = placed.Skip(from)
                               .Select(p => new Placed(p.Word, p.X, p.Y - shift))
                               .ToList();
                neededHeight = (int)Math.Ceiling(neededHeight - shift);
            }
        }

        return placed;
    }

    /// <summary>Height this transcript wants at the given width, including the gaps.</summary>
    public int MeasureHeight(int width) => MeasureTextOnly(width) + TopGap + BottomGap;

    /// <summary>
    /// Height of the wrapped text alone, measured by the SAME layout that paints it.
    ///
    /// The owning form used to measure this with TextRenderer, which is GDI, while
    /// the painting here uses Graphics.MeasureString with GenericTypographic, which
    /// is GDI+ and gives narrower glyphs. The two disagreed about how many lines the
    /// text needed, so the window was sized for fewer lines than were drawn and the
    /// transcript lost its opening words off the top.
    ///
    /// One measurement, used for both, cannot disagree with itself.
    /// </summary>
    public int MeasureTextOnly(int width)
    {
        if (_words.Count == 0) return 0;
        using var g = CreateGraphics();
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        Layout(g, Math.Max(10, width), 0, out int needed);
        return needed;
    }

    // ------------------------------------------------------------------- paint

    /// <summary>
    /// Paints what is behind this control, by asking the parent to draw itself into
    /// our buffer.
    ///
    /// This has to be done by hand. UserPaint plus AllPaintingInWmPaint means WinForms
    /// does NOT erase the background for us, and BackColor.Transparent only resolves
    /// against a parent's BackColor - it cannot reproduce a parent that custom-paints,
    /// which the gradient panel behind this one does.
    ///
    /// Leaving it empty did not produce a transparent control, it produced an
    /// un-erased one: the buffer kept whatever was in it, so the overlay showed a
    /// black rectangle with a smeared second copy of the status line above it.
    /// </summary>
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (Parent is null) { base.OnPaintBackground(e); return; }

        var g = e.Graphics;
        var saved = g.Save();
        try
        {
            // Shift into the parent's coordinates so it draws the region we occupy.
            g.TranslateTransform(-Left, -Top);
            using var pe = new PaintEventArgs(g, new Rectangle(Left, Top, Width, Height));
            InvokePaintBackground(Parent, pe);
            InvokePaint(Parent, pe);
        }
        finally { g.Restore(saved); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (_words.Count == 0) return;

        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int width = Math.Max(10, Width);
        int maxH = Math.Max(0, Height - TopGap - BottomGap);
        var placed = Layout(g, width, maxH, out _);

        long now = Environment.TickCount64;

        foreach (var p in placed)
        {
            long age = now - p.Word.Appeared;

            // Staggered words have a future timestamp, so they are simply not drawn
            // yet rather than drawn wrongly.
            if (age < 0) continue;

            double t = Math.Clamp(age / (double)FadeMs, 0, 1);

            // Ease out: fast to mostly-visible, then settling. A linear ramp reads as
            // a dimmer switch; this reads as the word arriving.
            double eased = 1 - Math.Pow(1 - t, 3);

            int alpha = (int)Math.Round(255 * eased);
            if (alpha <= 2) continue;

            using var brush = new SolidBrush(Color.FromArgb(alpha, ForeColor));
            g.DrawString(p.Word.Text, Font, brush,
                         p.X, p.Y + TopGap, StringFormat.GenericTypographic);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _fade?.Dispose();
        base.Dispose(disposing);
    }
}
