using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Encspect.Gui.Views;

namespace Encspect.Gui.Tests;

// The severity filters are the app's ToggleButtons; their checked colors are set in Styles.axaml over Fluent 2's window background.
public class FilterChipTests
{
    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void A_checked_chip_differs_from_the_window_keeps_the_dividers_outline_and_its_text_reads(string variant)
    {
        ThemeVariant theme = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        Color window = Resolve("SolidBackgroundFillColorBaseBrush", theme);
        foreach ((string background, string foreground, string border) in new[]
        {
            ("ToggleButtonBackgroundChecked", "ToggleButtonForegroundChecked", "ToggleButtonBorderBrushChecked"),
            ("ToggleButtonBackgroundCheckedPointerOver", "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonBorderBrushCheckedPointerOver"),
            ("ToggleButtonBackgroundCheckedPressed", "ToggleButtonForegroundCheckedPressed", "ToggleButtonBorderBrushCheckedPressed"),
        })
        {
            Color fill = Over(Resolve(background, theme), window);
            Assert.True(Math.Max(Math.Abs(fill.R - window.R), Math.Max(Math.Abs(fill.G - window.G), Math.Abs(fill.B - window.B))) >= 12, $"{background} is hardly different from the window in {variant}.");
            Assert.True(CategoryColors.ContrastRatio(fill, Over(Resolve(foreground, theme), fill)) >= 4.5, $"{foreground} on {background} reads below 4.5:1 in {variant}.");
            Assert.Equal(Resolve("DividerBrush", theme), Resolve(border, theme));
        }
    }

    private static Color Resolve(string key, ThemeVariant theme)
    {
        Assert.True(Application.Current!.TryGetResource(key, theme, out object? value), key + " is not a resource.");
        return ((ISolidColorBrush)value!).Color;
    }

    private static Color Over(Color top, Color under)
    {
        double a = top.A / 255.0;
        return Color.FromRgb((byte)Math.Round((top.R * a) + (under.R * (1 - a))), (byte)Math.Round((top.G * a) + (under.G * (1 - a))), (byte)Math.Round((top.B * a) + (under.B * (1 - a))));
    }
}
