using System.IO;
using System.Windows;
using System.Windows.Threading;
using WinStyler.Dock.Models;

namespace WinStyler.Dock;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private MainWindow? _dock;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Не даём запустить второй док одновременно.
        _singleInstance = new Mutex(true, "WinStyler.Dock.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, _) => _dock?.Cleanup();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _dock?.Cleanup();

        base.OnStartup(e);
        _dock = new MainWindow();
        _dock.Closed += (_, _) => Shutdown(); // закрыли док — выходим (и возвращаем панель задач)
        _dock.Show();
        if (e.Args.Contains("--settings")) _dock.OpenSettings();
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Ошибка не должна ронять док (и оставлять систему без панели задач).
        try
        {
            Directory.CreateDirectory(DockSettings.Dir);
            File.AppendAllText(Path.Combine(DockSettings.Dir, "errors.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n");
        }
        catch
        {
            // ignore
        }
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _dock?.Cleanup();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
