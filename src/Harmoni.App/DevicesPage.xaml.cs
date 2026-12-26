using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Harmoni.Core;

namespace Harmoni.App;

public partial class DevicesPage : UserControl, IPage
{
    private bool _loading = true;

    public DevicesPage()
    {
        InitializeComponent();
        _loading = false;
        HkPlay.HotkeyChanged += b => SetHotkey(s => s.HotkeyCyclePlayback = b);
        HkRec.HotkeyChanged += b => SetHotkey(s => s.HotkeyCycleRecording = b);
        Loc.Instance.PropertyChanged += (_, _) => { if (IsVisible) Reload(); };
    }

    private static HarmoniEngine E => App.Engine;

    private void SetHotkey(Action<AppSettings> set)
    {
        if (_loading) return;
        E.EditSettings(set, hotkeysChanged: true, raiseState: false);
        ShowWarn();
    }
    private void ClearPlay_Click(object s, RoutedEventArgs e) { HkPlay.Value = null; SetHotkey(x => x.HotkeyCyclePlayback = null); }
    private void ClearRec_Click(object s, RoutedEventArgs e) { HkRec.Value = null; SetHotkey(x => x.HotkeyCycleRecording = null); }
    private void ShowWarn() => HkWarn.Text = string.Join("\n", E.HotkeyProblems);

    public void Reload()
    {
        _loading = true;
        try
        {
            var st = E.Settings;
            HkPlay.Value = st.HotkeyCyclePlayback; HkRec.Value = st.HotkeyCycleRecording;
            ShowWarn();
            FillCycle(CyclePlay, false, st.CyclePlaybackIds); FillCycle(CycleRec, true, st.CycleRecordingIds);

            var mics = E.Audio.GetDevices(true).ToList();

        }
        finally { _loading = false; }
    }

    private void FillCycle(StackPanel panel, bool capture, List<string> selected)
    {
        panel.Children.Clear();
        var devs = E.Audio.GetDevices(capture);
        if (devs.Count == 0) { panel.Children.Add(new TextBlock { Text = Loc.T("tray.nodevices"), Style = (Style)FindResource("Dim") }); return; }
        foreach (var d in devs)
        {
            var cb = new CheckBox { Content = d.Name, Tag = d.Id, IsChecked = selected.Count == 0 || selected.Contains(d.Id) };
            cb.Click += (_, _) => SaveCycle(panel, capture);
            panel.Children.Add(cb);
        }
    }

    private void SaveCycle(StackPanel panel, bool capture)
    {
        if (_loading) return;
        var boxes = panel.Children.OfType<CheckBox>().ToList();
        var ids = boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList();
        if (ids.Count == boxes.Count || ids.Count == 0) ids.Clear();      // nothing or everything selected = cycle through all devices
        E.EditSettings(s => { if (capture) s.CycleRecordingIds = ids; else s.CyclePlaybackIds = ids; }, raiseState: false);
        if (ids.Count == 0) foreach (var b in boxes) b.IsChecked = true;
    }

}
