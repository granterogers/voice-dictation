using System;
using System.IO;
using System.Linq;
using System.Net.Http.Headers;
using System.Net.Http;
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

    // whisper.cpp defaults to min(4, hardware_concurrency) threads, which on a
    // 20-core machine leaves most of the CPU idle while the user waits. Measured on
    // this project's reference machine over 13s of noisy speech, with byte-identical
    // transcripts at every setting:
    //
    //   threads   small.en (final)   base (preview)
    //        4       4578 ms            1255 ms
    //        8       2488 ms             865 ms
    //       16       1930 ms             653 ms
    //       20       2022 ms             716 ms
    //
    // Scaling is strongly sublinear and turns back down at full occupancy: past
    // about 16 the threads contend with each other and with everything else on the
    // machine, so claiming every core is slower than leaving some headroom.
    private static readonly int ThreadCount = ChooseThreadCount(Environment.ProcessorCount);

    internal static int ChooseThreadCount(int cores)
    {
        // Half the machine, capped at 16 (where the measured curve peaks) and never
        // below 1 — the app runs in the background while the user is working, so
        // headroom matters more than the last few percent of throughput.
        return Math.Clamp(cores / 2, 1, 16);
    }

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

        // Resumable, because these are large files and a dropped connection part-way
        // through a 1.6GB download must not throw away what already arrived. The .part
        // file is kept between attempts and the transfer continues from its length via
        // an HTTP Range request; the host returns 206 for these.
        for (int attempt = 1; attempt <= MaxDownloadAttempts; attempt++)
        {
            long have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            try
            {
                using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                using var req = new HttpRequestMessage(HttpMethod.Get, UrlFor(type));
                if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);

                using var resp = await http.SendAsync(
                    req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

                // A server that ignores Range restarts the file, so the local copy has
                // to go too or the two halves would be spliced into a corrupt model.
                if (have > 0 && resp.StatusCode != System.Net.HttpStatusCode.PartialContent)
                {
                    Log.Write("WHISPER-MODEL", "server ignored Range - restarting");
                    try { File.Delete(partial); } catch { }
                    have = 0;
                }
                resp.EnsureSuccessStatusCode();

                long total = (resp.Content.Headers.ContentLength ?? 0) + have;

                using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                using (var dst = new FileStream(partial, have > 0 ? FileMode.Append : FileMode.Create,
                                                FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[1 << 20];
                    long done = have;
                    int read;
                    while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        done += read;
                        onProgress?.Invoke(done, total);
                    }
                }

                if (File.Exists(dest)) File.Delete(dest);
                File.Move(partial, dest);
                Log.Write("WHISPER-MODEL", $"{type} installed, {new FileInfo(dest).Length / 1024 / 1024}MB");
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
            catch (Exception ex)
            {
                long now = File.Exists(partial) ? new FileInfo(partial).Length : 0;
                Log.Write("WHISPER-MODEL",
                    $"attempt {attempt}/{MaxDownloadAttempts} for {type} stopped at {now / 1024 / 1024}MB: "
                    + $"{ex.GetType().Name}: {ex.Message}");

                // Keep the .part: the next attempt continues from it rather than
                // starting the whole download again.
                if (attempt == MaxDownloadAttempts) return false;
                try { await Task.Delay(TimeSpan.FromSeconds(3 * attempt), ct).ConfigureAwait(false); }
                catch { return false; }
            }
        }
        return false;
    }

    private const int MaxDownloadAttempts = 8;

    // Whisper.net's downloader has no resume, so the model is fetched directly from
    // the same repository it would use.
    private static string UrlFor(GgmlType type)
    {
        var name = type switch
        {
            GgmlType.LargeV3Turbo => "large-v3-turbo",
            GgmlType.SmallEn => "small.en",
            GgmlType.Small => "small",
            GgmlType.Base => "base",
            GgmlType.BaseEn => "base.en",
            GgmlType.Tiny => "tiny",
            GgmlType.TinyEn => "tiny.en",
            GgmlType.Medium => "medium",
            GgmlType.MediumEn => "medium.en",
            _ => "base",
        };
        return $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-{name}.bin";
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
                Log.Write("WHISPER-MODEL",
                    $"loaded {type} in {sw.ElapsedMilliseconds}ms, {ThreadCount} threads "
                    + $"of {Environment.ProcessorCount} cores");
            }

            using var processor = factory.CreateBuilder()
                .WithLanguage("en")
                .WithThreads(ThreadCount)
                .Build();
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
