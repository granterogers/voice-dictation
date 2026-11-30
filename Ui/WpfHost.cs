using System;
using System.Windows;
using Wpf.Ui.Appearance;

namespace VoiceDictation.Ui;

// ============================================================================
// WPF inside a WinForms app.
//
// The tray, the hotkey window, the audio capture and the dictation overlay are
// WinForms and stay that way; only the Settings and Guide windows are WPF. That
// means WinForms owns the message loop and there is no App.xaml, so the two
// things App.xaml would normally do have to be done here by hand:
//
//   1. Create an Application. Nothing is Run() on it — a second message loop
//      would fight the WinForms one. Constructing it is enough to establish
//      Application.Current.Resources, which is what every DynamicResource in
//      the pages resolves against.
//
//   2. Merge WPF-UI's ThemesDictionary and ControlsDictionary BEFORE our own
//      Tokens/Components. These are not optional and their absence does not
//      throw: WPF-UI's controls fall back to null templates, so the window
//      still opens at the right size with the right rounded corners and is
//      COMPLETELY BLANK. Verified against a self-contained single-file publish
//      before any of this was written, because that is the configuration that
//      ships and an ordinary build would not have caught it.
// ============================================================================
internal static class WpfHost
{
    private static Application _app;
    private static ThemeService _theme;
    private static readonly object Lock = new();

    public static ThemeService Theme => _theme;

    /// <summary>
    /// Changes how light/dark is decided. Pinning Light or Dark must first stop every
    /// open window following Windows, or the next system change would overrule the
    /// choice — SystemThemeWatcher only unwatches one window at a time, which is why
    /// this lives here, where the open windows are known.
    /// </summary>
    public static void SetPreference(ThemePreference preference)
    {
        if (_theme is null) return;

        if (preference == ThemePreference.Auto)
            foreach (var w in Open.Values) ThemeService.Watch(w);
        else
            foreach (var w in Open.Values) ThemeService.UnWatch(w);

        _theme.Preference = preference;
    }

    /// <summary>
    /// Prepares WPF. Safe to call more than once; only the first call does anything.
    /// Must run on the UI thread, which for this app is the WinForms thread.
    /// </summary>
    public static void Ensure(ThemePreference preference)
    {
        lock (Lock)
        {
            if (_app is not null) return;

            // An Application may already exist if something else created one.
            _app = Application.Current ?? new Application
            {
                // Closing the Settings window must not take the tray app down with it.
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
            };

            var dicts = _app.Resources.MergedDictionaries;
            dicts.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = ApplicationTheme.Light });
            dicts.Add(new Wpf.Ui.Markup.ControlsDictionary());
            dicts.Add(Load("Tokens.xaml"));
            dicts.Add(Load("Components.xaml"));

            _theme = new ThemeService(_app);
            _theme.Start(preference);
            Log.Write("WPF-HOST", $"ready, theme preference {preference}, "
                + $"effective {(_theme.Current == ApplicationTheme.Dark ? "dark" : "light")}");
        }
    }

    // Pack URIs survive single-file publish because XAML resources are compiled into
    // the assembly (as BAML) rather than written beside the exe.
    private static ResourceDictionary Load(string name) => new()
    {
        Source = new Uri($"pack://application:,,,/VoiceDictation;component/Ui/{name}", UriKind.Absolute),
    };

    // One live window per type. Keyed by type rather than held in a field per window
    // so adding a third window needs no new plumbing.
    private static readonly System.Collections.Generic.Dictionary<Type, Window> Open = new();

    /// <summary>
    /// Shows a window, keeping a single instance of it. Asking again brings the
    /// existing one forward instead of opening a second copy — the tray menu and the
    /// tray icon can both ask for Settings.
    /// </summary>
    public static T Show<T>(Func<T> create) where T : Window
    {
        if (Open.TryGetValue(typeof(T), out var existing) && existing is T live)
        {
            if (live.WindowState == WindowState.Minimized)
                live.WindowState = WindowState.Normal;
            live.Activate();
            return live;
        }

        var w = create();

        // Watch makes the window follow the WINDOWS setting, which is right for Auto
        // and wrong for everything else: watching a window while the user has pinned
        // Light would quietly drag the whole app back to dark the moment it opened.
        // Verified by a light-mode screenshot that came back identical to the dark one.
        if (_theme is null || _theme.Preference == ThemePreference.Auto)
            ThemeService.Watch(w);

        Open[typeof(T)] = w;
        w.Closed += (_, __) =>
        {
            if (Open.TryGetValue(typeof(T), out var cur) && ReferenceEquals(cur, w))
                Open.Remove(typeof(T));
        };
        w.Show();
        w.Activate();
        return w;
    }
}
