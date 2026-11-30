using System;
using System.Globalization;
using System.Windows.Media;

namespace VoiceDictation.Ui;

// ============================================================================
// The one palette — docs\UI-STYLE.md §2.
//
// Tokens.xaml mirrors these values; keep the two equal. Nothing outside this
// file and Tokens.xaml may name a hex colour.
//
// Note the namespace: the guide puts this kit in a `Theme` namespace, which
// cannot be used here because `VoiceDictation.Theme` is already a static class
// (the WinForms palette that the tray menu and the overlay still read). A
// namespace of that name would make every mention of `Theme` ambiguous.
// ============================================================================
internal static class Palette
{
    public const string AccentPrimary = "#1F6FEB";
    public const string AccentLight = "#5B9BFF";
    public const string AccentDark = "#134FB0";

    /// <summary>The colours that change between light and dark mode.</summary>
    public sealed record Mode(
        string SurfaceBase, string SurfaceCard, string BorderSoft,
        string TextPrimary, string TextSecondary, string AccentText);

    public static Mode Light { get; } =
        new("#F7F9FC", "#FFFFFF", "#E3E8F0", "#0B1220", "#4A5568", "#1F6FEB");
    public static Mode Dark { get; } =
        new("#0F1622", "#172131", "#26324A", "#E8EEF8", "#A9B6CC", "#5B9BFF");

    public static Mode For(bool dark) => dark ? Dark : Light;

    public static Color ToColor(string hex)
    {
        string h = hex.TrimStart('#');
        return Color.FromRgb(
            byte.Parse(h.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(h.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(h.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The same colour as a WinForms colour, so the tray menu — which stays WinForms
    /// and cannot read a WPF brush — is painted from this palette rather than a
    /// second, drifting set of values.
    /// </summary>
    public static System.Drawing.Color ToWinForms(string hex)
    {
        var c = ToColor(hex);
        return System.Drawing.Color.FromArgb(c.R, c.G, c.B);
    }
}
