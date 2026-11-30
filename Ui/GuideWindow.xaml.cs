using System;
using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace VoiceDictation.Ui;

public partial class GuideWindow : FluentWindow
{
    private sealed record Card(SymbolRegular Icon, string Title, string Body);

    public GuideWindow()
    {
        InitializeComponent();

        int stopSec = Math.Max(0, SettingsContext.Settings?.SilenceTimeoutSec ?? 0);
        foreach (var c in Entries(stopSec)) Cards.Children.Add(Build(c));

        // Escape closes it, as it did before.
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    private static Card[] Entries(int stopSec) =>
    [
        new(SymbolRegular.Keyboard24, "Press Win and backslash",
            "Press it once to begin and again to stop. Your words are cleaned up and pasted where the cursor is."),

        new(SymbolRegular.Mic24, "Or click the microphone",
            "The icon beside the clock starts dictation, and stops it when you click again. It turns red while it is listening."),

        new(SymbolRegular.Window24, "Click the window when you have finished",
            "Clicking anywhere on the window that shows your words means you are done. It stops, tidies the text and pastes it."),

        new(SymbolRegular.Dismiss24, "Click the cross to throw it away",
            "Nothing is pasted and the recording is discarded. Escape does the same. Use it when you would rather start again."),

        new(SymbolRegular.Timer24, "It also stops on its own",
            stopSec > 0
                ? $"After {stopSec} seconds with no new words it finishes by itself. It listens for words rather than silence, so background noise will not hold it open."
                : "Stopping on its own is turned off, so dictation runs until you click or press the hotkey. You can change this under General."),

        new(SymbolRegular.TextGrammarWand24, "Tidied as you speak",
            "Punctuation, capitals and paragraph breaks appear while you talk, and the window grows as you say more."),

        new(SymbolRegular.Sparkle24, "Cleaned before it is pasted",
            "Your speech is turned into text, then tidied into paragraphs. You can change the instructions under Cleanup."),

        new(SymbolRegular.DocumentText24, "If something looks wrong",
            "Every dictation is recorded in voice-dictation.log beside the app. It keeps the text at each stage, and never your key."),
    ];

    private static UIElement Build(Card c)
    {
        var icon = new SymbolIcon { Symbol = c.Icon };
        icon.SetResourceReference(StyleProperty, "CardIcon");

        var title = new System.Windows.Controls.TextBlock { Text = c.Title };
        title.SetResourceReference(StyleProperty, "RowTitle");

        var body = new System.Windows.Controls.TextBlock { Text = c.Body };
        body.SetResourceReference(StyleProperty, "RowCaption");

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(body);

        // A Grid, not a horizontal StackPanel: a StackPanel measures its children with
        // infinite width, so TextWrapping never takes effect and the caption is simply
        // cut off at the card's edge. The star column gives the text a real width.
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(text, 1);
        row.Children.Add(icon);
        row.Children.Add(text);

        var card = new Border { Child = row, Margin = new Thickness(0, 0, 8, 8) };
        card.SetResourceReference(FrameworkElement.StyleProperty, "CardBorder");
        return card;
    }
}
