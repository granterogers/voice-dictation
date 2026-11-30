using Xunit;

namespace VoiceDictation.Tests;

// Guards against a local model narrating instead of answering. The rambling cases
// below are real replies captured from gemma-4-E4B on a local llama-server.
public class CleanupGuardTests
{
    private const string Dictated =
        "Hi Mark, thanks for jumping on the call earlier. So I went back through the "
        + "numbers and the panel yield is coming in lower than we quoted. I think we "
        + "need to revisit the sheet optimization settings before the next run.";

    [Fact]
    public void A_genuine_cleanup_is_accepted()
    {
        const string reply =
            "Hi Mark, thanks for jumping on the call earlier. So, I went back through the "
            + "numbers, and the panel yield is coming in lower than we quoted. I think we "
            + "need to revisit the sheet optimization settings before the next run.";

        Assert.True(MessageFormatter.IsPlausibleCleanup(Dictated, reply));
    }

    [Fact]
    public void Unchanged_text_is_accepted()
    {
        // "Already correct, returned unchanged" is a valid cleanup.
        Assert.True(MessageFormatter.IsPlausibleCleanup(Dictated, Dictated));
    }

    [Fact]
    public void Regression_a_reply_that_narrates_a_plan_is_rejected()
    {
        // Captured verbatim: the model answered, then appended its working.
        const string reply = Dictated + "\n\n"
            + "Plan: 1. Identify greeting: \"Hi Mark,\" 2. Identify body: \"thanks for "
            + "jumping on the call earlier.\" 3. Identify closing: None.\n\n"
            + "4. Apply formatting rules: * Greeting on line 1, followed by blank line. "
            + "* Break body into short paragraphs (2-3 sentences max). * Break at "
            + "transition words (\"So\"). * No closing/sign-off.\n\n"
            + "Execution: * Greeting: Hi Mark, * Paragraph 1: Thanks for jumping on the "
            + "call earlier. * Paragraph 2: So, I went back through the numbers.";

        Assert.False(MessageFormatter.IsPlausibleCleanup(Dictated, reply));
    }

    [Fact]
    public void Regression_a_reply_that_reasons_before_answering_is_rejected()
    {
        const string reply =
            "The user wants me to correct the grammar, punctuation, and capitalization "
            + "of the provided dictated speech while preserving the original meaning and "
            + "content.\n\nOriginal text: \"" + Dictated + "\"\n\n"
            + "Here's a thinking process to arrive at the desired output: 1. Analyze the "
            + "input. 2. Identify errors. 3. Segment and correct. 4. Review and refine.";

        Assert.False(MessageFormatter.IsPlausibleCleanup(Dictated, reply));
    }

    [Fact]
    public void A_reply_that_throws_the_content_away_is_rejected()
    {
        Assert.False(MessageFormatter.IsPlausibleCleanup(Dictated, "I cannot help with that."));
        Assert.False(MessageFormatter.IsPlausibleCleanup(Dictated, "Sure! Here you go:"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_reply_is_rejected(string reply)
    {
        Assert.False(MessageFormatter.IsPlausibleCleanup(Dictated, reply));
    }

    [Fact]
    public void A_null_reply_is_rejected()
    {
        Assert.False(MessageFormatter.IsPlausibleCleanup(Dictated, null));
    }

    [Fact]
    public void Nothing_dictated_means_nothing_to_check()
    {
        Assert.True(MessageFormatter.IsPlausibleCleanup("", "anything"));
    }

    [Fact]
    public void Light_rewording_within_tolerance_survives()
    {
        // Cleanup legitimately adds a few words (commas become "and", etc.). The guard
        // must not be so tight that ordinary edits trip it.
        const string reply =
            "Hi Mark, and thanks for jumping on the call earlier. So, I went back through "
            + "all the numbers, and the panel yield is coming in a bit lower than we had "
            + "quoted. I think that we need to revisit the sheet optimization settings "
            + "before the next run.";

        Assert.True(MessageFormatter.IsPlausibleCleanup(Dictated, reply));
    }
}
