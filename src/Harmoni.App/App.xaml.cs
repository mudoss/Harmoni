using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Harmoni.Core;

namespace Harmoni.App;

public partial class App : Application
{
    public static App Instance { get; private set; } = null!;
    public static HarmoniEngine Engine { get; private set; } = null!;
    public static ApoInstaller Installer { get; private set; } = null!;
    public static ApoStatus? Apo { get; private set; }
    public static string? ProbeText { get; set; }              // report of the last administrator deep check
    public static ApoRuntime? Runtime { get; set; }          // result of the last "Test now"
    public static event Action? ApoChanged;

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private AudioDeviceManager? _audio;
    private HotkeyService? _hotkeys;
    private AppRouting? _routing;
    private TrayManager? _tray;
    private ToastWindow? _toast;
    private MainWindow? _main;
    private DispatcherTimer? _maintenance;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Instance = this;
        Log.Init();
        System.Windows.Forms.Application.SetUnhandledExceptionMode(System.Windows.Forms.UnhandledExceptionMode.CatchException);
        System.Windows.Forms.Application.ThreadException += (_, a) => Log.Error("Unhandled tray/UI exception", a.Exception);
        DispatcherUnhandledException += (_, a) => { Log.Error("Unhandled UI exception", a.Exception); a.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Error("Unhandled exception", a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { Log.Error("Unobserved task exception", a.Exception); a.SetObserved(); };

        // single instance: a second launch just brings the first one forward
        _mutex = new Mutex(true, "Harmoni.SingleInstance.Mutex", out bool first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting("Harmoni.ShowWindow").Set(); } catch { }
            Shutdown(); return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Harmoni.ShowWindow");
        new Thread(() => { while (_showEvent.WaitOne()) { if (_exiting) return; Dispatcher.BeginInvoke(new Action(ShowMain)); } }) { IsBackground = true }.Start();

        try
        {
            Log.Info($"Harmoni {Assembly.GetExecutingAssembly().GetName().Version} starting on Windows {Environment.OSVersion.Version}");
            _audio = new AudioDeviceManager();
            _hotkeys = new HotkeyService();
            _routing = new AppRouting();
            Installer = new ApoInstaller(LocateApoFiles);
            Engine = new HarmoniEngine(_audio, new ConfigStore(), new ApoParamsWriter(), _hotkeys, _routing, new DispatcherSynchronizationContext(Dispatcher));
            Engine.AddBuiltInProfiles();
            Engine.ApoActive = () => Apo == null || Apo.Active;
        }
        catch (Exception ex)
        {
            Log.Error("Startup failed", ex);
            MessageBox.Show("Harmoni could not start: " + ex.Message + "\n\nSee " + Log.Directory, "Harmoni", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(); return;
        }

        if (Engine.Settings.StartWithWindows) StartupManager.Set(true, Environment.ProcessPath ?? "");   // keeps the entry valid if the EXE was moved
        ThemeManager.Apply(Engine.Settings);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(new Action(() => ThemeManager.Apply(Engine.Settings)));

        _toast = new ToastWindow();
        Engine.NoticeRaised += ShowToast;
        _hotkeys.Resumed += Engine.OnSystemResumed;
        _hotkeys.SessionUnlocked += Engine.OnSessionUnlocked;
        Engine.Start();

        _tray = new TrayManager();
        _maintenance = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _maintenance.Tick += (_, _) => Engine.MaintenanceTick();
        _maintenance.Start();

        bool background = e.Args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));
        if (!(background && Engine.Settings.StartMinimized)) ShowMain();
        RefreshApoStatus();
        Dispatcher.BeginInvoke(new Action(PreloadUi), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// A single-file EXE unpacks its libraries into the temp folder. WPF only loads some of them when the first window
    /// gets a handle, which can be hours into a tray-only session, and a temp cleaner may have removed them by then
    /// (FileNotFoundException when opening the window). Creating the window handles at startup loads them while they
    /// still exist; loaded files stay locked and cannot be cleaned away.
    /// </summary>
    private void PreloadUi()
    {
        try
        {
            if (_exiting) return;
            _main ??= new MainWindow();
            new System.Windows.Interop.WindowInteropHelper(_main).EnsureHandle();
            if (_toast != null) new System.Windows.Interop.WindowInteropHelper(_toast).EnsureHandle();
        }
        catch (Exception ex) { _main = null; Log.Warn("Preloading the windows: " + ex.Message); }
    }

    /// <summary>
    /// Shows a notification. If the banner window is broken (it can be created long before it is first shown, e.g. right
    /// after logon), the failure is logged in full and a fresh window takes over, so notifications keep working.
    /// </summary>
    private void ShowToast(Notice n)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try { (_toast ??= new ToastWindow()).ShowNotice(n, Engine.Settings.Notifications); return; }
            catch (Exception ex)
            {
                Log.Error(attempt == 0 ? "Showing a notification" : "Showing a notification (second try)", ex);
                try { _toast?.Close(); } catch { }
                _toast = null;
            }
        }
    }

    private static bool IsMissingFile(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex is System.IO.FileNotFoundException or System.IO.FileLoadException or System.IO.DirectoryNotFoundException) return true;
        return false;
    }

    /// <summary>Starts a fresh copy (which unpacks its files again) and quits this one.</summary>
    private void RestartApp()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            Log.Warn("Program files are missing from the temp folder; restarting Harmoni");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                $"/c ping -n 3 127.0.0.1 >nul & start \"\" \"{exe}\" --restarted") { CreateNoWindow = true, UseShellExecute = false });
            ExitApp();
        }
        catch (Exception ex) { Log.Error("Restart", ex); }
    }

    public void ShowMain()
    {
        if (_exiting || Engine == null) return;
        try
        {
            _main ??= new MainWindow();
            if (!_main.IsVisible) _main.Show();
            if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
            _main.Activate();
        }
        catch (Exception ex)
        {
            _main = null;
            Log.Error("Opening the main window", ex);
            if (IsMissingFile(ex) && !Environment.GetCommandLineArgs().Contains("--restarted")) { RestartApp(); return; }
            MessageBox.Show("Harmoni could not open its window: " + ex.Message + "\n\nSee " + Log.Directory, "Harmoni", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void NavigateTo(string page) { ShowMain(); _main?.Navigate(page); }

    /// <summary>Finds the native processor files: next to the EXE (installed) or extracted from the single-file EXE (portable).</summary>
    private static (string tool, string dll)? LocateApoFiles()
    {
        var dir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var tool = Path.Combine(dir, "HarmoniApoSetup.exe"); var dll = Path.Combine(dir, "HarmoniApo.dll");
        if (File.Exists(tool) && File.Exists(dll)) return (tool, dll);
        try
        {
            var ver = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1";
            var tmp = Path.Combine(Path.GetTempPath(), "HarmoniSetup-" + ver);
            Directory.CreateDirectory(tmp);
            var asm = Assembly.GetExecutingAssembly();
            foreach (var name in new[] { "HarmoniApoSetup.exe", "HarmoniApo.dll" })
            {
                using var s = asm.GetManifestResourceStream(name);
                if (s == null) return null;
                var target = Path.Combine(tmp, name);
                // always refresh: a rebuilt processor with the same file size must never be mistaken for the old one
                try { using var f = File.Create(target); s.CopyTo(f); }
                catch (IOException) when (File.Exists(target)) { /* in use by a running setup: keep the existing copy */ }
            }
            return (Path.Combine(tmp, "HarmoniApoSetup.exe"), Path.Combine(tmp, "HarmoniApo.dll"));
        }
        catch (Exception ex) { Log.Error("Extracting audio processor", ex); return null; }
    }

    public static void RefreshApoStatus()
    {
        Task.Run(() =>
        {
            var st = Installer.Status();
            Apo = st;
            Log.Info($"Processor status: tool={st.ToolFound} registered={st.Registered} protection-off={st.ProtectionDisabled} attached={st.Attached}/{st.Devices}");
            Instance.Dispatcher.BeginInvoke(new Action(() => ApoChanged?.Invoke()));
        });
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try { _maintenance?.Stop(); _tray?.Dispose(); Engine?.Dispose(); _hotkeys?.Dispose(); _audio?.Dispose(); _routing?.Dispose(); _showEvent?.Set(); }
        catch (Exception ex) { Log.Error("Shutdown", ex); }
        _main?.ForceClose();
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e) { try { Engine?.Flush(); } catch { } base.OnSessionEnding(e); }
}
