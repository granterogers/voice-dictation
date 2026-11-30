using Wpf.Ui.Controls;

namespace VoiceDictation.Ui;

public partial class SettingsWindow : FluentWindow
{
    public SettingsWindow()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            if (RootNavigation.SelectedItem is null)
                RootNavigation.Navigate(typeof(Pages.GeneralPage));
        };

        // Settings apply as they are made, but the write to disk is coalesced; closing
        // the window is the one moment a pending write must not be lost.
        Closed += (_, _) => SettingsContext.Flush();
    }
}
