using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using VoiceDictation;   // LocalWhisper lives in this namespace; the rest of the app is global

// ============================================================================
// Always-on listener for the spoken wake phrase
//
// Holds the microphone whenever the app is idle and the feature is switched on,
// and starts a dictation when it hears the phrase. WakeWord decides whether the
// phrase was said; this file decides WHEN to ask, which is the whole engineering
// problem.
//
// The cost problem
//
//   Transcribing the microphone continuously is not affordable. The live preview
//   already runs the recogniser about twelve times per second of speech and that is
//   during a dictation the user asked for; doing the same all day, in the
//   background, would heat the machine for nothing.
//
//   So the listener does not transcribe continuously. It watches audio ENERGY,
//   which is nearly free, and only runs the recogniser on a short window after a
//   burst of speech has ended. In a quiet room it never runs at all. On a call it
//   runs once every few seconds on two or three seconds of audio, which is roughly
//   one twentieth of what the live preview costs.
//
// The ring buffer
//
//   Audio is kept in a fixed ring, not a growing stream. An always-on recorder that
//   appends would consume 115 MB an hour and never stop. Only the last few seconds
//   can possibly contain the phrase, so only the last few seconds are kept.
//
// Privacy
//
//   This holds the microphone open. It is off by default, it only ever transcribes
//   LOCALLY (it refuses to start when no local model is installed, rather than
//   quietly sending the room's audio to an API), and nothing it hears is written to
//   the trace log except the matched phrase itself.
// ============================================================================
internal sealed class WakeWordListener : IDisposable
{
    public const int SAMPLE_RATE = 16000;
    private const int BytesPerSecond = SAMPLE_RATE * 2;

    /// <summary>How much audio is retained. The phrase cannot be longer than this.</summary>
    private const double RingSeconds = 5.0;

    /// <summary>Energy above which a buffer counts as speech. Matches AudioRecorder.</summary>
    private const double SilenceThreshold = 0.005;

    /// <summary>
    /// Speech must last this long before a check is worth running. Filters out a
    /// cough, a door, a keyboard - anything too short to be a two-word phrase.
    /// </summary>
    private const double MinSpeechSeconds = 0.45;

    /// <summary>
    /// Quiet needed after speech before transcribing. Short, because the user is
    /// waiting: they said "start dictation" and are about to start talking.
    /// </summary>
    private const double TrailingSilenceSeconds = 0.35;

    /// <summary>
    /// A floor on how often the recogniser may run, however busy the room is. Without
    /// it, continuous conversation would queue a check per pause.
    /// </summary>
    private const double MinSecondsBetweenChecks = 1.0;

    /// <summary>How much of the ring is sent to the recogniser.</summary>
    private const double CheckSeconds = 3.5;

    private readonly object _lock = new();
    private readonly byte[] _ring = new byte[(int)(RingSeconds * BytesPerSecond)];
    private int _ringWrite;
    private int _ringFilled;

    private WaveInEvent _capture;
    private readonly int _deviceIndex;

    private double _voicedSeconds;
    private double _silentSeconds;
    private DateTime _lastCheck = DateTime.MinValue;
    private int _checking;                 // 0/1, Interlocked: one recogniser pass at a time
    private volatile bool _running;
    private volatile bool _disposed;

    /// <summary>The phrase to listen for. Read on the capture thread, so volatile.</summary>
    private volatile string _phrase;

    /// <summary>
    /// Raised when the phrase is heard. The argument is anything the speaker said
    /// after it, which the dictation should treat as its opening words.
    ///
    /// Raised on a thread-pool thread. The handler must marshal to the UI thread
    /// before touching dictation - StartDictation registers a global hotkey and
    /// RegisterHotKey is thread-affine (HANDOVER.md 9.1).
    /// </summary>
    public event Action<string> Heard;

    public WakeWordListener(int deviceIndex, string phrase)
    {
        _deviceIndex = deviceIndex < 0 ? 0 : deviceIndex;
        _phrase = phrase ?? WakeWord.DefaultStartPhrase;
    }

    public bool IsRunning => _running;

    public void SetPhrase(string phrase)
    {
        if (!string.IsNullOrWhiteSpace(phrase)) _phrase = phrase;
    }

    /// <summary>
    /// Opens the microphone. Refuses, with a logged reason, when there is no local
    /// model to listen with - sending always-on audio to a cloud API is not a
    /// fallback this feature is allowed to take.
    /// </summary>
    public bool Start()
    {
        if (_disposed || _running) return _running;

        if (!LocalWhisper.IsInstalled(LocalWhisper.PreviewModel))
        {
            Log.Write("WAKE-UNAVAILABLE",
                $"no local {LocalWhisper.PreviewModel} model - wake phrase needs one");
            return false;
        }

        try
        {
            _capture = new WaveInEvent
            {
                WaveFormat = new WaveFormat(SAMPLE_RATE, 16, 1),
                BufferMilliseconds = 100,
                DeviceNumber = _deviceIndex,
            };
            _capture.DataAvailable += OnData;
            _capture.RecordingStopped += (_, e) =>
            {
                if (e?.Exception is not null)
                    Log.Write("WAKE-CAPTURE-FAILED",
                        $"{e.Exception.GetType().Name}: {e.Exception.Message}");
            };
            _capture.StartRecording();
            _running = true;
            ResetDetection();
            Log.Write("WAKE-LISTENING", $"for \"{_phrase}\" on device {_deviceIndex}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("WAKE-START-FAILED", $"{ex.GetType().Name}: {ex.Message}");
            TearDown();
            return false;
        }
    }

    /// <summary>
    /// Releases the microphone. Called whenever a dictation begins: two WaveInEvents
    /// on one device is a configuration this app has no reason to rely on, and the
    /// listener has nothing to do while the user is already dictating.
    /// </summary>
    public void Stop()
    {
        if (!_running) return;
        _running = false;
        TearDown();
        ResetDetection();
        Log.Write("WAKE-STOPPED", "microphone released");
    }

    private void TearDown()
    {
        var c = _capture;
        _capture = null;
        if (c is null) return;
        try { c.StopRecording(); } catch { }
        try { c.Dispose(); } catch { }
    }

    private void ResetDetection()
    {
        lock (_lock)
        {
            _ringWrite = 0;
            _ringFilled = 0;
            _voicedSeconds = 0;
            _silentSeconds = 0;
        }
    }

    private void OnData(object sender, WaveInEventArgs e)
    {
        if (!_running || e.BytesRecorded <= 0) return;

        // Keep this callback cheap and incapable of throwing. It runs on NAudio's
        // capture thread, where a fault surfaces only through RecordingStopped - the
        // same trap AudioRecorder.OnData documents.
        try
        {
            AppendToRing(e.Buffer, e.BytesRecorded);

            double chunkSec = e.BytesRecorded / (double)BytesPerSecond;
            double rms = Rms(e.Buffer, e.BytesRecorded);

            bool ready = false;
            lock (_lock)
            {
                if (rms > SilenceThreshold)
                {
                    _voicedSeconds += chunkSec;
                    _silentSeconds = 0;
                }
                else
                {
                    _silentSeconds += chunkSec;

                    if (_voicedSeconds >= MinSpeechSeconds
                        && _silentSeconds >= TrailingSilenceSeconds)
                    {
                        ready = true;
                        _voicedSeconds = 0;   // consumed, whether or not the check runs
                    }
                    else if (_silentSeconds > RingSeconds)
                    {
                        // A long quiet spell: nothing in the ring can still be speech.
                        _voicedSeconds = 0;
                    }
                }
            }

            if (ready) MaybeCheck();
        }
        catch (Exception ex)
        {
            Log.Write("WAKE-DATA-FAILED", $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private void MaybeCheck()
    {
        if ((DateTime.UtcNow - _lastCheck).TotalSeconds < MinSecondsBetweenChecks) return;

        // One at a time. The recogniser takes a few hundred milliseconds and bursts of
        // speech arrive faster than that; queueing them would build a backlog that is
        // always answering a question about audio the user has moved on from.
        if (Interlocked.CompareExchange(ref _checking, 1, 0) != 0) return;
        _lastCheck = DateTime.UtcNow;

        byte[] wav = SnapshotWav(CheckSeconds);
        if (wav is null) { Interlocked.Exchange(ref _checking, 0); return; }

        _ = Task.Run(async () =>
        {
            try
            {
                string phrase = _phrase;
                var text = await LocalWhisper.Transcribe(LocalWhisper.PreviewModel, wav)
                                             .ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(text) || !_running) return;

                if (!WakeWord.Spoken(text, phrase)) return;

                // Clear the ring, or the same utterance is still sitting in it when the
                // next check runs and the phrase fires twice.
                ResetDetection();

                string rest = WakeWord.Remainder(text, phrase);
                Log.Write("WAKE-HEARD", rest.Length > 0
                    ? $"\"{phrase}\" followed by {rest.Split(' ').Length} word(s)"
                    : $"\"{phrase}\"");

                Heard?.Invoke(rest);
            }
            catch (Exception ex)
            {
                Log.Write("WAKE-CHECK-FAILED", $"{ex.GetType().Name}: {ex.Message}");
            }
            finally { Interlocked.Exchange(ref _checking, 0); }
        });
    }

    // ------------------------------------------------------------------ ring buffer

    private void AppendToRing(byte[] buf, int count)
    {
        lock (_lock)
        {
            int n = Math.Min(count, _ring.Length);
            int offset = count - n;          // a buffer larger than the ring keeps its tail

            int first = Math.Min(n, _ring.Length - _ringWrite);
            Buffer.BlockCopy(buf, offset, _ring, _ringWrite, first);
            if (n > first) Buffer.BlockCopy(buf, offset + first, _ring, 0, n - first);

            _ringWrite = (_ringWrite + n) % _ring.Length;
            _ringFilled = Math.Min(_ring.Length, _ringFilled + n);
        }
    }

    /// <summary>The most recent <paramref name="seconds"/> of audio, as a WAV.</summary>
    private byte[] SnapshotWav(double seconds)
    {
        byte[] pcm;
        lock (_lock)
        {
            int want = Math.Min(_ringFilled, (int)(seconds * BytesPerSecond));
            want -= want % 2;                             // never split a sample
            if (want < BytesPerSecond / 4) return null;   // under 250ms is not a phrase

            pcm = new byte[want];
            int start = ((_ringWrite - want) % _ring.Length + _ring.Length) % _ring.Length;
            int first = Math.Min(want, _ring.Length - start);
            Buffer.BlockCopy(_ring, start, pcm, 0, first);
            if (want > first) Buffer.BlockCopy(_ring, 0, pcm, first, want - first);
        }
        return WrapWav(pcm);
    }

    /// <summary>
    /// A 44-byte canonical PCM WAV header around the samples. Written by hand rather
    /// than through WaveFileWriter because this runs several times a minute and the
    /// alternative allocates a MemoryStream and a writer each time.
    /// </summary>
    private static byte[] WrapWav(byte[] pcm)
    {
        var ms = new MemoryStream(44 + pcm.Length);
        var w = new BinaryWriter(ms);
        w.Write(new[] { 'R', 'I', 'F', 'F' });
        w.Write(36 + pcm.Length);
        w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
        w.Write(16);                       // PCM fmt chunk size
        w.Write((short)1);                 // PCM
        w.Write((short)1);                 // mono
        w.Write(SAMPLE_RATE);
        w.Write(BytesPerSecond);           // byte rate
        w.Write((short)2);                 // block align
        w.Write((short)16);                // bits per sample
        w.Write(new[] { 'd', 'a', 't', 'a' });
        w.Write(pcm.Length);
        w.Write(pcm);
        w.Flush();
        return ms.ToArray();
    }

    private static double Rms(byte[] buf, int len)
    {
        int n = len / 2;
        if (n == 0) return 0;
        double sum = 0;
        for (int i = 0; i + 1 < len; i += 2)
        {
            double v = BitConverter.ToInt16(buf, i) / 32768.0;
            sum += v * v;
        }
        return Math.Sqrt(sum / n);
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }
}
