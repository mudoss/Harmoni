using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Harmoni.Core;
using Microsoft.Win32;

namespace Harmoni.App;

public partial class SettingsPage : UserControl, IPage
{
    private bool _loading = true;     // XAML sets slider ranges while loading, which raises ValueChanged before other controls exist

    public SettingsPage()
    {
        InitializeComponent();
        _loading = false;
        Loc.Instance.PropertyChanged += (_, _) => { if (IsVisible) Reload(); };
    }

    private static HarmoniEngine E => App.Engine;

    public void Reload()
    {
        _loading = true;
        try
        {
            var s = E.Settings; var n = s.Notifications;
            LangCombo.ItemsSource = new[] { new DeviceChoice("auto", Loc.T("settings.lang.auto")), new DeviceChoice("tr", "Türkçe"), new DeviceChoice("en", "English") }; LangCombo.SelectedValue = s.Language;
            ThemeCombo.ItemsSource = new[] { new DeviceChoice("system", Loc.T("settings.theme.system")), new DeviceChoice("light", Loc.T("settings.theme.light")), new DeviceChoice("dark", Loc.T("settings.theme.dark")) }; ThemeCombo.SelectedValue = s.Theme;
            StyleCombo.ItemsSource = new[] { new DeviceChoice("auto", Loc.T("settings.style.auto")), new DeviceChoice("win10", "Windows 10"), new DeviceChoice("win11", "Windows 11") }; StyleCombo.SelectedValue = s.Style;
            StartCheck.IsChecked = StartupManager.IsEnabled(); MinCheck.IsChecked = s.StartMinimized; MinCheck.IsEnabled = StartCheck.IsChecked == true; WakeCheck.IsChecked = s.ReapplyAfterWake;
            NotifOn.IsChecked = n.Enabled; NotifProfile.IsChecked = n.OnProfileSwitch; NotifDevice.IsChecked = n.OnDeviceSwitch;
            PosCombo.ItemsSource = new[]
            {
                new DeviceChoice("TopLeft", Loc.T("pos.topleft")), new DeviceChoice("TopCenter", Loc.T("pos.topcenter")), new DeviceChoice("TopRight", Loc.T("pos.topright")),
                new DeviceChoice("BottomLeft", Loc.T("pos.bottomleft")), new DeviceChoice("BottomCenter", Loc.T("pos.bottomcenter")), new DeviceChoice("BottomRight", Loc.T("pos.bottomright")),
            };
            PosCombo.SelectedValue = n.Position;
            DurSlider.Value = n.DurationMs / 1000.0; SizeSlider.Value = n.Scale * 100; OpSlider.Value = n.Opacity * 100;
            DurText.Text = (n.DurationMs / 1000.0).ToString("0.0") + " s"; SizeText.Text = (int)(n.Scale * 100) + "%"; OpText.Text = (int)(n.Opacity * 100) + "%";
            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            About.Text = $"Harmoni {ver?.ToString(3)}  -  {Loc.T("settings.about")}";
        }
        finally { _loading = false; }
    }

    private void Lang_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loading || LangCombo.SelectedValue is not string v) return;
        E.EditSettings(x => x.Language = v, raiseState: false);
        Loc.Instance.SetLanguage(v);
        E.RaiseStateForUi();
    }
    private void Theme_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeCombo.SelectedValue is not string v) return;
        E.EditSettings(x => x.Theme = v, raiseState: false); ThemeManager.Apply(E.Settings);
    }
    private void Style_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loading || StyleCombo.SelectedValue is not string v) return;
        E.EditSettings(x => x.Style = v, raiseState: false); ThemeManager.Apply(E.Settings);
    }

    private void Start_Click(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = StartCheck.IsChecked == true;
        if (!StartupManager.Set(on, Environment.ProcessPath ?? ""))
        {
            DarkDialog.Show(Loc.T("settings.startup.failed"), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Warning);
            StartCheck.IsChecked = StartupManager.IsEnabled(); return;
        }
        E.EditSettings(x => x.StartWithWindows = on, raiseState: false);
        MinCheck.IsEnabled = on;
    }
    private void Min_Click(object s, RoutedEventArgs e) { if (!_loading) E.EditSettings(x => x.StartMinimized = MinCheck.IsChecked == true, raiseState: false); }
    private void Wake_Click(object s, RoutedEventArgs e) { if (!_loading) E.EditSettings(x => x.ReapplyAfterWake = WakeCheck.IsChecked == true, raiseState: false); }

    private void Notif_Click(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        E.EditSettings(x => { var n = x.Notifications; n.Enabled = NotifOn.IsChecked == true; n.OnProfileSwitch = NotifProfile.IsChecked == true; n.OnDeviceSwitch = NotifDevice.IsChecked == true; }, raiseState: false);
    }
    private void Pos_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loading || PosCombo.SelectedValue is not string v) return;
        E.EditSettings(x => x.Notifications.Position = v, raiseState: false);
    }
    private void Notif_Slider(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || DurText == null || SizeText == null || OpText == null || DurSlider == null || SizeSlider == null || OpSlider == null) return;
        DurText.Text = DurSlider.Value.ToString("0.0") + " s"; SizeText.Text = (int)SizeSlider.Value + "%"; OpText.Text = (int)OpSlider.Value + "%";
        E.EditSettings(x => { var n = x.Notifications; n.DurationMs = (int)(DurSlider.Value * 1000); n.Scale = SizeSlider.Value / 100.0; n.Opacity = OpSlider.Value / 100.0; }, raiseState: false);
    }
    private void TestNotif_Click(object s, RoutedEventArgs e) => E.TestNotification();

    private void Export_Click(object s, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "Harmoni (*.json)|*.json", FileName = "harmoni-config.json", Title = Loc.T("settings.config.export") };
        if (dlg.ShowDialog() != true) return;
        try { E.SaveNow(); ConfigStore.ExportConfig(E.Config, dlg.FileName); DarkDialog.Show(Loc.T("settings.config.exported"), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Information); }
        catch (Exception ex) { Log.Error("Config export", ex); DarkDialog.Show(ex.Message, "Harmoni", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Import_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Harmoni (*.json)|*.json", Title = Loc.T("settings.config.import") };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var b = ConfigStore.ImportConfig(dlg.FileName);          // validated and sanitized before anything is replaced
            if (DarkDialog.Show(Loc.F("settings.config.confirm", b.Profiles.Count), "Harmoni", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            E.ReplaceConfig(b);
            StartupManager.Set(E.Settings.StartWithWindows, Environment.ProcessPath ?? "");
            ThemeManager.Apply(E.Settings);
            Reload();
        }
        catch (Exception ex) { Log.Error("Config import", ex); DarkDialog.Show(Loc.F("common.importfailed", ex.Message), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
