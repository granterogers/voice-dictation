using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;

namespace VoiceDictation.Stress;

/// <summary>
/// Turns text into the exact audio the app's recorder produces: 16 kHz, 16-bit, mono.
/// That match matters - LocalWhisper feeds the WAV straight in with no resampling, so
/// synthesizing at any other rate would test a path the app never takes.
///
/// Uses the Windows speech synthesiser, which is offline and needs no key. Several
/// voices and several speaking rates are used on purpose: a single voice would only
/// prove the pipeline copes with one accent at one tempo, and the recogniser's
/// mistakes are exactly what this tier exists to surface.
/// </summary>
internal sealed class Synthesizer : IDisposable
{
    private readonly SpeechSynthesizer _synth = new();
    private readonly string[] _voices;

    public Synthesizer()
    {
        _voices = _synth.GetInstalledVoices()
            .Where(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName == "en")
            .Select(v => v.VoiceInfo.Name)
            .ToArray();

        if (_voices.Length == 0)
            throw new InvalidOperationException("no English speech voices installed");
    }

    public IReadOnlyList<string> Voices => _voices;

    /// <param name="rate">-10 (slowest) to 10 (fastest). Dictation is rarely measured.</param>
    public byte[] Speak(string text, string voice, int rate = 0)
    {
        _synth.SelectVoice(voice);
        _synth.Rate = Math.Clamp(rate, -10, 10);

        return Render(() => _synth.Speak(text));
    }

    /// <summary>
    /// Speech with a long silence in the middle, which is what produces a hallucinated
    /// transcript. Whisper invents filler on near-silence - usually a stock Japanese
    /// phrase - and a length check cannot catch it, because a long silent recording
    /// passes easily.
    /// </summary>
    public byte[] SpeakWithPause(string before, string after, string voice, int pauseMs)
    {
        _synth.SelectVoice(voice);
        var builder = new PromptBuilder();
        builder.AppendText(before);
        builder.AppendBreak(TimeSpan.FromMilliseconds(pauseMs));
        builder.AppendText(after);
        return Render(() => _synth.Speak(builder));
    }

    /// <summary>
    /// Renders through a temporary WAV file rather than a memory stream.
    ///
    /// SetOutputToWaveStream writes at the VOICE's native format, which varies between
    /// installed voices and between machines - so the same test would feed Whisper
    /// 22 kHz here and 16 kHz on a build agent. Only SetOutputToWaveFile takes an
    /// explicit SpeechAudioFormatInfo, and a header-bearing WAV is what Transcribe
    /// expects, so raw PCM via SetOutputToAudioStream is not an option either.
    /// </summary>
    private byte[] Render(Action speak)
    {
        var path = Path.Combine(Path.GetTempPath(),
            "vd-stress-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            _synth.SetOutputToWaveFile(path, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            speak();
            _synth.SetOutputToNull();
            return File.ReadAllBytes(path);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    public void Dispose() => _synth.Dispose();
}
