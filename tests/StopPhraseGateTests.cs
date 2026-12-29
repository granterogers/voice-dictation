using System;
using Xunit;

namespace VoiceDictation.Tests;

// ============================================================================
// The policy that turns a sighting of the spoken stop phrase into an actual stop.
//
// The thing being protected here is the message. A false stop truncates it and
// loses every word after the cut, so the gate deliberately waits for a second
// look at the same audio before acting.
// ============================================================================
public class StopPhraseGateTests
{
    private const string Phrase = "end dictation";
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static StopPhraseGate New() { var g = new StopPhraseGate(); g.Reset(); return g; }

    [Fact]
    public void Absent_phrase_never_stops()
    {
        var g = New();
        Assert.False(g.Observe("hope you had a good weekend", Phrase, T0));
        Assert.False(g.Observe("I wanted to check the panel yield numbers", Phrase, T0.AddSeconds(0.6)));
        Assert.Equal(0, g.Sightings);
    }

    [Fact]
    public void One_sighting_is_not_enough()
    {
        var g = New();
        Assert.False(g.Observe("that is all for now end dictation", Phrase, T0));
        Assert.Equal(1, g.Sightings);
    }

    [Fact]
    public void Second_consecutive_sighting_stops()
    {
        var g = New();
        g.Observe("that is all for now end dictation", Phrase, T0);
        Assert.True(g.Observe("that is all for now end dictation", Phrase, T0.AddSeconds(0.6)));
    }

    [Fact]
    public void A_mishearing_corrected_by_the_next_pass_does_not_stop()
    {
        var g = New();
        // One pass hears it, the next re-reads the same audio and does not.
        Assert.False(g.Observe("send it on to end dictation", Phrase, T0));
        Assert.False(g.Observe("send it on to Ed and Dyson", Phrase, T0.AddSeconds(0.6)));
        Assert.Equal(0, g.Sightings);

        // The run restarts from scratch, so the next single sighting is still not enough.
        Assert.False(g.Observe("send it on to end dictation", Phrase, T0.AddSeconds(1.2)));
    }

    [Fact]
    public void Regression_a_stalled_second_pass_still_confirms_by_time()
    {
        // Every local transcription shares one gate. If a long job is in flight the
        // second display pass can be seconds away, and the phrase must not wait on it.
        var g = New();
        Assert.False(g.Observe("that is all for now end dictation", Phrase, T0));
        Assert.True(g.Observe("that is all for now end dictation", Phrase, T0.AddSeconds(1.6)));
    }

    [Fact]
    public void Phrase_in_the_middle_is_content_not_a_command()
    {
        var g = New();
        Assert.False(g.Observe("I said end dictation and then carried on talking", Phrase, T0));
        Assert.False(g.Observe("I said end dictation and then carried on talking", Phrase, T0.AddSeconds(0.6)));
        Assert.Equal(0, g.Sightings);
    }

    [Fact]
    public void Empty_phrase_is_inert()
    {
        var g = New();
        Assert.False(g.Observe("end dictation", "", T0));
        Assert.False(g.Observe("end dictation", null, T0.AddSeconds(0.6)));
        Assert.Equal(0, g.Sightings);
    }

    [Fact]
    public void Reset_clears_a_run_between_dictations()
    {
        var g = New();
        g.Observe("that is all for now end dictation", Phrase, T0);
        Assert.Equal(1, g.Sightings);

        g.Reset();
        Assert.Equal(0, g.Sightings);
        // A single sighting in the NEW dictation must not inherit the old count.
        Assert.False(g.Observe("that is all for now end dictation", Phrase, T0.AddSeconds(30)));
    }

    [Fact]
    public void Punctuation_and_casing_do_not_break_the_run()
    {
        // The preview and the display pass disagree about punctuation constantly.
        var g = New();
        Assert.False(g.Observe("that is all for now, end dictation.", Phrase, T0));
        Assert.True(g.Observe("that is all for now End Dictation", Phrase, T0.AddSeconds(0.6)));
    }
}
