using System;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace VoiceDictation.Tests;

/// <summary>
/// The same invariants as FormatterInvariantTests, but over generated transcripts
/// rather than a hand-written corpus. A failure prints its seed; replaying that seed
/// through TranscriptFuzzer.Build reproduces the exact input.
/// </summary>
public class FuzzInvariantTests
{
    private const int Cases = 400;

    private static string Format(string s) => MessageFormatter.EnforceMessageStructure(s);

    private static string[] Words(string s) =>
        Regex.Matches(s ?? "", @"[A-Za-z0-9']+").Select(m => m.Value.ToLowerInvariant()).ToArray();

    public static System.Collections.Generic.IEnumerable<object[]> Seeds() =>
        TranscriptFuzzer.Seeds(Cases);

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Never_throws(int seed)
    {
        var input = TranscriptFuzzer.Build(seed);
        var ex = Record.Exception(() => Format(input));
        Assert.True(ex is null, $"seed {seed} threw {ex?.GetType().Name}\n{input}");
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Is_idempotent(int seed)
    {
        var input = TranscriptFuzzer.Build(seed);
        var once = Format(input);
        var twice = Format(once);
        Assert.True(once == twice,
            $"seed {seed} not idempotent\n--- in ---\n{input}\n--- once ---\n{once}\n--- twice ---\n{twice}");
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Loses_no_content_words(int seed)
    {
        var input = TranscriptFuzzer.Build(seed);
        var before = Words(input);
        var after = Words(Format(input));

        // Markers folded into a salutation, and artifacts, are removed by design.
        var allowed = new[] { "right", "okay", "blank", "audio", "beep" };

        var missing = before.GroupBy(w => w)
            .Where(g => after.Count(w => w == g.Key) < g.Count())
            .Select(g => g.Key)
            .Where(w => !allowed.Contains(w))
            .ToArray();

        Assert.True(missing.Length == 0,
            $"seed {seed} lost: {string.Join(", ", missing)}\n--- in ---\n{input}\n--- out ---\n{Format(input)}");
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Emits_no_artifact_and_no_untidy_whitespace(int seed)
    {
        var input = TranscriptFuzzer.Build(seed);
        var actual = Format(input);

        Assert.DoesNotContain(">>", actual);
        Assert.DoesNotContain("BLANK_AUDIO", actual);
        Assert.DoesNotContain("BEEP", actual);
        Assert.DoesNotContain("  ", actual);
        Assert.DoesNotContain(" ,", actual);
        Assert.DoesNotContain("\n\n\n", actual);
        Assert.Equal(actual.Trim(), actual);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_greeting_gets_a_line_of_its_own(int seed)
    {
        // The hard requirement. Layout must hold whatever the body looks like and
        // whatever the cleanup model did or did not do.
        var c = TranscriptFuzzer.BuildCase(seed);
        if (c.Greeting.Length == 0) return;

        var actual = MessageFormatter.EnforceMessageStructure(c.Text);
        var firstBlock = actual.Split("\n\n")[0];

        Assert.True(firstBlock.Length <= 40 && firstBlock.TrimEnd().EndsWith(","),
            $"seed {seed}: greeting \"{c.Greeting}\" did not get its own line\n"
            + $"--- in ---\n{c.Text}\n--- out ---\n{actual}");
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_sign_off_gets_a_line_of_its_own(int seed)
    {
        var c = TranscriptFuzzer.BuildCase(seed);
        if (c.SignOff.Length == 0) return;

        var actual = MessageFormatter.EnforceMessageStructure(c.Text);
        var lastBlock = actual.Split("\n\n").Last();

        Assert.True(lastBlock.StartsWith(c.SignOff, StringComparison.OrdinalIgnoreCase),
            $"seed {seed}: sign-off \"{c.SignOff}\" did not get its own line\n"
            + $"--- in ---\n{c.Text}\n--- out ---\n{actual}");
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Never_empties_a_message(int seed)
    {
        var input = TranscriptFuzzer.Build(seed);
        if (Words(input).Length == 0) return;
        Assert.False(string.IsNullOrWhiteSpace(Format(input)), $"seed {seed} emptied:\n{input}");
    }
}
