using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Harmoni.Core;

namespace Harmoni.App;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, UserControl> _pages = new();
    private bool _forceClose;

    public MainWindow()
    {
        InitializeComponent();
        _pages["home"] = new HomePage(); _pages["audio"] = new AudioPage(); _pages["profiles"] = new ProfilesPage();
        _pages["devices"] = new DevicesPage(); _pages["settings"] = new SettingsPage(); _pages["diag"] = new DiagnosticsPage();
        Navigate("home");
        SourceInitialized += (_, _) => DwmHelper.Style(this, ThemeManager.IsDark, ((SolidColorBrush)Application.Current.Resources["Bg"]).Color);
        App.Engine.StateChanged += OnState;
        App.ApoChanged += UpdateStatus;
        Loc.Instance.PropertyChanged += (_, _) => UpdateStatus();
        UpdateStatus();
    }

    private void OnState()
    {
        if (!IsVisible) return;
        if (PageHost.Content is IPage p) p.Reload();
    }

    public void Navigate(string page)
    {
        if (!_pages.TryGetValue(page, out var ctl)) return;
        PageHost.Content = ctl;
        (ctl as IPage)?.Reload();
        switch (page)
        {
            case "home": NavHome.IsChecked = true; break;
            case "audio": NavAudio.IsChecked = true; break;
            case "profiles": NavProfiles.IsChecked = true; break;
            case "devices": NavDevices.IsChecked = true; break;
            case "settings": NavSettings.IsChecked = true; break;
            case "diag": NavDiag.IsChecked = true; break;
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string t && _pages.TryGetValue(t, out var ctl) && !ReferenceEquals(PageHost.Content, ctl))
        {
            PageHost.Content = ctl; (ctl as IPage)?.Reload();
        }
    }

    private void Status_Click(object sender, RoutedEventArgs e) => Navigate("audio");

    private void UpdateStatus()
    {
        var a = App.Apo;
        if (a == null) { StatusDot.Fill = (Brush)FindResource("TextDim"); StatusText.Text = Loc.T("status.checking"); return; }
        bool active = a.Active;
        StatusDot.Fill = (Brush)FindResource(active ? "Accent" : "Danger");
        StatusText.Text = active ? Loc.T("status.active") : Loc.T("status.inactive");
        if (PageHost.Content is IPage p) p.Reload();
    }

    public void ForceClose() { _forceClose = true; Close(); }

    // Closing the window keeps Harmoni running in the tray; "Exit" in the tray menu really quits.
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_forceClose) { base.OnClosing(e); return; }
        e.Cancel = true; Hide();
    }
}
