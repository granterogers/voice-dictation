using System;
using System.IO;

// ============================================================================
// Trace log
//
// Extracted from voice-dictation-program.cs so the speech and formatting code
// can be compiled into a test project without dragging in WinForms, NAudio and
// the tray app. See tests/VoiceDictation.Stress, which drives the real
// LocalWhisper against synthesized speech.
//
// This log is the highest-value debugging tool in the project (AGENTS.md s6):
// every "mystery" report so far has been answered by reading it rather than by
// reading the code. It deliberately records transcript text, and must never
// record the API key.
// ============================================================================
static class Log
{
    private static readonly object Gate = new object();

    // Overridable so a harness can write somewhere other than beside the binary.
    private static string _path;

    public static string Path
    {
        get => _path ??= System.IO.Path.Combine(AppContext.BaseDirectory, "voice-dictation.log");
        set => _path = value;
    }

    public static void Write(string stage, string detail = "")
    {
        try
        {
            lock (Gate)
                File.AppendAllText(Path,
                    $"{DateTime.Now:HH:mm:ss.fff}  {stage}{(detail.Length > 0 ? "  |  " + detail : "")}{Environment.NewLine}");
        }
        catch { }
    }
}
