using Xunit;

namespace VoiceDictation.Tests;

// Layout is a hard requirement: a dictated message must come out looking like a
// written one, with the greeting, body and sign-off on their own lines. These
// cases are drawn from dictation that reached the clipboard in one block.
public class MessageLayoutTests
{
    private static string Format(string input) =>
        MessageFormatter.EnforceMessageStructure(input);

    [Fact]
    public void Regression_whisper_speaker_marker_never_reaches_the_clipboard()
    {
        // ">>" marks a change of speaker. It is not something the user said, and it
        // was pasted verbatim at the start of a message.
        var actual = Format(">> Right, Justin. We have now adjusted the primary contact.");
        Assert.DoesNotContain(">", actual);
        Assert.StartsWith("Right, Justin,", actual);
    }

    [Fact]
    public void Regression_an_address_without_a_greeting_word_gets_its_own_line()
    {
        // "Right, Justin." is an opening address, but contains no Hi/Hello/Dear, so
        // the greeting rule missed it and the body ran on from it in one block.
        var actual = Format(
            ">> Right, Justin. We have now adjusted the primary contact as per your "
            + "request. Do let me know if I can help with anything else, best wishes.");

        var lines = actual.Split("\n\n");
        Assert.Equal("Right, Justin,", lines[0]);
        Assert.Contains("We have now adjusted", lines[1]);
        Assert.EndsWith("Best wishes.", actual);
    }

    [Theory]
    // A capitalised word after a marker is not necessarily a name. Each of these
    // would read as an address to someone called Monday.
    [InlineData("Right, Monday is fine for the install.")]
    [InlineData("Okay, Monday. We can ship then.")]
    [InlineData("So, Tuesday. That works for the delivery.")]
    [InlineData("Well, tomorrow. That gives us time.")]
    public void A_date_is_not_an_addressee(string input)
    {
        var first = Format(input).Split("\n\n")[0];
        Assert.DoesNotContain(",\n", first);
        // The first block must be a sentence, not a two-word salutation.
        Assert.True(first.Split(' ').Length > 3, $"treated as a salutation: {first}");
    }

    [Fact]
    public void A_marker_followed_by_a_lower_case_clause_is_not_an_address()
    {
        // "Right, the panel sizes are wrong" - no name, so nothing to split off.
        var actual = Format("Right, the panel sizes are wrong on the uprights.");
        Assert.StartsWith("Right, the panel sizes", actual);
    }

    [Fact]
    public void A_closing_line_starts_its_own_paragraph()
    {
        // Two sentences sit under the three-sentence rule, so without the closing
        // rule the courtesy ran on from the body.
        var actual = Format(
            "We have now adjusted the primary contact as per your request. "
            + "Do let me know if I can help with anything else.");

        var blocks = actual.Split("\n\n");
        Assert.Equal(2, blocks.Length);
        Assert.StartsWith("Do let me know", blocks[1]);
    }

    [Fact]
    public void Regression_a_closing_opener_does_not_delete_the_rest_of_the_message()
    {
        // StripTrailingCommentary once scanned from the top and discarded everything
        // after a line beginning "Let me know". Starting a PARAGRAPH there must not
        // reintroduce any loss.
        var actual = Format(
            "The order shipped this morning. Let me know if it does not arrive by Friday. "
            + "I will chase the courier if needed.");

        Assert.Contains("The order shipped", actual);
        Assert.Contains("Let me know", actual);
        Assert.Contains("chase the courier", actual);
    }

    [Fact]
    public void A_normal_greeting_still_wins()
    {
        var actual = Format("hi sergio thanks for reaching out. I will call you tomorrow.");
        Assert.StartsWith("Hi Sergio,", actual);
    }

    [Fact]
    public void Text_with_no_greeting_or_sign_off_is_left_alone_at_the_edges()
    {
        var actual = Format("Waiting for customer info.");
        Assert.Equal("Waiting for customer info.", actual);
    }
}
