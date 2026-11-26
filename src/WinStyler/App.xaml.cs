using System.Windows;
using System.Windows.Threading;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;

namespace WinStyler;

public partial class App : Application
{
    private const string MutexName = "WinStyler.SingleInstance";
    private const string OpenSettingsEvent = "WinStyler.OpenSettings";

    private Mutex? _mutex;
    private EventWaitHandle? _openSettings;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool wantSettings = e.Args.Contains("--settings");

        _mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            // Уже запущено — просим работающую копию открыть настройки.
            try
            {
                using var ev = EventWaitHandle.OpenExisting(OpenSettingsEvent);
                ev.Set();
            }
            catch { /* старая версия без события */ }
            Shutdown();
            return;
        }

        _openSettings = new EventWaitHandle(false, EventResetMode.AutoReset, OpenSettingsEvent);
        var waiter = new Thread(() =>
        {
            while (_openSettings.WaitOne())
                Dispatcher.BeginInvoke(() => Shell.OpenSettings());
        }) { IsBackground = true, Name = "OpenSettingsListener" };
        waiter.Start();

        DispatcherUnhandledException += OnCrash;
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Shell.EmergencyCleanup();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shell.EmergencyCleanup();
        SessionEnding += (_, _) => Shell.EmergencyCleanup();

        Shell.Start();
        if (wantSettings || SettingsStore.IsFirstRun) Shell.OpenSettings();
    }

    private void OnCrash(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Ошибка в одном месте не должна ронять Dock и оставлять Windows без панели задач.
        e.Handled = true;
        try
        {
            System.IO.File.AppendAllText(System.IO.Path.Combine(SettingsStore.Dir, "errors.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n");
        }
        catch { /* ignore */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Shell.EmergencyCleanup();
        _openSettings?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
