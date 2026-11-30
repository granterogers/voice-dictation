using System.Windows;
using System.Windows.Controls;

namespace VoiceDictation.Ui.Pages;

public partial class CleanupPage : Page
{
    private bool _loading = true;

    public CleanupPage()
    {
        InitializeComponent();
        PromptBox.Text = SettingsContext.Settings.PolishPrompt;
        _loading = false;
    }

    private void PromptChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        SettingsContext.Settings.PolishPrompt = PromptBox.Text;
        SettingsContext.Touch();
        ResetNote.Text = "";
    }

    private void ResetClicked(object sender, RoutedEventArgs e)
    {
        // A fresh AppSettings carries the shipped prompt, so there is only ever one
        // copy of it to keep in step.
        PromptBox.Text = new AppSettings().PolishPrompt;
        ResetNote.Text = "Original instructions restored.";
    }
}
