using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace VoiceDictation.Ui;

/// <summary>How light/dark is decided. Stored in settings as the string name.</summary>
internal enum ThemePreference { Auto, Light, Dark }

// ============================================================================
// Applies the tokens and follows the Windows light/dark setting, live
// (docs\UI-STYLE.md §7). Applies WPF-UI's theme with our accent — never the
// Windows accent — then swaps the mode colours in Application.Resources so
// every DynamicResource updates.
//
// Deviation from the guide, agreed with the user: the guide always follows
// Windows, but this app already had a manual light/dark toggle. Preference adds
// Auto on top rather than replacing the choice, so Auto is the default and
// Light/Dark still pin it.
// ============================================================================
internal sealed class ThemeService : IDisposable
{
    private readonly Application _app;
    private readonly Dispatcher _dispatcher;
    private bool _applying, _started;

    public ThemeService(Application app)
    {
        _app = app;
        _dispatcher = app.Dispatcher;
    }

    public ApplicationTheme Current { get; private set; } = ApplicationTheme.Unknown;

    private ThemePreference _preference = ThemePreference.Auto;
    public ThemePreference Preference
    {
        get => _preference;
        set { _preference = value; Apply(Resolve(value)); }
    }

    /// <summary>
    /// Raised after every change with the effective mode, so the parts that are still
    /// WinForms — the tray menu, and the overlay's own colours — can follow. Without
    /// this the WPF windows would switch and the tray menu would stay as it was.
    /// </summary>
    public event Action<bool> EffectiveThemeChanged;

    private static ApplicationTheme Resolve(ThemePreference p) => p switch
    {
        ThemePreference.Light => ApplicationTheme.Light,
        ThemePreference.Dark => ApplicationTheme.Dark,
        _ => IsWindowsDark() ? ApplicationTheme.Dark : ApplicationTheme.Light,
    };

    /// <summary>Call once at startup, on the UI thread.</summary>
    public void Start(ThemePreference preference)
    {
        if (_started) return;
        _started = true;
        _preference = preference;
        Apply(Resolve(preference));
        // Works even with no window open, which matters for a tray app: the Settings
        // window usually is not showing when Windows switches mode.
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        ApplicationThemeManager.Changed += OnWpfUiThemeChanged;
    }

    public void Apply(ApplicationTheme theme)
    {
        if (theme is not (ApplicationTheme.Light or ApplicationTheme.Dark))
            theme = ApplicationTheme.Light;
        _applying = true;
        try
        {
            // false: keep our accent rather than adopting the Windows one.
            ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, false);
            ApplyAccentAndTokens(theme);
        }
        finally { _applying = false; }
        Current = theme;
        EffectiveThemeChanged?.Invoke(theme == ApplicationTheme.Dark);
    }

    /// <summary>Call for each window: its Mica backdrop and caption colours follow Windows.</summary>
    public static void Watch(Window window) =>
        SystemThemeWatcher.Watch(window, WindowBackdropType.Mica, false);

    /// <summary>Stops a window following Windows, so a pinned Light or Dark sticks.</summary>
    public static void UnWatch(Window window)
    {
        try { SystemThemeWatcher.UnWatch(window); }
        catch (Exception ex) { Log.Write("THEME-UNWATCH-FAILED", ex.Message); }
    }

    public static bool IsWindowsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException
                                   or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General
            or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)) return;
        // Only Auto tracks Windows; an explicit Light or Dark stays put.
        if (_preference != ThemePreference.Auto) return;
        _dispatcher.BeginInvoke(() =>
        {
            var wanted = Resolve(ThemePreference.Auto);
            if (wanted != Current) Apply(wanted);
        });
    }

    // A watched window made WPF-UI switch theme by itself: put our accent and tokens
    // back on top.
    private void OnWpfUiThemeChanged(ApplicationTheme theme, Color systemAccent)
    {
        if (_applying || theme is not (ApplicationTheme.Light or ApplicationTheme.Dark)) return;
        _dispatcher.BeginInvoke(() => { ApplyAccentAndTokens(theme); Current = theme; });
    }

    private void ApplyAccentAndTokens(ApplicationTheme theme)
    {
        ApplicationAccentColorManager.Apply(Palette.ToColor(Palette.AccentPrimary), theme);
        var m = Palette.For(theme == ApplicationTheme.Dark);
        var res = _app.Resources;
        SetToken(res, "SurfaceBase", m.SurfaceBase);
        SetToken(res, "SurfaceCard", m.SurfaceCard);
        SetToken(res, "BorderSoft", m.BorderSoft);
        SetToken(res, "TextPrimary", m.TextPrimary);
        SetToken(res, "TextSecondary", m.TextSecondary);
        SetToken(res, "AccentText", m.AccentText);
        // WPF-UI's own controls read these keys, so they use the same palette.
        res["TextFillColorPrimaryBrush"] = Frozen(m.TextPrimary);
        res["TextFillColorSecondaryBrush"] = Frozen(m.TextSecondary);
        res["CardBackgroundFillColorDefaultBrush"] = Frozen(m.SurfaceCard);
        res["CardStrokeColorDefaultBrush"] = Frozen(m.BorderSoft);
    }

    private static void SetToken(ResourceDictionary res, string name, string hex)
    {
        res[name] = Palette.ToColor(hex);
        res[name + "Brush"] = Frozen(hex);
    }

    private static SolidColorBrush Frozen(string hex)
    {
        var b = new SolidColorBrush(Palette.ToColor(hex));
        b.Freeze();
        return b;
    }

    public void Dispose()
    {
        if (!_started) return;
        _started = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        ApplicationThemeManager.Changed -= OnWpfUiThemeChanged;
    }
}
