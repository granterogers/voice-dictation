using Xunit;

// Cases are drawn from what the SMALL model actually returns for a 3.5s window, not
// from what the phrase looks like written down. The listener's whole job is to be
// right about sloppy input.
public class WakeWordTests
{
    const string Start = "start dictation";

    [Theory]
    [InlineData("start dictation")]
    [InlineData("Start dictation.")]
    [InlineData("Start Dictation!")]
    [InlineData("start, dictation")]
    [InlineData("so anyway start dictation")]
    [InlineData("start the dictation")]          // one filler word is tolerated
    [InlineData("Start, um, dictation.")]
    public void Hears_the_phrase(string heard)
        => Assert.True(WakeWord.Spoken(heard, Start));

    [Theory]
    [InlineData("")]
    [InlineData("start")]
    [InlineData("dictation")]
    [InlineData("dictation start")]              // order matters
    [InlineData("start reading the dictation notes")]   // two words apart, not one
    [InlineData("I will start writing up the dictation")]
    public void Ignores_everything_else(string heard)
        => Assert.False(WakeWord.Spoken(heard, Start));

    [Fact]
    public void Keeps_what_was_said_after_the_phrase()
        => Assert.Equal("hi Chris, about the panels",
            WakeWord.Remainder("start dictation hi Chris, about the panels", Start));

    [Fact]
    public void Remainder_is_empty_when_nothing_followed()
        => Assert.Equal("", WakeWord.Remainder("okay start dictation", Start));

    [Fact]
    public void Remainder_is_empty_when_the_phrase_was_not_spoken()
        => Assert.Equal("", WakeWord.Remainder("the weather is fine", Start));

    [Fact]
    public void A_one_word_phrase_still_works()
        => Assert.True(WakeWord.Spoken("okay jarvis", "jarvis"));

    // The listener runs this on every burst of speech all day. A phrase the user
    // cleared out must never match everything.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void An_empty_phrase_never_matches(string phrase)
        => Assert.False(WakeWord.Spoken("start dictation", phrase));
}

// The stop keyword became a PHRASE matcher to carry "end dictation". These pin the
// generalisation: a one-word keyword must behave exactly as it did before, and a
// phrase must be removed whole rather than leaving its first word in the message.
public class StopPhraseTests
{
    [Fact]
    public void A_phrase_at_the_end_is_a_command()
        => Assert.True(StopKeyword.FindCommand("so that is the lot end dictation", "end dictation") >= 0);

    [Fact]
    public void A_phrase_mid_sentence_is_not()
        => Assert.Equal(-1, StopKeyword.FindCommand(
            "we should end dictation of these meetings", "end dictation"));

    [Fact]
    public void The_whole_phrase_is_stripped_not_just_its_last_word()
        => Assert.Equal("So that is the lot.",
            StopKeyword.Strip("So that is the lot end dictation", "end dictation"));

    [Fact]
    public void Words_of_the_phrase_must_be_consecutive()
        => Assert.Equal(-1, StopKeyword.FindCommand(
            "that is the end of the dictation", "end dictation"));

    [Fact]
    public void Punctuation_on_the_final_word_does_not_prevent_a_match()
        => Assert.Equal("So that is the lot.",
            StopKeyword.Strip("So that is the lot, end dictation.", "end dictation"));
}
