using System;
using System.Collections.Generic;
using System.Linq;

// ============================================================================
// Spoken wake phrase
//
// "Start dictation" spoken into Windows at any moment begins a dictation, with no
// hotkey and no click. The listener that hears it lives in WakeWordListener; this
// file is only the question "was the phrase said?", kept free of NAudio so the test
// project can compile this exact source file.
//
// Why a PHRASE and not a word
//
//   A single wake word has to be rare enough never to fire by accident, because the
//   listener is running all day while the user is on calls and in meetings. Every
//   ordinary English word fails that test, and an unusual one ("Jarvis") has to be
//   learned. Two ordinary words in a fixed order are vanishingly rare in speech and
//   need no learning at all - nobody says "start dictation" by accident.
//
// Why matching is sloppy on purpose
//
//   The listener transcribes two or three seconds of audio with the SMALL model, so
//   it mishears. "Start dictation" comes back as "start the dictation", "start,
//   dictation." or "Start Dictation!" routinely. Requiring an exact string makes the
//   feature feel broken; allowing the words to be separated by a little filler makes
//   it feel like it is listening. False positives are cheap here - a dictation that
//   starts unwanted is cancelled with Escape - while a false negative is the user
//   saying the phrase three times and giving up.
// ============================================================================
internal static class WakeWord
{
    public const string DefaultStartPhrase = "start dictation";
    public const string DefaultStopPhrase = "end dictation";

    /// <summary>
    /// How many unmatched words may sit between two words of the phrase.
    ///
    /// One, not zero: the recogniser inserts an article or a filler surprisingly
    /// often ("start THE dictation", "start, UM, dictation"). Two or more would start
    /// matching unrelated sentences that happen to contain both words.
    /// </summary>
    private const int MaxGapWords = 1;

    /// <summary>
    /// Whether <paramref name="phrase"/> was spoken anywhere in the transcript.
    ///
    /// Position is not considered, unlike StopKeyword.FindCommand. The stop keyword
    /// has to tell a command from dictated content because it is heard DURING
    /// dictation; the wake phrase is only ever heard when nothing is being dictated,
    /// so there is no content for it to be confused with.
    /// </summary>
    public static bool Spoken(string transcript, string phrase)
        => MatchEnd(transcript, phrase) >= 0;

    /// <summary>
    /// The index of the word at which the phrase finished, or -1 if it was not
    /// spoken. The caller uses this to drop everything up to and including the
    /// phrase, so a trailing "...start dictation right, so about the panels" does not
    /// lose the words that followed it.
    /// </summary>
    public static int MatchEnd(string transcript, string phrase)
    {
        if (string.IsNullOrWhiteSpace(transcript) || string.IsNullOrWhiteSpace(phrase))
            return -1;

        var words = StopKeyword.Tokenise(transcript).Select(t => t.Word).ToList();
        var target = PhraseWords(phrase);
        if (target.Count == 0 || words.Count < target.Count) return -1;

        for (int start = 0; start <= words.Count - target.Count; start++)
        {
            if (words[start] != target[0]) continue;

            int w = start;
            int t = 1;
            bool ok = true;

            while (t < target.Count)
            {
                int gap = 0;
                w++;
                while (w < words.Count && words[w] != target[t] && gap < MaxGapWords)
                { w++; gap++; }

                if (w >= words.Count || words[w] != target[t]) { ok = false; break; }
                t++;
            }

            if (ok) return w;
        }
        return -1;
    }

    /// <summary>
    /// The phrase as a list of normalised words. A phrase the user typed with odd
    /// spacing or punctuation ("Start,  Dictation") still has to match speech.
    /// </summary>
    public static List<string> PhraseWords(string phrase)
        => (phrase ?? "")
            .Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
            .Select(StopKeyword.Normalise)
            .Where(w => w.Length > 0)
            .ToList();

    /// <summary>
    /// Everything the speaker said AFTER the wake phrase.
    ///
    /// The listener hears a rolling window, so by the time the phrase is recognised
    /// the user may already be two or three words into what they wanted to dictate.
    /// Those words are real dictation and throwing them away is the difference
    /// between "say the phrase, wait for the chime, then speak" and simply speaking.
    /// </summary>
    public static string Remainder(string transcript, string phrase)
    {
        int end = MatchEnd(transcript, phrase);
        if (end < 0) return "";

        var tokens = StopKeyword.Tokenise(transcript);
        if (end + 1 >= tokens.Count) return "";

        int cut = tokens[end + 1].Start;
        return (transcript ?? "").Substring(cut).Trim();
    }
}
