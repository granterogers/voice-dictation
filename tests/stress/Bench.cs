using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using VoiceDictation.Tests;
using Whisper.net.Ggml;

namespace VoiceDictation.Stress;

/// <summary>
/// Compares speech-to-text models on the same synthesized audio.
///
/// The model choice recorded in LocalWhisper was measured on CPU, where Base won on
/// speed by a wide margin and the larger models cost seconds of wait after speaking
/// stops. That trade-off is entirely a CPU trade-off. On a GPU the ranking can
/// invert, so it has to be re-measured rather than reasoned about.
///
/// Reports accuracy and speed per model, plus the domain nouns each one got wrong -
/// which is where the models actually differ, and what no cleanup pass can repair.
/// </summary>
internal static class Bench
{
    public static async Task<int> Run(string[] args)
    {
        var wanted = args.FirstOrDefault(a => a.StartsWith("--models="))
            ?.Split('=')[1].Split(',') ?? new[] { "Base", "SmallEn", "LargeV3Turbo" };

        var models = new List<GgmlType>();
        foreach (var w in wanted)
            if (Enum.TryParse<GgmlType>(w, true, out var t)) models.Add(t);

        // Force the GPU backend rather than hoping it is picked.
        //
        // The CUDA native ships in runtimes\cuda\win-x64, but Whisper.net falls back
        // to CPU SILENTLY when it cannot load it - which is why the first run of this
        // benchmark reported LargeV3Turbo at 0.6x realtime and looked like a GPU that
        // was simply slow. Setting the order explicitly turns a silent fallback into
        // a visible one.
        if (!args.Contains("--cpu"))
        {
            try
            {
                // Vulkan before Cuda. The CUDA native needs cudart/cublas from the
                // CUDA toolkit, which is NOT installed here - Global Autocorrect only
                // works because it bundles its own 523MB copy. Vulkan ships with the
                // NVIDIA driver, so it needs nothing extra and runs on any GPU.
                var order = args.Contains("--cuda")
                    ? new List<Whisper.net.LibraryLoader.RuntimeLibrary>
                      {
                          Whisper.net.LibraryLoader.RuntimeLibrary.Cuda,
                          Whisper.net.LibraryLoader.RuntimeLibrary.Cpu,
                      }
                    : new List<Whisper.net.LibraryLoader.RuntimeLibrary>
                      {
                          Whisper.net.LibraryLoader.RuntimeLibrary.Vulkan,
                          Whisper.net.LibraryLoader.RuntimeLibrary.Cpu,
                      };
                Whisper.net.LibraryLoader.RuntimeOptions.RuntimeLibraryOrder = order;
                Console.WriteLine("runtime order: " + string.Join(", ", order));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"could not set runtime order: {ex.GetType().Name} {ex.Message}");
            }
        }

        // A real recording beats any amount of synthesized speech for choosing a
        // model: the stress corpus could not separate Base, SmallEn and LargeV3Turbo
        // because a speech synthesiser articulates far too clearly.
        var wavArg = args.FirstOrDefault(a => a.StartsWith("--wav="));
        if (wavArg is not null)
        {
            var path = wavArg.Split('=', 2)[1].Trim('"');
            var bytes = System.IO.File.ReadAllBytes(path);
            Console.WriteLine($"{System.IO.Path.GetFileName(path)}  "
                + $"{bytes.Length / 32000.0:0.0}s of real speech\n");

            foreach (var model in models)
            {
                if (!LocalWhisper.IsInstalled(model) && !await LocalWhisper.EnsureInstalled(model))
                {
                    Console.WriteLine($"{model}: download failed");
                    continue;
                }
                LocalWhisper.Unload();
                var sw2 = Stopwatch.StartNew();
                string heard;
                try { heard = await LocalWhisper.Transcribe(model, bytes); }
                catch (Exception ex) { heard = $"<FAILED {ex.GetType().Name}: {ex.Message}>"; }
                sw2.Stop();
                Console.WriteLine($"--- {model}  ({sw2.ElapsedMilliseconds}ms, "
                    + $"{bytes.Length / 32000.0 / (sw2.ElapsedMilliseconds / 1000.0):0.0}x realtime, "
                    + $"{Words(heard).Length} words)");
                Console.WriteLine(heard?.Trim());
                Console.WriteLine();
            }
            LocalWhisper.Unload();
            return 0;
        }

        using var synth = new Synthesizer();

        // Speak once, reuse for every model: the comparison must be of the models,
        // not of two different renderings of the same sentence.
        Console.WriteLine($"Speaking {StressCorpus.All.Count} utterances once...");
        var clips = new List<(StressCorpus.Entry Entry, byte[] Wav)>();
        int n = 0;
        foreach (var e in StressCorpus.All)
        {
            var voice = synth.Voices[n % synth.Voices.Count];
            // Faster than natural on purpose. At a measured pace every model scores
            // near-perfect and the comparison says nothing.
            clips.Add((e, synth.Speak(e.Text, voice, rate: 2)));
            n++;
        }

        double audioSec = clips.Sum(c => (double)c.Wav.Length) / (16000 * 2);
        Console.WriteLine($"{audioSec:0.0}s of audio\n");

        Console.WriteLine($"{"model",-14} {"accuracy",10} {"worst",7} {"time",9} {"xRT",7}");
        Console.WriteLine(new string('-', 52));

        foreach (var model in models)
        {
            if (!LocalWhisper.IsInstalled(model))
            {
                Console.WriteLine($"{model,-14}  downloading...");
                if (!await LocalWhisper.EnsureInstalled(model))
                {
                    Console.WriteLine($"{model,-14}  DOWNLOAD FAILED");
                    continue;
                }
            }

            LocalWhisper.Unload();
            var accs = new List<double>();
            var missed = new List<string>();
            var sw = Stopwatch.StartNew();

            foreach (var (entry, wav) in clips)
            {
                string heard;
                try { heard = await LocalWhisper.Transcribe(model, wav); }
                catch (Exception ex)
                {
                    Console.WriteLine($"{model,-14}  FAILED: {ex.GetType().Name} {ex.Message}");
                    heard = null;
                    break;
                }
                accs.Add(Accuracy(entry.Text, heard));
                missed.AddRange(MissedWords(entry.Text, heard));
            }
            sw.Stop();

            if (accs.Count == 0) continue;

            var sorted = accs.OrderBy(a => a).ToList();
            double median = sorted[sorted.Count / 2];
            double secs = sw.ElapsedMilliseconds / 1000.0;

            Console.WriteLine($"{model,-14} {median,9:P0} {sorted[0],6:P0} "
                + $"{secs,8:0.0}s {audioSec / secs,6:0.0}x");

            var top = missed.GroupBy(w => w).OrderByDescending(g => g.Count())
                .Take(6).Select(g => $"{g.Key}({g.Count()})");
            if (top.Any()) Console.WriteLine($"{"",14} missed: {string.Join(" ", top)}");
        }

        LocalWhisper.Unload();
        return 0;
    }

    private static string[] Words(string s) =>
        Regex.Matches(s ?? "", @"[A-Za-z0-9']+").Select(m => m.Value.ToLowerInvariant()).ToArray();

    private static double Accuracy(string spoken, string heard)
    {
        var want = Words(spoken);
        if (want.Length == 0) return 1;
        var got = Words(heard).ToList();
        int hit = 0;
        foreach (var w in want) if (got.Remove(w)) hit++;
        return (double)hit / want.Length;
    }

    private static IEnumerable<string> MissedWords(string spoken, string heard)
    {
        var got = Words(heard).ToList();
        foreach (var w in Words(spoken))
            if (!got.Remove(w) && w.Length > 3) yield return w;
    }
}
