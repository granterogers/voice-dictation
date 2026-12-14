using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using VoiceDictation.Tests;
using Whisper.net.Ggml;

namespace VoiceDictation.Stress;

/// <summary>
/// Speaks the corpus, transcribes it with the app's own Whisper, formats it with the
/// app's own formatter, and reports what broke.
///
/// Exits non-zero on an invariant violation, so a build agent fails on it. It does NOT
/// fail on a mis-hearing: no formatter can restore a word the recogniser never heard,
/// so word accuracy is reported as a number to watch rather than asserted. Asserting
/// it would make the suite fail for a reason nothing in this repo can fix, and a suite
/// that cries wolf gets ignored.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Contains("--bench")) return await Bench.Run(args);

        var model = args.Contains("--small") ? GgmlType.SmallEn : GgmlType.Base;
        int rounds = 1;
        var roundsArg = args.FirstOrDefault(a => a.StartsWith("--rounds="));
        if (roundsArg is not null) int.TryParse(roundsArg.Split('=')[1], out rounds);

        Console.WriteLine($"Stress: {StressCorpus.All.Count} utterances x {rounds} round(s), model {model}");

        if (!LocalWhisper.IsInstalled(model))
        {
            Console.WriteLine($"Downloading {model}...");
            var ok = await LocalWhisper.EnsureInstalled(model);
            if (!ok) { Console.Error.WriteLine("model download failed"); return 2; }
        }

        using var synth = new Synthesizer();
        Console.WriteLine($"Voices: {string.Join(", ", synth.Voices)}");

        var violations = new List<string>();
        var accuracies = new List<double>();
        var slowest = new List<(long Ms, string What)>();
        int spoken = 0;

        for (int round = 0; round < rounds; round++)
        {
            foreach (var entry in StressCorpus.All)
            {
                // Vary voice and tempo across the corpus so the suite is not a test of
                // one accent at one speed.
                var voice = synth.Voices[spoken % synth.Voices.Count];
                var rate = (spoken % 3) - 1;          // -1, 0, +1
                spoken++;

                byte[] wav;
                try { wav = synth.Speak(entry.Text, voice, rate); }
                catch (Exception ex)
                {
                    violations.Add($"[synth] {entry.Category}: {ex.Message}");
                    continue;
                }

                var sw = Stopwatch.StartNew();
                string raw;
                try { raw = await LocalWhisper.Transcribe(model, wav); }
                catch (Exception ex)
                {
                    violations.Add($"[transcribe] {entry.Category}: {ex.GetType().Name} {ex.Message}");
                    continue;
                }
                sw.Stop();
                slowest.Add((sw.ElapsedMilliseconds, $"{entry.Category} ({Words(entry.Text).Length}w)"));

                string formatted;
                try { formatted = MessageFormatter.EnforceMessageStructure(raw); }
                catch (Exception ex)
                {
                    violations.Add($"[format] {entry.Category}: {ex.GetType().Name} {ex.Message}\n  raw: {raw}");
                    continue;
                }

                violations.AddRange(Check(entry, raw, formatted).Select(v => $"[{entry.Category}/{voice}] {v}"));
                accuracies.Add(Accuracy(entry.Text, raw));
            }
        }

        Report(violations, accuracies, slowest);
        return violations.Count == 0 ? 0 : 1;
    }

    private static string[] Words(string s) =>
        Regex.Matches(s ?? "", @"[A-Za-z0-9']+").Select(m => m.Value.ToLowerInvariant()).ToArray();

    /// <summary>
    /// The invariants, applied to text that came back through real audio. These are the
    /// app's own guarantees, so a failure here is a bug in this repo even though the
    /// input came from a recogniser.
    /// </summary>
    private static IEnumerable<string> Check(StressCorpus.Entry entry, string raw, string formatted)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            yield return "transcribed to nothing";
            yield break;
        }

        if (string.IsNullOrWhiteSpace(formatted))
            yield return $"formatting emptied a non-empty transcript\n  raw: {raw}";

        if (MessageFormatter.EnforceMessageStructure(formatted) != formatted)
            yield return $"not idempotent\n  raw: {raw}\n  out: {formatted}";

        foreach (var artifact in new[] { ">>", "BLANK_AUDIO", "[BEEP]", "[MUSIC]", "[SOUND]" })
            if (formatted.Contains(artifact))
                yield return $"artifact \"{artifact}\" reached the output\n  out: {formatted}";

        if (formatted.Contains("  ") || formatted.Contains(" ,") || formatted.Contains("\n\n\n")
            || formatted != formatted.Trim())
            yield return $"untidy whitespace\n  out: {formatted.Replace("\n", "\\n")}";

        // Whisper's stock hallucination on near-silence. It must never reach a paste.
        if (formatted.Any(ch => ch >= 0x3000))
            yield return $"non-Latin hallucination reached the output\n  out: {formatted}";

        // The formatter may re-space and re-paragraph a transcript. It may not delete
        // from it - that is a bug in this repo regardless of what was transcribed.
        var lost = Words(raw).GroupBy(w => w)
            .Where(g => Words(formatted).Count(w => w == g.Key) < g.Count())
            .Select(g => g.Key)
            .Where(w => w is not ("right" or "okay" or "ok" or "alright"))
            .ToArray();
        if (lost.Length > 0)
            yield return $"formatter dropped {string.Join(", ", lost)}\n  raw: {raw}\n  out: {formatted}";
    }

    /// <summary>Fraction of spoken words that survived into the transcript.</summary>
    private static double Accuracy(string spoken, string heard)
    {
        var want = Words(spoken);
        if (want.Length == 0) return 1;
        var got = Words(heard).ToList();
        int hit = 0;
        foreach (var w in want) if (got.Remove(w)) hit++;
        return (double)hit / want.Length;
    }

    private static void Report(List<string> violations, List<double> accuracies,
                               List<(long Ms, string What)> slowest)
    {
        Console.WriteLine();
        if (accuracies.Count > 0)
        {
            var sorted = accuracies.OrderBy(a => a).ToList();
            Console.WriteLine($"Word accuracy  median {sorted[sorted.Count / 2]:P0}"
                + $"  worst {sorted[0]:P0}  (reported, not asserted - a mis-hearing is not a bug here)");
        }
        if (slowest.Count > 0)
        {
            var top = slowest.OrderByDescending(s => s.Ms).Take(3);
            Console.WriteLine("Slowest transcriptions: "
                + string.Join(", ", top.Select(t => $"{t.What} {t.Ms}ms")));
        }

        Console.WriteLine();
        if (violations.Count == 0)
        {
            Console.WriteLine("No invariant violations.");
            return;
        }

        Console.WriteLine($"{violations.Count} INVARIANT VIOLATION(S):");
        foreach (var v in violations.Take(40)) Console.WriteLine("  - " + v);
        if (violations.Count > 40) Console.WriteLine($"  ... and {violations.Count - 40} more");
    }
}
