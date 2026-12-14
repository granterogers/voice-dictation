using Xunit;

namespace VoiceDictation.Tests;

/// <summary>
/// The spoken stop command.
///
/// Two failure modes, pulling in opposite directions, and the tests are split to match:
/// the keyword must FIRE when it was an instruction, and must NOT fire when the same
/// word was part of the message. Cutting someone off mid-sentence is worse than the
/// feature not existing, so the false-positive cases are the ones that matter most.
///
/// Whatever reaches the clipboard must never contain the command word.
/// </summary>
public class StopKeywordTests
{
    private const string K = "transcribe";

    private static bool Fires(string s) => StopKeyword.FindCommand(s, K) >= 0;
    private static string Strip(string s) => StopKeyword.Strip(s, K);

    // ---- must fire -------------------------------------------------------

    [Theory]
    [InlineData("The quote is ready transcribe")]
    [InlineData("The quote is ready. Transcribe.")]
    [InlineData("The quote is ready, transcribe")]
    [InlineData("I will call you tomorrow transcribe.")]
    [InlineData("Transcribe")]
    public void Fires_when_the_word_ends_the_utterance(string spoken)
        => Assert.True(Fires(spoken), $"should have fired: {spoken}");

    // ---- must not fire ---------------------------------------------------

    [Theory]
    [InlineData("Can you transcribe that for me and send it over")]
    [InlineData("The transcribe button is greyed out on his machine")]
    [InlineData("I asked him to transcribe the meeting notes yesterday")]
    public void Does_not_fire_mid_sentence(string spoken)
        => Assert.False(Fires(spoken), $"should NOT have fired: {spoken}");

    [Theory]
    [InlineData("We need to discuss the transcription service")]
    [InlineData("He transcribed it already")]
    [InlineData("The transcriber is offline")]
    public void Does_not_fire_on_a_different_word(string spoken)
        => Assert.False(Fires(spoken), $"should NOT have fired: {spoken}");

    // ---- stripping -------------------------------------------------------

    [Fact]
    public void The_command_never_reaches_the_output()
    {
        Assert.DoesNotContain("transcribe", Strip("The quote is ready transcribe"),
            System.StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("The quote is ready transcribe", "The quote is ready.")]
    [InlineData("The quote is ready. Transcribe.", "The quote is ready.")]
    [InlineData("I will call you tomorrow, transcribe", "I will call you tomorrow.")]
    public void Stripping_closes_the_sentence_the_command_took_with_it(
        string spoken, string expected)
    {
        // The recogniser attaches the full stop to the command word, so removing the
        // word removes the punctuation too and the message ends mid-air.
        Assert.Equal(expected, Strip(spoken));
    }

    [Theory]
    [InlineData("Can you transcribe that for me")]
    [InlineData("We need to discuss the transcription service")]
    public void Text_that_did_not_trigger_is_returned_untouched(string spoken)
        => Assert.Equal(spoken, Strip(spoken));

    [Fact]
    public void An_empty_or_missing_keyword_never_fires()
    {
        Assert.True(StopKeyword.FindCommand("anything at all", "") < 0);
        Assert.True(StopKeyword.FindCommand("anything at all", null) < 0);
        Assert.Equal("anything at all", StopKeyword.Strip("anything at all", ""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Degenerate_input_does_not_throw(string spoken)
    {
        Assert.Null(Record.Exception(() => StopKeyword.FindCommand(spoken, K)));
        Assert.Null(Record.Exception(() => StopKeyword.Strip(spoken, K)));
    }

    [Fact]
    public void A_custom_keyword_works_the_same_way()
    {
        Assert.True(StopKeyword.FindCommand("the order shipped finish up", "finish up") >= 0
                 || StopKeyword.FindCommand("the order shipped done", "done") >= 0);
        Assert.False(StopKeyword.FindCommand("the quote is ready", "done") >= 0);
    }
}
