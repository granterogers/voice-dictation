using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VoiceDictation.Tests;

/// <summary>
/// Builds transcripts that nobody thought to write down.
///
/// A hand-written corpus only covers the shapes its author already had in mind, which
/// is exactly how every bug in this project shipped: a rule that worked on the
/// examples in front of it and failed on the next message. This assembles messages
/// from the parts a real dictation is made of - an optional greeting, some number of
/// sentences, an optional sign-off, and the noise the speech recogniser adds - so the
/// combinations are explored rather than enumerated.
///
/// Seeded, so a failure is reproducible: the seed is printed with the assertion and
/// replaying it reproduces the exact transcript.
/// </summary>
internal static class TranscriptFuzzer
{
    private static readonly string[] Greetings =
    {
        "hi dylan", "hello sarah", "hey mark", "dear Mr Patel", "Right, Justin",
        "Okay, Sarah", "morning", "", "",
    };

    private static readonly string[] Sentences =
    {
        "the panel yield is lower than we quoted",
        "I will call you tomorrow",
        "can you check whether the hinges arrived",
        "we need twelve units at six hundred millimetres",
        "the meeting is on Thursday the 10th of December",
        "he said and I quote we will not be paying for that",
        "send it to John the new starter today",
        "we shipped it to the U.S.A. last week",
        "the Microvellum sawing optimiser is producing a different yield",
        "there is no point starting assembly until this is sorted",
        "I think I think we should just leave it for now",
        "did you get a chance to look at the last email",
        "Monday is fine for the install",
        "but the doors have not arrived",
        "so what I would suggest is we rerun the optimiser",
        "however the deposit has still not cleared",
        "also can you let Danny know",
    };

    private static readonly string[] SignOffs =
    {
        "best wishes", "many thanks", "kind regards", "thanks a lot",
        "cheers", "thanks, Grant", "", "", "",
    };

    private static readonly string[] Closings =
    {
        "let me know if you have any questions",
        "do let me know if I can help with anything else",
        "hope that helps",
        "", "", "",
    };

    // What the speech recogniser adds that the speaker did not say.
    private static readonly string[] Artifacts = { ">>", ">", "[BLANK_AUDIO]", "[BEEP]", "" , "", "", "" };

    /// <summary>
    /// A generated transcript together with what it was built from, so a test can
    /// assert the layout guarantee - greeting on its own line, sign-off on its own
    /// line - rather than only checking the output is tidy. Tidiness was never the
    /// requirement; structure is.
    /// </summary>
    internal sealed class Case
    {
        public string Text;
        public string Greeting;    // "" when none
        public string SignOff;     // "" when none
    }

    public static string Build(int seed) => BuildCase(seed).Text;

    public static Case BuildCase(int seed)
    {
        var rng = new Random(seed);
        var sb = new StringBuilder();

        string Pick(string[] xs) => xs[rng.Next(xs.Length)];

        var lead = Pick(Artifacts);
        if (lead.Length > 0) sb.Append(lead).Append(' ');

        var greeting = Pick(Greetings);
        if (greeting.Length > 0)
        {
            sb.Append(greeting);
            sb.Append(rng.Next(2) == 0 ? ", " : ". ");
        }

        int bodyCount = 1 + rng.Next(6);
        for (int i = 0; i < bodyCount; i++)
        {
            var s = Pick(Sentences);
            sb.Append(s);
            // Dictation at speed loses its full stops; the splitter must cope either way.
            sb.Append(rng.Next(4) == 0 ? " " : (rng.Next(8) == 0 ? "? " : ". "));
        }

        var closing = Pick(Closings);
        if (closing.Length > 0) sb.Append(closing).Append(rng.Next(2) == 0 ? ". " : ", ");

        var signOff = Pick(SignOffs);
        if (signOff.Length > 0) sb.Append(signOff).Append('.');

        var text = sb.ToString();

        // Irregular spacing, as produced by stitching previews together.
        if (rng.Next(4) == 0) text = text.Replace(" ", rng.Next(2) == 0 ? "  " : " ");

        // Whisper sometimes returns an all-lower-case or oddly-capitalised clip.
        if (rng.Next(6) == 0) text = text.ToLowerInvariant();

        return new Case
        {
            Text = text.Trim(),
            Greeting = greeting,
            // "thanks, Grant" is the phrase plus a name; the phrase is what the
            // formatter matches on.
            SignOff = signOff.Split(',')[0],
        };
    }

    public static IEnumerable<object[]> Seeds(int count, int from = 1) =>
        Enumerable.Range(from, count).Select(i => new object[] { i });
}
