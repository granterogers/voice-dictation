using System.Collections.Generic;

namespace VoiceDictation;

// ============================================================================
// The cleanup request, shared by the cloud and local paths.
//
// The examples are sent as real user/assistant turns rather than described in
// the system prompt. Measured against gemma-4-E4B on a local llama-server, with
// the same model and machine:
//
//   rules written out in the system prompt   2177ms   rejected
//   the same rules shown as turns             175ms   accepted
//                                             839ms   accepted
//                                             500ms   accepted
//
// The old prompt numbered its rules, and a small instruct model reads a numbered
// procedure as something to work THROUGH: it replied "The user wants me to clean
// up a dictation transcript. 1. Identify Greeting/Sign-off..." and ran out of
// tokens before producing any cleaned text at all. There was never an answer for
// the plausibility guard to accept, which is why cleanup was being discarded
// roughly seven times in ten.
//
// Shown as turns, the same information reads as a pattern to continue, and the
// model emits the cleaned text directly. The speed-up is a side effect: it stops
// generating hundreds of characters of reasoning nobody wanted.
//
// Turns were necessary but not sufficient. The model still narrates once the
// input passes roughly 300 characters, whatever the prompt says - shortening the
// instruction, removing it entirely and repeating it in the final turn were all
// measured, and all narrated on a 429-character input. What controls it is the
// size of the input, so the transcript is cleaned in pieces that stay under the
// cliff: see MessageFormatter.SplitForCleanup.
//
// The system prompt is therefore one imperative line. The layout rules it used to
// carry were doing no work - the model ignored them on long input and had already
// obeyed the examples on short input - while adding a procedure for it to read as
// a checklist. Layout is enforced by MessageFormatter.EnforceMessageStructure.
//
// What belongs here, and what does not: the model decides meaning - grammar,
// wording, and WHERE a paragraph break belongs. MessageFormatter then enforces
// the mechanical structure (blank lines, capitalisation, spacing) and checks the
// result is plausible. Examples teach; they are not relied on for correctness.
// ============================================================================
internal static class CleanupPrompt
{
    /// <summary>
    /// The default instruction. Deliberately short and imperative - no numbered
    /// steps, nothing that invites the model to reason out loud. The worked
    /// examples below carry the formatting rules instead.
    /// </summary>
    /// The "keep every word" clause is load-bearing and was learned the hard way.
    /// A first attempt at this one-liner left it out, and the model began quietly
    /// deleting phrases it judged to be filler - "we got there in the end" came back
    /// as "we got there", identically at temperature 0, cold and warm. The guard did
    /// not catch it either: losing three words of twenty-three is well inside the
    /// retention threshold, which exists to catch narration, not quiet edits.
    /// Restoring the clause fixed it on every run and cost no speed.
    /// The clause was later found to be too strong. Holding every word also held
    /// every false start, every "so, anyway", and every tangled clause the speaker
    /// self-corrected mid-sentence - so the output stayed recognisably a transcript
    /// rather than becoming the written message the speaker meant.
    ///
    /// What the clause was actually protecting was CONTENT, not wording. So it now
    /// says that: facts, names, numbers and requests must survive, while the speech
    /// around them may be repaired. The retention guard still backstops it.
    public const string DefaultSystemPrompt =
        "Rewrite dictated speech as the clean written message the speaker meant. "
        + "Fix punctuation, capitalisation, grammar and agreement. Remove filler, "
        + "false starts and repeated words, and untangle sentences the speaker "
        + "restarted. Keep every fact, name, number, question and request - never "
        + "drop, summarise or invent content. Reply with the rewritten text only.";

    /// <summary>
    /// Fragments that identify a superseded default, so an installed copy can be
    /// recognised and migrated. A prompt the user has written themselves matches
    /// none of these and is left alone.
    ///
    /// Both entries are prompts that caused the narration described above: the
    /// first numbered its examples, the second spelled out the layout rules in
    /// prose. Measured on the same 429-character input, the second still narrated
    /// where the one-liner above did not.
    /// </summary>
    public static readonly string[] LegacyPromptMarkers =
    {
        "Example 1 input:",
        "Lay it out like a written message:",
        // The first one-liner. Narration-resistant, but it dropped the instruction
        // to keep the speaker's words and the model started deleting phrases.
        "Rewrite dictated speech as clean written text. Reply with the rewritten text only.",
        // The over-corrected successor: "keep every word" held the disfluencies too,
        // so output read as a tidied transcript rather than a written message.
        "and grammar only - keep every word the speaker said.",
    };

    /// <summary>Kept for compatibility with existing callers and tests.</summary>
    public const string LegacyPromptMarker = "Example 1 input:";

    // Four pairs, each teaching something the others do not:
    //   1. greeting and sign-off onto their own lines
    //   2. no greeting, and a body that must still be split at a change of subject
    //   3. a long technical dictation: several paragraphs, terms left intact
    //   4. a short remark that must NOT be split or dressed up
    private static readonly (string User, string Assistant)[] Examples =
    {
        ("hi sergio thanks for reaching out if you could kindly provide me a phone number "
         + "to reach you I will give you a call best wishes",

         "Hi Sergio,\n\nThanks for reaching out. If you could kindly provide me a phone "
         + "number to reach you, I will give you a call.\n\nBest wishes."),

        ("so I went back through the sawing numbers this morning and the panel yield is "
         + "lower than we quoted but I think that is down to the grain matching so what I "
         + "would suggest is we revisit the template patterns before the next run",

         "So I went back through the sawing numbers this morning, and the panel yield is "
         + "lower than we quoted. I think that is down to the grain matching.\n\n"
         + "What I would suggest is that we revisit the template patterns before the next run."),

        ("hi dylan thanks for your patience while I looked over this yes so if you're using "
         + "the default saw optimizer then that should by default include perfect graining so "
         + "you shouldn't really need to use the cut right template pattern names but if you "
         + "really feel like you have to then what you need to do is within the processing "
         + "station settings you need to switch from microvellum sawing optimizer to the cut "
         + "right ASCII option thereafter you should be able to drag across the template "
         + "patterns you wish",

         "Hi Dylan,\n\nThanks for your patience while I looked over this. Yes, if you're "
         + "using the default saw optimizer, that should by default include perfect graining, "
         + "so you shouldn't really need to use the Cut Right template pattern names.\n\n"
         + "But if you really feel like you have to, within the processing station settings "
         + "you need to switch from the Microvellum sawing optimizer to the Cut Right ASCII "
         + "option.\n\nThereafter, you should be able to drag across the template patterns "
         + "you wish."),

        // 5. Real dictation, with the things speech does and writing does not:
        //    a restarted sentence, a stray "anyway", and an agreement error. The
        //    facts all survive; the stumbling does not.
        ("anyway hope you are doing well I had a nice weekend I was informed that you "
         + "may possibly have been checking the wrong email address anyway so you're "
         + "adding both to this case let me know how you're getting on with the crashing",

         "Hope you are doing well, and that you had a nice weekend.\n\nI was informed "
         + "that you may have been checking the wrong email address, so I have added "
         + "both to this case.\n\nLet me know how you are getting on with the crashing."),

        ("waiting for customer info", "Waiting for customer info."),
    };

    /// <summary>
    /// The full message array for a chat completion: the instruction, the worked
    /// examples as turns, then the text to clean.
    /// </summary>
    public static object[] BuildMessages(string systemPrompt, string text)
    {
        var messages = new List<object>
        {
            new { role = "system", content = systemPrompt },
        };

        foreach (var (user, assistant) in Examples)
        {
            messages.Add(new { role = "user", content = user });
            messages.Add(new { role = "assistant", content = assistant });
        }

        messages.Add(new { role = "user", content = text });
        return messages.ToArray();
    }
}
