using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Harmoni.Core;

namespace Harmoni.App;

public partial class DiagnosticsPage : UserControl, IPage
{
    public DiagnosticsPage() { InitializeComponent(); }

    public void Reload()
    {
        try
        {
            var text = App.Engine.BuildDiagnostics(App.Apo, App.Runtime ?? ApoRuntime.Read());
            text += "\nSetup log (last lines):\n" + SetupLogTail();
            if (!string.IsNullOrEmpty(App.ProbeText)) text += "\nDeep check report:\n" + App.ProbeText;
            Out.Text = text;
        }
        catch (Exception ex) { Out.Text = "Diagnostics failed: " + ex.Message; }
    }

    private static string SetupLogTail()
    {
        try
        {
            var f = Path.Combine(Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData", "Harmoni", "setup.log");
            if (!File.Exists(f)) return "  (none)";
            var lines = File.ReadAllLines(f); var start = Math.Max(0, lines.Length - 40);
            return string.Join("\n", lines[start..]);
        }
        catch (Exception ex) { return "  (unreadable: " + ex.Message + ")"; }
    }

    private async void Deep_Click(object s, RoutedEventArgs e)
    {
        DeepBtn.IsEnabled = false; Out.Text = Loc.T("diag.deepcheck.running");
        var (ok, text) = await Task.Run(ApoSelfTest.RunDeepCheck);
        string message;
        if (!ok) message = text == "cancelled" ? Loc.T("apo.cancelled") : Loc.F("apo.failed", text);
        else
        {
            App.ProbeText = text;
            var d = DeepCheck.Parse(text);
            message = !d.ComOk ? Loc.F("deep.comfail", d.ComDetail) : d.Result switch
            {
                "loaded" => Loc.T("deep.loaded"), "notloaded" => Loc.T("deep.notloaded"), "protected" => Loc.T("deep.protected"), _ => Loc.T("deep.noaudiodg"),
            };
        }
        DeepBtn.IsEnabled = true; Reload();
        DarkDialog.Show(message, "Harmoni", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Refresh_Click(object s, RoutedEventArgs e) { App.RefreshApoStatus(); Reload(); }
    private void Copy_Click(object s, RoutedEventArgs e) { try { Clipboard.SetText(Out.Text); } catch (Exception ex) { Log.Warn("Clipboard: " + ex.Message); } }
    private void Logs_Click(object s, RoutedEventArgs e) => Open(Log.Directory);
    private void Setup_Click(object s, RoutedEventArgs e)
    {
        var f = Path.Combine(Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData", "Harmoni", "setup.log");
        if (File.Exists(f)) Open(f); else DarkDialog.Show(Loc.T("diag.nosetuplog"), "Harmoni", MessageBoxButton.OK, MessageBoxImage.Information);
    }
    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("Open " + path + ": " + ex.Message); }
    }
}
