using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Encspect.Gui;
using Encspect.Gui.ViewModels;
using Encspect.Gui.Views;
using Encspect.Host;

namespace Encspect.Gui.Tests;

public sealed class AboutTests
{
    // The CLI's --version prints "encspect " and the same ReportJsonWriter.ToolVersion (CommandLineTests checks it).
    private static readonly string Version = ReportJsonWriter.ToolVersion;

    [AvaloniaFact]
    public void The_help_menu_opens_the_about_window_with_the_version_of_the_command_line()
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "The Help menu is for Windows and Linux; macOS has About in the application menu (tested below).");

        MainWindow main = OpenMain();
        NativeMenuItem about = NativeMenu.GetMenu(main)!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Help")
            .Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "About Encspect");

        Click(about);

        AboutWindow window = Assert.IsType<AboutWindow>(AboutWindow.Current);
        Assert.True(window.IsVisible);
        Assert.Equal("About Encspect", window.Title);
        Assert.Equal("Version " + AboutWindow.ShortVersion(Version), window.FindControl<TextBlock>("VersionText")!.Text);
        Assert.StartsWith("Version 0.4.0", window.FindControl<TextBlock>("VersionText")!.Text);
        Assert.Contains("MIT License", window.FindControl<TextBlock>("CopyrightText")!.Text);

        // Choosing it again brings the same window forward.
        Click(about);
        Assert.Same(window, AboutWindow.Current);

        window.Close();
        Assert.False(window.IsVisible);
        Assert.Null(AboutWindow.Current);
        main.Close();
    }

    // The item of the application menu (App.axaml), where macOS has About; the menu exists on every platform.
    [AvaloniaFact]
    public void The_application_menu_opens_the_about_window_without_an_owner_when_no_window_is_open()
    {
        NativeMenuItem about = NativeMenu.GetMenu(Avalonia.Application.Current!)!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "About Encspect");

        Click(about);

        AboutWindow window = Assert.IsType<AboutWindow>(AboutWindow.Current);
        Assert.True(window.IsVisible);
        Assert.Equal("Version " + AboutWindow.ShortVersion(Version), window.FindControl<TextBlock>("VersionText")!.Text);
        window.Close();
        Assert.Null(AboutWindow.Current);
    }

    [AvaloniaFact]
    public void The_owner_is_a_visible_window_and_a_closed_one_is_not_chosen()
    {
        var closed = new Window();
        closed.Show();
        closed.Close();
        var shown = new Window();
        shown.Show();
        var other = new Window();
        other.Show();

        Assert.Same(shown, AboutWindow.PickOwner([closed, shown]));
        Assert.Null(AboutWindow.PickOwner([closed]));
        Assert.Null(AboutWindow.PickOwner([]));

        // With a closed owner, About still opens.
        AboutWindow.ShowFor(AboutWindow.PickOwner([closed]));
        Assert.NotNull(AboutWindow.Current);
        AboutWindow.Current!.Close();
        shown.Close();
        other.Close();
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void The_window_shows_the_app_icon_at_64_pixels_from_a_larger_image(string variant)
    {
        Avalonia.Application.Current!.RequestedThemeVariant = variant == "dark" ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        var owner = new Window();
        try
        {
            owner.Show();
            AboutWindow.ShowFor(owner);
            AboutWindow window = AboutWindow.Current!;

            Assert.NotNull(window.Icon);
            Image image = window.FindControl<Image>("IconImage")!;
            Assert.Equal(64, image.Width);
            Assert.Equal(64, image.Height);
            Assert.Equal(128, ((Avalonia.Media.Imaging.Bitmap)image.Source!).PixelSize.Width);
            ScreenshotTests.Save(window, $"about-{variant}.png");

            // The version is one line: its text is not wrapped.
            TextBlock version = window.FindControl<TextBlock>("VersionText")!;
            Assert.Equal(Avalonia.Media.TextWrapping.NoWrap, version.TextWrapping);
            Assert.NotNull(version.TextLayout);
            Assert.True(version.Bounds.Width >= version.TextLayout.WidthIncludingTrailingWhitespace, $"The version needs {version.TextLayout.WidthIncludingTrailingWhitespace:F0} px, it has {version.Bounds.Width:F0}.");

            // The line shows the command line's version, its commit cut to 9 characters.
            Assert.StartsWith(AboutWindow.ShortVersion(Version), Version);
            Assert.Equal("0.4.0+012345678", AboutWindow.ShortVersion("0.4.0+0123456789abcdef0123456789abcdef01234567"));
            Assert.Equal("0.4.0", AboutWindow.ShortVersion("0.4.0"));

            // Every commit hash fits: the widest one of each hex character, at the length the line shows.
            string release = ReportJsonWriter.ToolVersion.Split('+')[0];
            foreach (char c in "0123456789abcdef")
            {
                version.Text = AboutWindow.VersionLineFor(release + "+" + new string(c, 40));
                window.UpdateLayout();
                Assert.True(version.Bounds.Width >= version.TextLayout!.WidthIncludingTrailingWhitespace, $"\"{version.Text}\" needs {version.TextLayout.WidthIncludingTrailingWhitespace:F0} px, it has {version.Bounds.Width:F0}.");
            }

            window.Close();
        }
        finally
        {
            owner.Close();
            Avalonia.Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
        }
    }

    [AvaloniaFact]
    public void Every_window_carries_the_app_icon()
    {
        Assert.NotNull(new NoticesWindow().Icon);
        Assert.NotNull(new ErrorWindow("x", new InvalidOperationException("y"), "Close").Icon);
        MainWindow main = OpenMain();
        Assert.NotNull(main.Icon);
        main.Close();
        var detail = new DetailWindow(new DetailViewModel(Analyzer.CreateDefault()));
        Assert.NotNull(detail.Icon);
        detail.Close();
    }

    [AvaloniaTheory]
    [InlineData(Key.Escape, PhysicalKey.Escape)]
    [InlineData(Key.Enter, PhysicalKey.Enter)]
    public void Escape_and_Enter_close_the_window(Key key, PhysicalKey physical)
    {
        var owner = new Window();
        owner.Show();
        AboutWindow.ShowFor(owner);
        AboutWindow window = AboutWindow.Current!;
        Assert.True(window.IsVisible);

        // The headless platform sends keys to the active window.
        window.Activate();
        window.KeyPress(key, RawInputModifiers.None, physical, null);

        Assert.False(window.IsVisible);
        Assert.Null(AboutWindow.Current);
        owner.Close();
    }

    [AvaloniaFact]
    public void The_notices_are_the_file_that_ships_with_the_build()
    {
        var owner = new Window();
        owner.Show();
        AboutWindow.ShowFor(owner);
        AboutWindow window = AboutWindow.Current!;

        window.FindControl<Button>("NoticesButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        NoticesWindow notices = window.Notices!;
        string text = notices.Box.Text!;
        Assert.StartsWith("# Third-party notices", text);
        Assert.Contains("HarfBuzz", text);
        Assert.Equal("Third-Party Notices", Avalonia.Automation.AutomationProperties.GetName(notices.Box));
        Assert.Equal(File.ReadAllText(Path.Combine(RepositoryRoot(), "THIRD-PARTY-NOTICES.md")).ReplaceLineEndings("\n"), text.ReplaceLineEndings("\n"));

        notices.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(notices.IsVisible);
        window.Close();
        owner.Close();
    }

    // What the platform's menu does when the user chooses an item; Avalonia keeps the method off its public surface.
    private static void Click(NativeMenuItem item) =>
        typeof(NativeMenuItem).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .First(m => m.Name.EndsWith("RaiseClick", StringComparison.Ordinal) || m.Name.EndsWith("RaiseClicked", StringComparison.Ordinal))
            .Invoke(item, null);

    private static string RepositoryRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "THIRD-PARTY-NOTICES.md")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return dir ?? throw new FileNotFoundException("THIRD-PARTY-NOTICES.md");
    }

    private static MainWindow OpenMain()
    {
        var main = new MainWindow(Analyzer.CreateDefault(), new Settings(), new MainViewModel(Analyzer.CreateDefault(), roots: []));
        main.Show();
        return main;
    }
}
