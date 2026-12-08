using System.Linq;
using Xunit;

namespace VoiceDictation.Tests;

// The local cleanup model stops answering and starts narrating once a single
// request passes roughly 300 characters, so the transcript is cleaned in pieces.
// These lock down the one invariant that matters — no piece may exceed the budget
// unless it is a single sentence that cannot be split — plus the edge cases that
// would silently corrupt a dictation.
public class CleanupChunkingTests
{
    private const int Budget = MessageFormatter.CleanupChunkChars;

    [Fact]
    public void Regression_the_message_that_was_rejected_whole_is_split_into_usable_pieces()
    {
        // The exact transcript from the report: sent whole it produced 1013 characters
        // of "The user wants me to… Plan: 1." and was discarded, so the raw text was
        // pasted with no layout at all.
        const string transcript =
            "I Greg, hope you are doing well, just a quick note to say I tried to give your "
            + "office a call to speak to you directly. I want to let you know, I'm putting the "
            + "cases you have with me currently on hold as we are waiting for the reply on both. "
            + "Okay, just reply when you have the time and I'll be happy to assist best wishes.";

        var chunks = MessageFormatter.SplitForCleanup(transcript);

        Assert.True(chunks.Count > 1, "a 321-character transcript must not be sent as one request");
        Assert.All(chunks, c => Assert.True(c.Length <= Budget, $"chunk of {c.Length} exceeds {Budget}"));
    }

    [Fact]
    public void No_words_are_lost_or_duplicated_by_chunking()
    {
        const string transcript =
            "First we need to confirm the panel sizes. Then the edging has to be ordered. "
            + "After that the CNC programs can be written. Finally the job goes to assembly. "
            + "Let me know if any of that is wrong, because I would rather fix it now than "
            + "halfway through the run next week.";

        var rejoined = string.Join(" ", MessageFormatter.SplitForCleanup(transcript));
        Assert.Equal(transcript, rejoined);
    }

    [Fact]
    public void A_short_message_is_a_single_chunk()
    {
        var chunks = MessageFormatter.SplitForCleanup("Waiting for customer info.");
        Assert.Single(chunks);
        Assert.Equal("Waiting for customer info.", chunks[0]);
    }

    [Fact]
    public void Chunks_are_packed_rather_than_split_per_sentence()
    {
        // Three short sentences fit comfortably inside one budget, and sending three
        // requests where one would do costs round trips and strips the model of the
        // context it needs to word the join well.
        var chunks = MessageFormatter.SplitForCleanup("One thing. Another thing. A third thing.");
        Assert.Single(chunks);
    }

    [Fact]
    public void A_single_sentence_longer_than_the_budget_still_travels_whole()
    {
        // It cannot be made to fit, and dropping it would delete the dictation. It
        // goes alone so it does not drag a neighbour over the cliff with it.
        var monster = "This is one enormous unpunctuated run on sentence " + new string('x', Budget) + ".";
        var chunks = MessageFormatter.SplitForCleanup(monster + " A short one.");

        Assert.Equal(2, chunks.Count);
        Assert.Equal(monster, chunks[0]);
        Assert.Equal("A short one.", chunks[1]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_input_produces_no_chunks(string input)
    {
        Assert.Empty(MessageFormatter.SplitForCleanup(input));
    }

    [Fact]
    public void Null_input_produces_no_chunks()
    {
        Assert.Empty(MessageFormatter.SplitForCleanup(null));
    }

    [Fact]
    public void No_chunk_is_ever_blank()
    {
        var chunks = MessageFormatter.SplitForCleanup("One.   Two.    Three.");
        Assert.All(chunks, c => Assert.False(string.IsNullOrWhiteSpace(c)));
    }

    [Fact]
    public void An_initialism_does_not_start_a_new_chunk()
    {
        // "u.s.a." must not read as four sentence boundaries — the same guard the
        // paragraph splitter uses.
        var chunks = MessageFormatter.SplitForCleanup("We shipped it to the u.s.a. last week.");
        Assert.Single(chunks);
    }

    [Fact]
    public void A_long_transcript_is_split_into_several_pieces_all_within_budget()
    {
        var sentence = "This is a sentence of a fairly typical dictated length, about eighty characters. ";
        var transcript = string.Concat(Enumerable.Repeat(sentence, 12)).Trim();

        var chunks = MessageFormatter.SplitForCleanup(transcript);

        Assert.True(chunks.Count >= 4);
        Assert.All(chunks, c => Assert.True(c.Length <= Budget, $"chunk of {c.Length} exceeds {Budget}"));
    }
}
