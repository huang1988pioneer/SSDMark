using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SSDMark;

internal static class Dialogs
{
    public static async Task ShowInfoAsync(Window owner, string title, string message)
    {
        var dlg = CreateDialog(title, message, okOnly: true);
        await dlg.ShowDialog(owner);
    }

    public static async Task ShowErrorAsync(Window owner, string title, string message)
    {
        var dlg = CreateDialog(title, message, okOnly: true);
        await dlg.ShowDialog(owner);
    }

    public static async Task<bool> ShowYesNoAsync(Window owner, string title, string message)
    {
        bool yes = false;
        var msg = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(20, 16, 20, 8),
            MaxWidth = 380
        };

        var yesBtn = new Button { Content = "是", Classes = { "primary" }, Margin = new Avalonia.Thickness(0, 0, 8, 0), MinWidth = 72 };
        var noBtn = new Button { Content = "否", Classes = { "ghost" }, MinWidth = 72 };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Avalonia.Thickness(16, 8, 16, 16),
            Children = { yesBtn, noBtn }
        };

        var root = new StackPanel { Children = { msg, buttons } };
        var dlg = new Window
        {
            Title = title,
            Width = 440,
            Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = root,
            Background = new SolidColorBrush(Color.FromRgb(0x13, 0x1C, 0x2E))
        };

        yesBtn.Click += (_, _) => { yes = true; dlg.Close(); };
        noBtn.Click += (_, _) => dlg.Close();
        await dlg.ShowDialog(owner);
        return yes;
    }

    private static Window CreateDialog(string title, string message, bool okOnly)
    {
        var msg = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(20, 16, 20, 8),
            MaxWidth = 380
        };
        var ok = new Button { Content = "確定", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Avalonia.Thickness(16, 8, 16, 16), MinWidth = 80 };
        var root = new StackPanel { Children = { msg, ok } };
        var dlg = new Window
        {
            Title = title,
            Width = 440,
            MinHeight = 160,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = root,
            Background = new SolidColorBrush(Color.FromRgb(0x13, 0x1C, 0x2E))
        };
        ok.Click += (_, _) => dlg.Close();
        return dlg;
    }
}
