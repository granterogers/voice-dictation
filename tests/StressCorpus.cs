using System.Collections.Generic;
using System.Linq;

namespace VoiceDictation.Tests;

/// <summary>
/// What a person actually dictates, in the shapes that have broken this app.
///
/// Every category here corresponds to a bug that reached the clipboard: the one-word
/// utterance that the cleanup model expanded into a paragraph, the long technical
/// message that made it narrate instead of answer, the run-on sign-off that only got
/// its own line when the model happened to insert one, the speaker marker that was
/// pasted verbatim.
///
/// Used two ways. The invariant tests feed the text straight in, which is fast and
/// deterministic. The stress harness speaks each entry aloud and transcribes it back,
/// which is slow but catches the things only real audio produces - truncation,
/// hallucinated filler on near-silence, and mis-hearings.
/// </summary>
internal static class StressCorpus
{
    internal sealed class Entry
    {
        public string Category;
        public string Text;
        public override string ToString() => $"{Category}: {Text[..System.Math.Min(40, Text.Length)]}";
    }

    private static Entry E(string category, string text) => new() { Category = category, Text = text };

    public static IReadOnlyList<Entry> All { get; } = new[]
    {
        // --- the short end -------------------------------------------------
        // A one-word reply is where "cleanup" is most tempted to invent content,
        // and where a plausibility guard tuned for long text is loosest.
        E("tiny", "Yes."),
        E("tiny", "Approved."),
        E("tiny", "Waiting for customer info."),
        E("tiny", "No, not yet."),
        E("tiny", "Thanks."),

        // --- ordinary messages ---------------------------------------------
        E("short", "Spoke with the client and the issue has not been resolved."),
        E("short", "I have attached the drawings for the island units."),
        E("short", "Can you check whether the hinges arrived this morning."),

        // --- greetings and sign-offs ---------------------------------------
        // Layout is a hard requirement and must not depend on the cleanup model.
        E("greeting", "Hi Sergio, thanks for reaching out. I will call you tomorrow. Best wishes."),
        E("greeting", "Hello Dylan, the panel yield looks low. I will rerun it. Many thanks."),
        E("address", "Right, Justin. We have now adjusted the primary contact as per your request. Do let me know if I can help with anything else, best wishes."),
        E("address", "Okay, Sarah. The order shipped this morning. Thanks a lot."),
        E("signoff-runon", "I will send the revised quote over shortly thanks for your patience best wishes"),

        // --- the long end ---------------------------------------------------
        // Past roughly 300 characters the local model stopped answering and began
        // narrating a plan. This is the shape that produced that.
        E("long", "So I went back through the sawing numbers this morning and the panel yield is "
            + "lower than we quoted, but I think that is down to the grain matching, so what I "
            + "would suggest is that we revisit the template patterns before the next run and "
            + "see whether that brings it back in line with what we costed."),
        E("long", "Hi Dylan, thanks for your patience while I looked over this. If you are using "
            + "the default saw optimiser then that should already include perfect graining, so "
            + "you should not really need the Cut Right template pattern names. But if you feel "
            + "you have to, then within the processing station settings you need to switch from "
            + "the Microvellum sawing optimiser to the Cut Right ASCII option, and thereafter "
            + "you should be able to drag across the template patterns you want."),

        // --- several paragraphs ---------------------------------------------
        E("multi-paragraph", "I had a look at the job this morning and the carcass dimensions are "
            + "off by about three millimetres on the uprights, which is going to show once the "
            + "doors go on. So what I think we should do is pull the panel file back into the "
            + "optimiser and rerun it before anything else gets cut. Also, can you let Danny "
            + "know, because he was going to start assembly tomorrow morning and there is no "
            + "point him doing that until we have sorted this out. Let me know what you think."),

        // --- run-on with no punctuation --------------------------------------
        // Dictation at speed produces this, and the sentence splitter has to cope.
        E("run-on", "right so the thing is we have got three jobs going out on Thursday and only "
            + "one van so either we split it over two days or we get a courier in for the "
            + "smaller one which I think is probably cheaper anyway so let me know which you "
            + "would prefer and I will get it booked"),

        // --- numbers, dates and units ----------------------------------------
        // "Monday" must not be read as a person's name, and figures must survive.
        E("dates", "Right, Monday is fine for the install."),
        E("dates", "Okay, Monday. We can ship then."),
        E("numbers", "The total came to four thousand two hundred and fifty pounds excluding VAT."),
        E("numbers", "We need 12 units at 600 millimetres and 4 at 450 millimetres."),
        E("dates", "The meeting is on Thursday the 10th of December at 2 p.m."),

        // --- lists ------------------------------------------------------------
        E("list", "We need three things from them. The signed drawings, the deposit, and a "
            + "delivery date. Without those we cannot release it to the floor."),

        // --- technical vocabulary ----------------------------------------------
        // Domain nouns are where the speech models actually differ, and no cleanup
        // pass can restore a word that was never heard.
        E("technical", "The Microvellum sawing optimiser is producing a different yield to the "
            + "Cut Right ASCII export."),
        E("technical", "Check the NVIDIA settings so the discrete card is used and the crashing stops."),

        // --- questions and quotes ------------------------------------------------
        E("question", "Did you get a chance to look at the last email that I sent?"),
        E("quote", "He said, and I quote, we will not be paying for that."),

        // --- awkward edges ---------------------------------------------------------
        E("initialism", "We shipped it to the U.S.A. last week."),
        E("brackets", "Send it to John (the new starter) today."),
        E("repetition", "I think, I think we should probably just, just leave it for now."),
    }.ToList();

    public static IEnumerable<object[]> AsTheoryData() =>
        All.Select(e => new object[] { e.Category, e.Text });
}
