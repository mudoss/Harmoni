using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Harmoni.Core;

namespace Harmoni.App;

public partial class AudioPage : UserControl, IPage
{
    private static readonly string[] Labels = { "32", "64", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };
    private readonly List<Slider> _sliders = new();
    private readonly List<TextBlock> _values = new();
    private bool _loading = true;

    public AudioPage()
    {
        InitializeComponent();
        BuildEq(); BuildScale();
        _loading = false;
        Loc.Instance.PropertyChanged += (_, _) => { if (IsVisible) Reload(); };
    }

    private static HarmoniEngine E => App.Engine;

    private void BuildEq()
    {
        for (int i = 0; i < 10; i++)
        {
            int band = i;
            var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var val = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6), MinHeight = 18, FontSize = 12 };
            var sl = new Slider { Style = (Style)FindResource("EqSlider"), SmallChange = 0.5, LargeChange = 1, TickFrequency = 0.5, IsSnapToTickEnabled = true, HorizontalAlignment = HorizontalAlignment.Center };
            sl.ValueChanged += (_, e) =>
            {
                val.Text = Fmt(e.NewValue);
                if (!_loading) E.UpdateActive(p => p.Eq.Gains[band] = e.NewValue);
            };
            sl.MouseDoubleClick += (_, _) => sl.Value = 0;                              // double-click resets one band
            sl.PreviewMouseWheel += (_, e) => { sl.Value = Math.Clamp(sl.Value + (e.Delta > 0 ? 0.5 : -0.5), -12, 12); e.Handled = true; };
            var lab = new TextBlock { Text = Labels[i], HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0), FontWeight = FontWeights.SemiBold };
            var hz = new TextBlock { Text = "Hz", HorizontalAlignment = HorizontalAlignment.Center, FontSize = 10, Style = (Style)FindResource("Dim") };
            col.Children.Add(val); col.Children.Add(sl); col.Children.Add(lab); col.Children.Add(hz);
            Bands.Children.Add(col); _sliders.Add(sl); _values.Add(val);
        }
    }

    private bool? _scaleRounded;
    private void BuildScale()
    {
        // dB scale aligned with the slider rail (travel is the height minus the knob: 8 px pill or 20 px circle)
        Scale.Children.Clear(); _scaleRounded = ThemeManager.IsRounded;
        double h = 160, pad = ThemeManager.IsRounded ? 10 : 4, usable = h - 2 * pad;
        for (int k = 0; k <= 4; k++)
        {
            int db = 12 - k * 6;
            var t = new TextBlock { Text = db > 0 ? "+" + db : db.ToString(CultureInfo.InvariantCulture), FontSize = 11, Width = 40, TextAlignment = TextAlignment.Right };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            Canvas.SetLeft(t, 0); Canvas.SetTop(t, pad + usable * k / 4.0 - 8);
            Scale.Children.Add(t);
        }
    }

    private static string Fmt(double v) => v.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture);

    public void Reload()
    {
        if (_scaleRounded != ThemeManager.IsRounded) BuildScale();   // the knob size depends on the chosen Windows style
        _loading = true;
        try
        {
            var p = E.Active;
            ProfileLine.Text = Loc.F("audio.profileline", p.Name);
            EqSwitch.IsChecked = p.Eq.Enabled;
            for (int i = 0; i < 10; i++) { _sliders[i].Value = p.Eq.Gains[i]; _values[i].Text = Fmt(p.Eq.Gains[i]); }
            FullProtect.IsChecked = E.Settings.FullProtection;
            SurSwitch.IsChecked = p.Surround.Enabled;
            LevSwitch.IsChecked = p.Leveler.Enabled;
            ShowApo();
            FxErrorText.Text = E.LastFxError != null ? Loc.F("apo.fxerror", E.LastFxError) : "";
            if (App.Runtime != null) ShowRuntime(App.Runtime);
        }
        finally { _loading = false; }
    }

    private void ShowApo()
    {
        var a = App.Apo;
        if (a == null) { ApoState.Text = Loc.T("status.checking"); ApoDetail.Text = ""; TestBtn.IsEnabled = false; AltBtn.IsEnabled = false; InstallBtn.IsEnabled = false; RemoveBtn.IsEnabled = false; return; }
        ApoState.Text = a.Active ? Loc.T("apo.state.active") : Loc.T(a.ToolFound ? "apo.state.inactive" : "apo.state.missing");
        ApoState.SetResourceReference(TextBlock.ForegroundProperty, a.Active ? "Accent" : "Danger");
        ApoDetail.Text = a.Active ? Loc.F("apo.detail.active", a.Attached, a.Devices) : Loc.T("apo.detail.inactive");
        TestBtn.IsEnabled = a.Active; AltBtn.IsEnabled = a.ToolFound; InstallBtn.IsEnabled = a.ToolFound; RemoveBtn.IsEnabled = a.ToolFound && (a.Registered || a.Attached > 0);
        InstallBtn.Content = Loc.T(a.Active ? "apo.reinstall" : "apo.install");
    }

    private static string VerdictText(ApoRuntime r) => r.Verdict switch
    {
        ApoVerdict.Working => Loc.F("apo.verdict.ok", r.ProcessBlocks, r.ParamsSeq),
        ApoVerdict.NotLoaded => Loc.T("apo.verdict.notloaded"),
        ApoVerdict.LockFailed => Loc.T("apo.verdict.lockfailed"),
        ApoVerdict.FormatRejected => Loc.T("apo.verdict.format"),
        ApoVerdict.NoAudioYet => Loc.T("apo.verdict.noaudio"),
        ApoVerdict.SettingsUnreadable => Loc.F("apo.verdict.unreadable", "0x" + r.ParamsError.ToString("X")),
        _ => Loc.T("apo.verdict.nosettings"),
    };

    private void ShowRuntime(ApoRuntime r)
    {
        RuntimeText.Text = VerdictText(r);
        RuntimeText.SetResourceReference(TextBlock.ForegroundProperty, r.Verdict == ApoVerdict.Working ? "Accent" : "Danger");
    }

    private async void Test_Click(object s, RoutedEventArgs e)
    {
        TestBtn.IsEnabled = false;
        RuntimeText.Text = Loc.T("apo.testing"); RuntimeText.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        E.UpdateActive(_ => { });                 // make sure the newest settings are in the hand-off file
        await Task.Delay(350);                    // 40 ms publish delay + the processor's polling interval
        var r = await Task.Run(ApoSelfTest.Run);
        App.Runtime = r; ShowRuntime(r);
        TestBtn.IsEnabled = App.Apo?.Active == true;
    }

    private void EqSwitch_Click(object s, RoutedEventArgs e) { if (!_loading) E.UpdateActive(p => p.Eq.Enabled = EqSwitch.IsChecked == true); }
    private void Reset_Click(object s, RoutedEventArgs e) { E.UpdateActive(p => Array.Clear(p.Eq.Gains)); Reload(); }
    private void FullProtect_Click(object s, RoutedEventArgs e) { if (!_loading) E.SetFullProtection(FullProtect.IsChecked == true); }
    private void SurSwitch_Click(object s, RoutedEventArgs e) { if (!_loading) E.UpdateActive(p => p.Surround.Enabled = SurSwitch.IsChecked == true); }
    private void LevSwitch_Click(object s, RoutedEventArgs e) { if (!_loading) E.UpdateActive(p => p.Leveler.Enabled = LevSwitch.IsChecked == true); }

    private async void Install_Click(object s, RoutedEventArgs e)
    {
        if (DarkDialog.Show(Loc.T("apo.confirm.install"), "Harmoni", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        await RunSetup(true);
    }

    private async void Alt_Click(object s, RoutedEventArgs e)
    {
        if (DarkDialog.Show(Loc.T("apo.confirm.alt"), "Harmoni", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await RunSetup(true, legacyGfx: true);
    }

    private async void Remove_Click(object s, RoutedEventArgs e)
    {
        if (DarkDialog.Show(Loc.T("apo.confirm.remove"), "Harmoni", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await RunSetup(false);
    }

    private async Task RunSetup(bool install, bool legacyGfx = false)
    {
        InstallBtn.IsEnabled = false; AltBtn.IsEnabled = false; RemoveBtn.IsEnabled = false; ApoState.Text = Loc.T("apo.working");
        var (ok, msg) = await Task.Run(() => App.Installer.Run(install, legacyGfx));
        App.RefreshApoStatus();
        if (ok) DarkDialog.Show(Loc.T(!install ? "apo.done.remove" : legacyGfx ? "apo.done.alt" : "apo.done.install"), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Information);
        else if (msg == "cancelled") DarkDialog.Show(Loc.T("apo.cancelled"), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Information);
        else DarkDialog.Show(Loc.F("apo.failed", msg), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Warning);
        if (install) E.UpdateActive(_ => { });       // publish the current profile's settings to the freshly installed processor
        ShowApo();
    }
}
