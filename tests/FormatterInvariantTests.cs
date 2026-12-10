using System;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace VoiceDictation.Tests;

/// <summary>
/// Properties that must hold for EVERY dictation, not just the ones someone thought
/// to write a case for.
///
/// The bugs this project has shipped were all of this kind: a rule that worked on the
/// examples in front of it and failed on the next message. An example test proves one
/// input works; an invariant proves a whole class of inputs cannot break. Run across
/// StressCorpus, these cover every shape the app has actually choked on.
/// </summary>
public class FormatterInvariantTests
{
    private static string Format(string s) => MessageFormatter.EnforceMessageStructure(s);

    private static string[] Words(string s) =>
        Regex.Matches(s ?? "", @"[A-Za-z0-9']+").Select(m => m.Value.ToLowerInvariant()).ToArray();

    [Theory]
    [MemberData(nameof(StressCorpus.AsTheoryData), MemberType = typeof(StressCorpus))]
    public void Never_throws_and_never_empties_a_message(string category, string text)
    {
        var actual = Format(text);
        Assert.False(string.IsNullOrWhiteSpace(actual),
            $"[{category}] formatting emptied the message");
    }

    [Theory]
    [MemberData(nameof(StressCorpus.AsTheoryData), MemberType = typeof(StressCorpus))]
    public void No_word_is_lost(string category, string text)
    {
        // The formatter may re-space, re-case and re-paragraph. It may not delete what
        // the user said. StripTrailingCommentary once silently discarded everything
        // after a line beginning "Let me know", and nothing caught it.
        var before = Words(text);
        var after = Words(Format(text));

        var missing = before.GroupBy(w => w)
            .Where(g => after.Count(w => w == g.Key) < g.Count())
            .Select(g => g.Key)
            .Where(w => w != "right" && w != "okay")   // a marker is folded into the salutation
            .ToArray();

        Assert.True(missing.Length == 0,
            $"[{category}] lost: {string.Join(", ", missing)}\n{Format(text)}");
    }

    [Theory]
    [MemberData(nameof(StressCorpus.AsTheoryData), MemberType = typeof(StressCorpus))]
    public void Formatting_is_idempotent(string category, string text)
    {
        // The output is re-formatted every time a preview updates, so a rule that
        // changes its own output keeps changing it - the preview flickers and the
        // final paste differs from what was on screen.
        var once = Format(text);
        var twice = Format(once);
        Assert.True(once == twice,
            $"[{category}] not idempotent\n--- once ---\n{once}\n--- twice ---\n{twice}");
    }

    [Theory]
    [MemberData(nameof(StressCorpus.AsTheoryData), MemberType = typeof(StressCorpus))]
    public void No_transcription_artifact_survives(string category, string text)
    {
        // Whisper emits ">>" for a change of speaker and bracketed labels for sounds.
        // Both have reached the clipboard.
        var actual = Format(">> " + text + " [BLANK_AUDIO]");
        Assert.DoesNotContain(">>", actual);
        Assert.DoesNotContain("BLANK_AUDIO", actual);
    }

    [Theory]
    [MemberData(nameof(StressCorpus.AsTheoryData), MemberType = typeof(StressCorpus))]
    public void No_paragraph_runs_longer_than_the_rule_allows(string category, string text)
    {
        foreach (var para in Format(text).Split("\n\n"))
        {
            // The sign-off block is "Thanks,\nGrant" and is not a body paragraph.
            if (para.Contains('\n')) continue;
            var sentences = Regex.Split(para, @"(?<!\b[A-Za-z]\.)(?<=[.!?])\s+")
                .Where(s => s.Trim().Length > 0).Count();
            Assert.True(sentences <= 3,
                $"[{category}] paragraph of {sentences} sentences:\n{para}");
        }
    }

    [Theory]
    [MemberData(nameof(StressCorpus.AsTheoryData), MemberType = typeof(StressCorpus))]
    public void Output_is_tidy(string category, string text)
    {
        var actual = Format(text);
        Assert.DoesNotContain("  ", actual);           // no double spaces
        Assert.DoesNotContain(" ,", actual);
        Assert.DoesNotContain(" .", actual);
        Assert.DoesNotContain("\n\n\n", actual);       // no blank-line runs
        Assert.Equal(actual.Trim(), actual);           // no leading/trailing space
    }

    [Theory]
    [MemberData(nameof(StressCorpus.AsTheoryData), MemberType = typeof(StressCorpus))]
    public void A_message_starts_with_a_capital(string category, string text)
    {
        var actual = Format(text);
        var first = actual.FirstOrDefault(char.IsLetter);
        if (first != default)
            Assert.True(char.IsUpper(first), $"[{category}] starts lower case:\n{actual}");
    }

    [Theory]
    [MemberData(nameof(StressCorpus.AsTheoryData), MemberType = typeof(StressCorpus))]
    public void Whitespace_only_differences_in_input_do_not_change_the_output(
        string category, string text)
    {
        // Dictation arrives with irregular spacing depending on how previews were
        // stitched together. The result must not depend on it.
        var spaced = Regex.Replace(text, @"\s+", "   ");
        Assert.Equal(Format(text), Format(spaced));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\n")]
    [InlineData(".")]
    [InlineData("...")]
    [InlineData(">>")]
    [InlineData("[BLANK_AUDIO]")]
    public void Degenerate_input_does_not_throw(string text)
    {
        var ex = Record.Exception(() => Format(text));
        Assert.Null(ex);
    }
}
