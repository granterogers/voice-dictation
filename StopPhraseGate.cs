using System;

// ============================================================================
// When a sighting of the stop phrase becomes an actual stop.
//
// WHY THIS EXISTS
//
// The spoken stop phrase used to be checked in the "word pass" - the preview that
// re-transcribes the WHOLE recording from the beginning on every tick. That pass
// costs more the longer the dictation runs: a 58-second dictation sent 1182
// audio-seconds through it, and every local transcription shares one gate, so a
// pass in flight blocks everything behind it. The phrase was being noticed many
// seconds after it was said, which made the feature pointless - clicking or just
// falling silent was faster.
//
// The DISPLAY preview, by contrast, transcribes a five-second sliding window at a
// fixed ~0.6s cadence and stays current no matter how long the dictation runs.
// The phrase is now checked there, which costs nothing extra: the audio is already
// being transcribed for the screen.
//
// WHY THE DECISION IS NOT JUST "IS THE PHRASE PRESENT"
//
// The display pass re-reads overlapping audio, so the same words are transcribed
// several times over. That is an opportunity - a second look is a genuine second
// opinion on the same sound, not a cached answer - and a hazard, because acting on
// the first look means a single mis-hearing truncates the user's message.
//
// Kept free of WinForms, NAudio and network dependencies, like MessageFormatter
// and StopKeyword, so the test project can compile this exact source file.
// ============================================================================
internal sealed class StopPhraseGate
{
    private int _sightings;
    private DateTime _firstSeenUtc;

    /// <summary>How many consecutive passes have seen the phrase. Zero when absent.</summary>
    public int Sightings => _sightings;

    /// <summary>
    /// How long the phrase has been visible, or zero when it is not.
    /// </summary>
    public double HeldSeconds(DateTime nowUtc) =>
        _sightings == 0 ? 0 : Math.Max(0, (nowUtc - _firstSeenUtc).TotalSeconds);

    /// <summary>Clears the run. Called at the start of every dictation.</summary>
    public void Reset()
    {
        _sightings = 0;
        _firstSeenUtc = default;
    }

    /// <summary>
    /// Feeds one preview transcript in. Returns true when dictation should stop now.
    ///
    /// Only the TAIL of the transcript counts: StopKeyword.FindCommand requires the
    /// phrase to be the last words spoken, so a mention earlier in the message is
    /// content and is ignored here.
    /// </summary>
    public bool Observe(string transcript, string phrase, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(phrase))
        {
            _sightings = 0;
            return false;
        }

        bool present = StopKeyword.FindCommand(transcript, phrase) >= 0;

        if (!present)
        {
            // A phrase that was there and is no longer was a mis-hearing the next
            // pass corrected. Start the run again rather than carrying a stale count.
            _sightings = 0;
            return false;
        }

        if (_sightings == 0) _firstSeenUtc = nowUtc;
        _sightings++;

        return ShouldStop(nowUtc);
    }

    /// <summary>
    /// The policy: given that the phrase is visible at the end of the transcript
    /// right now, is that enough to end the dictation?
    /// </summary>
    private bool ShouldStop(DateTime nowUtc)
    {
        // Two independent looks at the same audio, not one.
        //
        // Acting on the first sighting fires about 0.6s sooner but makes a single
        // mis-hearing truncate the message - and everything spoken after it is lost,
        // which is the worst failure this app has. The display pass re-reads
        // overlapping audio, so the second look is a genuine second opinion rather
        // than the same answer repeated, and a false stop now needs two mis-hearings
        // in a row.
        //
        // The cost is bounded. Once the phrase settles into the committed text it is
        // there permanently, so the count climbs on its own and the second sighting
        // arrives at the next tick - one display interval, not a timeout.
        if (_sightings >= RequiredSightings) return true;

        // ...unless the passes have stalled. The count is a proxy for "looked at it
        // twice", and that proxy breaks if the gate is busy and the second look never
        // comes. A phrase still standing after this long is confirmed by elapsed
        // time instead, so the feature never waits on an unrelated transcription.
        return HeldSeconds(nowUtc) >= ConfirmBySeconds;
    }

    /// <summary>Consecutive passes that must see the phrase before it is acted on.</summary>
    private const int RequiredSightings = 2;

    /// <summary>
    /// Fallback confirmation when a second pass does not arrive. Every local
    /// transcription shares one gate, so a long job in flight can delay the next
    /// display pass; without this the phrase would wait behind that job.
    /// </summary>
    private const double ConfirmBySeconds = 1.5;
}
