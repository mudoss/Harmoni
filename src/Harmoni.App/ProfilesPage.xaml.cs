using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Harmoni.Core;
using Microsoft.Win32;

namespace Harmoni.App;

public sealed record DeviceChoice(string? Id, string Name)
{
    public override string ToString() => Name;     // the ComboBox selection box shows this
}

public partial class ProfilesPage : UserControl, IPage
{
    private bool _loading = true;
    private Guid? _selectedId;

    public ProfilesPage()
    {
        InitializeComponent();
        _loading = false;
        Loc.Instance.PropertyChanged += (_, _) => { if (IsVisible) Reload(); };
    }

    private static HarmoniEngine E => App.Engine;
    private Profile? Selected => _selectedId == null ? null : E.Profiles.FirstOrDefault(p => p.Id == _selectedId);

    public void Reload()
    {
        _loading = true;
        try
        {
            _selectedId ??= E.Active.Id;
            if (E.Profiles.All(p => p.Id != _selectedId)) _selectedId = E.Active.Id;
            List.Items.Clear();
            foreach (var p in E.Profiles.ToList())
            {
                var row = new StackPanel();
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(new TextBlock { Text = p.Name, FontWeight = p.Id == E.Active.Id ? FontWeights.SemiBold : FontWeights.Normal });
                if (p.Id == E.Active.Id) { var t = new TextBlock { Text = "  " + Loc.T("profiles.active"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center }; t.SetResourceReference(TextBlock.ForegroundProperty, "Accent"); line.Children.Add(t); }
                row.Children.Add(line);
                if (p.Hotkey != null) { var h = new TextBlock { Text = p.Hotkey.ToString(), FontSize = 11 }; h.SetResourceReference(TextBlock.ForegroundProperty, "TextDim"); row.Children.Add(h); }
                var item = new ListBoxItem { Content = row, Tag = p.Id };
                List.Items.Add(item);
                if (p.Id == _selectedId) item.IsSelected = true;
            }
            LoadEditor();
        }
        finally { _loading = false; }
    }

    private List<DeviceChoice> Choices(bool capture, string? current, bool keepOption)
    {
        var list = new List<DeviceChoice>();
        if (keepOption) list.Add(new DeviceChoice(null, Loc.T("profiles.keep")));
        var devs = E.Audio.GetDevices(capture);
        list.AddRange(devs.Select(d => new DeviceChoice(d.Id, d.Name)));
        if (current != null && devs.All(d => d.Id != current)) list.Add(new DeviceChoice(current, Loc.T("profiles.missing")));   // keep the saved choice visible even if unplugged
        return list;
    }

    private void LoadEditor()
    {
        var p = Selected; Editor.IsEnabled = p != null; if (p == null) return;
        NameBox.Text = p.Name;
        IconCombo.ItemsSource = new[] { "icon.auto", "icon.speaker", "icon.headphones", "icon.headset" }.Select(k => Loc.T(k)).ToList();
        IconCombo.SelectedIndex = (int)p.Icon;        // list order matches the ProfileIcon values
        IconPreview.Data = IconArt.For(E.IconFor(p));
        PlayCombo.ItemsSource = Choices(false, p.PlaybackDeviceId, true); PlayCombo.SelectedIndex = Math.Max(0, ((List<DeviceChoice>)PlayCombo.ItemsSource).FindIndex(c => c.Id == p.PlaybackDeviceId));
        RecCombo.ItemsSource = Choices(true, p.RecordingDeviceId, true); RecCombo.SelectedIndex = Math.Max(0, ((List<DeviceChoice>)RecCombo.ItemsSource).FindIndex(c => c.Id == p.RecordingDeviceId));
        CommCombo.ItemsSource = Choices(false, p.CommunicationDeviceId, true); CommCombo.SelectedIndex = Math.Max(0, ((List<DeviceChoice>)CommCombo.ItemsSource).FindIndex(c => c.Id == p.CommunicationDeviceId));
        VolSlider.Value = p.PlaybackVolume; VolText.Text = p.PlaybackVolume + "%";
        MicSlider.Value = p.MicVolume; MicText.Text = p.MicVolume + "%";
        HotkeyBox.Value = p.Hotkey; ShowHotkeyWarning(p);
        ApplyResult.Text = "";

        var r = E.Routing;
        bool ok = r != null && r.Supported;
        RoutesInfo.Text = ok ? Loc.T("routes.hint") : Loc.F("routes.unsupported", r?.UnsupportedReason ?? "?");
        RouteAdd.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        RouteList.Items.Clear();
        foreach (var rt in p.AppRoutes) RouteList.Items.Add(new ListBoxItem { Tag = rt, Content = RouteText(rt) });
        if (ok)
        {
            RoutePlay.ItemsSource = Choices(false, null, true); RoutePlay.SelectedIndex = 0;
            RouteRec.ItemsSource = Choices(true, null, true); RouteRec.SelectedIndex = 0;
            if (AppCombo.Items.Count == 0) RefreshApps_Click(this, new RoutedEventArgs());
        }
    }

    private string RouteText(AppRoute r)
    {
        string N(bool cap, string? id) => id == null ? "-" : E.Audio.GetDevices(cap).FirstOrDefault(d => d.Id == id)?.Name ?? Loc.T("profiles.missing");
        return $"{r.Process}   {Loc.T("profiles.playback")}: {N(false, r.PlaybackDeviceId)}   {Loc.T("profiles.recording")}: {N(true, r.RecordingDeviceId)}";
    }

    private void ShowHotkeyWarning(Profile p)
    {
        var k = p.Hotkey?.ToString();
        HotkeyWarn.Text = k == null ? "" : (E.HotkeyProblems.FirstOrDefault(x => x.StartsWith(k)) ?? "");
    }

    // ---- list actions ----
    private void List_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loading || List.SelectedItem is not ListBoxItem it || it.Tag is not Guid id) return;
        _selectedId = id; _loading = true; try { LoadEditor(); } finally { _loading = false; }
    }

    private void New_Click(object s, RoutedEventArgs e)
    {
        var p = E.AddProfile(Loc.T("profiles.newname"), true);
        _selectedId = p.Id; Reload();
    }
    private void Duplicate_Click(object s, RoutedEventArgs e) { if (Selected is { } p) { _selectedId = E.DuplicateProfile(p.Id).Id; Reload(); } }
    private void Delete_Click(object s, RoutedEventArgs e)
    {
        if (Selected is not { } p) return;
        if (E.Profiles.Count <= 1) { DarkDialog.Show(Loc.T("profiles.lastone"), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (DarkDialog.Show(Loc.F("profiles.confirmdelete", p.Name), "Harmoni", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        E.DeleteProfile(p.Id); _selectedId = E.Active.Id; Reload();
    }

    private void Import_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Harmoni (*.json)|*.json", Title = Loc.T("profiles.import") };
        if (dlg.ShowDialog() != true) return;
        try { var list = E.ImportProfiles(dlg.FileName); if (list.Count > 0) _selectedId = list[0].Id; Reload(); DarkDialog.Show(Loc.F("profiles.imported", list.Count), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Information); }
        catch (Exception ex) { Log.Error("Profile import", ex); DarkDialog.Show(Loc.F("common.importfailed", ex.Message), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Export_Click(object s, RoutedEventArgs e)
    {
        if (Selected is not { } p) return;
        var dlg = new SaveFileDialog { Filter = "Harmoni (*.json)|*.json", FileName = p.Name + ".harmoni-profile.json", Title = Loc.T("profiles.export") };
        if (dlg.ShowDialog() != true) return;
        try { ConfigStore.ExportProfile(p, dlg.FileName); }
        catch (Exception ex) { Log.Error("Profile export", ex); DarkDialog.Show(ex.Message, "Harmoni", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // ---- editor actions ----
    private void Name_Commit(object s, RoutedEventArgs e)
    {
        if (_loading || Selected is not { } p) return;
        var n = NameBox.Text.Trim();
        if (n.Length == 0 || n == p.Name) { NameBox.Text = p.Name; return; }
        if (E.Profiles.Any(x => x.Id != p.Id && string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase))) { DarkDialog.Show(Loc.T("profiles.nameexists"), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Information); NameBox.Text = p.Name; return; }
        E.RenameProfile(p.Id, n);
    }
    private void Name_KeyDown(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { Keyboard.ClearFocus(); } }

    private void Icon_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loading || Selected is not { } p || IconCombo.SelectedIndex < 0) return;
        var icon = (ProfileIcon)IconCombo.SelectedIndex;
        E.EditProfile(p.Id, x => x.Icon = icon, raiseState: false);
        if (Selected is { } now) IconPreview.Data = IconArt.For(E.IconFor(now));
    }

    private void Field_Changed(object s, SelectionChangedEventArgs e) => SaveFields();
    private void Field_Clicked(object s, RoutedEventArgs e) => SaveFields();
    private void Slider_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || VolText == null || MicText == null || VolSlider == null || MicSlider == null) return;
        VolText.Text = (int)VolSlider.Value + "%"; MicText.Text = (int)MicSlider.Value + "%";
        SaveFields();
    }

    private void SaveFields()
    {
        if (_loading || Selected is not { } p) return;
        string? Id(ComboBox c) => (c.SelectedItem as DeviceChoice)?.Id;
        var play = Id(PlayCombo); var rec = Id(RecCombo); var comm = Id(CommCombo);
        int vol = (int)Math.Round(VolSlider.Value), mic = (int)Math.Round(MicSlider.Value);
        E.EditProfile(p.Id, x => { x.PlaybackDeviceId = play; x.RecordingDeviceId = rec; x.CommunicationDeviceId = comm; x.PlaybackVolume = vol; x.MicVolume = mic; }, raiseState: false);
        IconPreview.Data = IconArt.For(E.IconFor(p));     // "Automatic" depends on the playback device
    }

    private void Hotkey_Changed(HotkeyBinding? b)
    {
        if (_loading || Selected is not { } p) return;
        E.EditProfile(p.Id, x => x.Hotkey = b, hotkeysChanged: true);
        ShowHotkeyWarning(p);
    }
    private void HotkeyClear_Click(object s, RoutedEventArgs e) { HotkeyBox.Value = null; Hotkey_Changed(null); }

    private async void Apply_Click(object s, RoutedEventArgs e)
    {
        if (Selected is not { } p) return;
        var res = await Task.Run(() => E.SwitchProfile(p.Id, false));
        ApplyResult.Text = res.Ok ? Loc.T("profiles.applied") : Loc.T("profiles.appliedwarn") + "\n• " + string.Join("\n• ", res.Warnings);
        ApplyResult.SetResourceReference(TextBlock.ForegroundProperty, res.Ok ? "Accent" : "Danger");
    }

    private void Capture_Click(object s, RoutedEventArgs e)
    {
        if (Selected is not { } p) return;
        if (DarkDialog.Show(Loc.T("profiles.captureconfirm"), "Harmoni", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        E.UpdateProfileFromCurrent(p.Id); Reload();
    }

    // ---- per-app routing ----
    private void RefreshApps_Click(object s, RoutedEventArgs e)
    {
        var apps = AppRouting.ListCandidateApps(); AppCombo.ItemsSource = apps; if (apps.Count > 0) AppCombo.SelectedIndex = 0;
    }
    private void AddRoute_Click(object s, RoutedEventArgs e)
    {
        if (Selected is not { } p || AppCombo.SelectedItem is not string app) return;
        var play = (RoutePlay.SelectedItem as DeviceChoice)?.Id; var rec = (RouteRec.SelectedItem as DeviceChoice)?.Id;
        if (play == null && rec == null) return;
        E.EditProfile(p.Id, x => { x.AppRoutes.RemoveAll(r => r.Process.Equals(app, StringComparison.OrdinalIgnoreCase)); x.AppRoutes.Add(new AppRoute { Process = app, PlaybackDeviceId = play, RecordingDeviceId = rec }); });
        Reload();
    }
    private void RemoveRoute_Click(object s, RoutedEventArgs e)
    {
        if (Selected is not { } p || RouteList.SelectedItem is not ListBoxItem it || it.Tag is not AppRoute r) return;
        E.EditProfile(p.Id, x => x.AppRoutes.RemoveAll(q => q.Process == r.Process)); Reload();
    }
    private void ApplyRoutes_Click(object s, RoutedEventArgs e)
    {
        if (Selected is not { } p || E.Routing is not { Supported: true } r) return;
        int n = r.Apply(p.AppRoutes);
        DarkDialog.Show(n > 0 ? Loc.F("routes.applied", n) : Loc.T("routes.noneRunning"), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Information);
    }
    private void ClearRoutes_Click(object s, RoutedEventArgs e)
    {
        if (E.Routing is not { Supported: true } r) return;
        if (DarkDialog.Show(Loc.T("routes.clearconfirm"), "Harmoni", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        DarkDialog.Show(r.ClearAll() ? Loc.T("routes.cleared") : Loc.T("routes.clearfailed"), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
