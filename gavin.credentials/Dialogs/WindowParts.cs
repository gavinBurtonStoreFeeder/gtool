using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Gavin.Credentials.Dialogs;

internal static class WindowParts
{
    public static TextBlock Explanation(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.75,
    };

    public static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontSize = 16,
        FontWeight = FontWeight.SemiBold,
    };

    public static StackPanel Labelled(string label, Control control) => new()
    {
        Spacing = 3,
        Children =
        {
            new TextBlock { Text = label, FontSize = 12, Opacity = 0.75 },
            control,
        },
    };

    public static StackPanel Page() => new()
    {
        Margin = new Thickness(14),
        Spacing = 10,
    };

    public static Border Boxed(Control child) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(10),
        Child = child,
    };
}
