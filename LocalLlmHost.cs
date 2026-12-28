using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoiceDictation;

// ============================================================================
// Running our own local model server
//
// Used only when no llama.cpp server is already running. When Global Autocorrect
// is up, LocalLlm reuses its server instead — loading a second copy of a
// multi-gigabyte model would not fit alongside it on a laptop GPU.
//
// Nothing is downloaded that is already on the machine. A full llama.cpp build
// and several GGUF models usually exist in Global Autocorrect's cache, and
// reusing them turns a multi-gigabyte download into none at all. llama.cpp is
// MIT-licensed and the models are public weights, so this is only a matter of
// not fetching the same bytes twice.
// ============================================================================
internal static class LocalLlmHost
{
    public static string CacheDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "VoiceDictation");

    private static Process _proc;
    private static LocalEndpoint _endpoint;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    // ------------------------------------------------------------------ finding

    /// <summary>Directories that may hold an unpacked llama.cpp build.</summary>
    private static IEnumerable<string> ServerSearchRoots()
    {
        yield return Path.Combine(CacheDir, "llama");

        var ga = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GlobalAutocorrect", "cache", "llama");
        if (Directory.Exists(ga)) yield return ga;
    }

    /// <summary>
    /// A usable llama-server. Prefers CUDA when present, since a GPU build is an
    /// order of magnitude faster, and the exe is a thin launcher that needs its
    /// sibling DLLs — so the whole directory matters, not just the file.
    /// </summary>
    public static string FindServerBinary()
    {
        foreach (var root in ServerSearchRoots())
        {
            if (!Directory.Exists(root)) continue;
            foreach (var flavour in new[] { "cuda", "cpu" })
            {
                var hits = Directory.GetDirectories(root, flavour, SearchOption.AllDirectories);
                foreach (var dir in hits.OrderByDescending(d => d))
                {
                    var exe = Path.Combine(dir, "llama-server.exe");
                    // Siblings prove it is a real unpacked build rather than a stub.
                    if (File.Exists(exe) && File.Exists(Path.Combine(dir, "llama-server-impl.dll")))
                        return exe;
                }
            }
        }
        return null;
    }

    private static IEnumerable<string> ModelSearchDirs()
    {
        yield return Path.Combine(CacheDir, "models");

        var ga = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GlobalAutocorrect", "cache", "models");
        if (Directory.Exists(ga)) yield return ga;
    }

    // Models known to do this job well, best first. Matched on filename.
    //
    // Size is a poor proxy for fitness here and picking the smallest file twice led
    // to the wrong model. Measured on this project's failure corpus:
    //
    //                      detect nonsense   narrates at 429 chars   keeps every word
    //   Qwen3-4B-Instruct       7/8 @ 48ms            no                   yes
    //   gemma-4-E4B             0/3                   yes                  yes
    //
    // The detection figure is why the preference exists at all. gemma-4-E4B answers
    // "OK" to every broken transcript, which makes a sense check on it worthless;
    // Qwen3-4B-Instruct-2507 is the non-thinking instruct variant and judges reliably
    // in a single token. Neither model can REPAIR a mis-hearing - see SenseCheck.
    private static readonly string[] PreferredModels =
    {
        "qwen3-4b-instruct",
        "qwen3-4b",
        "gemma-3-4b",
    };

    /// <summary>
    /// The best GGUF available: a known-good model if one is installed, otherwise the
    /// smallest, which at least loads quickly and leaves room for Whisper.
    /// </summary>
    public static string FindModel()
    {
        var all = new List<FileInfo>();
        foreach (var dir in ModelSearchDirs())
        {
            if (!Directory.Exists(dir)) continue;
            all.AddRange(Directory.GetFiles(dir, "*.gguf").Select(f => new FileInfo(f))
                .Where(f => f.Length > 100L * 1024 * 1024));
        }

        foreach (var wanted in PreferredModels)
        {
            var hit = all.FirstOrDefault(f =>
                f.Name.Replace("_", "-").Contains(wanted, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit.FullName;
        }

        return all.OrderBy(f => f.Length).FirstOrDefault()?.FullName;
    }

    /// <summary>True when the installed model is one we have measured for this job.</summary>
    public static bool HasPreferredModel()
    {
        var m = FindModel();
        if (m is null) return false;
        var name = Path.GetFileName(m).Replace("_", "-");
        return PreferredModels.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    public static bool CanRunWithoutDownloading => FindServerBinary() is not null && FindModel() is not null;

    // ------------------------------------------------------------------ running

    /// <summary>
    /// Starts a server if we can, and returns its endpoint. Idempotent: a server we
    /// already started and that is still alive is reused.
    /// </summary>
    public static async Task<LocalEndpoint> EnsureRunning(CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_proc is { HasExited: false } && _endpoint is not null) return _endpoint;

            var exe = FindServerBinary();
            var model = FindModel();
            if (exe is null || model is null)
            {
                Log.Write("LLM-HOST", $"cannot start: exe={(exe is null ? "missing" : "ok")} model={(model is null ? "missing" : "ok")}");
                return null;
            }

            // Adopt a server already serving this model instead of starting another.
            //
            // The server is a separate process that outlives the app, so every restart
            // used to start a fresh one beside the last. Three models then shared an
            // 8GB GPU and cleanup went from ~500ms to 10.7s - slow enough that the live
            // preview went stale and auto-stop fired while the user was still speaking.
            // A leak here does not look like a leak; it looks like the app cutting out.
            foreach (var existing in LocalLlm.DiscoverAll())
            {
                if (!string.Equals(Path.GetFullPath(existing.ModelPath ?? ""),
                                   Path.GetFullPath(model),
                                   StringComparison.OrdinalIgnoreCase)) continue;
                if (!await LocalLlm.IsReady(existing, ct).ConfigureAwait(false)) continue;

                Log.Write("LLM-HOST", $"adopted existing server pid {existing.Pid} on {existing.BaseAddress}");
                _endpoint = existing;
                MarkUsed();
                try { _proc = Process.GetProcessById(existing.Pid); JobLifetime.Adopt(_proc); } catch { }
                return _endpoint;
            }

            int port = FreePort();
            string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

            var args =
                $"-m \"{model}\" --host 127.0.0.1 --port {port} --api-key {key} " +
                // -ngl offloads to GPU when the build supports it and is ignored otherwise.
                "-ngl 99 -c 4096 --no-slots --reasoning-budget 0";

            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            Log.Write("LLM-HOST", $"starting {Path.GetFileName(exe)} with {Path.GetFileName(model)} on port {port}");
            _proc = Process.Start(psi);
            if (_proc is null) { Log.Write("LLM-HOST", "Process.Start returned null"); return null; }

            // Tie it to this app: without a job object a crash would orphan a process
            // holding gigabytes of memory, with no obvious owner to kill.
            JobLifetime.Adopt(_proc);

            // Drain the pipes, else the child blocks once they fill.
            _ = Task.Run(() => { try { _proc.StandardOutput.ReadToEnd(); } catch { } });
            _ = Task.Run(() => { try { _proc.StandardError.ReadToEnd(); } catch { } });

            var candidate = new LocalEndpoint(
                new Uri($"http://127.0.0.1:{port}"), key, model, _proc.Id, "VoiceDictation");

            // Loading several gigabytes takes a while; poll rather than guess a delay.
            var deadline = DateTime.UtcNow.AddMinutes(3);
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                if (_proc.HasExited) { Log.Write("LLM-HOST", $"exited early, code {_proc.ExitCode}"); return null; }
                if (await LocalLlm.IsReady(candidate, ct).ConfigureAwait(false))
                {
                    _endpoint = candidate;
                    MarkUsed();
                    Log.Write("LLM-HOST", $"ready on {candidate.BaseAddress} model={candidate.ModelName}");
                    return _endpoint;
                }
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }

            Log.Write("LLM-HOST", "did not become ready within 3 minutes");
            Stop();
            return null;
        }
        catch (Exception ex)
        {
            Log.Write("LLM-HOST", $"start failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally { Gate.Release(); }
    }

    public static void Stop()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch { }
        _proc = null;
        _endpoint = null;
    }

    /// <summary>
    /// When the server was last known to be wanted. Updated by EnsureRunning and by
    /// the app at the start and end of every dictation, so an idle shutdown measures
    /// time since the user last needed cleanup rather than time since the process
    /// started.
    /// </summary>
    public static DateTime LastUsedUtc { get; private set; } = DateTime.UtcNow;

    public static void MarkUsed() => LastUsedUtc = DateTime.UtcNow;

    public static bool IsRunning => _proc is { HasExited: false } || _endpoint is not null;

    /// <summary>
    /// Shuts the server down when it has gone unused for <paramref name="idleMinutes"/>.
    ///
    /// The model sits on roughly 1.5 GB of resident memory at 0% CPU between
    /// dictations, which is the single largest thing this app holds and the only one
    /// that buys nothing while idle. Reloading costs about 4.6 seconds, and the app
    /// hides that by starting the server when a dictation BEGINS rather than when
    /// cleanup needs it - the user is speaking throughout, and nothing they can see
    /// depends on this process.
    /// </summary>
    /// <returns>True if it was shut down by this call.</returns>
    public static bool StopIfIdle(int idleMinutes)
    {
        if (idleMinutes <= 0 || !IsRunning) return false;
        if ((DateTime.UtcNow - LastUsedUtc).TotalMinutes < idleMinutes) return false;

        Log.Write("LLM-HOST-IDLE",
            $"unused for {idleMinutes}min - releasing the model to free memory");
        Stop();
        return true;
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    // ------------------------------------------------------------------ installing

    /// <summary>
    /// Downloads a llama.cpp CPU build if none is on the machine. The CPU archive is
    /// about 24MB; the CUDA one is over 350MB plus a separate runtime, which is not a
    /// reasonable download to impose, so the GPU build is only ever reused, never fetched.
    /// </summary>
    public static async Task<bool> EnsureServerInstalled(Action<string> status = null, CancellationToken ct = default)
    {
        if (FindServerBinary() is not null) { status?.Invoke("llama.cpp already available"); return true; }

        try
        {
            status?.Invoke("Finding the latest llama.cpp build…");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("voice-dictation");

            var json = await http.GetStringAsync(
                "https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=5", ct).ConfigureAwait(false);

            string url = null, name = null;
            using (var doc = JsonDocument.Parse(json))
                foreach (var rel in doc.RootElement.EnumerateArray())
                {
                    foreach (var asset in rel.GetProperty("assets").EnumerateArray())
                    {
                        var n = asset.GetProperty("name").GetString() ?? "";
                        if (!n.Contains("bin-win-cpu-x64", StringComparison.OrdinalIgnoreCase)) continue;
                        url = asset.GetProperty("browser_download_url").GetString();
                        name = n;
                        break;
                    }
                    if (url is not null) break;
                }

            if (url is null) { status?.Invoke("No suitable llama.cpp build found."); return false; }

            var target = Path.Combine(CacheDir, "llama", Path.GetFileNameWithoutExtension(name), "cpu");
            Directory.CreateDirectory(target);
            var zip = Path.Combine(CacheDir, name);

            status?.Invoke($"Downloading {name}…");
            Log.Write("LLM-HOST", $"downloading {url}");
            await using (var src = await http.GetStreamAsync(url, ct).ConfigureAwait(false))
            await using (var dst = File.Create(zip))
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);

            status?.Invoke("Unpacking…");
            ZipFile.ExtractToDirectory(zip, target, overwriteFiles: true);
            try { File.Delete(zip); } catch { }

            bool ok = FindServerBinary() is not null;
            Log.Write("LLM-HOST", ok ? "llama.cpp installed" : "unpacked but no server binary found");
            status?.Invoke(ok ? "llama.cpp installed" : "Unpacked, but no server binary was found.");
            return ok;
        }
        catch (Exception ex)
        {
            Log.Write("LLM-HOST", $"install failed: {ex.GetType().Name}: {ex.Message}");
            status?.Invoke("Download failed — see voice-dictation.log.");
            return false;
        }
    }
}

// Kills child processes when this app exits, even after a crash. Without it a
// server holding gigabytes of memory would be left behind with no obvious owner.
internal static class JobLifetime
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attrs, string name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    private const int ExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x2000;

    private static IntPtr _job = IntPtr.Zero;

    public static void Adopt(Process proc)
    {
        try
        {
            if (_job == IntPtr.Zero)
            {
                _job = CreateJobObject(IntPtr.Zero, null);
                if (_job == IntPtr.Zero) return;

                // JOBOBJECT_EXTENDED_LIMIT_INFORMATION: the LimitFlags field sits at
                // offset 16 of the embedded BASIC_LIMIT_INFORMATION on x64.
                int size = Marshal.SizeOf<long>() * 6 + Marshal.SizeOf<IntPtr>() * 2 + 48;
                var ptr = Marshal.AllocHGlobal(size);
                try
                {
                    for (int i = 0; i < size; i++) Marshal.WriteByte(ptr, i, 0);
                    Marshal.WriteInt32(ptr, 16, unchecked((int)KillOnJobClose));
                    SetInformationJobObject(_job, ExtendedLimitInformation, ptr, (uint)size);
                }
                finally { Marshal.FreeHGlobal(ptr); }
            }

            AssignProcessToJobObject(_job, proc.Handle);
        }
        catch { }
    }
}
