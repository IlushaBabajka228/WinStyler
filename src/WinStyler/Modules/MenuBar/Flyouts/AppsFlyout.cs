using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WinStyler.Core.Controls;
using WinStyler.Core.Icons;
using WinStyler.Core.Platform;
using static WinStyler.Core.Controls.FlyoutUi;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.MenuBar.Flyouts;

/// <summary>
/// Запущенные программы — открытые и работающие в фоне (то, что в Windows прячется
/// за стрелочкой в трее). Любую можно открыть или завершить.
/// </summary>
public sealed class AppsFlyout : FlyoutWindow
{
    private readonly StackPanel _list = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(3) };
    private int? _confirmPid;

    public AppsFlyout()
    {
        var root = new StackPanel { Width = 340 };
        root.Children.Add(Header(L.T("Запущенные программы")));
        root.Children.Add(new ScrollViewer
        {
            Content = _list,
            MaxHeight = 480,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        root.Children.Add(Divider());
        root.Children.Add(Link(L.T("Диспетчер задач…"), () => { ShellActions.Open("taskmgr.exe"); Close(); }));
        Body = root;

        _list.Children.Add(Row(null, L.T("Загрузка…")));
        _refresh.Tick += (_, _) => _ = LoadAsync();
        Closed += (_, _) => _refresh.Stop();
        _ = LoadAsync();
        _refresh.Start();
    }

    private async Task LoadAsync()
    {
        var groups = WindowWatcher.Groups;
        var apps = await Task.Run(() => ProcessService.Collect(groups));
        Render(apps);
    }

    private void Render(List<RunningAppInfo> apps)
    {
        _list.Children.Clear();

        var windowed = apps.Where(a => a.HasWindows).ToList();
        var background = apps.Where(a => !a.HasWindows).ToList();

        if (windowed.Count > 0)
        {
            _list.Children.Add(Section(L.T("Открытые")));
            foreach (var a in windowed) _list.Children.Add(AppRow(a));
        }
        if (background.Count > 0)
        {
            _list.Children.Add(Section(L.T("Работают в фоне")));
            foreach (var a in background) _list.Children.Add(AppRow(a));
        }
        if (apps.Count == 0) _list.Children.Add(Row(null, L.T("Нет запущенных программ")));
    }

    private UIElement AppRow(RunningAppInfo app)
    {
        UIElement icon = app.IconPath != null && IconLoader.LoadSmall(app.IconPath) is ImageSource src
            ? new Image { Source = src, Width = 22, Height = 22 }
            : Glyph("", 16);

        int key = app.Pids.FirstOrDefault();
        bool confirming = _confirmPid == key;

        UIElement right;
        if (confirming)
        {
            var kill = new Button { Content = L.T("Завершить"), Style = (Style)FindResource("MacButton"), FontSize = 12, Padding = new Thickness(10, 3, 10, 3), Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)), Foreground = Brushes.White };
            kill.Click += (_, e) =>
            {
                e.Handled = true;
                _confirmPid = null;
                if (app.HasWindows) app.Windows.ForEach(ShellActions.Close);
                else if (!ShellActions.Kill(app.Pids))
                    MessageBox.Show(L.F("Не удалось завершить «{0}». Возможно, нужны права администратора.", app.Name), "WinStyler");
                _ = Task.Delay(700).ContinueWith(_ => Dispatcher.BeginInvoke(() => _ = LoadAsync()));
            };
            right = kill;
        }
        else
        {
            var close = new Button { Content = Glyph("", 10), Style = (Style)FindResource("ListRow"), Padding = new Thickness(7), ToolTip = L.T("Завершить") };
            close.Click += (_, e) =>
            {
                e.Handled = true;
                _confirmPid = key; // сначала просим подтверждение
                _ = LoadAsync();
            };
            right = close;
        }

        string sub = (app.HasWindows ? L.F("Окон: {0} · ", app.Windows.Count) : "") + ProcessService.FormatMemory(app.MemoryBytes);
        return Row(icon, app.Name, sub, right, click: () =>
        {
            if (app.HasWindows)
            {
                ShellActions.FocusWindow(app.Windows[0]);
                Close();
            }
            else if (app.ExePath != null)
            {
                ShellActions.Open(app.ExePath); // многие трей-программы по повторному запуску показывают своё окно
                Close();
            }
        });
    }
}
