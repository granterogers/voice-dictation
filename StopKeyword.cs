using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

// ============================================================================
// Spoken stop command
//
// Say a chosen word - "transcribe" by default - and dictation finishes there and
// then, instead of waiting out the silence timeout. The word is a COMMAND, not
// content, so it must never reach the clipboard.
//
// Two things make this harder than a string search.
//
// 1. The word is ordinary English. "Can you transcribe that for me" is dictation,
//    not an instruction, and cutting the user off mid-sentence is worse than not
//    having the feature at all. Which occurrences count is decided by
//    IsCommandPosition below.
//
// 2. It must be stripped from the FINAL transcript as well as the preview. The
//    preview and the final pass are separate transcriptions of the same audio and
//    they disagree about punctuation and casing - "transcribe", "Transcribe." and
//    "transcribe," are all the same spoken word - so stripping has to work on the
//    word, not on the exact string that triggered the stop.
//
// Kept free of WinForms, NAudio and network dependencies, like MessageFormatter,
// so the test project can compile this exact source file.
// ============================================================================
internal static class StopKeyword
{
    public const string DefaultKeyword = "transcribe";

    /// <summary>
    /// A word as spoken, with the punctuation the recogniser attached to it removed.
    /// "Transcribe." and "transcribe," are the same word; the apostrophe is kept so
    /// "that's" does not become two words.
    /// </summary>
    internal static string Normalise(string word) =>
        Regex.Replace(word ?? "", @"[^\p{L}\p{N}']", "").ToLowerInvariant();

    /// <summary>
    /// Splits a transcript into words, keeping each word's position in the original
    /// string so a match can be cut out without disturbing anything else.
    /// </summary>
    internal static List<(string Word, int Start, int Length)> Tokenise(string text)
    {
        var result = new List<(string, int, int)>();
        foreach (Match m in Regex.Matches(text ?? "", @"\S+"))
            result.Add((Normalise(m.Value), m.Index, m.Length));
        return result;
    }

    /// <summary>
    /// The index of the word that should end dictation, or -1 if the keyword was not
    /// spoken as a command. Only the LAST occurrence is considered: an earlier one is
    /// either content or a command the user has already spoken past.
    /// </summary>
    public static int FindCommand(string transcript, string keyword)
        => FindCommandSpan(transcript, keyword).Start;

    /// <summary>
    /// The span of words forming the stop command, or (-1, -1) if it was not spoken
    /// as one. A multi-word phrase - "end dictation" - is one command, and removing
    /// only its last word would leave "end" in the message.
    ///
    /// The words must be CONSECUTIVE here, unlike WakeWord, which tolerates a filler
    /// between them. The two fail in opposite directions: a wake phrase that misses
    /// costs a repeat, while a stop phrase that fires on "...we should end dictation
    /// of these meetings" truncates a message the user then has to retype. Strictness
    /// belongs on the side where a mistake destroys work.
    /// </summary>
    public static (int Start, int End) FindCommandSpan(string transcript, string keyword)
    {
        if (string.IsNullOrWhiteSpace(transcript) || string.IsNullOrWhiteSpace(keyword))
            return (-1, -1);

        var words = Tokenise(transcript);
        var target = (keyword ?? "")
            .Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalise)
            .Where(w => w.Length > 0)
            .ToList();

        if (target.Count == 0 || words.Count < target.Count) return (-1, -1);

        // Anchored at the very end, for the reason IsCommandPosition gives. For a
        // one-word keyword this is exactly the old behaviour: scanning backwards for
        // the last occurrence and requiring it to be the final word is the same test.
        int start = words.Count - target.Count;
        for (int k = 0; k < target.Count; k++)
            if (words[start + k].Word != target[k]) return (-1, -1);

        if (!IsCommandPosition(words, words.Count - 1)) return (-1, -1);
        return (start, words.Count - 1);
    }

    /// <summary>
    /// Whether the keyword at <paramref name="index"/> was meant as a command rather
    /// than as part of what the user was dictating.
    /// </summary>
    /// <param name="words">Every word of the transcript, normalised, in order.</param>
    /// <param name="index">Position of the keyword under consideration.</param>
    internal static bool IsCommandPosition(
        IReadOnlyList<(string Word, int Start, int Length)> words, int index)
    {
        // Only the very last word counts.
        //
        // The keyword is ordinary English, and cutting someone off mid-sentence is
        // worse than the feature not existing: "can you transcribe that for me" must
        // never end a recording. Anchoring to the final word cannot false-positive,
        // because anything the speaker says afterwards displaces it.
        //
        // The cost is the opposite error - a stray word appended by the recogniser
        // ("transcribe it", "transcribe." heard as two tokens) stops it firing, and
        // the user falls back to the silence timeout. That is a missed convenience
        // rather than a mangled message, which is the right way round to fail.
        //
        // Loosening this to the last two or three words would fire more often and
        // eventually trigger on "...I asked him to transcribe it". If that trade
        // looks worth making, the tests in StopKeywordTests encode both sides of it.
        return index == words.Count - 1;
    }

    /// <summary>
    /// Removes the command word from a transcript, leaving the rest untouched.
    /// Returns the text unchanged when the keyword was not spoken as a command, so
    /// this is safe to run over every transcript.
    /// </summary>
    public static string Strip(string transcript, string keyword)
    {
        if (string.IsNullOrEmpty(transcript)) return transcript;

        var (first, last) = FindCommandSpan(transcript, keyword);
        if (first < 0) return transcript;

        var words = Tokenise(transcript);
        int start = words[first].Start;
        int end = words[last].Start + words[last].Length;

        var before = transcript.Substring(0, start).TrimEnd();
        var after = transcript.Substring(end).TrimStart();

        // The recogniser attaches the sentence's punctuation to the command word
        // ("...for the install transcribe."), so removing the word takes the full stop
        // with it. Put one back rather than leave the sentence hanging.
        if (after.Length == 0)
        {
            if (before.Length > 0 && !".!?".Contains(before[before.Length - 1]))
            {
                if (before.EndsWith(",", StringComparison.Ordinal))
                    before = before.Substring(0, before.Length - 1).TrimEnd();
                before += ".";
            }
            return before;
        }

        return before.Length == 0 ? after : before + " " + after;
    }
}
