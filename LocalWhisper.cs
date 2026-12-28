using System;
using System.Collections.Generic;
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

    // Measured on this project's reference machine, 13s of noisy speech, 10 threads
    // (the count ChooseThreadCount picks on a 20-core CPU):
    //
    //   Base          141MB    748ms   17.4x realtime
    //   SmallEn       465MB   2217ms    5.9x
    //   LargeV3Turbo  1.5GB   9423ms    1.4x
    //
    // Base was once the default for BOTH passes, chosen against these numbers on a
    // single clip where it read "earlier" and "microvellum" correctly and SmallEn did
    // not. That clip was misleading.
    //
    // Re-measured on real dictation kept from this machine, 10.4s of ordinary speech,
    // the gap is not subtle:
    //
    //   Base          "Constie Margot answered the question as well, it wasn't a kiss."
    //   SmallEn       "The customer had got an answer to their question, so it wasn't my case."
    //   LargeV3Turbo  "The customer got an answer to their question, so I'm not going
    //                  to put it in my case."
    //
    // Base is not slightly worse there, it is unusable. The earlier comparison, and
    // the synthesized stress corpus, both missed this because clearly articulated
    // speech does not separate these models at all - every one of them scored
    // identically on the corpus. Only a real voice discriminates.
    //
    // So the passes are split. The PREVIEW only has to drive auto-stop, which counts
    // words rather than reading them, so it stays on Base and stays fast. The FINAL
    // pass is what reaches the clipboard and moves to SmallEn.
    //
    // LargeV3Turbo is better again, and is the right choice the moment the GPU is
    // free: on CPU it runs at 0.9x realtime, so it would add ten seconds of waiting
    // to ten seconds of speech. Vulkan loads and works, but another application's
    // 5.11GB model currently leaves it a few hundred MB of an 8GB card, which makes
    // the GPU path four times SLOWER than CPU. Revisit when that changes.
    //
    // Where the models still differ is domain nouns, and no cleanup pass can repair
    // those: it cannot restore a word that was never heard.
    public const GgmlType PreviewModel = GgmlType.Base;
    public const GgmlType FinalModel = GgmlType.SmallEn;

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
                // Infinite, deliberately: HttpClient.Timeout covers reading the response
                // body as well as the headers, so any finite value would abort a large
                // download part-way through however healthy the connection. Stalls are
                // caught per-read below instead.
                using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                using var req = new HttpRequestMessage(HttpMethod.Get, UrlFor(type));
                if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);

                using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connect.CancelAfter(ConnectTimeout);
                using var resp = await http.SendAsync(
                    req, HttpCompletionOption.ResponseHeadersRead, connect.Token).ConfigureAwait(false);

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

                    while (true)
                    {
                        // Each read gets its own deadline. Without one a half-open
                        // connection — the server gone, no FIN delivered — leaves this
                        // await pending forever: the download simply stops, no exception
                        // is thrown, and the retry loop below never runs. Observed in
                        // practice, stuck at 754MB of 1.6GB for three hours with the
                        // process still alive and the file untouched.
                        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        stall.CancelAfter(StallTimeout);

                        int read;
                        try
                        {
                            read = await src.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            // Surfaced as an IOException so the catch below treats it as
                            // an ordinary transfer failure and resumes from the .part.
                            throw new IOException(
                                $"no data for {StallTimeout.TotalSeconds:0}s at {done / 1024 / 1024}MB");
                        }

                        if (read <= 0) break;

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

    // How long to wait for the connection and headers. Generous, because this is one
    // round trip to a CDN and a slow link should not be mistaken for a dead one.
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(60);

    // How long a transfer may produce no bytes at all before it is treated as dead and
    // resumed. Measured against the buffer rather than the whole download, so a slow
    // but living connection is never interrupted: at 1MB reads even a 100 kB/s link
    // delivers something every ten seconds.
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(45);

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
    /// <summary>One transcribed span, with the audio times it covers.</summary>
    public readonly record struct Seg(string Text, double Start, double End);

    private static int _backendReady;
    private static string _backend = "cpu";

    /// <summary>Which backend transcription is running on, for the log and the UI.</summary>
    public static string Backend => _backend;

    /// <summary>
    /// Chooses the native backend, once, before the first model is loaded.
    ///
    /// The app shipped ONLY the CPU runtime until now, so every "is the GPU worth
    /// it?" measurement was answering a question the app could not act on - there
    /// was no GPU backend in the published build to select.
    ///
    /// Vulkan is tried first and the CPU is kept behind it, because the list is a
    /// fallback chain: if the Vulkan native library cannot load - no driver, no
    /// suitable device, a headless session - the loader moves down it silently and
    /// transcription still works. That silence is also the trap. It is exactly how
    /// forcing CUDA previously looked like it was working while running on the CPU,
    /// so the chosen order is logged rather than assumed.
    /// </summary>
    public static void ConfigureBackend(bool useGpu)
    {
        if (Interlocked.Exchange(ref _backendReady, 1) == 1) return;

        try
        {
            var order = new List<Whisper.net.LibraryLoader.RuntimeLibrary>();
            if (useGpu) order.Add(Whisper.net.LibraryLoader.RuntimeLibrary.Vulkan);
            order.Add(Whisper.net.LibraryLoader.RuntimeLibrary.Cpu);

            Whisper.net.LibraryLoader.RuntimeOptions.RuntimeLibraryOrder = order;
            _backend = useGpu ? "vulkan->cpu" : "cpu";
            Log.Write("WHISPER-BACKEND", $"order: {string.Join(" -> ", order)}");
        }
        catch (Exception ex)
        {
            // Never fatal: the default order still transcribes.
            Log.Write("WHISPER-BACKEND-FAILED", ex.GetType().Name + ": " + ex.Message);
        }
    }

    public static async Task<string> Transcribe(GgmlType type, byte[] wav, CancellationToken ct = default)
    {
        var segs = await TranscribeSegments(type, wav, ct).ConfigureAwait(false);
        if (segs is null) return null;
        return string.Concat(segs.Select(x => x.Text)).Trim();
    }

    /// <summary>
    /// Transcribes, keeping each segment's start and end time.
    ///
    /// The live preview needs these to accumulate text rather than replace it. A
    /// preview that re-transcribes a fixed window of the tail can never grow past
    /// that window, so the overlay stops keeping up with a speaker who is still
    /// talking. With times, everything the recogniser has stopped revising can be
    /// committed and only the live edge re-read, which keeps the cost flat AND lets
    /// the text accumulate.
    /// </summary>
    public static async Task<List<Seg>> TranscribeSegments(
        GgmlType type, byte[] wav, CancellationToken ct = default)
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
                    $"loaded {type} in {sw.ElapsedMilliseconds}ms on {_backend}, "
                    + $"{ThreadCount} threads of {Environment.ProcessorCount} cores");
            }

            using var processor = factory.CreateBuilder()
                .WithLanguage("en")
                .WithThreads(ThreadCount)
                .Build();
            using var stream = new MemoryStream(wav, writable: false);

            var segs = new List<Seg>();
            await foreach (var segment in processor.ProcessAsync(stream, ct).ConfigureAwait(false))
                segs.Add(new Seg(segment.Text,
                                 segment.Start.TotalSeconds,
                                 segment.End.TotalSeconds));

            return segs;
        }
        finally { Gate.Release(); }
    }

    // Final-pass models in order of preference. SmallEn first, for the reason given
    // above; Base remains the last resort because any model beats refusing to
    // transcribe, and it is the one guaranteed to be installed.
    private static readonly GgmlType[] FinalPreference =
        { GgmlType.SmallEn, GgmlType.LargeV3Turbo, GgmlType.Base };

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
            // Distinct: preview and final are the same model now, and counting it
            // twice would report double the disk actually used.
            foreach (var t in new[] { PreviewModel, FinalModel }.Distinct())
                if (IsInstalled(t)) total += new FileInfo(PathFor(t)).Length;
            return total;
        }
    }

    /// <summary>
    /// Loads a model's weights into the factory cache ahead of time.
    ///
    /// The factories are cached for the life of the process and only released on
    /// Quit, so the load cost is paid exactly once - but it was being paid on the
    /// user's FIRST dictation, where it sits directly between pressing the hotkey
    /// and seeing any text. Doing it at launch moves that cost off the path the
    /// user waits on, without adding any steady-state memory: the same weights were
    /// going to be resident from the first dictation onwards either way.
    /// </summary>
    public static async Task Prewarm(GgmlType type, CancellationToken ct = default)
    {
        if (!IsInstalled(type)) return;

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Factories.ContainsKey(type)) return;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            Factories[type] = WhisperFactory.FromPath(PathFor(type));
            Log.Write("WHISPER-PREWARM",
                $"loaded {type} in {sw.ElapsedMilliseconds}ms on {_backend}");
        }
        catch (Exception ex)
        {
            // Prewarming is an optimisation. If it fails the normal lazy load runs.
            Log.Write("WHISPER-PREWARM-FAILED", $"{type}: {ex.GetType().Name}: {ex.Message}");
        }
        finally { Gate.Release(); }
    }

    public static void Unload()
    {
        foreach (var f in Factories.Values)
            try { f.Dispose(); } catch { }
        Factories.Clear();
    }
}
