using System.Linq;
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

        foreach (var (_, label) in IdleChoices) IdleBox.Items.Add(label);
        int saved = SettingsContext.Settings.LlmIdleMinutes;
        int at = IdleChoices.ToList().FindIndex(c => c.Minutes == saved);
        // An unrecognised saved value (hand-edited, or from a later version) must not
        // leave the box blank and then silently rewrite the setting on first change.
        IdleBox.SelectedIndex = at >= 0 ? at : 2;

        _loading = false;
    }

    /// <summary>Minutes, and how each reads. 0 never releases the model.</summary>
    private static readonly (int Minutes, string Label)[] IdleChoices =
    {
        (0,  "Never \u2014 keep it loaded"),
        (5,  "After 5 minutes"),
        (15, "After 15 minutes"),
        (30, "After 30 minutes"),
        (60, "After an hour"),
    };

    private void IdleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || IdleBox is null) return;
        int i = IdleBox.SelectedIndex;
        if (i < 0 || i >= IdleChoices.Length) return;

        SettingsContext.Settings.LlmIdleMinutes = IdleChoices[i].Minutes;
        SettingsContext.Touch();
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
