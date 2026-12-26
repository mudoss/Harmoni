using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Harmoni.Core;

namespace Harmoni.App;

/// <summary>Small, non-activating, click-through banner shown when profiles/devices change.</summary>
public partial class ToastWindow : Window
{
    private readonly DispatcherTimer _hide = new();
    public ToastWindow()
    {
        InitializeComponent();
        _hide.Tick += (_, _) => { _hide.Stop(); Hide(); };
        SourceInitialized += (_, _) => DwmHelper.MakeToolOverlay(this);
    }

    public void ShowNotice(Notice n, NotificationSettings s)
    {
        BodyText.Text = n.Text; IconPath.Data = IconArt.For(n.Icon);
        Root.BorderBrush = (Brush)Application.Current.Resources[n.Kind == NoticeKind.Warning ? "Danger" : "Accent"];
        Root.LayoutTransform = new ScaleTransform(s.Scale, s.Scale);
        Opacity = s.Opacity;
        if (!IsVisible) Show();
        Topmost = false; Topmost = true;        // re-assert the z-order: the taskbar may have been rebuilt since the window was made
        UpdateLayout();
        var wa = SystemParameters.WorkArea;
        double w = ActualWidth, h = ActualHeight, m = 8;
        Left = s.Position.EndsWith("Left") ? wa.Left + m : s.Position.EndsWith("Right") ? wa.Right - w - m : wa.Left + (wa.Width - w) / 2;
        Top = s.Position.StartsWith("Top") ? wa.Top + m : wa.Bottom - h - m;
        _hide.Stop(); _hide.Interval = TimeSpan.FromMilliseconds(s.DurationMs); _hide.Start();
    }
}
