using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace VoiceDictation.Ui.Pages;

public partial class SoundsPage : Page
{
    private const string Custom = "Custom";

    // File name per entry, parallel to the combo boxes' displayed names.
    private readonly List<string> _files = new();

    private bool _loading = true;
    private bool _applyingScheme;
    private DispatcherTimer _pairTimer;

    public SoundsPage()
    {
        InitializeComponent();
        var s = SettingsContext.Settings;

        BuildCatalogue(s);

        SoundsOn.IsChecked = s.SoundsEnabled;

        SchemeBox.Items.Add(Custom);
        foreach (var sc in AppSettings.SoundSchemes) SchemeBox.Items.Add(sc.Name);
        SchemeBox.SelectedItem = SchemeBox.Items.Contains(s.SoundScheme) ? s.SoundScheme : Custom;

        VolumeSlider.Value = Math.Clamp(s.SoundVolume, 0, 100);
        VolumeValue.Text = $"{VolumeSlider.Value:0}%";

        Select(StartBox, s.SoundStart);
        Select(DoneBox, s.SoundDone);
        Select(ErrorBox, s.SoundError);

        _loading = false;
        RefreshEnabled();
    }

    // Every sound that can be chosen: the ones shipped beside the exe first, then
    // Windows' own. A stored sound that is on neither list is added anyway, marked
    // missing — otherwise opening this page would quietly replace the user's choice
    // with whatever sorts first.
    private void BuildCatalogue(AppSettings s)
    {
        var names = new List<string>();

        try
        {
            if (Directory.Exists(AppSettings.LocalSoundsDir))
                names.AddRange(Directory.GetFiles(AppSettings.LocalSoundsDir)
                    .Where(f => f.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                    .Select(Path.GetFileName));
        }
        catch (Exception ex) { Log.Write("SOUND-LIST-FAILED", ex.Message); }

        try
        {
            if (Directory.Exists(AppSettings.MediaDir))
                names.AddRange(Directory.GetFiles(AppSettings.MediaDir, "*.wav")
                    .Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) { Log.Write("SOUND-LIST-FAILED", ex.Message); }

        foreach (var stored in new[] { s.SoundStart, s.SoundDone, s.SoundError })
            if (!string.IsNullOrEmpty(stored)
                && !names.Any(n => string.Equals(n, Path.GetFileName(stored), StringComparison.OrdinalIgnoreCase)))
                names.Add(Path.GetFileName(stored));

        foreach (var n in names)
        {
            _files.Add(n);
            var label = Path.GetFileNameWithoutExtension(n);
            if (!File.Exists(Resolve(n))) label += "  (missing)";
            StartBox.Items.Add(label);
            DoneBox.Items.Add(label);
            ErrorBox.Items.Add(label);
        }
    }

    private static string Resolve(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var local = Path.Combine(AppSettings.LocalSoundsDir, name);
        return File.Exists(local) ? local : Path.Combine(AppSettings.MediaDir, name);
    }

    private void Select(ComboBox box, string file)
    {
        int i = _files.FindIndex(n =>
            string.Equals(n, Path.GetFileName(file), StringComparison.OrdinalIgnoreCase));
        box.SelectedIndex = i >= 0 ? i : (box.Items.Count > 0 ? 0 : -1);
    }

    private string FileFor(ComboBox box) =>
        box.SelectedIndex >= 0 && box.SelectedIndex < _files.Count ? _files[box.SelectedIndex] : "";

    private void RefreshEnabled()
    {
        bool on = SoundsOn.IsChecked == true;
        // Not available now: stays visible, greyed out (§4).
        SchemeCard.IsEnabled = on;
        VolumeCard.IsEnabled = on;
        CustomCard.IsEnabled = on;
    }

    private void SoundsToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SettingsContext.Settings.SoundsEnabled = SoundsOn.IsChecked == true;
        SettingsContext.Touch();
        RefreshEnabled();
    }

    private void SchemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var name = SchemeBox.SelectedItem as string;
        SettingsContext.Settings.SoundScheme = name ?? Custom;

        if (!string.IsNullOrEmpty(name) && name != Custom)
        {
            var sc = AppSettings.SoundSchemes.FirstOrDefault(x => x.Name == name);
            if (sc.Name is not null)
            {
                _applyingScheme = true;
                try { Select(StartBox, sc.Start); Select(DoneBox, sc.Done); Select(ErrorBox, sc.Error); }
                finally { _applyingScheme = false; }
                StoreSounds();
                PlayPair();
            }
        }
        SettingsContext.Touch();
    }

    private void CustomSoundChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _applyingScheme) return;
        // Picking a sound by hand means the set no longer matches a named one.
        SchemeBox.SelectedItem = Custom;
        SettingsContext.Settings.SoundScheme = Custom;
        StoreSounds();
        SettingsContext.Touch();
    }

    private void StoreSounds()
    {
        var s = SettingsContext.Settings;
        s.SoundStart = FileFor(StartBox);
        s.SoundDone = FileFor(DoneBox);
        s.SoundError = FileFor(ErrorBox);
    }

    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // See OverlayPage: a slider can raise ValueChanged before the x:Name fields exist.
        if (VolumeValue is null) return;
        VolumeValue.Text = $"{e.NewValue:0}%";
        if (_loading) return;
        SettingsContext.Settings.SoundVolume = (int)Math.Round(e.NewValue);
        SettingsContext.Touch();
        SoundPlayback.Play(Resolve(FileFor(DoneBox)), (int)Math.Round(e.NewValue));
    }

    private void PreviewClicked(object sender, RoutedEventArgs e) => PlayPair();

    // Start then finish, so the pair can be judged together the way they are heard.
    private void PlayPair()
    {
        int vol = (int)Math.Round(VolumeSlider.Value);
        SoundPlayback.Play(Resolve(FileFor(StartBox)), vol);

        _pairTimer?.Stop();
        _pairTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _pairTimer.Tick += (_, __) =>
        {
            _pairTimer.Stop();
            SoundPlayback.Play(Resolve(FileFor(DoneBox)), vol);
        };
        _pairTimer.Start();
    }
}
