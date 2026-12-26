using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Harmoni.Core;

namespace Harmoni.App;

/// <summary>Themed replacement for MessageBox (the Windows one is always white).</summary>
internal static class DarkDialog
{
    public static MessageBoxResult Show(string text, string caption, MessageBoxButton buttons, MessageBoxImage icon)
    {
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive && x.IsVisible);
        var w = new Window
        {
            Title = caption, Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = owner == null,
            Owner = owner, WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        w.SetResourceReference(Control.BackgroundProperty, "Bg");
        w.SetResourceReference(Control.ForegroundProperty, "Text");
        w.SetResourceReference(Control.FontFamilyProperty, "UiFont");

        var result = buttons == MessageBoxButton.OKCancel ? MessageBoxResult.Cancel : MessageBoxResult.OK;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var ok = new Button { Content = Loc.T("common.ok"), MinWidth = 90, IsDefault = true, Margin = new Thickness(0) };
        ok.SetResourceReference(FrameworkElement.StyleProperty, "AccentButton");
        ok.Click += (_, _) => { result = MessageBoxResult.OK; w.Close(); };
        row.Children.Add(ok);
        if (buttons == MessageBoxButton.OKCancel)
        {
            var cancel = new Button { Content = Loc.T("common.cancel"), MinWidth = 90, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            row.Children.Add(cancel);
        }
        else w.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) w.Close(); };

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(row);
        w.Content = panel;
        w.SourceInitialized += (_, _) => DwmHelper.Style(w, ThemeManager.IsDark, ((SolidColorBrush)Application.Current.Resources["Bg"]).Color);
        w.ShowDialog();
        return result;
    }
}
