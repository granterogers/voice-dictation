using System;
using System.Windows.Threading;

namespace VoiceDictation.Ui;

// ============================================================================
// The settings the WPF pages read and write.
//
// Pages reached through NavigationView's TargetPageType are constructed by the
// navigation system, which can only call a parameterless constructor — so the
// AppSettings instance cannot be passed in and lives here instead.
//
// Settings now apply the moment they change (docs\UI-STYLE.md §1.4): there is
// no Save button. Two consequences this type exists to manage:
//
//   * Every change must reach the running app immediately — the overlay's
//     colours, the tray menu, the theme — hence Changed.
//   * A slider raises a change per pixel dragged. Writing the file on each one
//     would be hundreds of writes per drag, so saving is coalesced (SaveDelay).
// ============================================================================
internal static class SettingsContext
{
    private static DispatcherTimer _saveTimer;

    /// <summary>The live settings. Pages mutate this, then call <see cref="Touch"/>.</summary>
    public static AppSettings Settings { get; set; }

    /// <summary>
    /// Raised on the UI thread after any change, before the file is written. The tray
    /// app listens so the overlay, menu and theme follow a change at once.
    /// </summary>
    public static event Action<AppSettings> Changed;

    /// <summary>Asks the overlay preview to show the current overlay settings.</summary>
    public static event Action PreviewRequested;

    /// <summary>Opens the Getting started guide.</summary>
    public static event Action GuideRequested;

    public static void RequestGuide() => GuideRequested?.Invoke();
    public static void RequestPreview() => PreviewRequested?.Invoke();

    /// <summary>
    /// Call after changing any property of <see cref="Settings"/>. Applies the change
    /// to the running app at once and schedules the file write.
    /// </summary>
    public static void Touch()
    {
        if (Settings is null) return;
        try { Changed?.Invoke(Settings); }
        catch (Exception ex) { Log.Write("SETTINGS-APPLY-FAILED", ex.Message); }

        _saveTimer ??= Build();
        // Restarting on every change is what coalesces a drag into one write: the
        // timer only elapses once the user has stopped moving the control.
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private static DispatcherTimer Build()
    {
        var t = new DispatcherTimer { Interval = SaveDelay };
        t.Tick += (_, __) =>
        {
            t.Stop();
            try { Settings?.Save(); }
            catch (Exception ex) { Log.Write("SETTINGS-SAVE-FAILED", ex.Message); }
        };
        return t;
    }

    /// <summary>
    /// How long to wait after the last change before writing settings to disk.
    /// </summary>
    private static TimeSpan SaveDelay => ChooseSaveDelay();

    internal static TimeSpan ChooseSaveDelay() => TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// Writes immediately, whatever the timer is doing. Called when the Settings
    /// window closes, so a change made a moment earlier is never lost.
    /// </summary>
    public static void Flush()
    {
        _saveTimer?.Stop();
        try { Settings?.Save(); }
        catch (Exception ex) { Log.Write("SETTINGS-SAVE-FAILED", ex.Message); }
    }
}
