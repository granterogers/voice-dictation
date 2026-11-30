# Fluent settings UI kit for WPF

Drop this file into any WPF project to give it a calm, Windows 11 Settings-style interface: a Mica window, a left navigation rail, one rounded card per setting with a plain-English caption, one blue accent, and light and dark mode that follow Windows live.

**How to use it:** copy the files in [section 7](#7-the-kit-files-to-copy) into your project, replace `YourApp` with your namespace, and build every page from the setting card in [section 4](#4-the-setting-card). To use your own brand colour, change only the three `Accent*` values (and `AccentText`) in `Tokens.xaml` and `Palette.cs`.

**For an AI assistant reading this:** use these files and values exactly; reference colours only through the `...Brush` tokens with `DynamicResource`, never a hex value in a page; follow the writing rules in section 5 for every label.

## 1. Principles

1. **Quiet by default, blue for meaning.** Neutral surfaces and text; the accent only for what is on, selected or actionable.
2. **One setting = one card.** Icon, title and a one-line caption on the left; the control on the right.
3. **Words do half the work.** Every title says what happens; every caption is one plain sentence.
4. **Changes apply at once.** No Save or Apply buttons on settings pages.
5. **Light and dark follow Windows, live.** The accent stays your own, never the Windows accent.

## 2. Tokens

| Token (`...Brush` for the brush) | Light | Dark | Use |
|---|---|---|---|
| `AccentPrimary` | `#1F6FEB` | `#1F6FEB` | On toggles, primary buttons, selection |
| `AccentLight` / `AccentDark` | `#5B9BFF` / `#134FB0` | same | Hover / pressed accent |
| `AccentText` | `#1F6FEB` | `#5B9BFF` | Accent-coloured text (links) |
| `SurfaceBase` | `#F7F9FC` | `#0F1622` | Window background |
| `SurfaceCard` | `#FFFFFF` | `#172131` | Cards |
| `BorderSoft` | `#E3E8F0` | `#26324A` | 1 px card outlines, dividers |
| `TextPrimary` | `#0B1220` | `#E8EEF8` | Titles, values, body |
| `TextSecondary` | `#4A5568` | `#A9B6CC` | Captions, subtitles |

Contrast (WCAG): text reaches 7:1 or more on both surfaces in both modes; white on `AccentPrimary` 4.6:1; `AccentText` 4.6:1 light and 5.8:1 dark. `AccentPrimary` is only 3.5:1 on dark cards, enough for toggles (3:1) but not for text, which is why links use `AccentText`. Re-check if you change the accent.

| Text style | Font | Size | Weight | Colour |
|---|---|---|---|---|
| `PageTitle` | Segoe UI Variable Display | 28 | SemiBold | TextPrimary |
| `SectionTitle` | Segoe UI Variable Text | 14 | SemiBold | TextPrimary |
| `RowTitle` | Segoe UI Variable Text | 14 | SemiBold | TextPrimary |
| `TextBody` | Segoe UI Variable Text | 14 | Regular | TextPrimary |
| `PageSubtitle` | Segoe UI Variable Text | 14 | Regular | TextSecondary |
| `RowCaption` | Segoe UI Variable Text | 12 | Regular | TextSecondary |

**Spacing:** 4, 8, 12, 16, 24, 32 only. **Corners:** 8 on cards, 4 on controls. **Borders:** 1 px `BorderSoft`, no shadows. **Window:** 920 × 640, minimum 760 × 520. **Icons:** WPF-UI's Fluent System Icons, 24 px variants (`{ui:SymbolIcon Alert24}`).

## 3. Layout

```
+--------------------------------------------------------------+
| [icon] App name                          (title bar, Mica)   |
+-----------------+--------------------------------------------+
| (o) General     |  Page title                    (28 / 600)  |
| (o) Notifications| One-line subtitle            (14, second.)|  24 below
| (o) Privacy     |  +--------------------------------------+  |
|                 |  | [i]  Row title              [ toggle ]|  |  cards 8 apart
|                 |  |      One-line caption                 |  |
|                 |  +--------------------------------------+  |
| (o) About       |  ...                                       |
+-----------------+--------------------------------------------+
  rail 220 px        page margin: 16 top, 32 sides, 32 bottom
```

- **Rail:** `NavigationView`, pane 220 px, no back button or pane toggle, About (or Help) in the footer items.
- **Page:** a title, a subtitle that says what the page is for (ending "Changes save as you make them."), then cards.
- **Scrolling:** the `NavigationView` scrolls each page. Never put a `ScrollViewer` in a page: it gets the page's full height, never scrolls, and still swallows the mouse wheel.

## 4. The setting card

```xml
<ui:CardControl Icon="{ui:SymbolIcon Power24}">
    <ui:CardControl.Header>
        <StackPanel>
            <TextBlock Style="{StaticResource RowTitle}" Text="Start when Windows starts" />
            <TextBlock Style="{StaticResource RowCaption}" Text="Opens quietly in the background when you sign in." />
        </StackPanel>
    </ui:CardControl.Header>
    <ui:ToggleSwitch IsChecked="{Binding StartWithWindows, Mode=TwoWay}" AutomationProperties.Name="Start when Windows starts" />
</ui:CardControl>
```

The card's fill, outline, corners, spacing and keyboard behaviour come from the style in `Components.xaml`, so a card is only its icon, header and control.

| Need | Control in the card |
|---|---|
| On / off | `ui:ToggleSwitch` |
| One of several | `ComboBox`, `MinWidth` 140 to 300 |
| A number in a range | `Slider` (`Width` 160) with its value beside it in SemiBold, right-aligned in 80 px ("0.7 s") |
| Two or three choices that need explaining | a `Border` with `CardBorder` instead of a `CardControl`: a `SymbolIcon` with `CardIcon` and the title on top, then `RadioButton`s indented 36, each a SemiBold name and a `RowCaption` (see `GeneralPage.xaml`) |
| Related extra settings | `ui:CardExpander` with the same header |
| Not available now | bind the card's `IsEnabled`: it stays visible, greyed out |

## 5. Writing

- **Titles say what happens**, in sentence case, as a person would put it: "Start when Windows starts", "Show a notice when updates install". Not "Autostart", not "Enable update notifications".
- **Captions are one sentence**, about 20 words at most, ending with a full stop: "Opens quietly in the background when you sign in."
- **Real numbers in plain units:** "Keeps about 30 days of history, roughly 2 MB."
- **Choices:** a name and one sentence each; the recommended one ends "Recommended."
- **Reassure briefly where it matters:** "Nothing is sent anywhere."
- No jargon, no internal names, no exclamation marks, no "Please", no "Successfully".

## 6. Accessibility

- Every control's `AutomationProperties.Name` equals its card title.
- Cards are not Tab stops (the style handles it); the control inside is.
- Check every page at 100% and 200% display scaling.
- Never colour alone for state: a toggle's knob moves, the selected rail item is bold as well as tinted.

## 7. The kit: files to copy

Needs .NET 8 or later and the WPF-UI package. Put the theme files in a `Theme` folder.

#### `YourApp.csproj` (the parts that matter)

```xml
<PropertyGroup>
  <OutputType>WinExe</OutputType>
  <TargetFramework>net8.0-windows</TargetFramework>
  <UseWPF>true</UseWPF>
  <Nullable>enable</Nullable>
  <ImplicitUsings>enable</ImplicitUsings>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="WPF-UI" Version="4.3.0" />
</ItemGroup>
```

#### `Theme/Tokens.xaml`

```xml
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:sys="clr-namespace:System;assembly=System.Runtime">
    <!-- The one palette. Palette.cs holds the same hex values. ThemeService copies the Light* or Dark* set into the
         plain names and rebuilds the *Brush entries when Windows switches mode. Pages use only the *Brush keys. -->

    <!-- Accent: your brand colour. Change these (and AccentText) to rebrand. -->
    <Color x:Key="AccentPrimary">#1F6FEB</Color>
    <Color x:Key="AccentLight">#5B9BFF</Color>
    <Color x:Key="AccentDark">#134FB0</Color>
    <SolidColorBrush x:Key="AccentPrimaryBrush" Color="{StaticResource AccentPrimary}" />
    <SolidColorBrush x:Key="AccentLightBrush" Color="{StaticResource AccentLight}" />
    <SolidColorBrush x:Key="AccentDarkBrush" Color="{StaticResource AccentDark}" />

    <!-- Current mode (light until ThemeService says otherwise). -->
    <Color x:Key="SurfaceBase">#F7F9FC</Color>
    <Color x:Key="SurfaceCard">#FFFFFF</Color>
    <Color x:Key="BorderSoft">#E3E8F0</Color>
    <Color x:Key="TextPrimary">#0B1220</Color>
    <Color x:Key="TextSecondary">#4A5568</Color>
    <Color x:Key="AccentText">#1F6FEB</Color>
    <SolidColorBrush x:Key="SurfaceBaseBrush" Color="#F7F9FC" />
    <SolidColorBrush x:Key="SurfaceCardBrush" Color="#FFFFFF" />
    <SolidColorBrush x:Key="BorderSoftBrush" Color="#E3E8F0" />
    <SolidColorBrush x:Key="TextPrimaryBrush" Color="#0B1220" />
    <SolidColorBrush x:Key="TextSecondaryBrush" Color="#4A5568" />
    <SolidColorBrush x:Key="AccentTextBrush" Color="#1F6FEB" />

    <!-- Type: Segoe UI Variable has optical sizes, Display for big text, Text for body. -->
    <FontFamily x:Key="FontFamilyDisplay">Segoe UI Variable Display, Segoe UI Variable, Segoe UI</FontFamily>
    <FontFamily x:Key="FontFamilyText">Segoe UI Variable Text, Segoe UI Variable, Segoe UI</FontFamily>
    <sys:Double x:Key="FontSizeDisplay">28</sys:Double>
    <sys:Double x:Key="FontSizeTitle">20</sys:Double>
    <sys:Double x:Key="FontSizeBody">14</sys:Double>
    <sys:Double x:Key="FontSizeCaption">12</sys:Double>

    <CornerRadius x:Key="RadiusCard">8</CornerRadius>
    <CornerRadius x:Key="RadiusControl">4</CornerRadius>

    <Style x:Key="TextBody" TargetType="TextBlock">
        <Setter Property="FontFamily" Value="{StaticResource FontFamilyText}" />
        <Setter Property="FontSize" Value="{StaticResource FontSizeBody}" />
        <Setter Property="Foreground" Value="{DynamicResource TextPrimaryBrush}" />
        <Setter Property="TextWrapping" Value="Wrap" />
    </Style>
    <Style x:Key="CardBorder" TargetType="Border">
        <Setter Property="Background" Value="{DynamicResource SurfaceCardBrush}" />
        <Setter Property="BorderBrush" Value="{DynamicResource BorderSoftBrush}" />
        <Setter Property="BorderThickness" Value="1" />
        <Setter Property="CornerRadius" Value="{StaticResource RadiusCard}" />
        <Setter Property="Padding" Value="16,14,16,10" />
        <Setter Property="Margin" Value="0,0,0,8" />
    </Style>
</ResourceDictionary>
```

#### `Theme/Components.xaml`

```xml
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml">
    <!-- Built only from Tokens.xaml (DynamicResource, because this file is merged beside it). -->

    <Style x:Key="PageTitle" TargetType="TextBlock">
        <Setter Property="FontFamily" Value="{DynamicResource FontFamilyDisplay}" />
        <Setter Property="FontSize" Value="{DynamicResource FontSizeDisplay}" />
        <Setter Property="FontWeight" Value="SemiBold" />
        <Setter Property="Foreground" Value="{DynamicResource TextPrimaryBrush}" />
        <Setter Property="Margin" Value="0,0,0,4" />
    </Style>
    <Style x:Key="PageSubtitle" TargetType="TextBlock">
        <Setter Property="FontFamily" Value="{DynamicResource FontFamilyText}" />
        <Setter Property="FontSize" Value="{DynamicResource FontSizeBody}" />
        <Setter Property="Foreground" Value="{DynamicResource TextSecondaryBrush}" />
        <Setter Property="TextWrapping" Value="Wrap" />
        <Setter Property="Margin" Value="0,0,0,24" />
    </Style>
    <Style x:Key="SectionTitle" TargetType="TextBlock">
        <Setter Property="FontFamily" Value="{DynamicResource FontFamilyText}" />
        <Setter Property="FontSize" Value="{DynamicResource FontSizeBody}" />
        <Setter Property="FontWeight" Value="SemiBold" />
        <Setter Property="Foreground" Value="{DynamicResource TextPrimaryBrush}" />
        <Setter Property="Margin" Value="2,16,0,8" />
    </Style>
    <Style x:Key="RowTitle" TargetType="TextBlock">
        <Setter Property="FontFamily" Value="{DynamicResource FontFamilyText}" />
        <Setter Property="FontSize" Value="{DynamicResource FontSizeBody}" />
        <Setter Property="FontWeight" Value="SemiBold" />
        <Setter Property="Foreground" Value="{DynamicResource TextPrimaryBrush}" />
        <Setter Property="TextWrapping" Value="Wrap" />
    </Style>
    <Style x:Key="RowCaption" TargetType="TextBlock">
        <Setter Property="FontFamily" Value="{DynamicResource FontFamilyText}" />
        <Setter Property="FontSize" Value="{DynamicResource FontSizeCaption}" />
        <Setter Property="Foreground" Value="{DynamicResource TextSecondaryBrush}" />
        <Setter Property="TextWrapping" Value="Wrap" />
        <Setter Property="Margin" Value="0,2,0,0" />
    </Style>
    <Style x:Key="LinkText" TargetType="Hyperlink">
        <Setter Property="Foreground" Value="{DynamicResource AccentTextBrush}" />
    </Style>
    <!-- An icon outside a CardControl (in a CardBorder card): without its own Foreground it stays black in dark mode. -->
    <Style x:Key="CardIcon" TargetType="ui:SymbolIcon">
        <Setter Property="FontSize" Value="20" />
        <Setter Property="Margin" Value="0,0,16,0" />
        <Setter Property="VerticalAlignment" Value="Center" />
        <Setter Property="Foreground" Value="{DynamicResource TextPrimaryBrush}" />
    </Style>

    <!-- The setting card. WPF-UI's CardControl is a button: without this each card is an unnamed Tab stop that does
         nothing; the switch, list or slider inside it is the control. -->
    <Style TargetType="ui:CardControl" BasedOn="{StaticResource {x:Type ui:CardControl}}">
        <Setter Property="Background" Value="{DynamicResource SurfaceCardBrush}" />
        <Setter Property="BorderBrush" Value="{DynamicResource BorderSoftBrush}" />
        <Setter Property="CornerRadius" Value="8" />
        <Setter Property="Margin" Value="0,0,0,8" />
        <Setter Property="Focusable" Value="False" />
        <Setter Property="IsTabStop" Value="False" />
    </Style>
</ResourceDictionary>
```

#### `Theme/Palette.cs`

```csharp
using System.Globalization;
using System.Windows.Media;

namespace YourApp.Theme;

/// <summary>The one palette. Tokens.xaml mirrors these values; keep the two equal.</summary>
public static class Palette
{
    // Your brand colour, plus a lighter and a darker shade.
    public const string AccentPrimary = "#1F6FEB";
    public const string AccentLight = "#5B9BFF";
    public const string AccentDark = "#134FB0";

    /// <summary>The colours that change between light and dark mode.</summary>
    public sealed record Mode(string SurfaceBase, string SurfaceCard, string BorderSoft, string TextPrimary, string TextSecondary, string AccentText);

    public static Mode Light { get; } = new("#F7F9FC", "#FFFFFF", "#E3E8F0", "#0B1220", "#4A5568", "#1F6FEB");
    public static Mode Dark { get; } = new("#0F1622", "#172131", "#26324A", "#E8EEF8", "#A9B6CC", "#5B9BFF");

    public static Mode For(bool dark) => dark ? Dark : Light;

    public static Color ToColor(string hex)
    {
        string h = hex.TrimStart('#');
        return Color.FromRgb(
            byte.Parse(h.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(h.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(h.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }
}
```

#### `Theme/ThemeService.cs`

```csharp
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace YourApp.Theme;

/// <summary>
/// Applies the tokens and follows the Windows light/dark setting, live. Applies WPF-UI's theme with our accent (never
/// the system accent), then swaps the mode colours in Application.Resources so every DynamicResource updates.
/// </summary>
public sealed class ThemeService(Application app) : IDisposable
{
    private readonly Dispatcher _dispatcher = app.Dispatcher;
    private bool _applying, _started;

    public ApplicationTheme Current { get; private set; } = ApplicationTheme.Unknown;

    /// <summary>Call once from OnStartup, on the UI thread.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        Apply(IsWindowsDark() ? ApplicationTheme.Dark : ApplicationTheme.Light);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;   // works even with no window open
        ApplicationThemeManager.Changed += OnWpfUiThemeChanged;
    }

    public void Apply(ApplicationTheme theme)
    {
        if (theme is not (ApplicationTheme.Light or ApplicationTheme.Dark)) theme = ApplicationTheme.Light;
        _applying = true;
        try
        {
            ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, false);   // false: keep our accent
            ApplyAccentAndTokens(theme);
        }
        finally { _applying = false; }
        Current = theme;
    }

    /// <summary>Call for each window: its Mica backdrop and caption colours follow Windows.</summary>
    public static void Watch(Window window) => SystemThemeWatcher.Watch(window, WindowBackdropType.Mica, false);

    public static bool IsWindowsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)) return;
        _dispatcher.BeginInvoke(() =>
        {
            var wanted = IsWindowsDark() ? ApplicationTheme.Dark : ApplicationTheme.Light;
            if (wanted != Current) Apply(wanted);
        });
    }

    // A watched window made WPF-UI switch theme by itself: put our accent and tokens back on top.
    private void OnWpfUiThemeChanged(ApplicationTheme theme, Color systemAccent)
    {
        if (_applying || theme is not (ApplicationTheme.Light or ApplicationTheme.Dark)) return;
        _dispatcher.BeginInvoke(() => { ApplyAccentAndTokens(theme); Current = theme; });
    }

    private void ApplyAccentAndTokens(ApplicationTheme theme)
    {
        ApplicationAccentColorManager.Apply(Palette.ToColor(Palette.AccentPrimary), theme);
        var m = Palette.For(theme == ApplicationTheme.Dark);
        var res = app.Resources;
        SetToken(res, "SurfaceBase", m.SurfaceBase);
        SetToken(res, "SurfaceCard", m.SurfaceCard);
        SetToken(res, "BorderSoft", m.BorderSoft);
        SetToken(res, "TextPrimary", m.TextPrimary);
        SetToken(res, "TextSecondary", m.TextSecondary);
        SetToken(res, "AccentText", m.AccentText);
        // WPF-UI's own controls read these keys, so they use the same palette.
        res["TextFillColorPrimaryBrush"] = Frozen(m.TextPrimary);
        res["TextFillColorSecondaryBrush"] = Frozen(m.TextSecondary);
        res["CardBackgroundFillColorDefaultBrush"] = Frozen(m.SurfaceCard);
        res["CardStrokeColorDefaultBrush"] = Frozen(m.BorderSoft);
    }

    private static void SetToken(ResourceDictionary res, string name, string hex)
    {
        res[name] = Palette.ToColor(hex);
        res[name + "Brush"] = Frozen(hex);
    }

    private static SolidColorBrush Frozen(string hex)
    {
        var b = new SolidColorBrush(Palette.ToColor(hex));
        b.Freeze();
        return b;
    }

    public void Dispose()
    {
        if (!_started) return;
        _started = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        ApplicationThemeManager.Changed -= OnWpfUiThemeChanged;
    }
}
```

#### `App.xaml`

```xml
<Application x:Class="YourApp.App"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml">
    <Application.Resources>
        <ResourceDictionary>
            <ResourceDictionary.MergedDictionaries>
                <ui:ThemesDictionary Theme="Light" />
                <ui:ControlsDictionary />
                <ResourceDictionary Source="Theme/Tokens.xaml" />
                <ResourceDictionary Source="Theme/Components.xaml" />
            </ResourceDictionary.MergedDictionaries>
        </ResourceDictionary>
    </Application.Resources>
</Application>
```

#### `App.xaml.cs`

```csharp
using System.Windows;
using YourApp.Theme;

namespace YourApp;

public partial class App : Application
{
    private ThemeService? _theme;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _theme = new ThemeService(this);
        _theme.Start();
        var window = new MainWindow();
        ThemeService.Watch(window);
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _theme?.Dispose();
        base.OnExit(e);
    }
}
```

#### `MainWindow.xaml`

```xml
<ui:FluentWindow x:Class="YourApp.MainWindow"
                 xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                 xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml"
                 xmlns:pages="clr-namespace:YourApp.Pages"
                 Title="Your App"
                 Width="920" Height="640" MinWidth="760" MinHeight="520"
                 WindowStartupLocation="CenterScreen"
                 WindowBackdropType="Mica"
                 ExtendsContentIntoTitleBar="True"
                 Foreground="{DynamicResource TextPrimaryBrush}">
    <Grid>
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto" />
            <RowDefinition Height="*" />
        </Grid.RowDefinitions>
        <ui:TitleBar Grid.Row="0" Title="Your App" />
        <!-- The NavigationView scrolls each page: pages have no ScrollViewer of their own. -->
        <ui:NavigationView x:Name="RootNavigation" Grid.Row="1"
                           PaneDisplayMode="Left" OpenPaneLength="220"
                           IsBackButtonVisible="Collapsed" IsPaneToggleVisible="False" FrameMargin="0">
            <ui:NavigationView.MenuItems>
                <ui:NavigationViewItem Content="General" Icon="{ui:SymbolIcon Settings24}" TargetPageType="{x:Type pages:GeneralPage}" />
            </ui:NavigationView.MenuItems>
            <ui:NavigationView.FooterMenuItems>
                <ui:NavigationViewItem Content="About" Icon="{ui:SymbolIcon Info24}" TargetPageType="{x:Type pages:AboutPage}" />
            </ui:NavigationView.FooterMenuItems>
        </ui:NavigationView>
    </Grid>
</ui:FluentWindow>
```

#### `MainWindow.xaml.cs`

```csharp
using Wpf.Ui.Controls;

namespace YourApp;

public partial class MainWindow : FluentWindow
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => { if (RootNavigation.SelectedItem is null) RootNavigation.Navigate(typeof(Pages.GeneralPage)); };
    }
}
```

#### `Pages/GeneralPage.xaml`

```xml
<Page x:Class="YourApp.Pages.GeneralPage"
      xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
      xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml"
      Title="General">
    <StackPanel Margin="32,16,32,32">
        <TextBlock Style="{StaticResource PageTitle}" Text="General" />
        <TextBlock Style="{StaticResource PageSubtitle}" Text="How the app starts and behaves. Changes save as you make them." />

        <!-- On / off -->
        <ui:CardControl Icon="{ui:SymbolIcon Power24}">
            <ui:CardControl.Header>
                <StackPanel>
                    <TextBlock Style="{StaticResource RowTitle}" Text="Start when Windows starts" />
                    <TextBlock Style="{StaticResource RowCaption}" Text="Opens quietly in the background when you sign in." />
                </StackPanel>
            </ui:CardControl.Header>
            <ui:ToggleSwitch IsChecked="True" AutomationProperties.Name="Start when Windows starts" />
        </ui:CardControl>

        <!-- One of several -->
        <ui:CardControl Icon="{ui:SymbolIcon LocalLanguage24}">
            <ui:CardControl.Header>
                <StackPanel>
                    <TextBlock Style="{StaticResource RowTitle}" Text="Language" />
                    <TextBlock Style="{StaticResource RowCaption}" Text="Used for menus and messages. Takes effect after a restart." />
                </StackPanel>
            </ui:CardControl.Header>
            <ComboBox MinWidth="180" SelectedIndex="0" AutomationProperties.Name="Language">
                <ComboBoxItem Content="English (United Kingdom)" />
                <ComboBoxItem Content="English (United States)" />
            </ComboBox>
        </ui:CardControl>

        <!-- A number in a range -->
        <ui:CardControl Icon="{ui:SymbolIcon Timer24}">
            <ui:CardControl.Header>
                <StackPanel>
                    <TextBlock Style="{StaticResource RowTitle}" Text="Wait before checking" />
                    <TextBlock Style="{StaticResource RowCaption}" Text="How long to pause after your last change." />
                </StackPanel>
            </ui:CardControl.Header>
            <StackPanel Orientation="Horizontal">
                <Slider x:Name="WaitSlider" Width="160" VerticalAlignment="Center" Minimum="1" Maximum="10" Value="3"
                        IsSnapToTickEnabled="True" TickFrequency="1" AutomationProperties.Name="Wait before checking" />
                <TextBlock Width="80" Margin="12,0,0,0" VerticalAlignment="Center" TextAlignment="Right" FontWeight="SemiBold"
                           Style="{StaticResource TextBody}" Text="{Binding Value, ElementName=WaitSlider, StringFormat={}{0:0} s}" />
            </StackPanel>
        </ui:CardControl>

        <!-- Two or three choices that need explaining -->
        <Border Style="{StaticResource CardBorder}">
            <StackPanel>
                <Grid Margin="0,0,0,8">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="Auto" />
                        <ColumnDefinition Width="*" />
                    </Grid.ColumnDefinitions>
                    <ui:SymbolIcon Symbol="Dismiss24" Style="{StaticResource CardIcon}" />
                    <StackPanel Grid.Column="1">
                        <TextBlock Style="{StaticResource RowTitle}" Text="When you close the window" />
                        <TextBlock Style="{StaticResource RowCaption}" Text="What the close button does." />
                    </StackPanel>
                </Grid>
                <RadioButton GroupName="Close" Margin="36,0,0,0" IsChecked="True" AutomationProperties.Name="Keep running">
                    <StackPanel Margin="0,0,0,4">
                        <TextBlock Style="{StaticResource TextBody}" FontWeight="SemiBold" Text="Keep running" />
                        <TextBlock Style="{StaticResource RowCaption}" Text="Stays in the notification area, ready when you need it. Recommended." />
                    </StackPanel>
                </RadioButton>
                <RadioButton GroupName="Close" Margin="36,0,0,0" AutomationProperties.Name="Quit">
                    <StackPanel Margin="0,0,0,4">
                        <TextBlock Style="{StaticResource TextBody}" FontWeight="SemiBold" Text="Quit" />
                        <TextBlock Style="{StaticResource RowCaption}" Text="Closes the app completely until you open it again." />
                    </StackPanel>
                </RadioButton>
            </StackPanel>
        </Border>
    </StackPanel>
</Page>
```

#### `Pages/GeneralPage.xaml.cs` (and the same for every page)

```csharp
namespace YourApp.Pages;

public partial class GeneralPage : System.Windows.Controls.Page
{
    public GeneralPage() => InitializeComponent();
}
```

#### `Pages/AboutPage.xaml`

```xml
<Page x:Class="YourApp.Pages.AboutPage"
      xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
      xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml"
      Title="About">
    <StackPanel Margin="32,16,32,32">
        <TextBlock Style="{StaticResource PageTitle}" Text="About" />
        <TextBlock Style="{StaticResource PageSubtitle}" Text="Version and updates." />
        <ui:CardControl Icon="{ui:SymbolIcon Info24}">
            <ui:CardControl.Header>
                <StackPanel>
                    <TextBlock Style="{StaticResource RowTitle}" Text="Your App 1.0.0" />
                    <TextBlock Style="{StaticResource RowCaption}">
                        Updates install by themselves. <Hyperlink Style="{StaticResource LinkText}" NavigateUri="https://example.com">What's new</Hyperlink>
                    </TextBlock>
                </StackPanel>
            </ui:CardControl.Header>
        </ui:CardControl>
    </StackPanel>
</Page>
```

#### `Pages/AboutPage.xaml.cs`

```csharp
namespace YourApp.Pages;

public partial class AboutPage : System.Windows.Controls.Page
{
    public AboutPage() => InitializeComponent();
}
```

## 8. Checklist for every new page

- [ ] Title, one-line subtitle, then cards; no `ScrollViewer`.
- [ ] Each setting is a `CardControl` (or `CardBorder` for explained choices) with a 24 px icon, `RowTitle`, `RowCaption`.
- [ ] No hex colours: only `{DynamicResource ...Brush}`.
- [ ] Titles and captions follow section 5.
- [ ] Every control has `AutomationProperties.Name` = its title.
- [ ] Checked in light and dark, at 100% and 200% scaling.
