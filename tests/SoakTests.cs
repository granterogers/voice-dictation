using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace VoiceDictation.Tests;

/// <summary>
/// The same invariants over tens of thousands of generated transcripts, in one test.
///
/// Deliberately not a [Theory] with one case per seed: at this volume that floods the
/// runner and stops at the first failure per case, which tells you one seed broke
/// rather than which RULE broke. This collects every violation first and reports them
/// grouped, so a single run says "117 failures, all the same shape" - which is what
/// turns a list of failing seeds into a diagnosis.
/// </summary>
public class SoakTests
{
    private const int Seeds = 25_000;

    private readonly ITestOutputHelper _out;
    public SoakTests(ITestOutputHelper output) => _out = output;

    private static string[] Words(string s) =>
        Regex.Matches(s ?? "", @"[A-Za-z0-9']+").Select(m => m.Value.ToLowerInvariant()).ToArray();

    [Fact]
    public void Soak()
    {
        var failures = new List<(string Rule, int Seed, string Detail)>();
        var allowedLoss = new[] { "right", "okay", "blank", "audio", "beep", "ok", "alright" };

        for (int seed = 1; seed <= Seeds; seed++)
        {
            var c = TranscriptFuzzer.BuildCase(seed);
            string actual;
            try
            {
                actual = MessageFormatter.EnforceMessageStructure(c.Text);
            }
            catch (Exception ex)
            {
                failures.Add(("throws", seed, $"{ex.GetType().Name}: {ex.Message}"));
                continue;
            }

            void Fail(string rule, string detail) => failures.Add((rule, seed, detail));

            if (Words(c.Text).Length > 0 && string.IsNullOrWhiteSpace(actual))
                Fail("empties-message", c.Text);

            if (MessageFormatter.EnforceMessageStructure(actual) != actual)
                Fail("not-idempotent", $"{c.Text}\n -> {actual}");

            if (actual.Contains(">>") || actual.Contains("BLANK_AUDIO") || actual.Contains("BEEP"))
                Fail("artifact-survived", actual);

            if (actual.Contains("  ") || actual.Contains(" ,") || actual.Contains("\n\n\n")
                || actual != actual.Trim())
                Fail("untidy", actual.Replace("\n", "\\n"));

            var before = Words(c.Text);
            var after = Words(actual);
            var missing = before.GroupBy(w => w)
                .Where(g => after.Count(w => w == g.Key) < g.Count())
                .Select(g => g.Key).Where(w => !allowedLoss.Contains(w)).ToArray();
            if (missing.Length > 0)
                Fail("word-lost", $"{string.Join(",", missing)} | {c.Text}");

            if (c.Greeting.Length > 0)
            {
                var first = actual.Split("\n\n")[0];
                if (first.Length > 40 || !first.TrimEnd().EndsWith(","))
                    Fail("greeting-not-split", $"{c.Text}\n -> {actual}");
            }

            // Every body paragraph is a finished sentence. Peeling a sign-off off a
            // run-on ("...can you let Danny know cheers.") used to leave the body
            // without its full stop - a flaw the other invariants all missed, because
            // tidiness and word-count say nothing about terminal punctuation.
            var blocks = actual.Split("\n\n");
            for (int b = 0; b < blocks.Length; b++)
            {
                var block = blocks[b];
                if (block.Contains('\n')) continue;              // sign-off + name
                if (b == 0 && block.TrimEnd().EndsWith(",")) continue;  // greeting
                // A full stop is only added to a letter - see the note in
                // MessageFormatter. A bare fragment keeps the punctuation it was
                // dictated with, so only a dangling comma is a violation here.
                bool isLetter = c.Greeting.Length > 0 || c.SignOff.Length > 0;
                if (!isLetter)
                {
                    if (block.TrimEnd().EndsWith(","))
                        Fail("dangling-comma", $"{c.Text}\n -> {actual}");
                    continue;
                }
                if (block.Length > 0 && !".!?".Contains(block[block.Length - 1]))
                    Fail("unterminated-paragraph", $"{c.Text}\n -> {actual}");
            }

            if (c.SignOff.Length > 0)
            {
                var last = actual.Split("\n\n").Last();
                if (!last.StartsWith(c.SignOff, StringComparison.OrdinalIgnoreCase))
                    Fail("signoff-not-split", $"{c.Text}\n -> {actual}");
            }
        }

        if (failures.Count > 0)
        {
            var grouped = failures.GroupBy(f => f.Rule).OrderByDescending(g => g.Count());
            var report = string.Join("\n\n", grouped.Select(g =>
                $"### {g.Key}: {g.Count()} of {Seeds}\n"
                + string.Join("\n", g.Take(3).Select(f => $"  seed {f.Seed}: {f.Detail}"))));
            _out.WriteLine(report);
            Assert.Fail($"{failures.Count} invariant violations over {Seeds} transcripts:\n\n{report}");
        }
    }
}
