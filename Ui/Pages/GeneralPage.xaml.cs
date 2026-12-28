using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using NAudio.Wave;

namespace VoiceDictation.Ui.Pages;

public partial class GeneralPage : Page
{
    // Set while the page is populating its controls from settings. Without it every
    // initial assignment would raise its own change event, write the file and — for
    // the mode radios — re-run the offline probe before the page is even on screen.
    private bool _loading = true;
    private bool _installing;

    public GeneralPage()
    {
        InitializeComponent();

        var s = SettingsContext.Settings;

        ModeCloud.IsChecked = !s.OfflineMode;
        ModeOffline.IsChecked = s.OfflineMode;

        SilenceSlider.Value = Math.Clamp(s.SilenceTimeoutSec, 0, 30);
        SilenceValue.Text = Describe(SilenceSlider.Value);

        DeviceBox.Items.Add("System default");
        for (int i = 0; i < WaveInEvent.DeviceCount; i++)
            DeviceBox.Items.Add(WaveInEvent.GetCapabilities(i).ProductName);
        DeviceBox.SelectedIndex = Math.Clamp(s.InputDeviceIndex + 1, 0, DeviceBox.Items.Count - 1);

        StopWordOn.IsChecked = s.StopKeywordEnabled;
        StopWordBox.Text = string.IsNullOrWhiteSpace(s.StopKeyword)
            ? global::StopKeyword.DefaultKeyword
            : s.StopKeyword;

        WakeOn.IsChecked = s.WakeWordEnabled;
        WakeBox.Text = string.IsNullOrWhiteSpace(s.WakeWord)
            ? global::WakeWord.DefaultStartPhrase
            : s.WakeWord;

        _loading = false;
        RefreshModeStatus();
        RefreshStopWord();
        RefreshWake();
    }

    private static string Describe(double seconds) =>
        seconds <= 0 ? "Never" : $"{seconds:0} s";

    private void ModeChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SettingsContext.Settings.OfflineMode = ModeOffline.IsChecked == true;
        SettingsContext.Touch();
        RefreshModeStatus();
    }

    private void SilenceChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // See OverlayPage: a slider can raise ValueChanged before the x:Name fields exist.
        if (SilenceValue is null) return;
        SilenceValue.Text = Describe(e.NewValue);
        if (_loading) return;
        SettingsContext.Settings.SilenceTimeoutSec = (int)Math.Round(e.NewValue);
        SettingsContext.Touch();
    }

    private void StopWordToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SettingsContext.Settings.StopKeywordEnabled = StopWordOn.IsChecked == true;
        SettingsContext.Touch();
        RefreshStopWord();
    }

    private void StopWordChanged(object sender, TextChangedEventArgs e)
    {
        // A slider can raise its event before x:Name fields exist (UI-STYLE, and the
        // trap in AGENTS.md s10); a TextBox raises TextChanged during parsing for the
        // same reason, so the same null check applies.
        if (StopWordBox is null || _loading) return;

        var word = StopWordBox.Text?.Trim();

        // An empty box would silently disable the feature while the toggle still reads
        // on, which looks like a bug. Keep the saved word until a real one is typed.
        if (string.IsNullOrWhiteSpace(word)) return;

        SettingsContext.Settings.StopKeyword = word;
        SettingsContext.Touch();
    }

    private void WakeToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SettingsContext.Settings.WakeWordEnabled = WakeOn.IsChecked == true;
        SettingsContext.Touch();
        RefreshWake();
    }

    private void WakeChanged(object sender, TextChangedEventArgs e)
    {
        if (WakeBox is null || _loading) return;

        var phrase = WakeBox.Text?.Trim();
        // Same reasoning as StopWordChanged: an empty box must not quietly turn a
        // feature off while its toggle still reads on.
        if (string.IsNullOrWhiteSpace(phrase)) return;

        SettingsContext.Settings.WakeWord = phrase;
        SettingsContext.Touch();
    }

    private void RefreshWake() => WakeCard.IsEnabled = WakeOn.IsChecked == true;

    private void RefreshStopWord()
    {
        // Greyed rather than hidden: a control that vanishes makes the card below jump
        // up the page, and the user loses their place.
        StopWordCard.IsEnabled = StopWordOn.IsChecked == true;
    }

    private void DeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        // Index 0 is "System default", stored as -1.
        SettingsContext.Settings.InputDeviceIndex = DeviceBox.SelectedIndex - 1;
        SettingsContext.Touch();
    }

    // Says what offline will actually do right now, rather than promising in general.
    private void RefreshModeStatus()
    {
        if (SettingsContext.Settings.OfflineMode == false)
        {
            ModeStatus.Text = "Your recordings are sent to Groq and are not stored there.";
            InstallButton.Visibility = Visibility.Collapsed;
            return;
        }

        bool speech = LocalWhisper.CanTranscribe;
        var running = LocalLlm.Discover(force: true);
        bool canHost = running is not null || LocalLlmHost.CanRunWithoutDownloading;

        string speechPart = speech
            ? $"Speech runs on {LocalWhisper.BestAvailableFinal()}"
            : "Speech models are not installed yet";

        string cleanupPart =
            running is not null ? $"cleanup uses {running.ModelName}"
            : LocalLlmHost.CanRunWithoutDownloading ? "cleanup starts its own model when needed"
            : "there is no local model, so only spacing and structure are tidied";

        ModeStatus.Text = $"{speechPart}, and {cleanupPart}.";

        bool needSomething = !speech || !canHost;
        InstallButton.Visibility = needSomething ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.IsEnabled = !_installing;
        InstallButton.Content =
            !speech && !canHost ? "Set up offline, about 165 MB"
            : !speech ? "Install the speech model, about 141 MB"
            : "Install the local model, about 24 MB";
    }

    // The speech model is about 140 MB. Progress is still reported continuously
    // rather than freezing the button, because this runs on whatever connection the
    // user has — and the work happens off the UI thread.
    private async void InstallClicked(object sender, RoutedEventArgs e)
    {
        if (_installing) return;
        _installing = true;
        InstallButton.IsEnabled = false;

        bool allOk = true;
        // Distinct: the preview and final passes use the same model, so this is one
        // download, not two.
        foreach (var model in new[] { LocalWhisper.PreviewModel, LocalWhisper.FinalModel }.Distinct())
        {
            if (LocalWhisper.IsInstalled(model)) continue;

            void Report(long done, long _) => Say($"Downloading the {model} speech model… {done / 1024 / 1024} MB");

            bool ok = await Task.Run(() => LocalWhisper.EnsureInstalled(model, Report));
            if (!ok) { allOk = false; break; }
        }

        // A llama.cpp build is only fetched when the machine has none. If one is
        // already present — usually another app's — it is reused rather than
        // downloading the same bytes again.
        if (allOk && !LocalLlmHost.CanRunWithoutDownloading && LocalLlm.Discover(force: true) is null)
            await Task.Run(() => LocalLlmHost.EnsureServerInstalled(Say));

        _installing = false;
        if (!allOk)
            ModeStatus.Text = "The download did not finish. See voice-dictation.log for what went wrong.";
        else
            RefreshModeStatus();
    }

    /// <summary>Updates the status line from whichever thread the download reports on.</summary>
    private void Say(string text)
    {
        try { Dispatcher.BeginInvoke(new Action(() => ModeStatus.Text = text)); }
        catch (Exception ex) { Log.Write("UI-SAY-FAILED", ex.Message); }
    }
}
