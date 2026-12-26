using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Harmoni.Core;
using WF = System.Windows.Forms;

namespace Harmoni.App;

/// <summary>Notification-area icon: open window, switch profile/devices, exit. Works while the window is closed.</summary>
public sealed class TrayManager : IDisposable
{
    private readonly WF.NotifyIcon _icon;
    private readonly WF.ContextMenuStrip _menu = new();
    private bool _disposed;

    public TrayManager()
    {
        Icon ico;
        var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Harmoni.ico"));
        using (var s = res.Stream) ico = new Icon(s, SystemInformation16());
        _icon = new WF.NotifyIcon { Icon = ico, Text = "Harmoni", Visible = true, ContextMenuStrip = _menu };
        _menu.Opening += (_, e) => { Rebuild(); e.Cancel = false; };   // an empty menu arrives pre-cancelled
        // a click (and so also a double-click) simply opens the main window
        _icon.MouseClick += (_, e) => { try { if (e.Button == WF.MouseButtons.Left) App.Instance.ShowMain(); } catch (Exception ex) { Log.Error("Tray click", ex); } };
        App.Engine.StateChanged += UpdateTooltip;
        UpdateTooltip();
        Rebuild();      // filled before the first right-click so it opens at the right size and place
    }

    private static System.Drawing.Size SystemInformation16() => WF.SystemInformation.SmallIconSize;

    private void UpdateTooltip()
    {
        if (_disposed) return;
        var t = "Harmoni - " + App.Engine.Active.Name;
        _icon.Text = t.Length > 63 ? t.Substring(0, 63) : t;     // NotifyIcon text limit
    }


    private void Rebuild()
    {
        WF.ToolStripManager.Renderer = new ThemedMenuRenderer(ThemeManager.IsDark, ThemeManager.IsRounded);
        _menu.Renderer = WF.ToolStripManager.Renderer;
        _menu.Items.Clear();
        var e = App.Engine;
        _menu.Items.Add(Item(Loc.T("tray.open"), () => App.Instance.ShowMain(), bold: true));
        _menu.Items.Add(new WF.ToolStripSeparator());

        var prof = new WF.ToolStripMenuItem(Loc.T("tray.profiles"));
        foreach (var p in e.Profiles.ToList())
        {
            var id = p.Id; var label = p.Name + (p.Hotkey != null ? "    " + p.Hotkey : "");
            var it = new WF.ToolStripMenuItem(label) { Checked = p.Id == e.Active.Id };
            it.Click += (_, _) => Task.Run(() => e.SwitchProfile(id));
            prof.DropDownItems.Add(it);
        }
        _menu.Items.Add(prof);

        _menu.Items.Add(DeviceMenu(Loc.T("tray.playback"), false));
        _menu.Items.Add(DeviceMenu(Loc.T("tray.recording"), true));

        _menu.Items.Add(new WF.ToolStripSeparator());
        _menu.Items.Add(Item(Loc.T("tray.exit"), () => App.Instance.ExitApp()));
    }

    private WF.ToolStripMenuItem DeviceMenu(string title, bool capture)
    {
        var menu = new WF.ToolStripMenuItem(title);
        var e = App.Engine; var def = e.Audio.GetDefaultId(capture);
        var devices = e.Audio.GetDevices(capture);
        if (devices.Count == 0) { menu.DropDownItems.Add(new WF.ToolStripMenuItem(Loc.T("tray.nodevices")) { Enabled = false }); return menu; }
        foreach (var d in devices)
        {
            var id = d.Id; var it = new WF.ToolStripMenuItem(d.Name) { Checked = id == def };
            it.Click += (_, _) => Task.Run(() => { if (e.SetDefaultFromUi(capture, id)) { } });
            menu.DropDownItems.Add(it);
        }
        return menu;
    }

    private static WF.ToolStripMenuItem Item(string text, Action a, bool bold = false)
    {
        var it = new WF.ToolStripMenuItem(text);
        if (bold) it.Font = new Font(it.Font, System.Drawing.FontStyle.Bold);
        it.Click += (_, _) => a();
        return it;
    }

    public void Dispose()
    {
        _disposed = true;
        _icon.Visible = false; _icon.Dispose(); _menu.Dispose();
    }
}
