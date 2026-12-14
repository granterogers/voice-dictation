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
    {
        if (string.IsNullOrWhiteSpace(transcript) || string.IsNullOrWhiteSpace(keyword))
            return -1;

        var words = Tokenise(transcript);
        var target = Normalise(keyword);
        if (target.Length == 0) return -1;

        for (int i = words.Count - 1; i >= 0; i--)
        {
            if (words[i].Word != target) continue;
            return IsCommandPosition(words, i) ? i : -1;
        }
        return -1;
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

        int index = FindCommand(transcript, keyword);
        if (index < 0) return transcript;

        var words = Tokenise(transcript);
        var (_, start, length) = words[index];

        var before = transcript.Substring(0, start).TrimEnd();
        var after = transcript.Substring(start + length).TrimStart();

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
