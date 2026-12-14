using System;
using System.Threading;

// ============================================================================
// Speech idle detection
//
// Extracted from voice-dictation-program.cs so it can be unit tested. Free of
// WinForms, NAudio and network dependencies: the test project compiles this exact
// source file rather than referencing the app.
// ============================================================================

// Tracks whether the live-preview transcription is reaching the service at all.
//
// This matters because the idle detector depends on the preview producing words. With
// no connection there is no word signal, stopping silently falls back to audio-energy
// detection — which ambient noise defeats — and the recording runs to the hard cap
// while every second of it is unusable anyway. Knowing the service is unreachable lets
// the pipeline fail fast and say so.
//
// Written from the preview background tasks and read from the pipeline loop.
internal sealed class PreviewHealth
{
    private int _consecutiveFailures;
    private int _successes;
    private int _lastWasNetwork = 1;

    public int ConsecutiveFailures => Volatile.Read(ref _consecutiveFailures);
    public bool AnySuccess => Volatile.Read(ref _successes) > 0;

    // Distinguishes "the machine is offline" from "the service answered and refused"
    // (a dead model, a bad key, a rate limit). Both stop the dictation, but telling
    // the user it is a connection problem when the key is wrong sends them after the
    // wrong fault entirely.
    public bool LastFailureWasNetwork => Volatile.Read(ref _lastWasNetwork) != 0;

    public void Success()
    {
        Interlocked.Increment(ref _successes);
        Volatile.Write(ref _consecutiveFailures, 0);
    }

    public void Failure(bool network = true)
    {
        Volatile.Write(ref _lastWasNetwork, network ? 1 : 0);
        Interlocked.Increment(ref _consecutiveFailures);
    }

    // Unreachable means repeated failures with nothing ever having got through. A
    // service that answered once and then stalled is a different problem — the final
    // transcription may still succeed, so the recording is worth keeping.
    public bool LooksUnreachable(int threshold = 3)
        => !AnySuccess && ConsecutiveFailures >= threshold;
}

// Decides when the speaker has finished, by watching whether the live transcription
// is still yielding NEW WORDS — not whether the microphone is quiet. Ambient noise
// (a fan, air conditioning, traffic) keeps audio energy above any usable silence
// threshold indefinitely, which is why energy-based stopping never fired in practice.
//
// Written to from the live-preview background tasks and read from the pipeline loop,
// so every field is accessed through Interlocked/Volatile.
internal sealed class SpeechIdleTracker
{
    private long _lastWordsTicks;
    private long _lastPreviewTicks;
    private int _wordCount;
    private int _anyPreview;

    public SpeechIdleTracker() { Touch(); NotePreview(); }

    /// <summary>
    /// When a preview last CAME BACK, whether or not it contained new words.
    ///
    /// "No new words for 3 seconds" is ambiguous on its own: it can mean the speaker
    /// stopped, or that no preview has returned in 3 seconds and nobody has looked.
    /// Those are opposite situations and the second one cut people off mid-sentence.
    /// Separating the two timestamps lets the caller insist on positive evidence - a
    /// preview that post-dates the idle window and still found nothing new.
    /// </summary>
    public void NotePreview() => Interlocked.Exchange(ref _lastPreviewTicks, DateTime.UtcNow.Ticks);

    public double SecondsSincePreview =>
        (DateTime.UtcNow - new DateTime(Interlocked.Read(ref _lastPreviewTicks), DateTimeKind.Utc)).TotalSeconds;

    public void Touch() => Interlocked.Exchange(ref _lastWordsTicks, DateTime.UtcNow.Ticks);

    // True once at least one live transcription has come back. Until then there is no
    // word signal at all and the caller must fall back to audio energy.
    public bool HasWordSignal => Volatile.Read(ref _anyPreview) != 0;

    public int WordCount => Volatile.Read(ref _wordCount);

    public double SecondsSinceNewWords =>
        (DateTime.UtcNow - new DateTime(Interlocked.Read(ref _lastWordsTicks), DateTimeKind.Utc)).TotalSeconds;

    // Compares word COUNT rather than the string: Whisper re-transcribes the whole
    // clip each pass and often rewords earlier text slightly, so an exact-match check
    // would read ordinary rewording as fresh speech and never time out.
    public bool NoteTranscript(string text)
    {
        Volatile.Write(ref _anyPreview, 1);
        NotePreview();

        int n = CountWords(text);
        if (n <= Volatile.Read(ref _wordCount)) return false;

        Volatile.Write(ref _wordCount, n);
        Touch();
        return true;
    }

    private static int CountWords(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        int n = 0;
        bool inWord = false;
        foreach (var c in s)
        {
            bool isWordChar = char.IsLetterOrDigit(c) || c == '\'';
            if (isWordChar && !inWord) { n++; inWord = true; }
            else if (!isWordChar) inWord = false;
        }
        return n;
    }
}
