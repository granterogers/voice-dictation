using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Whisper.net;
using Whisper.net.Ggml;

namespace VoiceDictation;

// ============================================================================
// Local speech-to-text
//
// whisper.cpp in-process via Whisper.net. The recorder already produces exactly
// what Whisper wants — 16 kHz, 16-bit, mono — so the WAV goes straight in with
// no resampling.
//
// Models are downloaded once into models\ beside the executable. They are large,
// so nothing is fetched until offline mode is actually switched on.
// ============================================================================
internal static class LocalWhisper
{
    public static string ModelDir => Path.Combine(AppContext.BaseDirectory, "models");

    // Measured on this project's reference machine (20-core CPU, 16s of speech):
    //   Base            141MB   11.6x realtime   98% of expected words
    //   Small.en        465MB    3.5x realtime   96%
    //   LargeV3Turbo   ~1.6GB                    the model the cloud path uses
    //
    // The live preview re-transcribes the whole clip each time, so it needs the fast
    // model. The final pass runs once, and accuracy there sets the ceiling on
    // everything downstream — cleanup cannot recover a word that was never heard —
    // so it uses the same model as the cloud rather than a smaller stand-in.
    public const GgmlType PreviewModel = GgmlType.Base;
    public const GgmlType FinalModel = GgmlType.LargeV3Turbo;

    // One factory per model, both kept loaded. Alternating between them on every
    // cycle would otherwise re-read hundreds of megabytes from disk each time.
    // Processors are cheap but not thread-safe, so each transcription builds its own
    // under the lock.
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly System.Collections.Generic.Dictionary<GgmlType, WhisperFactory> Factories = new();

    public static string PathFor(GgmlType type) => Path.Combine(ModelDir, $"ggml-{type}.bin");

    public static bool IsInstalled(GgmlType type)
    {
        var p = PathFor(type);
        // A partial download leaves a short file behind; anything under 20MB is not a
        // usable model and should be re-fetched rather than loaded and crashed on.
        return File.Exists(p) && new FileInfo(p).Length > 20L * 1024 * 1024;
    }

    /// <summary>
    /// Downloads a model if it is not already present. Reports bytes fetched so a
    /// multi-gigabyte download can show progress rather than appearing to hang.
    /// </summary>
    public static async Task<bool> EnsureInstalled(
        GgmlType type, Action<long, long> onProgress = null, CancellationToken ct = default)
    {
        if (IsInstalled(type)) return true;

        Directory.CreateDirectory(ModelDir);
        var dest = PathFor(type);
        var partial = dest + ".part";

        try
        {
            Log.Write("WHISPER-MODEL", $"downloading {type}");
            using (var src = await WhisperGgmlDownloader.Default
                       .GetGgmlModelAsync(type, cancellationToken: ct).ConfigureAwait(false))
            using (var dst = File.Create(partial))
            {
                var buffer = new byte[1 << 20];
                long total = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    total += read;
                    onProgress?.Invoke(total, 0);   // length is not known up front
                }
            }

            // Only becomes the real file once complete, so an interrupted download can
            // never be mistaken for an installed model.
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(partial, dest);

            Log.Write("WHISPER-MODEL", $"{type} installed, {new FileInfo(dest).Length / 1024 / 1024}MB");
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("WHISPER-MODEL", $"download failed for {type}: {ex.GetType().Name}: {ex.Message}");
            try { if (File.Exists(partial)) File.Delete(partial); } catch { }
            return false;
        }
    }

    /// <summary>Transcribes a 16 kHz mono WAV. Returns null if the model is unavailable.</summary>
    public static async Task<string> Transcribe(GgmlType type, byte[] wav, CancellationToken ct = default)
    {
        if (!IsInstalled(type)) return null;

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!Factories.TryGetValue(type, out var factory))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                factory = WhisperFactory.FromPath(PathFor(type));
                Factories[type] = factory;
                Log.Write("WHISPER-MODEL", $"loaded {type} in {sw.ElapsedMilliseconds}ms");
            }

            using var processor = factory.CreateBuilder().WithLanguage("en").Build();
            using var stream = new MemoryStream(wav, writable: false);

            var text = new System.Text.StringBuilder();
            await foreach (var segment in processor.ProcessAsync(stream, ct).ConfigureAwait(false))
                text.Append(segment.Text);

            return text.ToString().Trim();
        }
        finally { Gate.Release(); }
    }

    // Final-pass models in order of preference. The best one is the default, but a
    // smaller one already on disk is far better than refusing to transcribe — which
    // matters while the ~1.6GB preferred model is still downloading.
    private static readonly GgmlType[] FinalPreference =
        { GgmlType.LargeV3Turbo, GgmlType.SmallEn, GgmlType.Base };

    public static GgmlType BestAvailableFinal()
    {
        foreach (var t in FinalPreference)
            if (IsInstalled(t)) return t;
        return FinalModel;
    }

    /// <summary>Enough installed to transcribe at all, even if not with the best model.</summary>
    public static bool CanTranscribe => FinalPreference.Any(IsInstalled);

    public static bool BothModelsInstalled => IsInstalled(PreviewModel) && IsInstalled(FinalModel);

    public static long InstalledBytes
    {
        get
        {
            long total = 0;
            foreach (var t in new[] { PreviewModel, FinalModel })
                if (IsInstalled(t)) total += new FileInfo(PathFor(t)).Length;
            return total;
        }
    }

    public static void Unload()
    {
        foreach (var f in Factories.Values)
            try { f.Dispose(); } catch { }
        Factories.Clear();
    }
}
