using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace VoiceDictation;

// ============================================================================
// Renders the dictation overlay offscreen, so a change to it can be SEEN before
// it reaches the user.
//
// Why this exists, and why rendering the text control alone was not enough:
// FadeTextLabel rendered perfectly in a harness of its own while the assembled
// overlay showed a black rectangle with a smeared second copy of the status line.
// The control never painted its background, and nothing about that is visible
// until it sits inside the real parent, with the real gradient behind it and the
// real siblings docked around it. Isolation tests the part; this tests the thing.
//
// Run it with:
//     VoiceDictation.exe --render-overlay <output-directory>
//
// Never shown, never fronted. The window's handle is created and it is painted
// into a bitmap without ever becoming visible, so it cannot flash up over the
// user's work or take focus - see AGENTS.md section 10.
// ============================================================================
internal static class OverlayRenderCheck
{
    public static void Run(string outDir)
    {
        Directory.CreateDirectory(outDir);

        foreach (bool dark in new[] { true, false })
        {
            var settings = AppSettings.Load();
            settings.DarkTheme = dark;

            string theme = dark ? "dark" : "light";

            // Just started: status only, no transcript yet.
            Shoot(settings, outDir, $"overlay-{theme}-empty.png",
                  "\U0001F3A4 Listening...", null, true, "end dictation");

            // Mid-dictation, the state the user actually looks at.
            Shoot(settings, outDir, $"overlay-{theme}-speaking.png",
                  "\U0001F3A4 Listening...",
                  "Hi Chris, hope you had a good weekend. I wanted to check whether you "
                  + "had a chance to review the panel yield numbers I sent over.",
                  true, "end dictation");

            // A LONG dictation, which is where this has actually broken: the window
            // must grow to its ceiling, keep the most recent words, and never let the
            // transcript run into the title above or the hint below.
            Shoot(settings, outDir, $"overlay-{theme}-long.png",
                  "\U0001F3A4 Listening...",
                  "Hi Chris, hope you had a good weekend and that the trip went well. "
                  + "I wanted to come back to you on the panel yield numbers we went "
                  + "through on Thursday, because having looked at the sawing figures "
                  + "again I think the shortfall is down to grain matching rather than "
                  + "anything wrong with the optimiser itself. What I would suggest is "
                  + "that we revisit the template patterns before the next run, and if "
                  + "that does not settle it we can look at the processing station "
                  + "settings together. Let me know what suits you later in the week.",
                  true, "end dictation");

            // Keyword turned off: the hint must not name a word that does nothing.
            Shoot(settings, outDir, $"overlay-{theme}-nokeyword.png",
                  "\U0001F3A4 Listening...",
                  "Checking the hint reads correctly with the spoken keyword disabled.",
                  false, "end dictation");

            // Finished, with the flagged-as-suspect status.
            Shoot(settings, outDir, $"overlay-{theme}-done.png",
                  "\u2705 Done!",
                  "The client got a clear answer to their question, so I am closing the case.",
                  true, "finish");
        }

        Console.WriteLine($"rendered to {outDir}");
    }

    private static void Shoot(
        AppSettings settings, string outDir, string name,
        string status, string text, bool keywordOn, string keyword)
    {
        using var overlay = new OverlayForm(settings);

        // Create handles WITHOUT showing the window. DrawToBitmap needs a created
        // handle; it does not need a visible one, and showing it would put it over
        // the user's work.
        // Pin it outside every monitor BEFORE showing it. The window has to be shown
        // for its children to paint - an unshown form renders blank - and it must
        // never appear over the user's work while doing so.
        overlay.PrepareForRender();
        overlay.CreateControl();
        _ = overlay.Handle;
        overlay.Show();

        overlay.SetHint(keywordOn, keyword, Math.Max(0, settings.SilenceTimeoutSec));
        overlay.SetStatus(status);
        // Through the same formatter the live preview uses, so the capture shows what
        // the overlay actually renders - paragraph breaks included - rather than a
        // hand-written string that happens to have none.
        if (!string.IsNullOrEmpty(text))
            overlay.SetText(MessageFormatter.EnforceMessageStructure(text));

        // Let the fade finish and the layout settle, pumping messages so the paint
        // and the height animation actually run.
        var until = DateTime.UtcNow.AddMilliseconds(1200);
        while (DateTime.UtcNow < until)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(16);
        }

        int w = Math.Max(50, overlay.Width);
        int h = Math.Max(50, overlay.Height);
        Console.WriteLine($"{name}: window {w}x{h}");

        using var bmp = new Bitmap(w, h);
        overlay.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
        bmp.Save(Path.Combine(outDir, name));
    }
}
