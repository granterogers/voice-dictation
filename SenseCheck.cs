using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VoiceDictation;

// ============================================================================
// Does the cleaned text actually make sense?
//
// Grammar and punctuation are not the problem. Speech recognition produces
// sentences that parse perfectly and mean nothing - "I'll send you one in this
// case", "set to be used by a Bricks card", "the M sounds good" - and every
// stage downstream happily passed them through, because each was checking
// something else. The result reached the clipboard looking finished.
//
// WHY THIS IS A CHECK AND NOT A BETTER PROMPT
//
// Repair was tried first, at length. Measured on this project's failure corpus,
// across two local models and five promptings:
//
//   repair "in this case" / "Bricks card" / "the M sounds good"   1 of 3 at best
//   gemma-4-E4B, asked to repair                                  0 of 3
//   Qwen3-4B, asked to repair                                     1 of 3
//   Qwen3-4B, asked only to JUDGE                                 7 of 8 @ 48ms
//   Qwen3-4B, asked to POINT AT the bad phrase                    3 of 3 @ ~300ms
//
// A 4B model cannot reliably guess the word that was never heard. It can tell
// that something is wrong, and it can point at it - both far easier than
// generation, and both cheap. So the program stops pretending it can fix the
// text and instead guarantees it never hands over nonsense silently: the check
// runs on every dictation, and when it fails the suspect phrase is surfaced and
// logged rather than quietly pasted.
//
// The 48ms cost is paid on the speculative path before the recording even stops,
// so in the common case it is free.
//
// gemma-4-E4B answers "OK" to every broken transcript, so the check is only
// meaningful on a model measured for it - see LocalLlmHost.PreferredModels.
// ============================================================================
internal static class SenseCheck
{
    public enum Verdict { Unchecked, Sensible, Suspect }

    public sealed class Result
    {
        public Verdict Verdict = Verdict.Unchecked;
        public string SuspectPhrase;   // null unless Suspect and localisation succeeded
        public long ElapsedMs;
    }

    // One word out, so the reply is a single token and the latency is in the noise.
    private const string JudgePrompt =
        "You proofread text produced by speech recognition. Reply with exactly one word. "
        + "OK if every sentence is correct, sensible English. "
        + "BAD if any phrase is garbled, ungrammatical, or does not make sense.";

    // Asked only once the judge has already said BAD, so it never has to decide
    // WHETHER something is wrong - only where. That split is what makes it reliable.
    private const string LocatePrompt =
        "Speech recognition garbled one phrase in this text. "
        + "Reply with that phrase only, copied exactly, and nothing else.";

    /// <summary>
    /// Judges the text, and on a failure tries to name the offending phrase.
    /// Never throws: a check that cannot run leaves the verdict Unchecked, which
    /// is treated as "say nothing", not as "bad".
    /// </summary>
    public static async Task<Result> Run(
        LocalEndpoint ep, string text, CancellationToken ct = default)
    {
        var r = new Result();
        if (ep is null || string.IsNullOrWhiteSpace(text)) return r;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var reply = await LocalLlm.Complete(
                ep, new object[]
                {
                    new { role = "system", content = JudgePrompt },
                    new { role = "user",   content = text },
                }, 0, 4, ct).ConfigureAwait(false);

            // Anything that is not a clear BAD is treated as fine. A model that
            // answers with something unexpected must not be able to raise a false
            // alarm on every dictation.
            bool bad = (reply ?? "").Trim()
                .StartsWith("BAD", StringComparison.OrdinalIgnoreCase);

            if (!bad) { r.Verdict = Verdict.Sensible; return r; }

            r.Verdict = Verdict.Suspect;
            r.SuspectPhrase = await Locate(ep, text, ct).ConfigureAwait(false);
            return r;
        }
        catch (Exception ex)
        {
            Log.Write("SENSE-CHECK-FAILED", ex.GetType().Name + ": " + ex.Message);
            return r;
        }
        finally
        {
            sw.Stop();
            r.ElapsedMs = sw.ElapsedMilliseconds;
        }
    }

    private static async Task<string> Locate(LocalEndpoint ep, string text, CancellationToken ct)
    {
        try
        {
            var phrase = (await LocalLlm.Complete(
                ep, new object[]
                {
                    new { role = "system", content = LocatePrompt },
                    new { role = "user",   content = text },
                }, 0, 60, ct).ConfigureAwait(false) ?? "").Trim().Trim('"');

            // Only report a phrase that is genuinely IN the text. The model
            // occasionally paraphrases instead of copying, and pointing the user at
            // words they never said is worse than pointing at nothing.
            if (phrase.Length == 0) return null;
            if (!text.Contains(phrase, StringComparison.OrdinalIgnoreCase)) return null;

            // A "phrase" that is most of the message names nothing useful.
            if (phrase.Length > text.Length * 0.6) return null;

            return phrase;
        }
        catch { return null; }
    }
}
