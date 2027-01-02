using Avalonia.Controls;
using Avalonia.Layout;

namespace Encspect.Gui.Views;

// A question with two answers: ShowDialog<bool> gives true for the one that does it. Enter takes that one, Esc and closing the window cancel.
internal sealed class ConfirmWindow : Window
{
    public ConfirmWindow(string title, string question, string accept)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var yes = new Button { Content = accept, IsDefault = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancel", IsCancel = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) => Close(true);
        no.Click += (_, _) => Close(false);
        Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 16,
            MinWidth = 280,
            Children =
            {
                new TextBlock { Text = question },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { yes, no } },
            },
        };
        Opened += (_, _) => yes.Focus();
    }
}
