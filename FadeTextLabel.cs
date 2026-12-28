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
        public bool IsBreak;       // a paragraph boundary, not a word: occupies space, draws nothing
    }

    /// <summary>
    /// The token that stands in for a paragraph break in the word stream.
    ///
    /// A break has to be a token rather than a property of the word after it, because
    /// the diff in SetText compares token lists position by position: a break that
    /// appears between two unchanged words must register as a change at that point,
    /// not silently alter a word that otherwise matches.
    ///
    /// U+2029 (PARAGRAPH SEPARATOR) is used rather than "\n" so it can never collide
    /// with a token produced by splitting real text on whitespace.
    /// </summary>
    private const string ParagraphMark = "\u2029";

    /// <summary>Extra vertical space a paragraph break adds, as a fraction of a line.</summary>
    private const float ParagraphGapRatio = 0.55f;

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

        // Two indices, not one: skipping marks unevenly means the matched prefix can
        // be a different length in each list, and the old single `shared` silently
        // indexed both.
        var (keep, from) = SharedPrefix(incoming);

        // Everything past the common prefix is re-made, so a revised word animates.
        if (_words.Count > keep) _words.RemoveRange(keep, _words.Count - keep);

        int incomingNew = incoming.Count - from;
        double perWord = incomingNew > 0
            ? Math.Min(StaggerMs, MaxBurstMs / (double)incomingNew)
            : 0;

        int fresh = 0;
        for (int i = from; i < incoming.Count; i++)
        {
            _words.Add(new Word
            {
                Text = incoming[i],
                IsBreak = incoming[i] == ParagraphMark,
                Appeared = now + (long)(fresh * perWord),
            });
            fresh++;
        }

        if (fresh > 0 && !_fade.Enabled) _fade.Start();
        Invalidate();
    }

    /// <summary>
    /// How many leading tokens of <paramref name="incoming"/> match what is already
    /// on screen. Everything past this point is rebuilt and re-fades.
    ///
    /// Paragraph marks make this harder than it looks. The formatter starts a new
    /// paragraph every third sentence, so the moment a fourth sentence arrives a
    /// ParagraphMark is INSERTED in the middle of text the user is already reading.
    /// A strict position-by-position comparison stops dead at that insertion, so the
    /// whole remainder of the transcript is discarded and fades in again - a visible
    /// flash every few sentences, exactly the flicker this control exists to avoid.
    /// </summary>
    /// <returns>
    /// Keep: how many on-screen tokens survive. From: where to start reading
    /// <paramref name="incoming"/>. They differ whenever the two lists disagree about
    /// how many paragraph marks the matched run contains.
    /// </returns>
    private (int Keep, int From) SharedPrefix(List<string> incoming)
    {
        // Marks are skipped on both sides, so only real words are compared. A mark
        // appearing (or moving) between two unchanged words therefore does not end
        // the run, and the text already on screen keeps its position and opacity -
        // the gap simply opens up around it.
        //
        // The cost is that a mark which is REMOVED also goes unnoticed, leaving a gap
        // on screen that the formatter no longer wants. That is the right trade: a
        // stale gap is invisible to a reader, and re-fading forty words is not.
        int i = 0, j = 0;

        while (true)
        {
            while (i < _words.Count && _words[i].IsBreak) i++;
            while (j < incoming.Count && incoming[j] == ParagraphMark) j++;

            if (i >= _words.Count || j >= incoming.Count) break;
            if (!string.Equals(_words[i].Text, incoming[j], StringComparison.Ordinal)) break;
            i++; j++;
        }

        // The answer indexes `incoming`, and must not stop short of a mark that is
        // already matched by everything around it: trailing marks are absorbed so a
        // break at the very end of the settled text is not rebuilt every pass.
        while (j < incoming.Count && incoming[j] == ParagraphMark
               && i < _words.Count && _words[i].IsBreak)
        { i++; j++; }

        return (i, j);
    }

    public void Clear()
    {
        _words.Clear();
        _fade.Stop();
        Invalidate();
    }

    /// <summary>The whole transcript, for measurement by the owning form.</summary>
    public string FullText => string.Join(" ",
        _words.Select(w => w.IsBreak ? "\n\n" : w.Text)).Replace(" \n\n ", "\n\n");

    /// <summary>
    /// Splits into drawable words, KEEPING paragraph boundaries as explicit tokens.
    ///
    /// The previous one line - text.Split((char[])null, RemoveEmptyEntries) - split on
    /// every whitespace character, newlines included, so the blank lines the formatter
    /// had already produced were destroyed here and the preview rendered one unbroken
    /// block. The pasted result had paragraphs the whole time, because the clipboard
    /// never passes through this control.
    /// </summary>
    private static List<string> Tokenise(string text)
    {
        var tokens = new List<string>();
        var blocks = System.Text.RegularExpressions.Regex.Split(text ?? "", @"\n\s*\n");

        foreach (var block in blocks)
        {
            var words = block.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            if (tokens.Count > 0) tokens.Add(ParagraphMark);
            tokens.AddRange(words);
        }
        return tokens;
    }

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

        float paragraphGap = lineH * ParagraphGapRatio;

        float x = 0, y = 0;
        // Where each line begins, and the y it begins at. The y is tracked rather than
        // recomputed as index * lineH, because a paragraph gap makes lines unevenly
        // spaced and the trim below has to shift by real distance, not line count.
        var lineStarts = new List<int> { 0 };
        var lineYs = new List<float> { 0f };

        foreach (var w in _words)
        {
            if (w.IsBreak)
            {
                // Close the current line even if it is part-full, then add the gap.
                if (x > 0) { x = 0; y += lineH; }
                y += paragraphGap;
                lineStarts.Add(placed.Count);
                lineYs.Add(y);
                continue;
            }

            float ww = g.MeasureString(w.Text, Font, int.MaxValue, StringFormat.GenericTypographic).Width;

            if (x > 0 && x + ww > width)
            {
                x = 0;
                y += lineH;
                lineStarts.Add(placed.Count);
                lineYs.Add(y);
            }

            placed.Add(new Placed(w, x, y));
            x += ww + spaceW;
        }

        neededHeight = (int)Math.Ceiling(y + lineH);

        // Drop whole lines from the top until it fits, then shift the rest up.
        if (maxHeight > 0 && neededHeight > maxHeight)
        {
            int drop = 0;
            while (drop + 1 < lineYs.Count && neededHeight - lineYs[drop] > maxHeight)
                drop++;

            if (drop > 0)
            {
                int from = lineStarts[drop];
                float shift = lineYs[drop];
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
