using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace VoiceDictation.Ui.Pages;

public partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        VersionCaption.Text = $"Version {AppVersion.Current}. Press Win and backslash, or click the "
            + "microphone beside the clock, to start dictating.";
    }

    private void OpenGuide(object sender, RoutedEventArgs e) => SettingsContext.RequestGuide();

    private void OpenLog(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(Log.Path))
            {
                // Nothing has been dictated yet, so there is no file to open. Saying so
                // beats launching an error dialog from the shell.
                VersionCaption.Text = "There is no log yet — it appears after your first dictation.";
                return;
            }
            Process.Start(new ProcessStartInfo(Log.Path) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write("OPEN-LOG-FAILED", ex.Message); }
    }
}
