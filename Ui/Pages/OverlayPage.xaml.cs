using System;
using System.Windows;
using System.Windows.Controls;

namespace VoiceDictation.Ui.Pages;

public partial class OverlayPage : Page
{
    private bool _loading = true;

    public OverlayPage()
    {
        InitializeComponent();
        var s = SettingsContext.Settings;

        TitleSize.Value = Math.Clamp(s.OverlayTitleFontSize, 7, 24);
        TextSize.Value = Math.Clamp(s.OverlayFontSize, 7, 24);
        OpacitySlider.Value = Math.Clamp(s.OverlayOpacity, 20, 100);

        TitleSizeValue.Text = $"{TitleSize.Value:0.0} pt";
        TextSizeValue.Text = $"{TextSize.Value:0.0} pt";
        OpacityValue.Text = $"{OpacitySlider.Value:0}%";

        _loading = false;

        // The preview window belongs to the tray app, which closes it when it is no
        // longer being looked at.
        Unloaded += (_, __) => SettingsContext.RequestPreview();
    }

    // Each handler begins by checking its own TextBlock for null. XAML applies
    // attributes in document order, so Minimum="7" coerces Value from 0 up to 7 and
    // raises ValueChanged while InitializeComponent is still running — before the
    // x:Name fields exist. Only sliders whose minimum is above zero hit this, which is
    // why the pages with Minimum="0" never crashed.
    private void TitleSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TitleSizeValue is null) return;
        TitleSizeValue.Text = $"{e.NewValue:0.0} pt";
        if (_loading) return;
        SettingsContext.Settings.OverlayTitleFontSize = (float)e.NewValue;
        SettingsContext.Touch();
    }

    private void TextSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TextSizeValue is null) return;
        TextSizeValue.Text = $"{e.NewValue:0.0} pt";
        if (_loading) return;
        SettingsContext.Settings.OverlayFontSize = (float)e.NewValue;
        SettingsContext.Touch();
    }

    private void OpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValue is null) return;
        OpacityValue.Text = $"{e.NewValue:0}%";
        if (_loading) return;
        SettingsContext.Settings.OverlayOpacity = (int)Math.Round(e.NewValue);
        SettingsContext.Touch();
    }

    // WPF has no colour picker of its own, and the overlay's colours are stored as
    // plain RGB numbers, so WinForms' dialog is used rather than building one.
    private static bool Pick(int r, int g, int b, out System.Drawing.Color chosen)
    {
        using var dlg = new System.Windows.Forms.ColorDialog
        {
            Color = System.Drawing.Color.FromArgb(r, g, b),
            FullOpen = true,
            AnyColor = true,
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            chosen = dlg.Color;
            return true;
        }
        chosen = default;
        return false;
    }

    private void PickBackground(object sender, RoutedEventArgs e)
    {
        var s = SettingsContext.Settings;
        if (!Pick(s.OverlayBgR, s.OverlayBgG, s.OverlayBgB, out var c)) return;
        s.OverlayBgR = c.R; s.OverlayBgG = c.G; s.OverlayBgB = c.B;
        SettingsContext.Touch();
    }

    private void PickText(object sender, RoutedEventArgs e)
    {
        var s = SettingsContext.Settings;
        if (!Pick(s.TextColorR, s.TextColorG, s.TextColorB, out var c)) return;
        s.TextColorR = c.R; s.TextColorG = c.G; s.TextColorB = c.B;
        SettingsContext.Touch();
    }

    private void PickStatus(object sender, RoutedEventArgs e)
    {
        var s = SettingsContext.Settings;
        if (!Pick(s.StatusColorR, s.StatusColorG, s.StatusColorB, out var c)) return;
        s.StatusColorR = c.R; s.StatusColorG = c.G; s.StatusColorB = c.B;
        SettingsContext.Touch();
    }

    private void TogglePreview(object sender, RoutedEventArgs e) => SettingsContext.RequestPreview();
}
