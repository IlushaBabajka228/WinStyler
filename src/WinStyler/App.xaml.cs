using System.Security.AccessControl;
using System.Security.Principal;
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
    private const string ExitEvent = "WinStyler.Exit";

    private Mutex? _mutex;
    private EventWaitHandle? _openSettings;
    private EventWaitHandle? _exit;

    /// <summary>Это основная копия WinStyler (а не повторный запуск, который лишь передаёт просьбу).</summary>
    private bool _primary;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // --optimizer-mock [страница] [light|dark] — оптимизатор на выдуманной Windows: отдельное окно, Dock и настройки не участвуют.
        int mi = Array.IndexOf(e.Args, "--optimizer-mock");
        if (mi >= 0)
        {
            Core.Localization.L.Init(e.Args.Contains("en") ? "en" : SettingsStore.PeekLanguage());
            if (e.Args.Contains("light")) SettingsStore.Current.Appearance.Theme = ThemeMode.Light;
            if (e.Args.Contains("dark")) SettingsStore.Current.Appearance.Theme = ThemeMode.Dark;
            ThemeManager.Apply();
            SettingsUi.Optimizer.OptimizerHub.UseMock();
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            var test = new SettingsUi.SettingsWindow(onlyOptimizer: true);
            test.Show();
            if (e.Args.FirstOrDefault(a => a.StartsWith("optimizer")) is { } page) test.Navigate(page);
            return;
        }

        // --migrate [--autostart] — запускает установщик от имени пользователя: убрать старую копию, включить автозапуск и закрыться.
        if (e.Args.Contains("--migrate"))
        {
            Core.Platform.OldInstall.Migrate();
            if (e.Args.Contains("--autostart")) Core.Platform.AutoStart.Set(true);
            Shutdown();
            return;
        }

        // Перезапуск (например, после смены языка): ждём, пока старая копия закроется и вернёт панель задач.
        int ai = Array.IndexOf(e.Args, "--after");
        if (ai >= 0 && ai + 1 < e.Args.Length && int.TryParse(e.Args[ai + 1], out int oldPid))
        {
            try { System.Diagnostics.Process.GetProcessById(oldPid).WaitForExit(10000); } catch { /* уже закрылась */ }
        }

        Core.Localization.L.Init(SettingsStore.PeekLanguage());
        bool wantSettings = e.Args.Contains("--settings");
        // --settings [страница] — открыть настройки сразу на нужной странице (dock, menubar, start…).
        int si = Array.IndexOf(e.Args, "--settings");
        string settingsPage = si >= 0 && si + 1 < e.Args.Length && !e.Args[si + 1].StartsWith("--") ? e.Args[si + 1] : "";
        // --exit — закрыть работающую копию (так делает установщик перед обновлением и удалением).
        bool wantExit = e.Args.Contains("--exit");
        // --start / --spotlight — открыть «Пуск» или поиск (можно повесить на ярлык или кнопку мыши).
        bool wantStart = e.Args.Contains("--start");
        bool wantSpotlight = e.Args.Contains("--spotlight");
        // --cleaner — открыть «Очистку диска».
        bool wantCleaner = e.Args.Contains("--cleaner");
        // --finder [папка] — открыть Проводник WinStyler.
        int fi = Array.IndexOf(e.Args, "--finder");
        string? finderRequest = fi < 0 ? null : fi + 1 < e.Args.Length ? e.Args[fi + 1] : "";

        // Старая копия осталась (установку прервали) — убираем её до запуска, чтобы две не спорили за панель задач и помощника.
        if (!wantExit && Core.Platform.OldInstall.Exists()) Core.Platform.OldInstall.Migrate();

        // Установщик может работать под другой учётной записью (администратора) — ему разрешаем только видеть «замок» и просить закрыться.
        var user = WindowsIdentity.GetCurrent().User!;
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var lockAccess = new MutexSecurity();
        lockAccess.AddAccessRule(new MutexAccessRule(user, MutexRights.FullControl, AccessControlType.Allow));
        lockAccess.AddAccessRule(new MutexAccessRule(admins, MutexRights.Synchronize, AccessControlType.Allow));
        _mutex = MutexAcl.Create(true, MutexName, out bool first, lockAccess);
        if (!first)
        {
            // Уже запущено — передаём просьбу работающей копии: открыть Проводник или настройки.
            try
            {
                System.IO.File.WriteAllText(RequestFile, wantExit ? "exit" : wantStart ? "start" : wantSpotlight ? "spotlight" : wantCleaner ? "cleaner"
                    : finderRequest != null ? "finder|" + finderRequest : "settings|" + settingsPage);
                using var ev = EventWaitHandle.OpenExisting(OpenSettingsEvent);
                ev.Set();
            }
            catch { /* старая версия без события */ }
            Shutdown();
            return;
        }
        if (wantExit)
        {
            // Закрывать нечего — и запускаться не надо.
            _mutex.ReleaseMutex();
            Shutdown();
            return;
        }
        _primary = true;

        _openSettings = new EventWaitHandle(false, EventResetMode.AutoReset, OpenSettingsEvent);
        var waiter = new Thread(() =>
        {
            while (_openSettings.WaitOne())
                Dispatcher.BeginInvoke(HandleRequest);
        }) { IsBackground = true, Name = "OpenSettingsListener" };
        waiter.Start();

        // Отдельное событие «закройся» для установщика: он работает с правами администратора и не должен писать файлы в папку пользователя.
        var exitAccess = new EventWaitHandleSecurity();
        exitAccess.AddAccessRule(new EventWaitHandleAccessRule(user, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        exitAccess.AddAccessRule(new EventWaitHandleAccessRule(admins, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, AccessControlType.Allow));
        _exit = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, ExitEvent, out _, exitAccess);
        new Thread(() => { _exit.WaitOne(); Dispatcher.BeginInvoke(Shell.Exit); }) { IsBackground = true, Name = "ExitListener" }.Start();

        DispatcherUnhandledException += OnCrash;
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Shell.EmergencyCleanup();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shell.EmergencyCleanup();
        SessionEnding += (_, _) => Shell.EmergencyCleanup();

        Shell.Start();
        if (wantSettings || SettingsStore.IsFirstRun) Shell.OpenSettings(settingsPage.Length > 0 ? settingsPage : null);
        if (finderRequest != null) Modules.Finder.Finder.Open(finderRequest.Length > 0 ? finderRequest : null);
        if (wantCleaner) Modules.Cleaner.CleanerWindow.ShowSingle();
    }

    /// <summary>Перезапустить WinStyler (новая копия дождётся закрытия этой).</summary>
    public static void Restart()
    {
        SettingsStore.Save();
        var exe = Environment.ProcessPath!;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, $"--after {Environment.ProcessId} --settings") { UseShellExecute = false });
        Shell.Exit();
    }

    private static string RequestFile => System.IO.Path.Combine(SettingsStore.Dir, "request.txt");

    /// <summary>Просьба от повторного запуска WinStyler.exe.</summary>
    private static void HandleRequest()
    {
        string request = "settings";
        try
        {
            if (System.IO.File.Exists(RequestFile))
            {
                request = System.IO.File.ReadAllText(RequestFile);
                System.IO.File.Delete(RequestFile);
            }
        }
        catch { /* ignore */ }

        if (request == "exit")
        {
            Shell.Exit();
            return;
        }
        if (request == "start") Modules.Launcher.Launcher.ToggleStart();
        else if (request == "spotlight") Modules.Launcher.Launcher.ToggleSpotlight();
        else if (request == "cleaner") Modules.Cleaner.CleanerWindow.ShowSingle();
        else if (request.StartsWith("finder|"))
        {
            string path = request["finder|".Length..];
            Modules.Finder.Finder.Open(path.Length > 0 ? path : null);
        }
        else Shell.OpenSettings(request.StartsWith("settings|") && request.Length > "settings|".Length ? request["settings|".Length..] : null);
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
        // Повторный запуск настроек не загружал — ему нельзя ни сохранять их, ни трогать панель задач,
        // иначе он затрёт настройки основной копии значениями по умолчанию.
        if (_primary) Shell.EmergencyCleanup();
        _openSettings?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
