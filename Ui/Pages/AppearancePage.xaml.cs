using System.Windows;
using System.Windows.Controls;

namespace VoiceDictation.Ui.Pages;

public partial class AppearancePage : Page
{
    private bool _loading = true;

    public AppearancePage()
    {
        InitializeComponent();

        switch (WpfHost.Theme?.Preference ?? ThemePreference.Auto)
        {
            case ThemePreference.Light: ThemeLight.IsChecked = true; break;
            case ThemePreference.Dark: ThemeDark.IsChecked = true; break;
            default: ThemeAuto.IsChecked = true; break;
        }

        _loading = false;
    }

    private void ThemeChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        var pref = ThemeLight.IsChecked == true ? ThemePreference.Light
                 : ThemeDark.IsChecked == true ? ThemePreference.Dark
                 : ThemePreference.Auto;

        // Setting Preference applies the theme, which raises EffectiveThemeChanged;
        // the tray app listens to that and updates DarkTheme, the menu and the
        // overlay's colours. This page only records the choice.
        SettingsContext.Settings.ThemeMode = pref.ToString();
        WpfHost.SetPreference(pref);
        SettingsContext.Touch();
    }
}
