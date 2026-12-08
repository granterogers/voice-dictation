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

    // ------------------------------------------------- narration, not cleanup

    [Theory]
    // Exactly what gemma-4-E4B returned when the prompt listed its rules as a
    // numbered procedure: it worked through them out loud and ran out of tokens
    // before producing any cleaned text.
    [InlineData("The user wants me to clean up a dictation transcript. The input is...")]
    [InlineData("Thinking process: first identify the greeting, then the sign-off.")]
    [InlineData("**Identify Greeting/Sign-off:** there is no explicit greeting here.")]
    [InlineData("1. **Apply Formatting Rules:** start directly with the body.")]
    [InlineData("Let me analyse this transcript before rewriting it properly.")]
    [InlineData("My thinking process: identify the greeting first.")]
    public void Regression_a_reply_that_narrates_the_task_is_rejected(string reply)
    {
        Assert.True(MessageFormatter.LooksLikeReasoning(reply));
    }

    [Theory]
    // Dictation that merely mentions users, steps or analysis must still pass.
    [InlineData("The user guide is attached, let me know if it helps.")]
    [InlineData("First, I went to the shop, and then I came home again.")]
    [InlineData("Step 1 of the install is done, I will do the rest tomorrow.")]
    [InlineData("Hi Sarah,\n\nThanks for your patience.\n\nBest wishes.")]
    public void Ordinary_dictation_is_not_mistaken_for_narration(string reply)
    {
        Assert.False(MessageFormatter.LooksLikeReasoning(reply));
    }

    [Fact]
    public void Regression_narration_is_rejected_even_when_the_word_counts_look_plausible()
    {
        // The length guard alone passed this: it is close enough in size to the
        // original, and repeats enough of its words.
        const string original = "check the log and publish and run a few dictations";
        const string reply = "The user wants me to check the log and publish and run a few dictations";
        Assert.False(MessageFormatter.IsPlausibleCleanup(original, reply));
    }
}
