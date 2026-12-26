using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Harmoni.Core;

namespace Harmoni.App;

public partial class HomePage : UserControl, IPage
{
    private bool _loading = true;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(900) };

    public HomePage()
    {
        InitializeComponent();
        _loading = false;
        _poll.Tick += (_, _) => { if (IsVisible) LiveRefresh(); };
        Loaded += (_, _) => { _poll.Start(); Reload(); };
        Unloaded += (_, _) => _poll.Stop();
        Loc.Instance.PropertyChanged += (_, _) => { if (IsVisible) Reload(); };
    }

    private static HarmoniEngine E => App.Engine;

    public void Reload()
    {
        _loading = true;
        try
        {
            FillCombo(PlayCombo, false); FillCombo(MicCombo, true);
            ProfileCombo.ItemsSource = E.Profiles.ToList(); ProfileCombo.SelectedValue = E.Active.Id;
            var p = E.Active;
            EqSwitch.IsChecked = p.Eq.Enabled; SurSwitch.IsChecked = p.Surround.Enabled; LevSwitch.IsChecked = p.Leveler.Enabled;
            LiveRefresh(true);
            ApoBanner.Visibility = (App.Apo != null && !App.Apo.Active) ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _loading = false; }
    }

    private void FillCombo(ComboBox cb, bool capture)
    {
        var list = E.Audio.GetDevices(capture);
        cb.ItemsSource = list.ToList();
        cb.SelectedValue = E.Audio.GetDefaultId(capture);
    }

    /// <summary>Follows volume changes made elsewhere (keyboard keys, Windows mixer) without fighting the user's own drag.</summary>
    private void LiveRefresh(bool force = false)
    {
        bool was = _loading; _loading = true;
        try
        {
            var play = E.Audio.GetDefaultId(false); var mic = E.Audio.GetDefaultId(true);
            if (force || !PlayVol.IsMouseCaptureWithin) { var v = play != null ? E.Audio.GetVolume(play) : null; PlayVol.IsEnabled = v != null; if (v != null) PlayVol.Value = v.Value; PlayVolText.Text = v != null ? v + "%" : "-"; }
            if (force || !MicVol.IsMouseCaptureWithin) { var v = mic != null ? E.Audio.GetVolume(mic) : null; MicVol.IsEnabled = v != null; if (v != null) MicVol.Value = v.Value; MicVolText.Text = v != null ? v + "%" : "-"; }
            if (!PlayCombo.IsDropDownOpen && (string?)PlayCombo.SelectedValue != play) PlayCombo.SelectedValue = play;
            if (!MicCombo.IsDropDownOpen && (string?)MicCombo.SelectedValue != mic) MicCombo.SelectedValue = mic;
        }
        finally { _loading = was; }
    }

    private void PlayCombo_Changed(object s, SelectionChangedEventArgs e) { if (!_loading && PlayCombo.SelectedValue is string id) E.SetDefaultFromUi(false, id); }
    private void MicCombo_Changed(object s, SelectionChangedEventArgs e) { if (!_loading && MicCombo.SelectedValue is string id) E.SetDefaultFromUi(true, id); }
    private void ProfileCombo_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loading || ProfileCombo.SelectedValue is not Guid id || id == E.Active.Id) return;
        System.Threading.Tasks.Task.Run(() => E.SwitchProfile(id));
    }

    private void PlayVol_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (PlayVolText == null) return; PlayVolText.Text = (int)e.NewValue + "%"; if (!_loading) E.SetPlaybackVolume((int)Math.Round(e.NewValue)); }
    private void MicVol_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (MicVolText == null) return; MicVolText.Text = (int)e.NewValue + "%"; if (!_loading) E.SetMicVolume((int)Math.Round(e.NewValue)); }

    private void EqSwitch_Click(object s, RoutedEventArgs e) { if (!_loading) E.UpdateActive(p => p.Eq.Enabled = EqSwitch.IsChecked == true); }
    private void SurSwitch_Click(object s, RoutedEventArgs e) { if (!_loading) E.UpdateActive(p => p.Surround.Enabled = SurSwitch.IsChecked == true); }
    private void LevSwitch_Click(object s, RoutedEventArgs e) { if (!_loading) E.UpdateActive(p => p.Leveler.Enabled = LevSwitch.IsChecked == true); }
    private void OpenAudio_Click(object s, RoutedEventArgs e) => App.Instance.NavigateTo("audio");
}
