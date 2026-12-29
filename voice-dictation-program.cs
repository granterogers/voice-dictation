// ============================================================================
// VoiceDictation — Win+\ to record, auto-stops on silence, transcribes & polishes
// C# / .NET 8 / Windows Forms / NAudio
// ============================================================================
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net.Http;
using System.Linq;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.Wave;

namespace VoiceDictation;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Renders the REAL overlay offscreen to PNGs and exits. Not a debug leftover:
        // it is the only way to see this window as the user sees it.
        //
        // The dictation overlay cannot be checked by eye while it is being built. It
        // is WS_EX_NOACTIVATE and topmost, it appears over whatever the user is
        // working in, and bringing it up to look at it interrupts them - which they
        // have asked not to happen.
        //
        // Rendering the control on its own was tried instead, and was not enough. It
        // passed while the assembled overlay showed a black rectangle and a smeared
        // second copy of the status line, because the bug was in how the control
        // composed with its PARENT. Only the whole window shows that.
        if (args.Length >= 2 && args[0] == "--render-overlay")
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            OverlayRenderCheck.Run(args[1]);
            return;
        }

        using var mutex = new Mutex(true, "VoiceDictation_SingleInstance", out bool isNew);
        if (!isNew) return;

        // A fatal exception used to leave NOTHING in the trace log. The app simply
        // vanished, and the only record was an APPCRASH entry in the Windows event
        // log naming KERNELBASE.dll and an exception code - which says a managed
        // exception escaped, and nothing whatsoever about which one or from where.
        //
        // Diagnosing the clipboard crash meant going and finding that event. Writing
        // the exception here costs nothing and turns the same failure into one line
        // in the file this project already tells you to read first (AGENTS.md s6).
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            Log.Write("FATAL", ex is null
                ? "unhandled non-exception: " + e.ExceptionObject
                : $"{ex.GetType().FullName}: {ex.Message}\n{ex.StackTrace}");
        };

        // Exceptions on the WinForms UI thread. Logged and swallowed: a failed menu
        // click or paint should not take the tray icon down with it.
        Application.ThreadException += (_, e) =>
            Log.Write("UI-EXCEPTION",
                $"{e.Exception.GetType().FullName}: {e.Exception.Message}\n{e.Exception.StackTrace}");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        // A faulted Task whose exception is never observed. Harmless to log, and this
        // pipeline is almost entirely background tasks.
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Write("UNOBSERVED-TASK", e.Exception.GetBaseException().ToString());
            e.SetObserved();
        };

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayApp());
    }
}

// Diagnostic trace, written next to the exe. Deliberately never records API keys or
// credentials - only pipeline stage names, sound file names, and transcript text.
// Log moved to Log.cs so the speech and formatting code can be compiled into a
// test project without dragging in WinForms and NAudio. See tests/.

static class SoundPlayback
{
    // Fire-and-forget WAV playback with volume control (System.Media.SoundPlayer has no
    // volume API, so this uses NAudio instead). Each call owns its own reader/output pair,
    // disposed when playback finishes so overlapping sounds don't step on each other.
    public static void Play(string path, int volumePercent)
    {
        try
        {
            if (!File.Exists(path)) { Log.Write("SOUND-MISSING", path); return; }
            var reader = new NAudio.Wave.AudioFileReader(path)
            {
                Volume = Math.Clamp(volumePercent, 0, 100) / 100f
            };
            var output = new NAudio.Wave.WaveOutEvent();
            output.Init(reader);
            output.PlaybackStopped += (_, _) => { output.Dispose(); reader.Dispose(); };
            output.Play();
        }
        // Swallowing this used to mean a sound that silently never played — with MP3
        // in the mix (which needs a decoder NAudio resolves at runtime) that would be
        // indistinguishable from sounds being switched off.
        catch (Exception ex) { Log.Write("SOUND-FAILED", $"{Path.GetFileName(path)}: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>
    /// How long a sound file plays for, or 0 if it cannot be read. Used to work out
    /// how much of the start of a recording is the app's own chime rather than the
    /// user (see AudioRecorder's lead-in).
    /// </summary>
    public static double DurationSeconds(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return 0;
            using var reader = new NAudio.Wave.AudioFileReader(path);
            return reader.TotalTime.TotalSeconds;
        }
        catch (Exception ex)
        {
            Log.Write("SOUND-DURATION-FAILED", $"{Path.GetFileName(path)}: {ex.Message}");
            return 0;
        }
    }
}

static class AppVersion
{
    public static readonly string Current =
        Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "v0.0.0-dev";
}

// ============================================================================
// Settings
// ============================================================================

class AppSettings
{
    public string SoundStart { get; set; } = "enter_voice_mode.mp3";
    public string SoundDone { get; set; } = "exit_voice_mode.mp3";
    public string SoundError { get; set; } = "disconnected.mp3";
    public bool SoundsEnabled { get; set; } = true;
    public int SoundVolume { get; set; } = 60;
    public string SoundScheme { get; set; } = "Claude";

    // Curated presets. Chosen by measuring every WAV in C:\Windows\Media for duration
    // and RMS level, then picking short + quiet combinations; the defaults above were
    // 0.84s/1.07s/2.11s, which is why the old set felt loud and drawn out. Each scheme
    // pairs a lighter "start" against a slightly more settled "done" so the two stay
    // distinguishable even at low volume.
    public static readonly (string Name, string Start, string Done, string Error)[] SoundSchemes =
    {
        // name        start                           done                       error
        // Claude's own voice-mode SFX, extracted from the installed desktop app into
        // sounds\. Local use only — these are Anthropic assets, never commit them.
        ("Claude",    "enter_voice_mode.mp3",         "exit_voice_mode.mp3",      "disconnected.mp3"),
        ("Minimal",   "Windows Navigation Start.wav", "Windows Menu Command.wav", "Windows Information Bar.wav"),
        ("Soft",      "Windows Feed Discovered.wav",  "ding.wav",                 "Windows Pop-up Blocked.wav"),
        ("Crisp",     "Windows Startup.wav",          "Windows Recycle.wav",      "Windows Error.wav"),
        ("Window",    "Windows Restore.wav",          "Windows Minimize.wav",     "Windows Recycle.wav"),
        ("Classic",   "Speech On.wav",                "Speech Off.wav",           "Windows Foreground.wav"),
    };
    public float OverlayFontSize { get; set; } = 10.5f;        // dictated text
    public float OverlayTitleFontSize { get; set; } = 10f;     // the status line
    public int OverlayBgR { get; set; } = 24;
    public int OverlayBgG { get; set; } = 24;
    public int OverlayBgB { get; set; } = 28;
    public int OverlayOpacity { get; set; } = 90;
    public int TextColorR { get; set; } = 230;
    public int TextColorG { get; set; } = 230;
    public int TextColorB { get; set; } = 230;
    public int StatusColorR { get; set; } = 120;
    public int StatusColorG { get; set; } = 180;
    public int StatusColorB { get; set; } = 255;
    public int InputDeviceIndex { get; set; } = -1;

    // Seconds of no NEW transcribed words before dictation finishes by itself.
    // 0 = never stop automatically (end it with a click or the hotkey).
    public int SilenceTimeoutSec { get; set; } = 5;

    // Diagnostics: keep the audio of each dictation next to the log, with what the
    // recogniser made of it. Off by default - the WAVs are large and they are a
    // recording of the user's voice, so nothing is written unless this is turned on
    // deliberately.
    //
    // Exists because the choice of speech model cannot be settled on synthesized
    // speech: Base, SmallEn and LargeV3Turbo all scored identically on the stress
    // corpus, which is too clean to separate them. Only real audio discriminates.
    public bool KeepAudio { get; set; } = false;

    // Say this word to finish dictation immediately instead of waiting out the
    // silence timeout. The word is a command, so it is stripped from the result and
    // never reaches the clipboard - see StopKeyword.
    //
    // Existing installs have no value saved for either of these. StopKeywordEnabled
    // deserializes to false there, which is the right default for someone who never
    // asked for it: a word that silently cuts a recording short is a bad surprise.
    // A new install gets it on, because the keyword is why it exists.
    /// <summary>
    /// Use the GPU for transcription when one is usable. On by default: the fallback
    /// to CPU is automatic, so the only cost of trying is a failed library load at
    /// startup. Off is for diagnosing a suspected driver problem.
    /// </summary>
    public bool UseGpu { get; set; } = true;

    public string StopKeyword { get; set; } = global::StopKeyword.DefaultKeyword;
    public bool StopKeywordEnabled { get; set; } = true;

    /// <summary>
    /// Hold the microphone while idle and start dictating when the wake phrase is
    /// spoken, with no hotkey and no click.
    ///
    /// OFF by default, and deliberately so. This is the only setting in the app that
    /// keeps the microphone open when the user has not asked for anything, and that
    /// is a decision to opt into rather than to discover. It also needs a local
    /// speech model: WakeWordListener refuses to start without one rather than
    /// streaming the room to an API.
    /// </summary>
    public bool WakeWordEnabled { get; set; } = false;

    /// <summary>
    /// The phrase that starts dictation. A phrase rather than a word because the
    /// listener is running all day - see WakeWord for why two ordinary words beat one
    /// unusual one.
    /// </summary>
    public string WakeWord { get; set; } = global::WakeWord.DefaultStartPhrase;

    /// <summary>
    /// Release the local cleanup model after this many minutes without a dictation.
    /// 0 never releases it.
    ///
    /// It holds roughly 1.5 GB resident at 0% CPU between dictations - the largest
    /// thing this app keeps and the only one that buys nothing while idle. Reloading
    /// costs about 4.6 seconds, which the app hides by starting the server when a
    /// dictation BEGINS: the user speaks for longer than that, and nothing visible
    /// during dictation depends on this process.
    /// </summary>
    public int LlmIdleMinutes { get; set; } = 15;

    // Light/dark for every window, including the overlay. This stays the *effective*
    // mode — the overlay and tray menu read it directly and know nothing about
    // following Windows — while ThemeMode records what the user actually chose.
    public bool DarkTheme { get; set; } = true;

    // "Auto" (follow Windows, the default for a new install), "Light" or "Dark".
    // Existing installs have no value for this and would deserialize to null, which
    // must keep their saved DarkTheme rather than silently switching them to Auto —
    // see TrayApp where it is resolved.
    public string ThemeMode { get; set; }

    // false = Groq cloud (default). true = local models only, nothing leaves the PC.
    public bool OfflineMode { get; set; } = false;
    // The instruction sent with every cleanup. Editable in Settings; the worked
    // examples that go with it live in CleanupPrompt and are not user-editable,
    // because they are what stops a small local model narrating instead of
    // answering.
    public string PolishPrompt { get; set; } = CleanupPrompt.DefaultSystemPrompt;

    public static readonly string MediaDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");

    // Sounds shipped next to the exe. Not committed to the repo — see .gitignore.
    public static readonly string LocalSoundsDir = Path.Combine(AppContext.BaseDirectory, "sounds");

    // The default scheme points at files in sounds\, which is gitignored — so on a
    // fresh clone they are absent. Rather than going silently mute, fall back to this
    // all-Windows scheme, which exists on every machine.
    private static readonly (string Start, string Done, string Error) FallbackScheme =
        ("Windows Feed Discovered.wav", "ding.wav", "Windows Pop-up Blocked.wav");

    // A stored sound is either an absolute path, a file in sounds\, or a Windows media
    // name. Checking sounds\ first lets a scheme reference a bundled file by bare name.
    private static string Locate(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (Path.IsPathRooted(name)) return File.Exists(name) ? name : null;
        var local = Path.Combine(LocalSoundsDir, name);
        if (File.Exists(local)) return local;
        var media = Path.Combine(MediaDir, name);
        return File.Exists(media) ? media : null;
    }

    private static string ResolveSound(string name, string fallback) =>
        Locate(name) ?? Locate(fallback) ?? "";

    public Color OverlayBgColor => Color.FromArgb(OverlayBgR, OverlayBgG, OverlayBgB);
    public Color TextColor => Color.FromArgb(TextColorR, TextColorG, TextColorB);
    public Color StatusColor => Color.FromArgb(StatusColorR, StatusColorG, StatusColorB);

    public string SoundStartPath => ResolveSound(SoundStart, FallbackScheme.Start);
    public string SoundDonePath => ResolveSound(SoundDone, FallbackScheme.Done);
    public string SoundErrorPath => ResolveSound(SoundError, FallbackScheme.Error);

    private static string SettingsPath => Path.Combine(AppContext.BaseDirectory, "settings.json");
    private static string SettingsPathAlt => Path.Combine(Directory.GetCurrentDirectory(), "settings.json");

    // Settings must survive an abrupt exit. A half-written file used to parse as
    // nothing and silently reset EVERY preference back to defaults — including
    // Cloud/Offline — with no trace that it had happened.
    /// <summary>
    /// Brings a settings file written by an older build up to date.
    ///
    /// Only the shipped prompt is replaced, never one the user has written: the old
    /// default is recognised by its worked-example markers. That prompt made the
    /// local model narrate its reasoning instead of answering, so leaving an existing
    /// install on it would mean cleanup kept being discarded - respecting a setting
    /// the user never chose, at the cost of the feature not working.
    /// </summary>
    private static AppSettings Migrate(AppSettings s)
    {
        if (s.PolishPrompt is not null
            && CleanupPrompt.LegacyPromptMarkers.Any(m => s.PolishPrompt.Contains(m)))
        {
            Log.Write("SETTINGS-MIGRATED", "replaced the old cleanup prompt with the current default");
            s.PolishPrompt = CleanupPrompt.DefaultSystemPrompt;
        }
        return s;
    }

    public static AppSettings Load()
    {
        foreach (var p in new[] { SettingsPath, SettingsPathAlt })
        {
            if (!File.Exists(p)) continue;
            try
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(p));
                if (loaded is not null) return Migrate(loaded);
            }
            catch (Exception ex)
            {
                // Loud, and keep the damaged file: losing every preference quietly is
                // far worse than the parse failure itself.
                Log.Write("SETTINGS-CORRUPT", $"{Path.GetFileName(p)}: {ex.GetType().Name}: {ex.Message}");
                try { File.Copy(p, p + ".corrupt", overwrite: true); } catch { }

                // The last known-good copy is written alongside every save.
                var backup = p + ".bak";
                if (File.Exists(backup))
                {
                    try
                    {
                        var restored = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(backup));
                        if (restored is not null)
                        {
                            Log.Write("SETTINGS-RESTORED", "recovered from .bak");
                            return restored;
                        }
                    }
                    catch { }
                }
                Log.Write("SETTINGS", "falling back to defaults - previous preferences lost");
            }
        }
        return new();
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            try { WriteAtomic(SettingsPath, json); }
            catch { WriteAtomic(SettingsPathAlt, json); }
        }
        catch (Exception ex) { Log.Write("SETTINGS-SAVE-FAILED", ex.GetType().Name + ": " + ex.Message); }
    }

    // Write to a temporary file and swap it in, so the real file is never partially
    // written. File.Replace is atomic on NTFS and keeps the previous contents as the
    // .bak that Load() falls back to.
    private static void WriteAtomic(string path, string contents)
    {
        var tmp = path + ".tmp";
        var bak = path + ".bak";

        File.WriteAllText(tmp, contents);

        if (File.Exists(path))
        {
            // Replace needs the destination to exist; it moves the old file to bak.
            File.Replace(tmp, path, bak, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tmp, path);
            try { File.Copy(path, bak, overwrite: true); } catch { }
        }
    }
}

// ============================================================================
// Overlay window
// ============================================================================

// Vertical gradient with a soft accent glow along the top edge and a hairline
// border. Painted rather than a flat BackColor so the overlay reads as a panel
// with depth instead of a grey rectangle.
sealed class GradientPanel : Panel
{
    public Color TopColor = Color.FromArgb(42, 42, 50);
    public Color BottomColor = Color.FromArgb(24, 24, 28);
    public Color AccentColor = Color.FromArgb(120, 180, 255);

    public GradientPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var r = ClientRectangle;
        if (r.Width <= 0 || r.Height <= 0) return;

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using (var fill = new LinearGradientBrush(
                   new Rectangle(0, 0, r.Width, r.Height),
                   TopColor, BottomColor, LinearGradientMode.Vertical))
            g.FillRectangle(fill, r);

        // Accent glow fading downward from the top edge.
        int glowH = Math.Min(22, Math.Max(4, r.Height / 5));
        using (var glow = new LinearGradientBrush(
                   new Rectangle(0, 0, r.Width, glowH),
                   Color.FromArgb(70, AccentColor), Color.FromArgb(0, AccentColor),
                   LinearGradientMode.Vertical))
            g.FillRectangle(glow, 0, 0, r.Width, glowH);

        // Bright hairline right at the top, like a lit edge.
        using (var lip = new SolidBrush(Color.FromArgb(150, AccentColor)))
            g.FillRectangle(lip, 0, 0, r.Width, 1);

        // Subtle outer border so the panel separates from whatever is behind it.
        using (var pen = new Pen(Color.FromArgb(46, 255, 255, 255)))
            g.DrawRectangle(pen, 0, 0, r.Width - 1, r.Height - 1);
    }
}

// Circular close affordance, drawn rather than a "✕" glyph in a Button: a text
// glyph sits on the font's baseline (never quite centred), hints unpredictably at
// small sizes, and cannot be given rounded stroke ends. Two anti-aliased rounded
// strokes inside a filled circle render identically at any size.
sealed class CloseCircle : Control
{
    public Color CircleColor = Color.FromArgb(58, 58, 66);
    public Color MarkColor = Color.FromArgb(236, 72, 62);
    private bool _hover;

    public CloseCircle()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        AppIcons.DrawCloseMark(e.Graphics, new RectangleF(0, 0, Width, Height),
            _hover ? MarkColor : CircleColor,
            _hover ? Color.White : MarkColor);
    }
}

// A hairline divider. Drawn as a horizontal gradient that fades to nothing at
// both ends rather than a flat rule butted against the padding: a full-width line
// on a rounded, translucent panel reads as a seam between two windows, while a
// fading one reads as a separator inside one.
//
// Its background is the parent's, rendered explicitly. An empty OnPaintBackground
// under UserPaint means "not erased", not "transparent" - the same trap that once
// left a black rectangle behind the transcript.
sealed class RuleLine : Control
{
    public Color LineColor = Color.FromArgb(120, 180, 255);

    public RuleLine()
    {
        // SupportsTransparentBackColor is required before BackColor = Transparent is
        // even accepted - without it the setter throws at construction.
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        TabStop = false;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (Parent is null) { base.OnPaintBackground(e); return; }
        var g = e.Graphics;
        var saved = g.Save();
        try
        {
            g.TranslateTransform(-Left, -Top);
            using var pe = new PaintEventArgs(g, new Rectangle(Left, Top, Width, Height));
            InvokePaintBackground(Parent, pe);
            InvokePaint(Parent, pe);
        }
        finally { g.Restore(saved); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int w = Width, y = Height / 2;
        if (w <= 4) return;

        var band = new Rectangle(0, y, w, 1);
        using var brush = new LinearGradientBrush(
            new Rectangle(0, y, w, 2), Color.Transparent, Color.Transparent,
            LinearGradientMode.Horizontal);

        // Transparent at both ends, solid across the middle two thirds.
        brush.InterpolationColors = new ColorBlend
        {
            Colors = new[]
            {
                Color.FromArgb(0, LineColor),
                Color.FromArgb(210, LineColor),
                Color.FromArgb(210, LineColor),
                Color.FromArgb(0, LineColor),
            },
            Positions = new[] { 0f, 0.18f, 0.82f, 1f },
        };
        e.Graphics.FillRectangle(brush, band);
    }
}

sealed class OverlayForm : Form
{
    private readonly Label _statusLabel;
    private readonly FadeTextLabel _textLabel;
    private readonly Label _hintLabel;
    private readonly RuleLine _topRule;
    private readonly RuleLine _bottomRule;
    private readonly GradientPanel _panel;
    private readonly CloseCircle _btnClose;

    // X clicked: abandon the cycle and paste nothing, exactly like Escape.
    public event Action CloseClicked;

    // Body clicked: the user has finished speaking — stop the mic and process what
    // was captured, same as a second tray click.
    public event Action BodyClicked;

    // --- layout -------------------------------------------------------------
    // The window grows UPWARDS as the transcript gets longer: the bottom edge is
    // pinned and the top edge rises, so it never creeps over the taskbar or shifts
    // sideways. Growth is eased rather than stepped so it reads as a slide.
    private const int MIN_HEIGHT = 142;

    /// <summary>
    /// The floor, which moves with the hint. MIN_HEIGHT assumes a one-line hint; a
    /// two-line one has to be paid for here as well, or the window is a line short
    /// everywhere the floor is used - and the floor is what an empty overlay gets.
    /// </summary>
    private int MinHeight =>
        MIN_HEIGHT + (_hintLabel is null ? 0 : Math.Max(0, _hintLabel.Height - HINT_H));
    private const int PAD_H = 16;
    // Breathing room. These were tuned when the overlay held a title and a block of
    // text and nothing else; adding the hint line underneath left the transcript
    // pinched between the two with no margin either side of it.
    private const int PAD_TOP = 12;
    // Small, because the hint strip below already carries its own margin: the two
    // stacked left the hint floating well clear of the bottom edge.
    private const int PAD_BOTTOM = 6;
    private const int CLOSE_SIZE = 34;

    // The title row and the close circle share this height so their vertical centres
    // line up exactly, rather than the title floating below the button.
    private const int STATUS_H = CLOSE_SIZE;

    // Breathing room between the title and the transcript.
    // A rule now carries most of the separation that these gaps used to provide, so
    // they are smaller than they were: the divider plus a small gap reads as more
    // deliberate than a large empty one, and keeps the window shorter.
    private const int TITLE_GAP = 2;        // between the rule and the transcript
    private const int HINT_H = 30;          // the hint's strip, including its own margin

    // The two dividers are NOT the same height. The top one separates the title row
    // and the close button from the transcript and needs room on both sides of it,
    // or the line sits hard under the X. The bottom one divides two blocks of text
    // that already have their own margins, so the same figure there is just a hole.
    private const int TOP_RULE_H = 24;
    private const int BOTTOM_RULE_H = 14;



    private int _bottomAnchor;
    private int _targetHeight = MIN_HEIGHT;
    private double _animHeight = MIN_HEIGHT;
    private string _fullText = "";
    private double _baseOpacity = 0.75;

    // --- animation ----------------------------------------------------------
    private enum Anim { Hidden, Entering, Idle, Exiting }
    private Anim _anim = Anim.Hidden;
    private double _reveal;                       // 0 = tucked into the tray, 1 = shown
    private const double REVEAL_STEP = 0.055;     // ~15ms ticks => ~270ms fade
    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly System.Windows.Forms.Timer _topmostTimer;

    public OverlayForm(AppSettings s)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(330, MIN_HEIGHT);
        DoubleBuffered = true;

        // Rounded corners (DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2).
        try { int pref = 2; DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int)); } catch { }

        _panel = new GradientPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(PAD_H, PAD_TOP, PAD_H, PAD_BOTTOM)
        };

        _statusLabel = new Label
        {
            Dock = DockStyle.Top, Height = STATUS_H,
            BackColor = Color.Transparent,
            AutoSize = false, Text = "",
            TextAlign = ContentAlignment.MiddleLeft,
            // Reserve the close circle's column so a long status cannot run under it.
            Padding = new Padding(0, 0, CLOSE_SIZE + 12, 0)
        };

        _textLabel = new FadeTextLabel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            // Gap below the title, so the transcript is not crowded against it.
            TopGap = TITLE_GAP,

            // NOT HINT_H. The hint is a separate control docked to the bottom, so the
            // strip it occupies is already outside this control's bounds; reserving
            // it again here took the space twice. The window was then sized for three
            // lines while the control could only draw two, and the transcript quietly
            // lost its opening words off the top.
            BottomGap = 6,
        };

        // How to finish, stated rather than assumed. Both ways out of a dictation
        // were previously discoverable only by accident: clicking the overlay has
        // always worked, and the spoken keyword is configurable, so the one word that
        // actually stops it is whatever the user has set.
        _hintLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = HINT_H,
            BackColor = Color.Transparent,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Text = ""
        };

        _topRule = new RuleLine { Dock = DockStyle.Top, Height = TOP_RULE_H };
        _bottomRule = new RuleLine { Dock = DockStyle.Bottom, Height = BOTTOM_RULE_H };

        _btnClose = new CloseCircle
        {
            Size = new Size(CLOSE_SIZE, CLOSE_SIZE),
            // Same vertical band as the title row, so the two centres align.
            Location = new Point(Width - CLOSE_SIZE - 10, PAD_TOP)
        };
        _btnClose.Click += (_, _) => CloseClicked?.Invoke();

        // Docked controls are laid out from the highest index DOWN, so this add
        // order is the reverse of the order they appear in: status, rule, transcript,
        // rule, hint. Add the hint before its rule and the rule lands on the wrong
        // side of it.
        _panel.Controls.Add(_textLabel);
        _panel.Controls.Add(_bottomRule);
        _panel.Controls.Add(_hintLabel);
        _panel.Controls.Add(_topRule);
        _panel.Controls.Add(_statusLabel);
        // Parented to the gradient panel, not the form, so its transparent background
        // resolves to the gradient behind it rather than the form's flat colour.
        _panel.Controls.Add(_btnClose);
        Controls.Add(_panel);
        _btnClose.BringToFront();

        // Clicking the body means "I've finished speaking". A Click on a child Label or
        // Panel does not bubble to the Form, so every visible surface is wired
        // individually. The X button is deliberately excluded — it cancels instead.
        foreach (var c in new Control[] { this, _panel, _statusLabel, _textLabel,
                                          _hintLabel, _topRule, _bottomRule })
        {
            c.Cursor = Cursors.Hand;
            c.Click += (_, _) => BodyClicked?.Invoke();
        }

        ApplyColors(s);

        _topmostTimer = new System.Windows.Forms.Timer { Interval = 200 };
        _topmostTimer.Tick += (_, _) => { AssertTopmost(); VerifyNotCovered(); };

        _animTimer = new System.Windows.Forms.Timer { Interval = 15 };   // ~60fps
        _animTimer.Tick += (_, _) => StepAnimation();

        // Re-assert z-order the instant another application comes to the foreground,
        // rather than waiting up to a full timer interval to notice.
        _foregroundProc = OnForegroundChanged;
        try
        {
            _winEventHook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, _foregroundProc, 0, 0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);

            // The return was never checked before: a failed hook is silent, and would
            // leave z-order relying entirely on the 200ms poll.
            Log.Write("FOREGROUND HOOK",
                _winEventHook == IntPtr.Zero ? "FAILED to install" : "installed");
        }
        catch (Exception ex) { Log.Write("FOREGROUND HOOK", "threw: " + ex.Message); }
    }

    // ------------------------------------------------------------------ interop

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder buf, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder buf, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    private const uint GA_ROOT = 2;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOPMOST = 0x00000008;
    private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

    private string _lastCoveredBy;

    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd,
        int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod,
        WinEventProc cb, uint pid, uint tid, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    // Held in a field: the hook keeps an unmanaged pointer to this delegate, and
    // letting it be collected would crash the callback.
    private readonly WinEventProc _foregroundProc;
    private IntPtr _winEventHook = IntPtr.Zero;

    private void OnForegroundChanged(IntPtr hook, uint ev, IntPtr hwnd,
        int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 /* OBJID_WINDOW */) return;
        if (!Visible) return;
        try { AssertTopmost(); } catch { }
    }

    // Push the window back into the topmost band without stealing focus. Setting
    // TopMost alone is not enough — WinForms treats it as a no-op when the property
    // is already true, even after the OS has demoted the window.
    private void AssertTopmost()
    {
        if (!Visible || !IsHandleCreated) return;
        try
        {
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        catch { }
    }

    // Being in the topmost band is not the same as being visible: among topmost
    // windows the most recently positioned one wins, so another always-on-top window
    // can still sit over us. Hit-test our own centre to find out what is actually in
    // front, log it, and force to the very front of the band.
    //
    // The demote-then-promote is what moves us to the TOP of the topmost band —
    // re-applying HWND_TOPMOST to a window that is already topmost is a no-op.
    // It only runs when we are genuinely covered, so it costs nothing normally.
    private void VerifyNotCovered()
    {
        if (!Visible || !IsHandleCreated || _anim != Anim.Idle) return;

        try
        {
            var centre = new POINT { X = Left + Width / 2, Y = Top + Height / 2 };
            var hit = WindowFromPoint(centre);
            var root = hit == IntPtr.Zero ? IntPtr.Zero : GetAncestor(hit, GA_ROOT);
            if (root == Handle) { _lastCoveredBy = null; return; }

            bool stillTopmost = (GetWindowLong(Handle, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;

            SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);

            var desc = Describe(root) + (stillTopmost ? "" : "  [we had LOST WS_EX_TOPMOST]");
            if (desc != _lastCoveredBy)
            {
                _lastCoveredBy = desc;
                Log.Write("OVERLAY COVERED", desc);
            }
        }
        catch { }
    }

    private static string Describe(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "(nothing)";
        var cls = new StringBuilder(256);
        GetClassName(hwnd, cls, cls.Capacity);
        var txt = new StringBuilder(256);
        GetWindowText(hwnd, txt, txt.Capacity);

        string proc = "?";
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            proc = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;
        }
        catch { }

        bool theirTopmost = (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
        return $"{proc} | class={cls} | title=\"{txt}\" | topmost={theirTopmost}";
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_winEventHook != IntPtr.Zero)
        {
            try { UnhookWinEvent(_winEventHook); } catch { }
            _winEventHook = IntPtr.Zero;
        }
        base.OnFormClosed(e);
    }

    // ------------------------------------------------------------------ colours

    private static Color Shift(Color c, int d) => Color.FromArgb(
        Math.Clamp(c.R + d, 0, 255), Math.Clamp(c.G + d, 0, 255), Math.Clamp(c.B + d, 0, 255));

    public void ApplyColors(AppSettings s)
    {
        if (InvokeRequired) { Invoke(() => ApplyColors(s)); return; }

        var bg = s.OverlayBgColor;
        _baseOpacity = Math.Clamp(s.OverlayOpacity, 10, 100) / 100.0;

        BackColor = Shift(bg, -6);
        _panel.TopColor = Shift(bg, 20);
        _panel.BottomColor = Shift(bg, -6);
        _panel.AccentColor = s.StatusColor;
        _panel.Invalidate();

        // Only drive Opacity directly when no animation is in flight; otherwise the
        // animation owns it and would be fighting this.
        if (_anim == Anim.Idle || _anim == Anim.Hidden) Opacity = _baseOpacity;

        _statusLabel.ForeColor = s.StatusColor;
        _statusLabel.Font = new Font("Segoe UI",
            Math.Clamp(s.OverlayTitleFontSize, 7f, 24f), FontStyle.Bold);

        // The whole window is layered, so a control cannot be more opaque than the form.
        // "More opaque" is achieved by making the chip read as solid: a notably lighter
        // fill than the gradient behind it, and a bright glyph.
        _btnClose.CircleColor = Shift(bg, 34);
        _btnClose.MarkColor = Color.FromArgb(236, 72, 62);
        _btnClose.Invalidate();
        _textLabel.ForeColor = s.TextColor;
        _textLabel.Font = new Font("Segoe UI", s.OverlayFontSize);

        // A QUARTER of the way to the background, not half. Half was unreadable on a
        // dark overlay - the hint is meant to be quieter than the transcript, not
        // hidden, and it is the only place the app states how to finish.
        //
        // Blended rather than a fixed grey because the user chooses both colours, so
        // any constant would be invisible against some combinations and glaring
        // against others.
        // The hint is the accent colour, at the transcript's own size and semibold.
        // It was previously a dimmed blend of the text colour two points smaller,
        // which read as a footnote of the transcript rather than as the app telling
        // you how to finish - and the two ran together on a long dictation.
        _hintLabel.ForeColor = s.StatusColor;
        _hintBaseFontSize = Math.Clamp(s.OverlayFontSize, 8.25f, 24f);
        FitHint();

        _topRule.LineColor = s.StatusColor;
        _bottomRule.LineColor = s.StatusColor;
        _topRule.Invalidate();
        _bottomRule.Invalidate();
    }

    // ------------------------------------------------------------------ sizing

    // Prefer the monitor the user is actually working on — the window that will
    // receive the paste — rather than wherever the mouse happens to be parked.
    private static Screen TargetScreen()
    {
        try
        {
            var fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                var s = Screen.FromHandle(fg);
                if (s != null) return s;
            }
        }
        catch { }
        try { return Screen.FromPoint(Cursor.Position) ?? Screen.PrimaryScreen!; }
        catch { return Screen.PrimaryScreen!; }
    }

    private int MeasureRequiredHeight(string text, out int maxTextHeight)
    {
        var wa = TargetScreen().WorkingArea;
        // Everything that is NOT transcript, taken from the controls themselves rather
        // than restated as constants here.
        //
        // Restating them is how this broke twice: the gaps live on the text control,
        // and a copy of them in this sum silently stops matching the moment one is
        // tuned. Leaving BottomGap out made the window exactly BottomGap too short,
        // which is enough to lose a whole line off the top of the transcript.
        int chromeH = PAD_TOP + PAD_BOTTOM + STATUS_H + _hintLabel.Height
                      + _topRule.Height + _bottomRule.Height
                      + _textLabel.TopGap + _textLabel.BottomGap;
        int maxWindow = Math.Max(MinHeight, (int)(wa.Height * 0.6));
        maxTextHeight = maxWindow - chromeH;

        // The floor has to move with the hint. A two-line hint that is not paid for
        // here leaves the empty window one line too short and clips it.
        int floor = MinHeight;
        if (string.IsNullOrEmpty(text)) return floor;

        // Measured by the control that will draw it, AT THE WIDTH IT WILL DRAW AT.
        //
        // Deriving the width from the form (Width - PAD_H * 2) is close but not equal
        // to the control's own width, because it sits inside the gradient panel's
        // padding. A few pixels narrower is enough to push one more word onto a new
        // line, so the window was sized for fewer lines than were painted and the
        // transcript lost its opening words off the top.
        int wrapWidth = _textLabel.Width > 10
            ? _textLabel.Width
            : Math.Max(50, Width - PAD_H * 2);
        int textH = _textLabel.MeasureTextOnly(wrapWidth);

        return Math.Clamp(textH + chromeH + 6, floor, maxWindow);
    }


    // Grows to fit, but never shrinks until the next dictation starts.
    //
    // The preview is re-transcribed from scratch several times a second, and the text
    // it returns is not monotonic: a word the recogniser reconsiders can make the
    // whole thing briefly shorter. Sizing the window to whatever the latest preview
    // happens to need makes it jump up and down while the user is still speaking,
    // which reads as the app malfunctioning rather than as transcription in progress.
    //
    // A floor is enough to stop that. ShowOverlay clears it, so the window still
    // starts small for the next dictation and only ever grows within one.
    private void RelayoutForText()
    {
        _textLabel.SetText(_fullText);

        int required = MeasureRequiredHeight(_fullText, out _);
        _heightFloor = Math.Max(_heightFloor, required);
        _targetHeight = _heightFloor;
        if (Visible && !_animTimer.Enabled) _animTimer.Start();
    }

    /// <summary>
    /// The hint under the transcript. Shows the keyword actually configured, because
    /// it is settable and naming the wrong word is worse than naming none.
    /// </summary>
    public void SetHint(bool keywordEnabled, string keyword, int silenceSec)
    {
        if (InvokeRequired) { Invoke(() => SetHint(keywordEnabled, keyword, silenceSec)); return; }

        var word = keyword?.Trim();
        bool hasWord = keywordEnabled && !string.IsNullOrWhiteSpace(word);
        bool hasPause = silenceSec > 0;

        // Every ladder ends the same two ways, because "click anywhere" is the one
        // route that always works and is the last thing to go. "Anywhere" teaches
        // that the whole window is the target, not just the X, so the word survives
        // longer than the trailing "to finish".
        if (hasWord && hasPause)
        {
            _hintPhrasings = new[]
            {
                $"Click anywhere, say \u201c{word}\u201d, or pause for {silenceSec}s",
                $"Click anywhere, say \u201c{word}\u201d, or pause {silenceSec}s",
                $"Click anywhere, or say \u201c{word}\u201d",
                "Click anywhere to finish",
                "Click to finish",
            };
            _hintFullCount = 2;
        }
        else if (hasWord)
        {
            _hintPhrasings = new[]
            {
                $"Click anywhere, or say \u201c{word}\u201d, to finish",
                $"Click anywhere, or say \u201c{word}\u201d to finish",
                $"Click anywhere, or say \u201c{word}\u201d",
                "Click anywhere to finish",
                "Click to finish",
            };
            _hintFullCount = 3;
        }
        else if (hasPause)
        {
            _hintPhrasings = new[]
            {
                $"Click anywhere, or just pause for {silenceSec}s, to finish",
                $"Click anywhere, or pause for {silenceSec}s, to finish",
                $"Click anywhere, or pause for {silenceSec}s",
                $"Click anywhere, or pause {silenceSec}s",
                "Click anywhere to finish",
                "Click to finish",
            };
            _hintFullCount = 4;
        }
        else
        {
            _hintPhrasings = new[] { "Click anywhere to finish", "Click to finish" };
            _hintFullCount = 1;
        }

        FitHint();
    }

    private float _hintBaseFontSize = 9f;
    private int _oneLineH = 16;

    /// <summary>
    /// How many leading phrasings still state EVERY way out of a dictation. Past
    /// this point a wording has given something up, so a second line is preferred
    /// to reaching it.
    /// </summary>
    private int _hintFullCount = 1;
    private Font _hintFont;
    private string[] _hintPhrasings = { "" };

    /// <summary>
    /// Picks the fullest wording of the hint that fits on one line, and only shrinks
    /// the type when even the shortest will not.
    ///
    /// Dropping WORDS before dropping POINTS, because the hint has to stay legible -
    /// it is the only place the app says how to finish - and because its length is
    /// not bounded: the keyword is user-configurable, so "say X to finish" can be any
    /// width at all. The previous version only shrank the font, hit its 8.25pt floor
    /// with a two-word keyword, and rendered "...to" with "finish" off the edge.
    /// </summary>
    private void FitHint()
    {
        if (_hintPhrasings.Length == 0) return;

        int avail = (_hintLabel.Width > 20 ? _hintLabel.Width : Width - PAD_H * 2) - 8;

        using (var probe = new Font("Segoe UI", _hintBaseFontSize, FontStyle.Bold))
            _oneLineH = TextRenderer.MeasureText("Ag", probe).Height;

        // One line, but only among the wordings that still say everything.
        for (int i = 0; i < _hintFullCount && i < _hintPhrasings.Length; i++)
            if (Measure(_hintPhrasings[i], _hintBaseFontSize) <= avail)
            { Apply(_hintPhrasings[i], _hintBaseFontSize, 1); return; }

        // Nothing complete fits on one line. Take a SECOND LINE before dropping any
        // of the ways out, because each is something the user cannot discover by any
        // other route - the window is 330px and the keyword is user-configurable, so
        // one line simply cannot be made to hold them all.
        int twoLineH = MeasureWrapped(_hintPhrasings[0], _hintBaseFontSize, avail);
        if (twoLineH <= _oneLineH * 2)
        { Apply(_hintPhrasings[0], _hintBaseFontSize, 2); return; }

        // Even two lines will not hold it: a keyword long enough to reach here is
        // beyond helping, so fall back to the reduced wordings on one line.
        for (int i = _hintFullCount; i < _hintPhrasings.Length; i++)
            if (Measure(_hintPhrasings[i], _hintBaseFontSize) <= avail)
            { Apply(_hintPhrasings[i], _hintBaseFontSize, 1); return; }

        var shortest = _hintPhrasings[_hintPhrasings.Length - 1];
        for (float size = _hintBaseFontSize - 0.25f; size >= 8.25f; size -= 0.25f)
            if (Measure(shortest, size) <= avail)
            { Apply(shortest, size, 1); return; }

        Apply(shortest, 8.25f, 1);

        int Measure(string t, float size)
        {
            using var f = new Font("Segoe UI", size, FontStyle.Bold);
            return TextRenderer.MeasureText(t, f).Width;
        }

        int MeasureWrapped(string t, float size, int width)
        {
            using var f = new Font("Segoe UI", size, FontStyle.Bold);
            return TextRenderer.MeasureText(t, f, new Size(width, 0),
                                            TextFormatFlags.WordBreak).Height;
        }

        void Apply(string t, float size, int lines)
        {
            _hintLabel.Text = t;
            // HINT_H is one line plus the strip's own margin, so a second line costs
            // only the line itself.
            int wanted = HINT_H + (lines > 1 ? _oneLineH * (lines - 1) : 0);
            if (_hintLabel.Height != wanted)
            {
                _hintLabel.Height = wanted;

                // The floor moves with the hint, so a window already sitting on the
                // old floor has to be let up to meet it. Without this the second
                // line is taken out of the transcript instead of added to the
                // window, which is exactly the clipping this hint is meant to avoid.
                if (_heightFloor < MinHeight) _heightFloor = MinHeight;
                if (_targetHeight < MinHeight)
                {
                    _targetHeight = MinHeight;
                    if (Visible && !_animTimer.Enabled) _animTimer.Start();
                }
            }

            // Only ever dispose a font this method created. _hintLabel.Font falls back
            // to the parent's ambient font when none was assigned, and disposing that
            // takes the font out from under every other control.
            var old = _hintFont;
            _hintFont = new Font("Segoe UI", size, FontStyle.Bold);
            _hintLabel.Font = _hintFont;
            old?.Dispose();
        }
    }

    private int _heightFloor = MIN_HEIGHT;

    // ------------------------------------------------------------------ animation

    // Smoothstep: symmetric, zero velocity at both ends, so the slide eases out of
    // the tray and settles without a visible stop.
    private static double Smooth(double t) => t * t * (3.0 - 2.0 * t);

    private void StepAnimation()
    {
        bool busy = false;

        switch (_anim)
        {
            case Anim.Entering:
                _reveal += REVEAL_STEP;
                if (_reveal >= 1.0) { _reveal = 1.0; _anim = Anim.Idle; }
                busy = true;
                break;

            case Anim.Exiting:
                _reveal -= REVEAL_STEP;
                if (_reveal <= 0.0)
                {
                    _reveal = 0.0;
                    _anim = Anim.Hidden;
                    _animTimer.Stop();
                    _topmostTimer.Stop();
                    Hide();
                    return;
                }
                busy = true;
                break;
        }

        // Ease the height toward its target. Closing a fixed FRACTION of the remaining
        // distance each tick means a target that changes mid-flight is absorbed without
        // restarting the animation — which matters because live transcription updates
        // the target roughly once a second.
        // Gentler than it was (0.22). Growth during dictation is the motion the user
        // watches most, and a slower approach reads as the window expanding to make
        // room rather than snapping to a new size.
        var diff = _targetHeight - _animHeight;
        if (Math.Abs(diff) < 0.5) _animHeight = _targetHeight;
        else { _animHeight += diff * 0.14; busy = true; }

        ApplyFrame();

        if (!busy && _anim == Anim.Idle) _animTimer.Stop();
    }

    /// <summary>
    /// Pins the window far outside every monitor and fully opaque, for the offscreen
    /// render check (OverlayRenderCheck).
    ///
    /// It has to be a mode rather than just moving the window, because ApplyFrame
    /// re-anchors to the work area on EVERY frame: a window merely moved offscreen
    /// would be dragged straight back over whatever the user is working in, which is
    /// precisely what must never happen.
    /// </summary>
    internal void PrepareForRender()
    {
        _renderProbe = true;
        _reveal = 1.0;
        _anim = Anim.Idle;
    }

    private bool _renderProbe;

    private void ApplyFrame()
    {
        int h = Math.Max(MinHeight, (int)Math.Round(_animHeight));

        if (_renderProbe)
        {
            SetBounds(-8000, -8000, Width, h);
            Opacity = 1.0;
            return;
        }

        double e = Smooth(Math.Clamp(_reveal, 0, 1));

        // At reveal 0 the window sits fully below the work area — i.e. down in the
        // tray — and rises into place as it reveals.
        // Mostly a fade now. The window used to travel its own height plus 56px,
        // which at this duration is a lot of movement for something that appears
        // over whatever the user is working in; a short rise under a fade is calmer
        // and still gives the overlay a direction to come from.
        int restingTop = _bottomAnchor - h;
        int slide = (int)Math.Round((1.0 - e) * 28);

        SetBounds(Left, restingTop + slide, Width, h);
        Opacity = _baseOpacity * e;
        AssertTopmost();
    }

    // ------------------------------------------------------------------ public API

    public void ShowOverlay(string status)
    {
        if (InvokeRequired) { Invoke(() => ShowOverlay(status)); return; }

        _statusLabel.Text = status;
        _textLabel.Clear();
        _fullText = "";

        _heightFloor = MinHeight;
        _targetHeight = MinHeight;
        _animHeight = MinHeight;

        var wa = TargetScreen().WorkingArea;
        Left = wa.Right - Width - 12;
        _bottomAnchor = wa.Bottom - 12;

        // Re-entering from a partially-faded exit continues from where it got to,
        // so rapid start/stop never flashes.
        if (_anim != Anim.Exiting) _reveal = 0.0;
        _anim = Anim.Entering;

        Opacity = _baseOpacity * Smooth(_reveal);
        SetBounds(Left, _bottomAnchor - MinHeight + (int)((1 - Smooth(_reveal)) * (MinHeight + 56)),
                  Width, MinHeight);

        TopMost = true;
        Show();
        AssertTopmost();
        _topmostTimer.Start();
        _animTimer.Start();
    }

    /// <summary>
    /// SetText without waiting for the UI thread. For callers that hold a lock or a
    /// semaphore the UI thread might also want.
    /// </summary>
    public void PostText(string text)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(() => SetText(text)); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    public void SetText(string text)
    {
        if (InvokeRequired) { Invoke(() => SetText(text)); return; }
        _fullText = text ?? "";
        // Grow to fit rather than truncating at a fixed character count; only text
        // beyond the maximum window height is trimmed, and then from the front.
        RelayoutForText();
        AssertTopmost();
    }

    public void SetStatus(string status)
    {
        if (InvokeRequired) { Invoke(() => SetStatus(status)); return; }
        _statusLabel.Text = status;
        AssertTopmost();
    }

    public void HideOverlay()
    {
        if (InvokeRequired) { Invoke(() => HideOverlay()); return; }
        if (!Visible) { _anim = Anim.Hidden; return; }
        // Slide back down into the tray rather than vanishing.
        _anim = Anim.Exiting;
        _animTimer.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x00000080;   // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return cp;
        }
    }
}

// ============================================================================
// Audio recorder
// ============================================================================

sealed class AudioRecorder : IDisposable
{
    public const int SAMPLE_RATE = 16000;
    private const double SILENCE_THRESHOLD = 0.005;

    private const int MAX_RECORD_SEC = 300;

    private readonly WaveInEvent _capture;
    private readonly MemoryStream _ms;
    private readonly WaveFileWriter _writer;
    private readonly ManualResetEventSlim _done = new(false);

    private volatile bool _speechStarted;
    private bool _capHit;
    private double _silenceAccum;
    private DateTime _startTime;
    private int _totalBytesWritten;
    private readonly object _lock = new();

    public bool IsFinished => _done.IsSet;
    public int TotalBytesWritten { get { lock (_lock) return _totalBytesWritten; } }

    // True once any chunk exceeded SILENCE_THRESHOLD. Whisper hallucinates confident
    // filler ("thanks for watching", often in another language) when fed near-silence,
    // so the pipeline uses this to discard a recording that never contained speech.
    public bool SpeechDetected => _speechStarted;

    // Quiet time (seconds) since the last chunk that exceeded SILENCE_THRESHOLD.
    // Used only as a fallback when live transcription is unavailable.
    public double SilenceSeconds { get { lock (_lock) return _silenceAccum; } }

    // ---- NEW: snapshot of bytes written at last chunk boundary ----
    private int _bytesAtLastChunk = 0;
    public int BytesSinceLastChunk { get { lock (_lock) return _totalBytesWritten - _bytesAtLastChunk; } }
    public void MarkChunkSent() { lock (_lock) _bytesAtLastChunk = _totalBytesWritten; }

    // Audio to throw away at the very start of a recording, before anything is
    // written or measured.
    //
    // The start chime plays through the speakers at the moment the microphone opens,
    // so the microphone hears it. Whisper does not ignore it: fed the app's own
    // enter_voice_mode.mp3 it returns "[Music]", and with silence around it "[BEEP]".
    // On a short dictation that artefact IS the message - one logged transcript was
    // the single word "Oh".
    //
    // Counted in bytes rather than by clock, so it is exact regardless of how late
    // the first buffer arrives.
    private readonly int _leadInBytes;
    private int _leadInDropped;

    public int LeadInBytes => _leadInBytes;
    public int LeadInBytesDropped => _leadInDropped;
    public double ElapsedSeconds => (DateTime.UtcNow - _startTime).TotalSeconds;

    public AudioRecorder(int deviceIndex = -1, double leadInSeconds = 0)
    {
        _leadInBytes = (int)(Math.Max(0, leadInSeconds) * SAMPLE_RATE * 2);

        _ms = new MemoryStream();
        var fmt = new WaveFormat(SAMPLE_RATE, 16, 1);
        _writer = new WaveFileWriter(new IgnoreDisposeStream(_ms), fmt);
        _capture = new WaveInEvent
        {
            WaveFormat = fmt, BufferMilliseconds = 100,
            DeviceNumber = deviceIndex < 0 ? 0 : deviceIndex
        };
        _capture.DataAvailable += OnData;
        // NAudio reports a fault in the capture callback here rather than throwing it
        // anywhere a caller can see. Discarding it made an exception inside OnData
        // look exactly like the user not speaking: recording simply stopped, and the
        // pipeline reported "No speech detected".
        _capture.RecordingStopped += (_, e) =>
        {
            if (e?.Exception is not null)
                Log.Write("CAPTURE-FAILED",
                    $"{e.Exception.GetType().Name}: {e.Exception.Message}");
            _done.Set();
        };
    }

    public void Start() { _startTime = DateTime.UtcNow; _capture.StartRecording(); }

    // When capture actually stopped. Everything after this moment is wait the user
    // sits through watching nothing happen, which is the number worth tracking -
    // measuring from the start of the cycle would mostly measure how long they spoke.
    // Set once: a second StopNow (cancel racing auto-stop) must not move the anchor.
    public DateTime? StoppedAt { get; private set; }

    public void StopNow()
    {
        StoppedAt ??= DateTime.UtcNow;
        try { _capture.StopRecording(); } catch { }
    }
    public void WaitUntilDone() => _done.Wait();

    public byte[] GetCurrentWav() { lock (_lock) { _writer.Flush(); return SilenceLeadIn(_ms.ToArray()); } }
    public byte[] GetFinalWav() { lock (_lock) { _writer.Flush(); return SilenceLeadIn(_ms.ToArray()); } }

    /// <summary>
    /// The last <paramref name="seconds"/> of audio as a standalone WAV.
    ///
    /// Lets the on-screen preview run the accurate model at a cost that does not grow
    /// with the length of the dictation. Re-transcribing the whole clip each time is
    /// what forces the preview onto the fast, inaccurate model: a twenty-second clip
    /// costs twice what a ten-second one does, every single pass.
    ///
    /// A fresh canonical header is written rather than the original patched. Rewriting
    /// the RIFF and data sizes in place is exactly the kind of assumption about where a
    /// WAV's audio starts that has already cost this project time (see SilenceLeadIn).
    /// </summary>
    public byte[] GetTailWav(double seconds) => GetWindowWav(0, seconds, fromEnd: true);

    /// <summary>
    /// Audio from <paramref name="fromSec"/> onwards, capped at
    /// <paramref name="maxLenSec"/>, as a standalone WAV. Returns null when there is
    /// not enough audio yet. Also reports how long the returned span actually is, so
    /// the caller can map segment times back onto the whole recording.
    /// </summary>
    public byte[] GetWindowWav(double fromSec, double maxLenSec, bool fromEnd = false)
        => GetWindowWav(fromSec, maxLenSec, fromEnd, out _);

    public byte[] GetWindowWav(double fromSec, double maxLenSec, bool fromEnd, out double spanSec)
    {
        spanSec = 0;
        var full = GetCurrentWav();
        if (full is null) return null;

        int data = FindDataChunk(full);
        if (data < 0) return full;

        int bytesPerSec = SAMPLE_RATE * 2;                 // 16-bit mono
        int available = full.Length - data;

        int want, start;
        if (fromEnd)
        {
            want = Math.Min(available, (int)(maxLenSec * bytesPerSec));
            want -= want % 2;
            if (want <= 0) return null;
            start = data + available - want;
        }
        else
        {
            int offset = (int)(fromSec * bytesPerSec);
            offset -= offset % 2;
            if (offset >= available) return null;
            want = Math.Min(available - offset, (int)(maxLenSec * bytesPerSec));
            want -= want % 2;
            if (want <= 0) return null;
            start = data + offset;
        }
        spanSec = want / (double)bytesPerSec;

        var wav = new byte[44 + want];
        using (var ms = new MemoryStream(wav))
        using (var w = new BinaryWriter(ms))
        {
            w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + want);
            w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16);                                   // PCM header size
            w.Write((short)1);                             // PCM
            w.Write((short)1);                             // mono
            w.Write(SAMPLE_RATE);
            w.Write(bytesPerSec);                          // byte rate
            w.Write((short)2);                             // block align
            w.Write((short)16);                            // bits per sample
            w.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            w.Write(want);
        }
        Buffer.BlockCopy(full, start, wav, 44, want);
        return wav;
    }

    /// <summary>
    /// Replaces the start of the recording with digital silence, so the start chime
    /// never reaches Whisper. Whisper labels non-speech rather than ignoring it: the
    /// app's own enter_voice_mode.mp3 transcribes as "[Music]", or "[BEEP]" with
    /// silence around it, and on a short dictation that artefact is the whole message.
    ///
    /// Zeroed rather than cut out, so the WAV's length and header stay exactly as
    /// NAudio wrote them. Trimming would mean rewriting the RIFF and data sizes, and
    /// this project has already lost time to assuming where a WAV's audio begins.
    /// </summary>
    private byte[] SilenceLeadIn(byte[] wav)
    {
        if (_leadInBytes <= 0 || wav is null) return wav;

        int data = FindDataChunk(wav);
        if (data < 0) return wav;

        int zero = Math.Min(_leadInBytes, wav.Length - data);
        if (zero > 0) Array.Clear(wav, data, zero);
        _leadInDropped = zero;      // reported in the log, for diagnosis
        return wav;
    }

    /// <summary>Offset of the first audio byte, found rather than assumed.</summary>
    private static int FindDataChunk(byte[] wav)
    {
        // Walk the RIFF chunks. A PCM header is usually 44 bytes, but an 18-byte fmt
        // chunk pushes the audio to 46, and a LIST chunk pushes it further still.
        for (int i = 12; i + 8 <= wav.Length;)
        {
            int size = BitConverter.ToInt32(wav, i + 4);
            if (wav[i] == 'd' && wav[i + 1] == 'a' && wav[i + 2] == 't' && wav[i + 3] == 'a')
                return i + 8;
            if (size <= 0) return -1;
            i += 8 + size + (size % 2);   // chunks are word-aligned
        }
        return -1;
    }

    private void OnData(object sender, WaveInEventArgs e)
    {
        // Everything is written, exactly as it arrives. An earlier attempt dropped the
        // lead-in here instead - skipping bytes, shifting offsets and returning early
        // from this callback - and capture then stopped roughly a second in, every
        // time, reporting "No speech detected". The cause was never pinned down, which
        // is the point: this callback runs on NAudio's capture thread, and a fault in
        // it surfaces only through RecordingStopped. Keep it boring.
        //
        // The chime is removed from the audio in GetCurrentWav/GetFinalWav instead,
        // where a mistake cannot take the microphone down with it.
        lock (_lock) { _writer.Write(e.Buffer, 0, e.BytesRecorded); _totalBytesWritten += e.BytesRecorded; }

        double rms = ComputeRms(e.Buffer, e.BytesRecorded);
        double elapsed = (DateTime.UtcNow - _startTime).TotalSeconds;
        double chunkSec = (double)e.BytesRecorded / _capture.WaveFormat.AverageBytesPerSecond;

        // Accumulate quiet time and expose it, but do not stop here. Whether a pause
        // means "finished" is decided by RunPipeline, which has the far better signal:
        // whether the live transcription is still producing new WORDS. Audio energy
        // alone is defeated by a fan or air conditioning, which never falls below the
        // threshold, so the old silence auto-stop effectively never fired.
        lock (_lock)
        {
            // While still inside the lead-in, loud audio is the app's own start chime,
            // not the user. Letting it set _speechStarted would defeat the near-silence
            // guard that stops Whisper hallucinating on an empty room.
            bool inLeadIn = _totalBytesWritten <= _leadInBytes;

            if (!inLeadIn && rms > SILENCE_THRESHOLD) { _speechStarted = true; _silenceAccum = 0; }
            else if (_speechStarted) _silenceAccum += chunkSec;
        }

        if (elapsed > MAX_RECORD_SEC && !_capHit)
        {
            // Hitting the cap truncates mid-sentence, so make it visible in the log
            // rather than leaving it to look like a transcription bug.
            _capHit = true;
            Log.Write("MAX-RECORD-CAP", $"stopped at {MAX_RECORD_SEC}s - audio truncated");
            _capture.StopRecording();
        }
    }

    private static double ComputeRms(byte[] buf, int len)
    {
        int n = len / 2; if (n == 0) return 0;
        double sum = 0;
        for (int i = 0; i < len; i += 2) { double v = BitConverter.ToInt16(buf, i) / 32768.0; sum += v * v; }
        return Math.Sqrt(sum / n);
    }

    public void Dispose()
    {
        try { _capture.Dispose(); } catch { }
        try { _writer.Dispose(); } catch { }
        try { _ms.Dispose(); } catch { }
        _done.Dispose();
    }
}

// ============================================================================
// Tray application
// ============================================================================

sealed class TrayApp : ApplicationContext
{
    private static readonly string GROQ_API_KEY = LoadApiKey();
    private const string WHISPER_URL = "https://api.groq.com/openai/v1/audio/transcriptions";
    private const string WHISPER_MODEL = "whisper-large-v3-turbo";
    private const string CHAT_URL = "https://api.groq.com/openai/v1/chat/completions";
    private const string CHAT_MODEL = "openai/gpt-oss-120b";

    // Minimum new audio (bytes) before we fire a live-preview transcription.
    // At 16kHz/16bit/mono: 1 byte = 31.25µs → 32000 bytes ≈ 1 second of audio.
    private const int LIVE_PREVIEW_MIN_NEW_BYTES = 32000; // ~1 second

    // Click-to-start with no speech at all: give up rather than hold the overlay open
    // until the recorder's 120s hard cap.
    private const int MANUAL_IDLE_TIMEOUT_SEC = 15;

    // Added to the start sound's own length before deciding how much of the recording
    // to ignore. Covers the delay between Play() returning and the speakers actually
    // sounding, plus the chime's decay tail.
    private const double START_CHIME_MARGIN_SEC = 0.25;

    // How far into the silence timeout to start transcribing speculatively, as a
    // fraction of that timeout.
    //
    // The trade-off is one of wasted work against saved waiting. Start at the first
    // hint of a pause and almost every mid-sentence breath triggers a transcription
    // and a cleanup that are then discarded - on the cloud path that is quota, and
    // this project has tripped a 429 before. Start too late and there is not enough
    // of the window left to hide the work in.
    //
    // 0.55 leaves nearly half the timeout as head start (1.65s of a 3s setting) while
    // requiring a pause long enough to be unusual mid-sentence.
    private const double SPECULATIVE_AT_FRACTION = 0.55;

    // Below this there is no window worth exploiting, and auto-stop off (0) means
    // there is no pause to speculate into at all.
    private const double SPECULATIVE_MIN_WINDOW_SEC = 1.5;

    // Pause between putting text on the clipboard and sending Ctrl+V. The target
    // window reads the clipboard when it receives the keystroke, and on a cold
    // clipboard that can arrive before the data is available. 150ms was a guess
    // carried from the first version; 40ms is still several times the observed
    // Clipboard.SetText round trip and saves 110ms from every single dictation.
    private const int CLIPBOARD_SETTLE_MS = 40;

    /// <summary>
    /// Puts text on the clipboard from a dedicated STA thread, returning false rather
    /// than throwing.
    ///
    /// This used to be a bare `new Thread(() => { Clipboard.SetText(output); ... })`
    /// with no catch anywhere on it. An exception on a thread like that is not
    /// observed by the awaiting code - it is an unhandled exception on a foreign
    /// thread, which terminates the process. It also left the TaskCompletionSource
    /// unset, so the only alternative to crashing was hanging.
    ///
    /// Both ways of reaching that are ordinary, not exotic: Clipboard.SetText throws
    /// ArgumentException on an empty string (a silent recording formats to one), and
    /// ExternalException whenever another application is holding the clipboard open,
    /// which clipboard managers and remote desktop sessions do routinely.
    /// </summary>
    private static Task<bool> SetClipboardText(string text)
    {
        var tcs = new TaskCompletionSource<bool>();

        var sta = new Thread(() =>
        {
            // Contention is transient by nature - the other process is mid-copy and
            // lets go in milliseconds - so a couple of quick retries recover far more
            // often than they cost.
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    Clipboard.SetText(text);
                    tcs.TrySetResult(true);
                    return;
                }
                catch (Exception ex)
                {
                    Log.Write("CLIPBOARD-FAILED",
                        $"attempt {attempt}/3: {ex.GetType().Name}: {ex.Message}");
                    if (attempt < 3) Thread.Sleep(60);
                }
            }
            tcs.TrySetResult(false);
        });

        sta.IsBackground = true;
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        return tcs.Task;
    }

    // The on-screen preview transcribes only this much of the audio past the last
    // committed point, so its cost stays flat however long the dictation runs.
    //
    // The window length IS the refresh rate, and the refresh rate is what the user
    // experiences as smoothness: text that lands every two seconds reads as the app
    // lurching, the same text every half second reads as it keeping up.
    //
    // Measured on this machine, SmallEn transcribes 8s of speech in about 1s, so a
    // five-second window costs roughly 600ms and the preview updates about twice a
    // second. Shorter would refresh faster still, but leaves too little context
    // either side of the settle margin below to commit anything.
    //
    // The GPU does NOT help here, which was worth measuring before relying on it. On
    // a 77-second clip Vulkan beat the CPU by 1.36x; on a realistic 8-second one the
    // two were identical to within 1% (996ms against 988ms). Whisper's per-chunk
    // setup dominates at dictation lengths, so the transfer cost cancels the compute
    // gain exactly. Long dictations still benefit, which is why the backend stays.
    private const double DisplayPreviewWindowSec = 5.0;

    // How much of the end of a preview span is treated as still in flux. Whisper
    // re-reads a trailing word once the word after it exists, so committing right up
    // to the edge bakes in exactly the words most likely to change.
    private const double PreviewSettleSec = 1.2;
    // A floor, not a target: a pass is started as soon as the previous one returns,
    // so the real cadence is however fast the model manages. This only stops a very
    // fast machine spinning on transcription it gains nothing from.
    private const double DisplayPreviewIntervalSec = 0.6;

    /// <summary>
    /// Real silence, from the audio, required before a transcript-derived idle signal
    /// is allowed to end a cycle. The transcript can stall; the microphone cannot.
    /// </summary>
    private const double MinSilenceToStopSec = 1.0;

    /// <summary>How long after launch the background warm-up waits before loading.</summary>
    private const int WarmUpDelaySec = 5;



    private static double SpeculativeAfterSeconds(int idleStopSec) =>
        idleStopSec < SPECULATIVE_MIN_WINDOW_SEC
            ? double.MaxValue                      // never
            : idleStopSec * SPECULATIVE_AT_FRACTION;

    private const string TRAY_TEXT_IDLE = "Voice Dictation — click or Win+\\ to dictate";
    private const string TRAY_TEXT_ACTIVE = "Voice Dictation — recording (click to stop)";

    private readonly NotifyIcon _trayIcon;
    private readonly Icon _iconIdle;
    private readonly Icon _iconActive;
    private readonly HotkeyWindow _hotkeyWindow;
    private readonly HttpClient _http;
    private readonly OverlayForm _overlay;
    private AppSettings _settings;

    private volatile bool _isRecording;
    private volatile bool _cancelRequested;
    // The done sound has two possible trigger points (manual Win+\ stop, and end of
    // pipeline). Only one of them should ever be heard per dictation cycle.
    private volatile bool _donePlayed;
    private DateTime _lastTrayClick = DateTime.MinValue;
    private volatile bool _manualStopOnly;
    private AudioRecorder? _activeRecorder;
    private WakeWordListener? _wake;
    private System.Windows.Forms.Timer? _idleSweep;

    /// <summary>
    /// Words the user had already spoken after the wake phrase, carried into the
    /// dictation that phrase started. Consumed once by RunPipeline.
    /// </summary>
    private string _wakeCarryOver = "";

    private const int HOTKEY_ID = 1;
    private const int HOTKEY_ESCAPE = 2;
    private const int MOD_WIN = 0x0008;
    private const int MOD_NOREPEAT = 0x4000;
    private const int VK_OEM_5 = 0xDC;
    private const int VK_ESCAPE = 0x1B;

    public TrayApp()
    {
        _settings = AppSettings.Load();

        // Must happen before the first model load - the backend order is read once,
        // when the native library is resolved.
        LocalWhisper.ConfigureBackend(_settings.UseGpu);
        StartWarmUp();
        InitTheme();
        // 30s was too short once recordings could run long: a big WAV upload plus Whisper
        // could exceed it, and the catch fell back to a partial live preview.
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", GROQ_API_KEY);

        _overlay = new OverlayForm(_settings);
        _ = _overlay.Handle;

        // Clicking the overlay body means "done speaking": route it through the same
        // state machine as a second tray click, so Capturing stops and processes and
        // Processing just reports that it is still working.
        _overlay.BodyClicked += () =>
        {
            if (Phase == DictationPhase.Idle) return;
            Log.Write("OVERLAY CLICK", "finish requested");
            ToggleDictation();
        };

        // The overlay's X abandons the cycle, exactly like Escape.
        _overlay.CloseClicked += () =>
        {
            Log.Write("OVERLAY CLOSE", "cancel requested");
            _cancelRequested = true;
            _activeRecorder?.StopNow();
            _overlay.HideOverlay();
        };

        // Drawn rather than extracted from shell32 so idle and recording share one shape
        // and differ only in colour.
        _iconIdle = AppIcons.MicIcon(AppIcons.MicIdle);
        _iconActive = AppIcons.MicIcon(AppIcons.MicRecording);

        _trayIcon = new NotifyIcon
        {
            Icon = _iconIdle, Text = TRAY_TEXT_IDLE,
            Visible = true, ContextMenuStrip = BuildMenu()
        };

        // Assigning ContextMenuStrip only binds the RIGHT button, so left-click is free
        // to act as a start/stop toggle. This handler runs on the UI thread, which the
        // Escape-hotkey registration in StartDictation depends on (see HANDOVER.md 9.1).
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            // Click-started dictation is manual-stop: the mic keeps listening until the
            // next click. Without this the 2s silence auto-stop ends the cycle on its
            // own, and the "switch it off" click lands in Idle and starts a new one.
            _manualStopOnly = true;
            // Tray icons invite double-clicks, and NotifyIcon raises MouseClick for each
            // one — without this guard a double-click would start and instantly stop a
            // cycle, yielding a "no speech detected" error.
            var now = DateTime.UtcNow;
            if ((now - _lastTrayClick).TotalMilliseconds < 400) return;
            _lastTrayClick = now;
            ToggleDictation();
        };

        _hotkeyWindow = new HotkeyWindow(OnHotkeyPressed);
        HotkeyWindow.RegisterHotKey(_hotkeyWindow.Handle, HOTKEY_ID, MOD_WIN, VK_OEM_5);

        Log.Write("APP LAUNCH", AppVersion.Current);
        PlaySound(_settings.SoundStartPath);

        // Checked once a minute rather than scheduled for the exact moment: the
        // deadline moves every time a dictation happens, and a timer that is reset
        // from several places is how a shutdown fires during a dictation.
        _idleSweep = new System.Windows.Forms.Timer { Interval = 60_000 };
        _idleSweep.Tick += (_, _) =>
        {
            if (Phase != DictationPhase.Idle) return;
            LocalLlmHost.StopIfIdle(_settings.LlmIdleMinutes);
        };
        _idleSweep.Start();

        // Last, so the microphone is only taken once everything that might fail during
        // construction has already succeeded.
        SyncWakeListener();
    }

    // Rebuilt whenever the theme changes: the renderer reads Theme at paint time, but
    // the item colours and fonts are assigned here.
    private ContextMenuStrip BuildMenu()
    {
        var m = new ContextMenuStrip
        {
            Renderer = new FluentMenuRenderer(),
            BackColor = Theme.Card,
            ForeColor = Theme.Text,
            Font = Theme.MenuFont(),
            ShowImageMargin = false,
            // The menu paints its own 1px outline on a rounded path; the system
            // shadow is drawn against the square window and shows the old corners.
            DropShadowEnabled = false,
            // The renderer owns this: the hover pill is drawn at full item width and
            // relies on the strip's padding for its inset.
            Padding = FluentMenuRenderer.MenuPadding,
        };

        // No title row: the tray tooltip already names the app and the hotkey.
        // Glyphs are Segoe Fluent Icons, named by code point rather than written as
        // characters: they live in the Private Use Area, so in source they are an
        // invisible box whose meaning depends on the file's encoding surviving every
        // tool that touches it.
        m.Items.Add(FluentMenuRenderer.WithGlyph(
            Item("Getting started", (_, _) => OpenGuide()), FluentGlyph.Help));
        m.Items.Add(FluentMenuRenderer.WithGlyph(
            Item("Settings", (_, _) => OpenSettings()), FluentGlyph.Settings));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(FluentMenuRenderer.WithGlyph(Item("Quit", (_, _) =>
        {
            HotkeyWindow.UnregisterHotKey(_hotkeyWindow.Handle, HOTKEY_ID);
            HotkeyWindow.UnregisterHotKey(_hotkeyWindow.Handle, HOTKEY_ESCAPE);
            _wake?.Dispose();
            LocalLlmHost.Stop();
            LocalWhisper.Unload();
            _trayIcon.Visible = false; Application.Exit();
        }), FluentGlyph.Power));
        return m;

        static ToolStripMenuItem Item(string text, EventHandler onClick)
            => new(text, null, onClick) { Padding = new Padding(4, 3, 4, 3) };
    }

    // ------------------------------------------------------- theme and settings UI

    // The Settings and Guide windows are WPF (docs\UI-STYLE.md); everything else here
    // stays WinForms. Ui\WpfHost.cs explains how the two coexist in one process.
    private void InitTheme()
    {
        // ThemeMode is absent on installs made before it existed. Their saved
        // DarkTheme is a real choice and must be honoured rather than being replaced
        // by Auto, which could flip the app to light on first run after an update.
        var preference = Enum.TryParse<Ui.ThemePreference>(_settings.ThemeMode, out var p)
            ? p
            : (_settings.DarkTheme ? Ui.ThemePreference.Dark : Ui.ThemePreference.Light);

        Ui.WpfHost.Ensure(preference);
        Ui.SettingsContext.Settings = _settings;

        // WPF decides the effective mode (it is the only part that knows what Windows
        // is set to); the WinForms palette, overlay and tray menu follow it.
        Ui.WpfHost.Theme.EffectiveThemeChanged += dark =>
        {
            if (Theme.IsDark == dark && _settings.DarkTheme == dark) return;
            _settings.DarkTheme = dark;
            Theme.Apply(dark);

            // The overlay's colours are stored per theme, so switching mode adopts the
            // matching set — leaving a dark overlay under a light interface reads as a
            // bug rather than a preference.
            var ov = Theme.OverlayDefaults(dark);
            _settings.OverlayBgR = ov.Bg.R; _settings.OverlayBgG = ov.Bg.G; _settings.OverlayBgB = ov.Bg.B;
            _settings.TextColorR = ov.Text.R; _settings.TextColorG = ov.Text.G; _settings.TextColorB = ov.Text.B;
            _settings.StatusColorR = ov.Status.R; _settings.StatusColorG = ov.Status.G; _settings.StatusColorB = ov.Status.B;

            ApplyLiveSettings(_settings);
        };

        Ui.SettingsContext.Changed += ApplyLiveSettings;
        Ui.SettingsContext.GuideRequested += OpenGuide;
        Ui.SettingsContext.PreviewRequested += ToggleOverlayPreview;

        Theme.Apply(_settings.DarkTheme);
    }

    // There is no Save button any more: every change arrives here the moment it is
    // made and has to reach the running app at once.
    private void ApplyLiveSettings(AppSettings s)
    {
        _settings = s;
        _overlay.ApplyColors(s);
        _trayIcon.ContextMenuStrip = BuildMenu();
        SyncWakeListener();
    }

    private void OpenGuide() => Ui.WpfHost.Show(() => new Ui.GuideWindow());

    private void OpenSettings() => Ui.WpfHost.Show(() => new Ui.SettingsWindow());

    // The Overlay page shows the real overlay rather than a mock-up, so what is being
    // adjusted is what will be seen. Asking again hides it.
    private void ToggleOverlayPreview()
    {
        if (_isRecording) return;   // never fight a real dictation for the window
        if (_overlay.Visible) { _overlay.HideOverlay(); return; }
        _overlay.ApplyColors(_settings);
        _overlay.SetHint(_settings.StopKeywordEnabled, _settings.StopKeyword,
                         Math.Max(0, _settings.SilenceTimeoutSec));
        _overlay.ShowOverlay("Listening");
        _overlay.SetText("This is how your words will look while you speak.");
    }

    // A dictation cycle has three distinct phases. _isRecording spans the whole cycle,
    // while _activeRecorder is non-null only while the mic is actually capturing — so
    // the two together distinguish "still talking" from "waiting on Groq".
    private enum DictationPhase { Idle, Capturing, Processing }

    private DictationPhase Phase =>
        !_isRecording ? DictationPhase.Idle
        : _activeRecorder != null ? DictationPhase.Capturing
        : DictationPhase.Processing;

    private void OnHotkeyPressed(int id)
    {
        if (id == HOTKEY_ESCAPE)
        {
            if (_isRecording)
            {
                _cancelRequested = true;
                _activeRecorder?.StopNow();
            }
            return;
        }

        // Win+\ keeps the original silence auto-stop behaviour.
        _manualStopOnly = false;
        ToggleDictation();
    }

    // Single entry point for both Win+\ and a left-click on the tray icon. Must be
    // called on the UI thread — StartDictation registers a global hotkey, which is
    // thread-affine to the hotkey window's message queue (see HANDOVER.md 9.1).
    private void ToggleDictation()
    {
        switch (Phase)
        {
            case DictationPhase.Idle:
                StartDictation();
                break;

            case DictationPhase.Capturing:
                Log.Write("TOGGLE", "stop requested while capturing");
                _activeRecorder?.StopNow();
                PlayDoneOnce();
                break;

            case DictationPhase.Processing:
                // Mic already stopped, audio in flight to Groq, nothing pasted yet.
                // Acknowledge the click rather than silently swallowing it, but never
                // throw away speech the user has already waited on.
                Log.Write("TOGGLE", "ignored - already processing");
                _overlay.SetStatus("⏳ Still working... (Esc to cancel)");
                break;
        }
    }

    private void StartDictation()
    {
        // Load the cleanup model NOW, alongside the recording, not when the cleanup
        // step reaches for it. A cold start is about 4.6 seconds and the user is
        // about to speak for longer than that, so the wait disappears into time they
        // were spending anyway. Fire and forget: nothing here waits on it, and
        // Polish() already degrades to the raw transcript if it is not ready.
        if (_settings.OfflineMode)
        {
            LocalLlmHost.MarkUsed();
            if (!LocalLlmHost.IsRunning
                && (LocalLlmHost.CanRunWithoutDownloading || LocalLlmHost.HasPreferredModel()))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var ep = await LocalLlmHost.EnsureRunning().ConfigureAwait(false);
                        if (ep is not null) LocalLlm.PrimeInBackground(ep, _settings.PolishPrompt);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("LLM-PRELOAD-FAILED", $"{ex.GetType().Name}: {ex.Message}");
                    }
                });
            }
        }

        _isRecording = true;
        _cancelRequested = false;
        _donePlayed = false;
        HotkeyWindow.RegisterHotKey(_hotkeyWindow.Handle, HOTKEY_ESCAPE, MOD_NOREPEAT, VK_ESCAPE);
        SetTrayRecording(true);

        Task.Run(async () =>
        {
            try { await RunPipeline(); }
            catch { PlaySound(_settings.SoundErrorPath); _overlay.HideOverlay(); }
            finally
            {
                _isRecording = false;
                SetTrayRecording(false);
                // RegisterHotKey/UnregisterHotKey are thread-affine to the window's message
                // queue — must run on the UI thread, not this background Task.Run thread,
                // or the OS-level registration silently never releases.
                try { _overlay.BeginInvoke(new Action(() =>
                {
                    HotkeyWindow.UnregisterHotKey(_hotkeyWindow.Handle, HOTKEY_ESCAPE);
                    // The cycle is over and the microphone is free, so start listening
                    // again. On the UI thread with the unregister, because both have to
                    // happen after _isRecording has gone false for Phase to read Idle.
                    SyncWakeListener();
                })); }
                catch { }
            }
        });
    }

    // Mirrors the cycle state onto the tray icon so a click-driven toggle is visible
    // without the overlay. NotifyIcon is not a Control, so marshal via the overlay's
    // handle when called from the pipeline's background thread.
    private void SetTrayRecording(bool active)
    {
        void Apply()
        {
            try
            {
                _trayIcon.Icon = active ? _iconActive : _iconIdle;
                _trayIcon.Text = active ? TRAY_TEXT_ACTIVE : TRAY_TEXT_IDLE;
            }
            catch { }
        }

        if (_overlay.InvokeRequired)
        {
            try { _overlay.BeginInvoke(new Action(Apply)); } catch { }
        }
        else Apply();
    }

    /// <summary>
    /// Ends a cycle the user abandoned, releasing everything it still holds.
    ///
    /// Both cancel paths used to simply return. That left the live-preview task
    /// running, and every transcription shares ONE gate - so an abandoned cycle kept
    /// hold of it, the next cycle's passes queued behind a cycle nobody was waiting
    /// for, and after two or three cancellations the app stopped responding
    /// altogether. The log showed it plainly: CYCLE START and "cancel requested" with
    /// no CYCLE END, ever.
    ///
    /// It also never played a sound, so pressing the X gave no feedback at all.
    /// </summary>
    private void AbandonCycle(CancellationTokenSource displayCts)
    {
        try { displayCts?.Cancel(); } catch { }
        try { displayCts?.Dispose(); } catch { }

        _activeRecorder = null;

        // The same chime as a normal finish: the dictation is over either way, and
        // silence reads as the app having hung - which, until now, it had.
        PlayDoneOnce();
        _overlay.HideOverlay();
        Log.Write("CYCLE-ABANDONED", "cancelled by the user");
        Log.Write("=== CYCLE END ===");
    }

    /// <summary>
    /// Loads everything offline dictation needs, in the background, shortly after
    /// launch - so the first dictation does not pay for it.
    ///
    /// Measured on a cold start, the first cycle spent about nine seconds between
    /// the hotkey and the first transcription: roughly 1.5s loading SmallEn, 0.2s
    /// loading Base, and 4.6s starting and priming llama-server. Every one of those
    /// is a once-per-process cost that was simply being paid at the worst possible
    /// moment - while the user was already speaking.
    ///
    /// This adds no steady-state memory. Whisper's factories and llama-server both
    /// stay resident from the first dictation until Quit regardless; warming up only
    /// decides WHEN they load, not whether. The one case it costs anything is a
    /// session where the user never dictates at all, which is why it waits for the
    /// machine to settle after sign-in first and only runs when offline mode is on.
    /// </summary>
    private void StartWarmUp()
    {
        if (!_settings.OfflineMode) return;

        _ = Task.Run(async () =>
        {
            try
            {
                // Let sign-in finish. Racing Windows' own startup work would make the
                // whole desktop feel slower to win back a second here.
                await Task.Delay(TimeSpan.FromSeconds(WarmUpDelaySec)).ConfigureAwait(false);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                Log.Write("WARM-UP", "starting");

                // The recogniser first: it is on the critical path for the live
                // preview, where the llama model is only needed at the end.
                await LocalWhisper.Prewarm(LocalWhisper.FinalModel).ConfigureAwait(false);
                await LocalWhisper.Prewarm(LocalWhisper.PreviewModel).ConfigureAwait(false);

                if (LocalLlmHost.CanRunWithoutDownloading || LocalLlmHost.HasPreferredModel())
                {
                    var ep = await LocalLlmHost.EnsureRunning().ConfigureAwait(false);
                    if (ep is not null)
                        LocalLlm.PrimeInBackground(ep, _settings.PolishPrompt);
                }

                Log.Write("WARM-UP", $"ready in {sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                // Never allowed to affect anything: the lazy paths all still work.
                Log.Write("WARM-UP-FAILED", $"{ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    // ------------------------------------------------------------- wake phrase

    /// <summary>
    /// Brings the always-on listener into line with the current settings. Safe to
    /// call at any time: it is how the Settings window's live-apply reaches this
    /// feature, as well as how launch starts it.
    /// </summary>
    private void SyncWakeListener()
    {
        bool wanted = _settings.WakeWordEnabled && Phase == DictationPhase.Idle;

        if (!wanted)
        {
            _wake?.Stop();
            return;
        }

        if (_wake is null)
        {
            _wake = new WakeWordListener(_settings.InputDeviceIndex, _settings.WakeWord);
            _wake.Heard += OnWakePhraseHeard;
        }
        else
        {
            _wake.SetPhrase(_settings.WakeWord);
        }

        if (!_wake.IsRunning) _wake.Start();
    }

    /// <summary>
    /// The phrase was heard. Raised on a thread-pool thread, so everything here is
    /// marshalled to the UI thread before it touches dictation: StartDictation
    /// registers a global hotkey, and RegisterHotKey is thread-affine to the hotkey
    /// window's message queue (HANDOVER.md 9.1). Calling it from here directly would
    /// fail silently and leak the registration.
    /// </summary>
    private void OnWakePhraseHeard(string spokenAfterPhrase)
    {
        if (!_overlay.IsHandleCreated || _overlay.IsDisposed) return;

        try
        {
            _overlay.BeginInvoke(() =>
            {
                if (Phase != DictationPhase.Idle) return;   // already busy; ignore
                _wakeCarryOver = spokenAfterPhrase ?? "";
                _wake?.Stop();                              // release the mic for the recorder
                ToggleDictation();
            });
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private async Task RunPipeline()
    {
        Log.Write("=== CYCLE START ===");
        PlaySound(_settings.SoundStartPath);
        _overlay.SetHint(_settings.StopKeywordEnabled, _settings.StopKeyword,
                         Math.Max(0, _settings.SilenceTimeoutSec));
        _overlay.ShowOverlay("\U0001F3A4 Listening...");

        // Warm the local model's prompt cache while the user is still speaking. There
        // are seconds of speech before any cleanup is wanted, and a cold server costs
        // ~465ms on the first request - see LocalLlm.PrimeInBackground. Discovery is
        // cached and cheap, this does not block, and it is a no-op when the server has
        // already been primed or there is none.
        if (_settings.OfflineMode)
        {
            // Resolve the SAME endpoint the cleanup will use. Priming a different
            // server than the one that does the work warms the wrong cache and the
            // first dictation still pays the cold cost.
            _ = Task.Run(async () =>
            {
                try { LocalLlm.PrimeInBackground(await ResolveLocalEndpoint(), _settings.PolishPrompt); }
                catch { }
            });
        }

        // 0 disables auto-stop entirely (end it with a click or the hotkey).
        int idleStopSec = Math.Max(0, _settings.SilenceTimeoutSec);
        Log.Write("MODE", (_manualStopOnly ? "click-started" : "hotkey-started")
            + (idleStopSec > 0 ? $", auto-stop after {idleStopSec}s with no new words" : ", manual stop only"));

        // Skip past the start chime. Its real length is read from the file rather than
        // assumed, because the sound is user-configurable: the bundled Claude set runs
        // 0.60s, but a Windows scheme sound can be twice that. The margin covers the
        // gap between asking for playback and the speakers actually producing sound.
        double leadIn = _settings.SoundsEnabled
            ? SoundPlayback.DurationSeconds(_settings.SoundStartPath) + START_CHIME_MARGIN_SEC
            : 0;

        using var rec = new AudioRecorder(_settings.InputDeviceIndex, leadIn);
        _activeRecorder = rec;
        rec.Start();
        if (leadIn > 0) Log.Write("LEAD-IN", $"ignoring first {leadIn:0.00}s (start sound)");

        // Best live text we have so far (accumulates across preview calls)
        string liveText = "";

        // Whether a live-preview transcription is currently in flight
        bool previewInFlight = false;

        var idle = new SpeechIdleTracker();
        var health = new PreviewHealth();
        bool stopKeywordHeard = false;

        // The on-screen preview, run SEPARATELY from the word signal that drives
        // auto-stop.
        //
        // Keeping them apart is deliberate. Auto-stop counts words on the whole clip
        // with the fast model, and that signal was only just repaired; a rolling
        // window would make the count stop growing while the speaker was still going,
        // which is precisely the failure that was fixed. So the window feeds the
        // screen and nothing else.
        bool displayInFlight = false;
        var displayCts = new CancellationTokenSource();
        var lastDisplay = DateTime.MinValue;

        // Exactly ONE of the two passes may write the preview text.
        //
        // They run on different schedules and transcribe different audio - the word
        // pass the whole clip, the display pass only its last few seconds - so while
        // both were writing, the overlay alternated between a long transcript and a
        // short one several times a second, resizing to each. It read as the app
        // glitching.
        //
        // The word pass writes only until the first accurate result arrives, so the
        // overlay still fills immediately instead of sitting blank for the two or
        // three seconds the accurate model needs. After that the display pass owns
        // the text and the word pass goes back to doing only what it is for: counting
        // words for auto-stop.
        bool displayHasWritten = false;

        // Text the recogniser has stopped revising, and how far into the recording it
        // reaches. The preview is committedText plus a re-read of whatever follows,
        // so it GROWS with the dictation instead of sliding along behind it, while
        // each pass still reads only a few seconds of audio.
        string committedText = "";
        double committedSec = 0;

        // Decides when a sighting of the spoken stop phrase is acted on. Fed from
        // the DISPLAY pass below, which stays current at a fixed cost, rather than
        // from the word pass, whose cost grows with the dictation - see StopPhraseGate.
        var stopGate = new StopPhraseGate();
        stopGate.Reset();
        bool offlineAbort = false;
        long previewAudioBytes = 0;
        var started = DateTime.UtcNow;
        SpeculativeTail speculative = null;

        while (!rec.IsFinished)
        {
            await Task.Delay(150);

            // Nothing was ever said — give up rather than listen to an empty room.
            if (!rec.SpeechDetected
                && (DateTime.UtcNow - started).TotalSeconds > MANUAL_IDLE_TIMEOUT_SEC)
            {
                Log.Write("IDLE TIMEOUT", $"no speech within {MANUAL_IDLE_TIMEOUT_SEC}s");
                _cancelRequested = true;
                rec.StopNow();
            }

            // Unreachable service: there is no word signal to stop on, the energy
            // fallback is defeated by ambient noise, and the audio cannot be
            // transcribed anyway — so the recording would otherwise run to the 300s
            // cap producing nothing. Stop immediately and say why.
            if (health.LooksUnreachable() && !_cancelRequested)
            {
                Log.Write(health.LastFailureWasNetwork ? "OFFLINE" : "SERVICE-UNAVAILABLE",
                    $"{health.ConsecutiveFailures} preview attempts failed, none succeeded - stopping");
                offlineAbort = true;
                rec.StopNow();
            }

            // Finished speaking? Judged on new WORDS, so background noise does not hold
            // the recording open. Audio energy is only the fallback for when live
            // transcription has not produced anything yet (e.g. the API is unreachable).
            if (idleStopSec > 0 && rec.SpeechDetected && !_cancelRequested)
            {
                // Never stop while a transcription is outstanding: it may well contain
                // the words just spoken. Without this the clock keeps running through
                // the request round-trip, so the effective timeout is shorter than the
                // configured one by however long the preview took.
                // "No new words for N seconds" is ambiguous, and the two meanings are
                // opposites: either the speaker stopped, or no preview has come back
                // in N seconds and nobody has looked. Acting on the second cut people
                // off mid-sentence ("...the one thing that constant crashing is to
                // me").
                //
                // An earlier attempt required a run of audio silence as corroboration.
                // That cannot work, and this file says so twice already: ambient noise
                // keeps energy above any usable threshold indefinitely. Measured on a
                // real recording from this machine, the background between sentences
                // had the SAME level as the speech - median RMS 0.0135 against 0.0155,
                // peaks 0.056 against 0.049. No threshold separates those. The gate
                // could therefore never be satisfied, auto-stop by word signal was
                // effectively disabled, and a 5-second sentence became a 20-second
                // recording with 15 seconds of noise fed to Whisper.
                //
                // The fix is positive evidence instead of corroboration: demand a
                // preview that came back AFTER the idle window opened and still found
                // nothing new. Rearranged, that is simply the gap between the last new
                // word and the last preview.
                bool confirmedByPreview =
                    idle.SecondsSinceNewWords - idle.SecondsSincePreview >= idleStopSec;

                // ...and the microphone has to agree.
                //
                // Every other term here is derived from transcription, which lags the
                // speaker by design and has already stalled outright once. When it
                // does, "no new words" is a statement about the transcriber, not about
                // whether anyone is still talking - and acting on it cuts the speaker
                // off mid-sentence. Silence is measured from the audio itself, in real
                // time, and cannot lag. Nothing stops this cycle while the microphone
                // can still hear speech.
                // It demands the FULL idle threshold of real silence, not a token
                // amount: the tray text promises "auto-stop after 3s", and with a
                // shorter requirement a speaker drawing breath mid-sentence could be
                // cut off on the strength of a transcript that had stopped moving.
                bool micAgrees = rec.SilenceSeconds >= idleStopSec;

                bool wordsIdle = idle.HasWordSignal && !previewInFlight
                                 && idle.SecondsSinceNewWords >= idleStopSec
                                 && confirmedByPreview
                                 && micAgrees;
                bool soundIdle = !idle.HasWordSignal && rec.SilenceSeconds >= idleStopSec;

                // Start the real work BEFORE the recorder stops.
                //
                // The app is about to sit through the rest of the silence timeout doing
                // nothing, then transcribe and clean up while the user waits. Those two
                // costs can overlap: once the user has been quiet for a while, the
                // audio is almost certainly complete, so transcription and cleanup can
                // run against it now and be finished by the time auto-stop fires.
                //
                // If the user turns out to have been mid-pause, the result is thrown
                // away and the normal path runs - correctness never depends on the
                // guess being right.
                if (speculative is null && !previewInFlight
                    && idle.HasWordSignal
                    && idle.SecondsSinceNewWords >= SpeculativeAfterSeconds(idleStopSec))
                {
                    speculative = new SpeculativeTail
                    {
                        WordCount = idle.WordCount,
                        Bytes = rec.TotalBytesWritten,
                        At = DateTime.UtcNow,
                    };
                    var snapshot = rec.GetCurrentWav();
                    Log.Write("SPECULATIVE-START",
                        $"{idle.SecondsSinceNewWords:0.0}s quiet of {idleStopSec}s, "
                        + $"{idle.WordCount} words, {snapshot.Length} wav bytes");
                    speculative.Work = RunTail(snapshot);
                }

                if (wordsIdle || soundIdle)
                {
                    Log.Write("AUTO-STOP", wordsIdle
                        ? $"no new words for {idle.SecondsSinceNewWords:0.0}s and {rec.SilenceSeconds:0.0}s silence "
                          + $"(threshold {idleStopSec}s, {idle.WordCount} words)"
                        : $"no sound for {rec.SilenceSeconds:0.0}s (threshold {idleStopSec}s, no live transcription)");
                    // Stop FIRST, then play. The other way round the microphone is
                    // still open while the finish chime sounds, so the chime lands in
                    // the tail of the recording and Whisper transcribes it as "[BEEP]".
                    rec.StopNow();
                    PlayDoneOnce();
                    // Free the transcription gate for the final pass immediately.
                    try { displayCts.Cancel(); } catch { }
                }
            }

            if (_cancelRequested) { AbandonCycle(displayCts); return; }

            // Fire a new live preview when:
            //   - no preview is already running
            //   - enough new audio has accumulated since the last preview was sent
            //   - total audio is at least ~0.5 s (8000 bytes) so Whisper has something to chew on
            // Each preview re-transcribes the WHOLE clip, so firing once a second makes
            // the audio sent grow with the square of the dictation length: a 37s
            // dictation billed about 700 audio-seconds against Groq's quota, roughly
            // twenty times the audio actually spoken, and started tripping 429s.
            //
            // Backing the interval off as the clip grows keeps it responsive at the
            // start — when there is least to re-send — and sparse later, when each
            // preview is expensive and matters least. The word signal that drives
            // auto-stop only needs refreshing every few seconds.
            double elapsedSec = (DateTime.UtcNow - started).TotalSeconds;
            double intervalSec = Math.Clamp(elapsedSec / 10.0, 1.0, 8.0);

            // Back off while the speaker is going, hurry up when a stop is close.
            //
            // Auto-stop now needs a preview that post-dates the idle window, so on a
            // long clip - where the interval has grown to 8s - the user would wait for
            // the next scheduled preview before anything could confirm they had
            // finished. Tightening the interval once they fall quiet keeps the backoff
            // where it pays (mid-speech, when previews are expensive and matter least)
            // without making it the thing that decides how long they wait.
            if (idle.HasWordSignal && idle.SecondsSinceNewWords >= idleStopSec * 0.5)
                intervalSec = Math.Min(intervalSec, 1.0);
            int requiredNewBytes = (int)(AudioRecorder.SAMPLE_RATE * 2 * intervalSec);

            // Accurate preview over a short window, for the screen only.
            //
            // Not started once the speaker has fallen quiet: every transcription goes
            // through one gate, so a window job running when auto-stop fires would
            // make the FINAL pass queue behind it - adding to the one wait the user
            // actually feels, in order to improve a preview they have stopped reading.
            bool nearingStop = idle.HasWordSignal
                               && idle.SecondsSinceNewWords >= idleStopSec * 0.5;

            if (!displayInFlight && !nearingStop
                && LocalWhisper.IsInstalled(LocalWhisper.FinalModel)
                && _settings.OfflineMode
                && rec.TotalBytesWritten >= 16000
                && (DateTime.UtcNow - lastDisplay).TotalSeconds >= DisplayPreviewIntervalSec)
            {
                displayInFlight = true;
                lastDisplay = DateTime.UtcNow;

                // Read from where the last pass stopped being sure - but NEVER from so
                // far back that the window cannot reach the end of the audio.
                //
                // The window is capped at DisplayPreviewWindowSec. Anchoring it only to
                // committedSec meant that as soon as committedSec fell more than that
                // far behind, the window stopped covering newly spoken audio entirely:
                // it re-read the same seconds forever, the preview froze on old text,
                // and - because the auto-stop word signal is taken from this pass -
                // auto-stop then saw no new words and cut the speaker off mid-sentence.
                // One stall, both symptoms, after about a window's worth of speech.
                double recordedSec = rec.TotalBytesWritten / (double)(AudioRecorder.SAMPLE_RATE * 2);
                double latestStart = Math.Max(0, recordedSec - DisplayPreviewWindowSec);

                double from = committedSec;
                if (from < latestStart)
                {
                    // The settled text has fallen behind the audio. Skip forward so the
                    // preview keeps tracking live speech; the FINAL pass reads the whole
                    // recording regardless, so nothing is lost from the actual result.
                    Log.Write("DISPLAY-PREVIEW-SKIP",
                        $"committed {committedSec:0.0}s is behind {latestStart:0.0}s - jumping forward");
                    from = latestStart;
                    committedSec = latestStart;
                }

                var winWav = rec.GetWindowWav(from, DisplayPreviewWindowSec, false, out double winSpan);

                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (winWav is null) return;
                        var segs = await LocalWhisper.TranscribeSegments(
                            LocalWhisper.FinalModel, winWav, displayCts.Token);
                        if (segs is null || displayCts.IsCancellationRequested) return;

                        // Whisper revises the end of a span as more audio arrives -
                        // a trailing word is routinely re-read once its following
                        // word exists. Anything finishing well before the end of
                        // this span will not be revisited, so it can be committed;
                        // the rest is re-read next pass.
                        var settled = new System.Text.StringBuilder();
                        var live = new System.Text.StringBuilder();
                        double newCommitted = from;

                        foreach (var seg in segs)
                        {
                            bool stable = seg.End <= winSpan - PreviewSettleSec;
                            if (stable)
                            {
                                settled.Append(seg.Text);
                                newCommitted = from + seg.End;
                            }
                            else live.Append(seg.Text);
                        }

                        // A FULL window must commit something, stable or not.
                        //
                        // Whisper returns ONE segment for a five-second window of
                        // continuous speech, and a segment ending at 5.0s in a 5.0s
                        // window can never satisfy "ends at least PreviewSettleSec
                        // before the end". So on continuous speech nothing was ever
                        // stable, committedSec never advanced, and the preview showed a
                        // rolling five-second view instead of an accumulating
                        // transcript: 56 words spoken, never more than 21 on screen,
                        // and the count falling as often as it rose.
                        //
                        // That also drove the cut-off. Auto-stop reads its word signal
                        // from this text, so a count oscillating around twenty reads as
                        // "no new words" - true of the preview, false of the speaker.
                        //
                        // Once the window is full, the audio at its start will never be
                        // read again. Holding out for a tidier boundary does not get a
                        // better answer, it just discards the words. Commit them.
                        bool windowFull = recordedSec - from >= DisplayPreviewWindowSec - 0.25;

                        if (newCommitted <= from && windowFull && live.Length > 0)
                        {
                            Log.Write("DISPLAY-PREVIEW-FORCE",
                                $"full window with no settled segment - committing {winSpan:0.0}s anyway");
                            settled.Append(live);
                            live.Clear();
                            newCommitted = from + winSpan;
                        }

                        if (newCommitted > from)
                        {
                            committedText += settled.ToString();
                            committedSec = newCommitted;
                        }

                        // committedText already holds everything settled, so the live
                        // edge is all that is added. The previous form fell back to
                        // appending `settled` when nothing was live, which after the
                        // commit above printed those words twice.
                        var shown = (committedText + live.ToString()).Trim();

                        Log.Write("DISPLAY-PREVIEW",
                            $"{from:0.0}-{from + winSpan:0.0}s of {recordedSec:0.0}s, "
                            + $"{segs.Count} seg(s), committed to {committedSec:0.0}s, "
                            + $"{shown.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length} words shown");

                        if (!string.IsNullOrWhiteSpace(shown))
                        {
                            displayHasWritten = true;

                            // Posted, not sent. SetText marshals with Invoke, which
                            // BLOCKS this task until the UI thread takes it - and the
                            // UI thread may itself be waiting on the transcription
                            // gate this task is holding. Posting cannot deadlock, and
                            // a preview frame is not worth waiting for anyway.
                            _overlay.PostText(PreviewText(StripStopKeyword(shown)));

                            // Feed the auto-stop signal from HERE as well.
                            //
                            // Every transcription shares one gate. This pass runs far
                            // more often than the word pass, so it holds that gate
                            // most of the time and the word pass can go seconds
                            // without running - during which auto-stop sees no new
                            // words and cuts the speaker off mid-sentence.
                            //
                            // committedText grows monotonically, so its word count is
                            // exactly the signal auto-stop wants, and taking it here
                            // means the signal stays fresh no matter which pass won
                            // the gate.
                            idle.NoteTranscript(shown);

                            // The spoken stop phrase, checked HERE.
                            //
                            // This pass reads a five-second sliding window at a fixed
                            // ~0.6s cadence, so the words it returns are current no
                            // matter how long the dictation has run. The word pass
                            // that used to own this check re-transcribes the entire
                            // recording, which on a one-minute dictation meant the
                            // phrase was noticed many seconds after it was spoken.
                            // Checking it here costs nothing: the audio is already
                            // being transcribed for the screen.
                            if (_settings.StopKeywordEnabled && !stopKeywordHeard
                                && stopGate.Observe(shown, _settings.StopKeyword,
                                                    DateTime.UtcNow))
                            {
                                stopKeywordHeard = true;
                                Log.Write("STOP-KEYWORD",
                                    $"heard \"{_settings.StopKeyword}\" in the display "
                                    + $"preview after {stopGate.Sightings} sighting(s) "
                                    + $"- finishing now");
                                // Stop FIRST, then play: the chime would otherwise
                                // land in the tail of the recording and come back as
                                // "[BEEP]".
                                rec.StopNow();
                                PlayDoneOnce();
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        // Display only - never allowed to affect the dictation.
                        Log.Write("DISPLAY-PREVIEW-FAILED", ex.GetType().Name + ": " + ex.Message);
                    }
                    finally { displayInFlight = false; }
                });
            }

            if (!previewInFlight
                && rec.BytesSinceLastChunk >= requiredNewBytes
                && rec.TotalBytesWritten >= 8000)
            {
                previewInFlight = true;
                rec.MarkChunkSent();

                // Snapshot the WAV right now and fire off transcription concurrently
                var wavSnapshot = rec.GetCurrentWav();

                _ = Task.Run(async () =>
                {
                    try
                    {
                        Interlocked.Add(ref previewAudioBytes, wavSnapshot.Length);
                        var t = await Transcribe(wavSnapshot, preview: true);
                        health.Success();
                        if (!string.IsNullOrWhiteSpace(t))
                        {
                            // Keep liveText RAW — it is the fallback if the final
                            // transcription fails — and format only what is displayed.
                            liveText = t;
                            idle.NoteTranscript(t);

                            // The spoken stop command. Checked here rather than in the
                            // loop below because this is the moment new words arrive;
                            // waiting for the next tick would add a preview interval
                            // (up to 8s) to a feature whose whole point is not waiting.
                            // Backstop only. In offline mode the display pass above
                            // owns this check and gets there first; this is what
                            // catches the phrase when there is no display pass to run
                            // - online mode, or no local model installed. It is slow
                            // for the reason StopPhraseGate documents, which is why it
                            // is no longer the primary path.
                            if (_settings.StopKeywordEnabled && !stopKeywordHeard
                                && StopKeyword.FindCommand(t, _settings.StopKeyword) >= 0)
                            {
                                Log.Write("STOP-KEYWORD",
                                    $"heard \"{_settings.StopKeyword}\" in the word pass "
                                    + "- finishing now");
                                stopKeywordHeard = true;
                                // Stop FIRST, then play, for the same reason as
                                // auto-stop: the chime would otherwise land in the tail
                                // of the recording and be transcribed as "[BEEP]".
                                rec.StopNow();
                                PlayDoneOnce();
                            }

                            if (!displayHasWritten)
                                _overlay.SetText(PreviewText(StripStopKeyword(liveText)));
                            _overlay.SetStatus("\U0001F3A4 Listening...");
                        }
                    }
                    catch (Exception ex)
                    {
                        // Previously silent. A run of these is the only early warning
                        // that the service is unreachable, which the loop below acts on.
                        health.Failure(IsNetworkFailure(ex));
                        if (health.ConsecutiveFailures <= 3)
                            Log.Write("PREVIEW-FAILED",
                                $"#{health.ConsecutiveFailures} {(IsNetworkFailure(ex) ? "network" : "service")} "
                                + $"{ex.GetType().Name}: {ex.Message}");
                    }
                    finally { previewInFlight = false; }
                });
            }
        }

        _activeRecorder = null;

        if (_cancelRequested) { AbandonCycle(displayCts); return; }

        rec.WaitUntilDone();

        if (offlineAbort)
        {
            PlaySound(_settings.SoundErrorPath);
            _overlay.SetStatus(health.LastFailureWasNetwork
                ? "⚠ Offline — not pasted"
                : "⚠ Service down — not pasted");
            await Task.Delay(2200); _overlay.HideOverlay(); return;
        }

        var finalWav = rec.GetFinalWav();

        // Length alone is not enough: a long recording of pure silence still passes it,
        // and Whisper answers near-silence with confident hallucinated filler.
        if (!rec.SpeechDetected)
        {
            // Everything needed to tell "the user said nothing" apart from "the capture
            // died" or "the lead-in ate the audio", in one line: a bare byte count sent
            // the last investigation down three wrong paths.
            Log.Write("NO SPEECH",
                $"{finalWav.Length} wav bytes, {rec.TotalBytesWritten} recorded, "
                + $"{rec.LeadInBytesDropped}/{rec.LeadInBytes} lead-in dropped, "
                + $"{rec.ElapsedSeconds:0.00}s elapsed, device {_settings.InputDeviceIndex}");
            PlaySound(_settings.SoundErrorPath);
            _overlay.SetStatus("❌ No speech detected");
            await Task.Delay(1500); _overlay.HideOverlay(); return;
        }

        if (finalWav.Length < 10000)
        {
            PlaySound(_settings.SoundErrorPath);
            _overlay.SetStatus("\u274C No speech detected");
            await Task.Delay(1500); _overlay.HideOverlay(); return;
        }

        _overlay.SetStatus("\U0001F50D Transcribing...");

        // Was the early start still a faithful transcription of everything said?
        //
        // Two independent checks, because each covers the other's blind spot. The word
        // count comes from the live preview, which is accurate but can lag on a long
        // clip where previews are backed off. The silence figure comes from audio
        // energy, which is immediate but is defeated by a noisy room. Requiring both
        // means a resumed sentence has to evade two different detectors to be lost.
        TailResult tail = null;
        bool usedSpeculative = false;
        if (speculative is not null)
        {
            double sinceSnapshot = (DateTime.UtcNow - speculative.At).TotalSeconds;
            bool noNewWords = idle.WordCount == speculative.WordCount;
            bool noNewSound = rec.SilenceSeconds >= sinceSnapshot;

            if (noNewWords && noNewSound)
            {
                var wait = System.Diagnostics.Stopwatch.StartNew();
                tail = await speculative.Work;
                wait.Stop();
                usedSpeculative = true;
                Log.Write("SPECULATIVE-USED",
                    $"saved the wait; {wait.ElapsedMilliseconds}ms still outstanding at auto-stop");
            }
            else
            {
                Log.Write("SPECULATIVE-DISCARDED",
                    $"{(noNewWords ? "" : "new words ")}{(noNewSound ? "" : "new sound ")}"
                    + $"after snapshot - transcribing the full recording instead");
                // Let the discarded work finish and fall away rather than abandoning a
                // half-written HTTP request or a model mid-inference.
                _ = speculative.Work.ContinueWith(t => _ = t.Exception,
                                                  TaskScheduler.Default);
            }
        }

        if (tail is null) tail = await RunTail(finalWav);

        string raw = tail.Raw;
        if (tail.Error is not null)
        {
            var ex = tail.Error;
            // Do NOT fall back to the live preview. It is a snapshot taken partway
            // through, so it is missing everything said after it — pasting it is
            // indistinguishable from a successful dictation that quietly lost its
            // ending, and the user has no way to tell. Paste nothing and say so; the
            // partial text goes to the log, so it is recoverable if it mattered.
            Log.Write("TRANSCRIBE-FAILED", $"{ex.GetType().Name}: {ex.Message}");
            if (!string.IsNullOrWhiteSpace(liveText))
                Log.Write("PARTIAL-DISCARDED", JsonSerializer.Serialize(liveText));

            PlaySound(_settings.SoundErrorPath);
            _overlay.SetStatus("\u26A0 Failed \u2014 not pasted");
            await Task.Delay(2200); _overlay.HideOverlay(); return;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            PlaySound(_settings.SoundErrorPath);
            _overlay.SetStatus("\u274C No text returned");
            await Task.Delay(1500); _overlay.HideOverlay(); return;
        }

        // Words spoken between the wake phrase and the recorder opening the device.
        // The listener heard them; the recorder never did, because it did not exist
        // yet. Prepending them is safe from duplication: the recorder's buffer starts
        // empty at the moment the listener releases the microphone, so the two
        // recordings cannot overlap.
        if (_wakeCarryOver.Length > 0)
        {
            Log.Write("WAKE-CARRYOVER", JsonSerializer.Serialize(_wakeCarryOver));
            raw = _wakeCarryOver.TrimEnd() + " " + raw.TrimStart();
            _wakeCarryOver = "";
        }

        Log.Write("PREVIEW-COST",
            $"{previewAudioBytes / (AudioRecorder.SAMPLE_RATE * 2):0} audio-seconds sent for "
            + $"{finalWav.Length / (AudioRecorder.SAMPLE_RATE * 2):0}s of speech");
        Log.Write("RAW", JsonSerializer.Serialize(raw));

        if (_settings.KeepAudio) SaveAudioForDiagnosis(finalWav, raw);

        // Cleanup and formatting already happened inside RunTail. On the speculative
        // path they finished while the app was still waiting out the silence, so there
        // is nothing left to do here but paste.
        string output = tail.Output;
        Log.Write("FORMATTED", JsonSerializer.Serialize(output));
        _overlay.SetText(output);

        // The text is still pasted. Withholding it would be worse: the user would
        // lose a dictation over a judgement the model gets wrong roughly one time in
        // eight, and they can see and fix a flagged phrase in a second. What changes
        // is that nonsense no longer arrives looking finished.
        if (tail.Sense.Verdict == SenseCheck.Verdict.Suspect)
        {
            Log.Write("SENSE-SUSPECT", tail.Sense.SuspectPhrase is null
                ? "reads as garbled, phrase not located"
                : JsonSerializer.Serialize(tail.Sense.SuspectPhrase));
            _overlay.SetStatus(tail.Sense.SuspectPhrase is null
                ? "\u26a0 Check this one \u2014 may be misheard"
                : $"\u26a0 Check: \u201c{Shorten(tail.Sense.SuspectPhrase, 40)}\u201d");
        }
        else
        {
            _overlay.SetStatus("\u2705 Done!");
        }

        // Nothing to paste. Whisper labels silence rather than returning nothing, so a
        // cycle with no speech in it arrives here as "[BLANK_AUDIO]" and strips to an
        // empty string - and Clipboard.SetText THROWS on empty, which used to take the
        // whole app down with it.
        if (string.IsNullOrEmpty(output))
        {
            Log.Write("NOTHING-HEARD", "no speech in the recording - nothing pasted");
            _overlay.SetStatus("\U0001F507 Didn\u2019t catch that");
            LogCycleTiming(rec, tail, output, usedSpeculative, 0);
            await Task.Delay(1400);
            _overlay.HideOverlay();
            Log.Write("=== CYCLE END ===");
            return;
        }

        var clip = System.Diagnostics.Stopwatch.StartNew();
        bool copied = await SetClipboardText(output);
        await Task.Delay(CLIPBOARD_SETTLE_MS);
        clip.Stop();

        if (!copied)
        {
            // The text is on screen, so it is not lost - but pressing Ctrl+V now would
            // paste whatever the user previously copied, which is worse than pasting
            // nothing at all.
            _overlay.SetStatus("\u26a0 Clipboard busy \u2014 text shown, not pasted");
            LogCycleTiming(rec, tail, output, usedSpeculative, clip.ElapsedMilliseconds);
            await Task.Delay(2500);
            _overlay.HideOverlay();
            Log.Write("=== CYCLE END ===");
            return;
        }

        Log.Write("PASTE (Ctrl+V)");
        SendCtrlV();

        // One line per cycle, with the wait the user actually felt and a breakdown
        // that names the slow stage. Words are included because the cost does not
        // scale evenly with them: transcription is roughly linear in audio length,
        // while cleanup steps up once the transcript crosses a chunk boundary.
        // tools/timing-report.ps1 aggregates these by word count.
        LogCycleTiming(rec, tail, output, usedSpeculative, clip.ElapsedMilliseconds);
        PlayDoneOnce();
        await Task.Delay(2000);
        _overlay.HideOverlay();
        Log.Write("=== CYCLE END ===");
    }

    // Which local server the cleanup and the sense check both talk to.
    //
    // Prefer a model measured for this job over whichever one happens to be running.
    // Reusing a neighbour's server costs no memory, which is why it used to come
    // first - but Global Autocorrect runs gemma-4-E4B, which narrates instead of
    // answering and scores 0/3 at spotting nonsense, so a sense check on it would be
    // theatre. When a model from LocalLlmHost.PreferredModels is installed we host it
    // ourselves and accept the memory; otherwise the old order stands, because any
    // cleanup beats none.
    private static async Task<LocalEndpoint> ResolveLocalEndpoint()
    {
        LocalEndpoint endpoint = null;
        if (LocalLlmHost.HasPreferredModel())
            endpoint = await LocalLlmHost.EnsureRunning();

        endpoint ??= LocalLlm.Discover();
        if (endpoint is null && LocalLlmHost.CanRunWithoutDownloading)
            endpoint = await LocalLlmHost.EnsureRunning();
        return endpoint;
    }

    private static string Shorten(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max).TrimEnd() + "…";

    // One structured line per dictation, written at the moment the text reaches the
    // screen. Deliberately machine-readable (key=value, fixed order) so a run of them
    // can be aggregated without re-parsing prose - tools/timing-report.ps1 does this
    // and buckets by word count.
    //
    // "wait" is the headline: capture stopped to text pasted. It is what the user
    // feels, and it excludes both how long they spoke and the silence timeout they
    // chose. The stage figures beneath it sum to roughly the wait on the normal path;
    // on the speculative path they were paid for BEFORE capture stopped, so the wait
    // is small while the stages are not - which is the whole point of speculating,
    // and why both numbers are reported rather than one.
    private static void LogCycleTiming(
        AudioRecorder rec, TailResult tail, string output, bool usedSpeculative, long clipboardMs)
    {
        try
        {
            long waitMs = rec?.StoppedAt is DateTime stopped
                ? (long)(DateTime.UtcNow - stopped).TotalMilliseconds
                : -1;

            int words = string.IsNullOrWhiteSpace(output)
                ? 0
                : output.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length;

            double audioSec = rec is null
                ? 0
                : rec.TotalBytesWritten / (double)(AudioRecorder.SAMPLE_RATE * 2);

            string sense = (tail?.Sense?.Verdict ?? SenseCheck.Verdict.Unchecked) switch
            {
                SenseCheck.Verdict.Sensible => "ok",
                SenseCheck.Verdict.Suspect => "suspect",
                _ => "off",
            };

            Log.Write("TIMING",
                $"wait={waitMs}ms words={words} audio={audioSec:0.0}s "
                + $"transcribe={tail?.TranscribeMs ?? 0}ms polish={tail?.PolishMs ?? 0}ms "
                + $"format={tail?.FormatMs ?? 0}ms sense={sense}/{tail?.Sense?.ElapsedMs ?? 0}ms "
                + $"clipboard={clipboardMs}ms "
                + $"speculative={(usedSpeculative ? "used" : "no")}");
        }
        catch (Exception ex)
        {
            // Instrumentation must never break a dictation that otherwise succeeded.
            Log.Write("TIMING-FAILED", ex.GetType().Name + ": " + ex.Message);
        }
    }

    // Everything that happens between "the audio is final" and "the text is ready to
    // paste": transcribe, clean up, format. Pulled out of RunPipeline so the identical
    // work can be started EARLY, during the silence the app is already waiting through
    // (see SpeculativeTail), instead of only after the recorder stops.
    private sealed class TailResult
    {
        public string Raw;
        public string Output;        // cleaned and formatted, ready for the clipboard
        public Exception Error;      // transcription failed outright
        public bool NoText;          // transcription succeeded but returned nothing

        // Stage costs, so a slow cycle names its own culprit instead of needing a
        // repro harness to find it. Measured inside RunTail because that is the only
        // place that sees all three, speculative path included.
        public long TranscribeMs;
        public long PolishMs;
        public long FormatMs;

        // Whether the finished text reads as sense, and which phrase does not.
        public SenseCheck.Result Sense = new();
    }

    /// <summary>
    /// Removes the spoken stop command from a transcript. Safe to call on anything:
    /// it returns the text unchanged unless the keyword was actually spoken as a
    /// command, so it can sit on the preview path as well as the final one.
    /// </summary>
    private string StripStopKeyword(string text)
    {
        if (!_settings.StopKeywordEnabled) return text;
        try { return StopKeyword.Strip(text, _settings.StopKeyword); }
        catch (Exception ex)
        {
            // Never let this break a dictation. A command word left in the paste is a
            // visible annoyance; a thrown exception loses the whole message.
            Log.Write("STOP-KEYWORD-FAILED", ex.GetType().Name + ": " + ex.Message);
            return text;
        }
    }

    /// <summary>
    /// Writes the dictation's audio and transcript to audio\ beside the log, so a
    /// model can be judged against the voice it actually has to cope with rather
    /// than against a speech synthesiser.
    /// </summary>
    private static void SaveAudioForDiagnosis(byte[] wav, string raw)
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "audio");
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.WriteAllBytes(Path.Combine(dir, stamp + ".wav"), wav);
            File.WriteAllText(Path.Combine(dir, stamp + ".txt"), raw ?? "");
            Log.Write("AUDIO-KEPT", $"{stamp}.wav ({wav.Length / 1024}KB)");
        }
        catch (Exception ex)
        {
            Log.Write("AUDIO-KEEP-FAILED", ex.GetType().Name + ": " + ex.Message);
        }
    }

    private async Task<TailResult> RunTail(byte[] wav)
    {
        var r = new TailResult();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        try { r.Raw = await Transcribe(wav); }
        catch (Exception ex) { r.Error = ex; return r; }
        finally { r.TranscribeMs = sw.ElapsedMilliseconds; }

        if (string.IsNullOrWhiteSpace(r.Raw)) { r.NoText = true; return r; }

        // Strip the spoken stop command BEFORE cleanup.
        //
        // The preview and the final pass are separate transcriptions of the same
        // audio and disagree about punctuation and casing, so the word has to be
        // removed here too - detecting it in the preview does not remove it from
        // this one. Before Polish, not after: handed "...for the install
        // transcribe.", the cleanup model treats the command as content and works it
        // into a sentence, after which no amount of stripping finds it again.
        if (_settings.StopKeywordEnabled)
        {
            var stripped = StripStopKeyword(r.Raw);
            if (!ReferenceEquals(stripped, r.Raw) && stripped != r.Raw)
            {
                Log.Write("STOP-KEYWORD-STRIPPED", JsonSerializer.Serialize(stripped));
                r.Raw = stripped;
            }
        }

        if (string.IsNullOrWhiteSpace(r.Raw)) { r.NoText = true; return r; }

        string polished = "";
        sw.Restart();
        try { polished = await Polish(r.Raw); }
        catch (Exception ex) { Log.Write("POLISH-FAILED", ex.GetType().Name + ": " + ex.Message); }
        r.PolishMs = sw.ElapsedMilliseconds;

        var output = !string.IsNullOrWhiteSpace(polished) ? polished : r.Raw;
        sw.Restart();
        try { output = MessageFormatter.EnforceMessageStructure(output); }
        catch (Exception ex) { Log.Write("FORMAT-FAILED", ex.GetType().Name + ": " + ex.Message); }
        r.FormatMs = sw.ElapsedMilliseconds;

        r.Output = output;

        // Checked here rather than at the paste, so the speculative path pays for it
        // during the silence the app is already waiting through. On that path it
        // costs the user nothing at all.
        r.Sense = await CheckSense(output);
        return r;
    }

    // Only meaningful on a model measured for it; on anything else the verdict stays
    // Unchecked and nothing is claimed either way.
    private async Task<SenseCheck.Result> CheckSense(string output)
    {
        if (_settings.OfflineMode && LocalLlmHost.HasPreferredModel())
        {
            try { return await SenseCheck.Run(await LocalLlmHost.EnsureRunning(), output); }
            catch (Exception ex)
            {
                Log.Write("SENSE-CHECK-FAILED", ex.GetType().Name + ": " + ex.Message);
            }
        }
        return new SenseCheck.Result();
    }

    // A tail started before the recording stopped, plus what the recording looked like
    // at the moment it was snapshotted - enough to decide afterwards whether it is
    // still a faithful transcription of everything the user said.
    private sealed class SpeculativeTail
    {
        public Task<TailResult> Work;
        public int WordCount;        // words the live preview had seen
        public int Bytes;            // audio captured at snapshot
        public DateTime At;
    }

    // Run the same deterministic formatter used on the final output over the in-progress
    // transcript, so the preview shows paragraph breaks, capitalisation and spacing as it
    // builds rather than one dense run-on line. Display only — never mutates liveText,
    // which has to stay raw for the fallback path. Falls back to the unformatted text if
    // the formatter trips on a partial sentence.
    // A genuine connectivity failure has no HTTP status: the request never got an
    // answer. HttpRequestException.StatusCode being set means the service DID reply
    // and refused — a dead model, a bad key, a rate limit — which needs different
    // wording and a different fix.
    private static bool IsNetworkFailure(Exception ex) =>
        ex is TaskCanceledException
        || ex is OperationCanceledException
        || (ex is HttpRequestException http && http.StatusCode is null);

    private static string PreviewText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return raw ?? "";
        try { return MessageFormatter.EnforceMessageStructure(raw); }
        catch { return raw; }
    }

    // preview: the live in-progress pass, which re-transcribes the whole clip roughly
    // once a second and so needs the fast model. The final pass runs once and uses the
    // accurate one.
    private async Task<string> Transcribe(byte[] wav, bool preview = false)
    {
        if (_settings.OfflineMode)
        {
            var model = preview ? LocalWhisper.PreviewModel : LocalWhisper.BestAvailableFinal();
            var local = await LocalWhisper.Transcribe(model, wav);
            if (local is not null) return local;

            // No model installed. Throwing rather than silently returning nothing keeps
            // this on the same path as any other transcription failure, so the user is
            // told instead of being left with an empty overlay.
            throw new InvalidOperationException(
                $"Offline mode is on but the {model} speech model is not installed.");
        }

        return await TranscribeInCloud(wav);
    }

    private async Task<string> TranscribeInCloud(byte[] wav)
    {
        using var c = new MultipartFormDataContent();
        c.Add(new StringContent(WHISPER_MODEL), "model");
        var fc = new ByteArrayContent(wav);
        fc.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        c.Add(fc, "file", "recording.wav");
        var r = await _http.PostAsync(WHISPER_URL, c);
        r.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("text").GetString() ?? "";
    }

    private async Task<string> Polish(string text)
    {
        var systemPrompt = _settings.PolishPrompt.TrimEnd()
            + "\n\nREMINDER: Output ONLY the cleaned text. No explanations, no notes, no commentary. Stop immediately after the cleaned text.";

        string result = _settings.OfflineMode
            ? await PolishLocally(systemPrompt, text)
            : await PolishInCloud(systemPrompt, text);

        return MessageFormatter.StripTrailingCommentary(
            result, stripped => Log.Write("STRIPPED-COMMENTARY", stripped));
    }

    private async Task<string> PolishInCloud(string systemPrompt, string text)
    {
        var body = new
        {
            model = CHAT_MODEL,
            // The same worked examples as the local path. The cloud model does not
            // narrate the way a 4B model does, but sharing the examples keeps the two
            // paths producing the same layout - otherwise switching between cloud and
            // offline silently changes how a message is broken into paragraphs.
            messages = CleanupPrompt.BuildMessages(systemPrompt, text),
            temperature = 0.15, max_tokens = 8192
        };

        var r = await _http.PostAsync(CHAT_URL,
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
        r.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
    }

    // Offline cleanup. If no local model is reachable the deterministic formatter still
    // runs on the raw transcript, so structure, capitalisation and spacing are applied
    // either way — only the grammar pass is lost. Returning the text unchanged here is
    // a deliberate degrade, not a failure: throwing would discard the dictation.
    private async Task<string> PolishLocally(string systemPrompt, string text)
    {
        // Prefer a model measured for this job over whichever one happens to be
        // running. Reusing a neighbour's server costs no memory, which is why it used
        // to come first - but Global Autocorrect runs gemma-4-E4B, which narrates
        // instead of answering and scores 0/3 at spotting nonsense. A sense check on
        // it would be theatre. When a model from LocalLlmHost.PreferredModels is
        // installed we host it ourselves and accept the memory; otherwise the old
        // order stands, because any cleanup beats none.
        var endpoint = await ResolveLocalEndpoint();

        if (endpoint is null)
        {
            Log.Write("LOCAL-LLM", "no local model server available - formatter only");
            return text;
        }

        if (!await LocalLlm.IsReady(endpoint))
        {
            Log.Write("LOCAL-LLM", $"found {endpoint.Source} pid {endpoint.Pid} but it is not answering - formatter only");
            return text;
        }

        // Cleaned in pieces, not whole. Past roughly 300 characters this model stops
        // answering and starts narrating a plan instead, which the guard below then
        // discards — so the user gets the raw transcript and no layout at all. See
        // MessageFormatter.SplitForCleanup for the measurements.
        //
        // Each piece is sent and judged on its own, so one bad piece costs a sentence
        // rather than the whole dictation. llama.cpp caches the shared prompt prefix,
        // so the worked examples are paid for once however many pieces there are.
        var chunks = MessageFormatter.SplitForCleanup(text);
        if (chunks.Count == 0) return text;

        Log.Write("LOCAL-LLM", $"using {endpoint.Source} on {endpoint.BaseAddress} "
            + $"model={endpoint.ModelName}, {text.Length} chars in {chunks.Count} chunk(s)");

        var total = System.Diagnostics.Stopwatch.StartNew();
        var cleaned = new System.Collections.Generic.List<string>(chunks.Count);
        int accepted = 0;

        foreach (var chunk in chunks)
        {
            var ok = await CleanOneChunk(endpoint, systemPrompt, chunk);
            if (ok != null) accepted++;
            cleaned.Add(ok ?? chunk);
        }

        total.Stop();
        Log.Write(accepted == chunks.Count ? "LOCAL-LLM-OK" : "LOCAL-LLM-PARTIAL",
            $"{total.ElapsedMilliseconds}ms, {accepted}/{chunks.Count} chunk(s) accepted");

        // Joined with a blank line: a chunk boundary is a sentence boundary the model
        // was not allowed to smooth over, which is also where a paragraph break is
        // most defensible. EnforceMessageStructure respects breaks that are already
        // there and re-splits anything still too dense.
        return string.Join("\n\n", cleaned);
    }

    // One piece of a transcript, sent and verified. Returns null if the reply was not
    // a plausible cleanup, leaving the caller to keep that piece's raw text.
    //
    // Measured against gemma-4-E4B on a local llama-server:
    //   - The worked examples in PolishPrompt are load-bearing here. Without
    //     them a 4B model narrates its reasoning ("Here's a thinking process…")
    //     and buries the answer. With them it emits the cleaned text directly.
    //   - A json_schema response_format returns in ~1s instead of ~6s, but the
    //     grammar constraint leaves no room to work and the model echoes the
    //     input back unchanged. Faster and useless.
    //   - An assistant prefill does not continue here; llama-server restarts the
    //     turn, giving "HiHi Mark,".
    private static async Task<string> CleanOneChunk(LocalEndpoint endpoint, string systemPrompt, string chunk)
    {
        // Budget the reply to roughly the size of the input. A cleanup is a lightly
        // edited version of what it was given, so anything much longer is the model
        // narrating — and generating those tokens is pure latency, since the
        // plausibility check below throws the reply away anyway. One measured cycle
        // spent 8.6s producing 1548 characters from an input of 78, all discarded.
        int approxInputTokens = Math.Max(16, chunk.Length / 3);
        int maxTokens = Math.Clamp((int)(approxInputTokens * 1.8) + 64, 96, 1200);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        string reply;
        try
        {
            reply = await LocalLlm.Complete(endpoint, systemPrompt, chunk, 0.15, maxTokens);
        }
        catch (Exception ex)
        {
            Log.Write("LOCAL-LLM-FAILED", $"{ex.GetType().Name}: {ex.Message} - keeping raw text");
            return null;
        }
        sw.Stop();

        // Verify rather than trust. If it narrated instead of answering, keep the raw
        // transcript: Whisper has already punctuated it and the formatter will give it
        // structure, so rejecting a bad reply costs almost nothing.
        var candidate = MessageFormatter.StripTrailingCommentary(reply);
        if (MessageFormatter.IsPlausibleCleanup(chunk, candidate)) return candidate;

        // Log what it actually said, not just how long it was. A rejection recorded as
        // a character count told us nothing and cost a separate repro harness to
        // diagnose; one line of the reply names the failure mode on sight.
        var firstLine = (candidate ?? "").Split('\n').FirstOrDefault()?.Trim() ?? "";
        if (firstLine.Length > 90) firstLine = firstLine.Substring(0, 90) + "…";
        Log.Write("LOCAL-LLM-REJECTED",
            $"{sw.ElapsedMilliseconds}ms, {candidate?.Length ?? 0} chars from {chunk.Length} "
            + $"- keeping raw text. Reply began: \"{firstLine}\"");
        return null;
    }

    private static string LoadApiKey()
    {
        foreach (var dir in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var p = Path.Combine(dir, "groq_key.txt");
            if (File.Exists(p)) { var k = File.ReadAllText(p).Trim(); if (!string.IsNullOrEmpty(k)) return k; }
        }

        using var dlg = new OpenFileDialog
        {
            Title = "Locate groq_key.txt",
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() == DialogResult.OK)
        {
            var k = File.ReadAllText(dlg.FileName).Trim();
            if (!string.IsNullOrEmpty(k))
            {
                try { File.Copy(dlg.FileName, Path.Combine(AppContext.BaseDirectory, "groq_key.txt"), overwrite: true); } catch { }
                return k;
            }
        }

        MessageBox.Show("groq_key.txt not found.", "Voice Dictation", MessageBoxButtons.OK, MessageBoxIcon.Error);
        Environment.Exit(1); return "";
    }

    private void PlaySound(string path, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!_settings.SoundsEnabled) { Log.Write("SOUND-SKIP (disabled)", $"line {line}"); return; }
        Log.Write("SOUND", $"{System.IO.Path.GetFileName(path)}  (line {line})");
        SoundPlayback.Play(path, _settings.SoundVolume);
    }

    // Plays the done sound at most once per dictation cycle, whichever trigger fires
    // first — stopping manually with Win+\ used to chime, then chime again on paste.
    private void PlayDoneOnce([System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (_donePlayed) { Log.Write("DONE-SUPPRESSED", $"already played (line {line})"); return; }
        _donePlayed = true;
        Log.Write("DONE-SOUND", $"line {line}");
        PlaySound(_settings.SoundDonePath);
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private static void SendCtrlV()
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero); keybd_event(0x56, 0, 0, UIntPtr.Zero);
        keybd_event(0x56, 0, 2, UIntPtr.Zero); keybd_event(0x11, 0, 2, UIntPtr.Zero);
    }
}

sealed class IgnoreDisposeStream : Stream
{
    private readonly Stream _s;
    public IgnoreDisposeStream(Stream s) => _s = s;
    public override bool CanRead => _s.CanRead;
    public override bool CanSeek => _s.CanSeek;
    public override bool CanWrite => _s.CanWrite;
    public override long Length => _s.Length;
    public override long Position { get => _s.Position; set => _s.Position = value; }
    public override void Flush() => _s.Flush();
    public override int Read(byte[] b, int o, int c) => _s.Read(b, o, c);
    public override long Seek(long o, SeekOrigin r) => _s.Seek(o, r);
    public override void SetLength(long v) => _s.SetLength(v);
    public override void Write(byte[] b, int o, int c) => _s.Write(b, o, c);
    protected override void Dispose(bool d) { }
}

sealed class HotkeyWindow : NativeWindow
{
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, int m, int vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    private readonly Action<int> _cb;
    public HotkeyWindow(Action<int> cb) { _cb = cb; CreateHandle(new CreateParams()); }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312) _cb(m.WParam.ToInt32());
        base.WndProc(ref m);
    }
}
