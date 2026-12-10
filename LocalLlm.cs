using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoiceDictation;

// ============================================================================
// Local language model
//
// llama.cpp's server speaks the OpenAI chat-completions API, which is exactly
// what the cloud path already sends — so using a local model is a matter of
// pointing at a different base address, not a different client.
//
// Global Autocorrect (a sibling app) already runs one: llama-server renamed to
// GlobalAutocorrect-AI.exe, bound to loopback on a free port, with a per-launch
// API key. Rather than loading a second copy of the same model — which will not
// fit alongside it on a laptop GPU — this discovers the running server and
// reuses it.
//
// The port and key are read from the process command line. That sounds invasive
// but exposes nothing new: Windows already makes CommandLine readable to any
// process running as the same user via WMI. The real protection on that server
// is that it binds to 127.0.0.1 only.
// ============================================================================

/// <summary>A reachable local model server.</summary>
internal sealed record LocalEndpoint(Uri BaseAddress, string ApiKey, string ModelPath, int Pid, string Source)
{
    public string ModelName => string.IsNullOrEmpty(ModelPath)
        ? "local"
        : Path.GetFileNameWithoutExtension(ModelPath);
}

internal static class LocalLlm
{
    // Executable names known to be llama.cpp's server. GlobalAutocorrect ships it
    // renamed, so matching on "llama-server" alone would miss it.
    private static readonly string[] ServerExeNames =
    {
        "llama-server",
        "GlobalAutocorrect-AI",
    };

    private static LocalEndpoint _cached;
    private static DateTime _cachedAt = DateTime.MinValue;
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Finds a running llama.cpp server owned by this user. Cached briefly, because
    /// the WMI query is not cheap and a dictation cycle asks more than once.
    /// </summary>
    /// <summary>
    /// Every local server currently running, newest discovery order. Used to adopt a
    /// server this app started before it was restarted, rather than starting a second
    /// copy of the same multi-gigabyte model beside it.
    /// </summary>
    public static List<LocalEndpoint> DiscoverAll()
    {
        var found = new List<LocalEndpoint>();
        try
        {
            foreach (var name in ServerExeNames)
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    using (proc)
                    {
                        var cmd = CommandLineOf(proc.Id);
                        if (string.IsNullOrEmpty(cmd)) continue;
                        if (!int.TryParse(Arg(cmd, "--port"), out int p) || p <= 0) continue;

                        found.Add(new LocalEndpoint(
                            new Uri($"http://127.0.0.1:{p}"),
                            Arg(cmd, "--api-key") ?? "",
                            Arg(cmd, "-m") ?? Arg(cmd, "--model") ?? "",
                            proc.Id,
                            name));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("LOCAL-LLM", "enumeration failed: " + ex.Message);
        }
        return found;
    }

    public static LocalEndpoint Discover(bool force = false)
    {
        if (!force && _cached is not null && DateTime.UtcNow - _cachedAt < CacheFor)
        {
            // Still alive? A stale endpoint is worse than none.
            try { using var _ = Process.GetProcessById(_cached.Pid); return _cached; }
            catch { _cached = null; }
        }

        LocalEndpoint found = null;
        try
        {
            foreach (var name in ServerExeNames)
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    using (proc)
                    {
                        var cmd = CommandLineOf(proc.Id);
                        if (string.IsNullOrEmpty(cmd)) continue;

                        var port = Arg(cmd, "--port");
                        if (!int.TryParse(port, out int p) || p <= 0) continue;

                        found = new LocalEndpoint(
                            new Uri($"http://127.0.0.1:{p}"),
                            Arg(cmd, "--api-key") ?? "",
                            Arg(cmd, "-m") ?? Arg(cmd, "--model") ?? "",
                            proc.Id,
                            name);
                        break;
                    }
                }
                if (found is not null) break;
            }
        }
        catch (Exception ex)
        {
            Log.Write("LOCAL-LLM", "discovery failed: " + ex.Message);
        }

        _cached = found;
        _cachedAt = DateTime.UtcNow;
        return found;
    }

    private static string CommandLineOf(int pid)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}");
            foreach (ManagementObject mo in searcher.Get())
                using (mo)
                    return mo["CommandLine"] as string;
        }
        catch { }
        return null;
    }

    // Pulls a flag's value out of a command line, handling both quoted and bare forms.
    private static string Arg(string commandLine, string flag)
    {
        int i = commandLine.IndexOf(flag + " ", StringComparison.Ordinal);
        if (i < 0) return null;

        int start = i + flag.Length + 1;
        while (start < commandLine.Length && commandLine[start] == ' ') start++;
        if (start >= commandLine.Length) return null;

        if (commandLine[start] == '"')
        {
            int close = commandLine.IndexOf('"', start + 1);
            return close < 0 ? null : commandLine.Substring(start + 1, close - start - 1);
        }

        int end = commandLine.IndexOf(' ', start);
        return end < 0 ? commandLine.Substring(start) : commandLine.Substring(start, end - start);
    }

    /// <summary>Is the endpoint actually answering? A process can exist before it is ready.</summary>
    public static async Task<bool> IsReady(LocalEndpoint ep, CancellationToken ct = default)
    {
        if (ep is null) return false;
        try
        {
            using var http = new HttpClient { BaseAddress = ep.BaseAddress, Timeout = TimeSpan.FromSeconds(4) };
            if (!string.IsNullOrEmpty(ep.ApiKey))
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ep.ApiKey);
            var r = await http.GetAsync("/v1/models", ct).ConfigureAwait(false);
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private static int _primedPid = -1;

    /// <summary>
    /// Process the worked examples once, in the background, so the first real
    /// dictation does not pay for them.
    ///
    /// llama.cpp caches the prompt prefix, which is what makes cleaning a transcript
    /// in several pieces cheap - but the cache is per-process and starts empty.
    /// Measured on the same 124-character request: 987ms on a freshly started server
    /// against 522ms once warm. Global Autocorrect restarts often enough that this is
    /// the common case rather than the rare one - its port changed three times in a
    /// single afternoon - so the first dictation after a restart was reliably the
    /// slowest one.
    ///
    /// max_tokens=1 is enough: the cost being avoided is reading the prefix, not
    /// generating a reply. Failures are ignored by design; this is an optimisation,
    /// and a server that cannot answer it will be caught by IsReady anyway.
    /// </summary>
    public static void PrimeInBackground(LocalEndpoint ep, string systemPrompt)
    {
        if (ep is null || ep.Pid == _primedPid) return;
        _primedPid = ep.Pid;

        _ = Task.Run(async () =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await Complete(ep, systemPrompt, "ok", 0, 1).ConfigureAwait(false);
                Log.Write("LOCAL-LLM-PRIMED", $"{sw.ElapsedMilliseconds}ms, pid {ep.Pid}");
            }
            catch (Exception ex)
            {
                Log.Write("LOCAL-LLM-PRIME-FAILED", $"{ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Chat completion against the local server. Same request shape as the cloud
    /// path, so the calling code does not care which one it got.
    /// </summary>
    public static Task<string> Complete(
        LocalEndpoint ep, string systemPrompt, string userText,
        double temperature, int maxTokens, CancellationToken ct = default)
        => Complete(ep, CleanupPrompt.BuildMessages(systemPrompt, userText),
                    temperature, maxTokens, ct);

    /// <summary>
    /// As above, but with the full message array supplied - the worked examples are
    /// sent as real conversation turns, which is what stops a small instruct model
    /// narrating its reasoning instead of answering (see CleanupPrompt).
    /// </summary>
    public static async Task<string> Complete(
        LocalEndpoint ep, object[] messages,
        double temperature, int maxTokens, CancellationToken ct = default)
    {
        using var http = new HttpClient { BaseAddress = ep.BaseAddress, Timeout = TimeSpan.FromSeconds(120) };
        if (!string.IsNullOrEmpty(ep.ApiKey))
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ep.ApiKey);

        var body = new
        {
            // llama-server serves whatever model it was launched with; the name is
            // accepted and ignored, so send the real one for readable logs.
            model = ep.ModelName,
            messages,
            temperature,
            max_tokens = maxTokens,
            stream = false,
        };

        var resp = await http.PostAsync("/v1/chat/completions",
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), ct)
            .ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.GetProperty("choices")[0]
                  .GetProperty("message").GetProperty("content").GetString() ?? "";
    }
}
