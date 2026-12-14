using System;
using System.Threading;
using Xunit;

namespace VoiceDictation.Tests;

/// <summary>
/// When dictation is allowed to finish by itself.
///
/// The rule under test is the one that decides it: a recording stops when the word
/// count has been unchanged for the timeout AND a preview that post-dates the start
/// of that window came back anyway. Both halves earned their place by failing in
/// opposite directions - stopping mid-sentence, then never stopping at all.
/// </summary>
public class IdleStopTests
{
    /// <summary>The live rule from the pipeline, kept in one place so it can be tested.</summary>
    private static bool WordsIdle(double sinceNewWords, double sincePreview, double timeout)
        => sinceNewWords >= timeout && (sinceNewWords - sincePreview) >= timeout;

    [Fact]
    public void Stops_when_a_fresh_preview_confirms_no_new_words()
    {
        // Words last changed 4s ago; a preview came back 0.5s ago and found nothing
        // new. That is positive evidence the speaker finished.
        Assert.True(WordsIdle(sinceNewWords: 4.0, sincePreview: 0.5, timeout: 3));
    }

    [Fact]
    public void Does_not_stop_when_no_preview_has_come_back_yet()
    {
        // Words "unchanged" for 4s only because the last preview was 3.9s ago and is
        // still outstanding. The speaker may be mid-sentence - this is the case that
        // chopped "...the one thing that constant crashing is to me".
        Assert.False(WordsIdle(sinceNewWords: 4.0, sincePreview: 3.9, timeout: 3));
    }

    [Fact]
    public void Regression_a_noisy_room_does_not_prevent_stopping()
    {
        // Ambient noise used to gate this rule, via a required run of audio silence.
        // On a real recording from the author's machine the background between
        // sentences measured the same level as the speech, so the gate could never be
        // satisfied and a 5-second sentence ran 20 seconds. Nothing about the room may
        // enter this decision: given a confirming preview, it stops.
        Assert.True(WordsIdle(sinceNewWords: 3.1, sincePreview: 0.05, timeout: 3));
    }

    [Fact]
    public void Does_not_stop_before_the_timeout()
    {
        Assert.False(WordsIdle(sinceNewWords: 2.9, sincePreview: 0.1, timeout: 3));
    }

    [Fact]
    public void A_preview_marks_itself_even_when_it_adds_no_words()
    {
        // The tracker must record that a preview RETURNED, separately from whether it
        // found anything. Conflating the two is what made "no new words" ambiguous.
        var t = new SpeechIdleTracker();
        t.NoteTranscript("one two three");
        Thread.Sleep(60);
        var beforeWords = t.SecondsSinceNewWords;

        t.NoteTranscript("one two three");          // same count, no new words
        Assert.True(t.SecondsSincePreview < beforeWords,
            "a preview that added nothing must still refresh the preview timestamp");
        Assert.True(t.SecondsSinceNewWords >= beforeWords,
            "and must not reset the word timestamp");
    }
}
