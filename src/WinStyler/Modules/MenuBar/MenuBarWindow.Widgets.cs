using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Media.Control;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using WinStyler.Modules.Actions;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.MenuBar;

/// <summary>Виджеты строки меню (музыка, CPU, память, сеть, диск) и свои кнопки.</summary>
public partial class MenuBarWindow
{
    private readonly DispatcherTimer _widgetTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private TextBlock? _cpuText, _ramText, _netText, _diskText, _musicText, _musicGlyph;
    private Button? _musicButton;
    private string _widgetKey = "";

    private void BuildWidgets()
    {
        // Пересобираем, только если набор виджетов или кнопок поменялся.
        string key = string.Join("|", M.WidgetNowPlaying, M.WidgetCpu, M.WidgetRam, M.WidgetNetSpeed, M.WidgetDisk,
            string.Join(";", M.Actions.Select(a => $"{a.Title}/{a.Label}/{a.Target}/{a.Hotkey}/{a.ShowInMenuBar}")));
        if (key == _widgetKey) return;
        _widgetKey = key;

        ActionsPanel.Children.Clear();
        foreach (var a in M.Actions.Where(a => a.ShowInMenuBar && a.Target.Length > 0))
        {
            var action = a;
            var b = WidgetButton(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(a.Label) ? a.Title : a.Label,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI Emoji, Segoe UI Symbol"),
                FontSize = 13.5,
            }, a.Title + (a.Hotkey.Length > 0 ? $"  ({a.Hotkey})" : ""));
            b.Click += (_, _) => ActionRunner.Run(action);
            ActionsPanel.Children.Add(b);
        }

        WidgetsPanel.Children.Clear();
        _cpuText = _ramText = _netText = _diskText = _musicText = null;
        _musicButton = null;

        if (M.WidgetNowPlaying)
        {
            _musicGlyph = new TextBlock { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            _musicText = new TextBlock { MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(_musicGlyph);
            sp.Children.Add(_musicText);
            _musicButton = WidgetButton(sp, L.T("Сейчас играет"));
            _musicButton.Visibility = Visibility.Collapsed;
            Wire(_musicButton, (_, _) => ShowMusicMenu());
            WidgetsPanel.Children.Add(_musicButton);
            _ = InitMediaAsync();
        }
        if (M.WidgetCpu) WidgetsPanel.Children.Add(StatWidget("", L.T("Процессор — открыть Диспетчер задач"), out _cpuText, () => ShellActions.Open("taskmgr.exe")));
        if (M.WidgetRam) WidgetsPanel.Children.Add(StatWidget("", L.T("Память — открыть Диспетчер задач"), out _ramText, () => ShellActions.Open("taskmgr.exe")));
        if (M.WidgetNetSpeed) WidgetsPanel.Children.Add(StatWidget("", L.T("Скорость сети (загрузка / отдача)"), out _netText, () => ShellActions.Open("ms-settings:datausage")));
        if (M.WidgetDisk) WidgetsPanel.Children.Add(StatWidget("", L.T("Свободно на системном диске"), out _diskText, () => Finder.Finder.Open(Finder.Places.Computer)));

        bool any = _cpuText != null || _ramText != null || _netText != null || _diskText != null;
        if (any)
        {
            if (!_widgetTimer.IsEnabled)
            {
                _widgetTimer.Tick -= WidgetTick;
                _widgetTimer.Tick += WidgetTick;
                _widgetTimer.Start();
            }
            WidgetTick(null, EventArgs.Empty);
        }
        else _widgetTimer.Stop();
    }

    private Button WidgetButton(UIElement content, string tip) => new()
    {
        Style = (Style)FindResource("MenuBarItem"),
        Content = content,
        ToolTip = tip,
        Padding = new Thickness(7, 0, 7, 0),
    };

    private Button StatWidget(string glyph, string tip, out TextBlock text, Action click)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0), Opacity = 0.85 });
        text = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        sp.Children.Add(text);
        var b = WidgetButton(sp, tip);
        b.Click += (_, _) => click();
        return b;
    }

    // ----- Цифры -----

    private long _idle, _kernel, _user;
    private long _rx, _tx;
    private DateTime _netAt;

    private void WidgetTick(object? sender, EventArgs e)
    {
        if (_cpuText != null && GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long di = idle - _idle, dt = kernel - _kernel + user - _user;
            if (_idle != 0 && dt > 0) _cpuText.Text = $"{Math.Clamp(100 - di * 100 / dt, 0, 100),2}%";
            (_idle, _kernel, _user) = (idle, kernel, user);
        }
        if (_ramText != null)
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref m)) _ramText.Text = $"{m.dwMemoryLoad}%";
        }
        if (_netText != null)
        {
            long rx = 0, tx = 0;
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    var s = ni.GetIPStatistics();
                    rx += s.BytesReceived;
                    tx += s.BytesSent;
                }
            }
            catch { /* ignore */ }
            var now = DateTime.Now;
            double sec = (now - _netAt).TotalSeconds;
            if (_rx != 0 && sec > 0.2)
                _netText.Text = $"↓{Speed((rx - _rx) / sec)} ↑{Speed((tx - _tx) / sec)}";
            (_rx, _tx, _netAt) = (rx, tx, now);
        }
        if (_diskText != null)
        {
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
                _diskText.Text = FileOperations.FormatSize(d.AvailableFreeSpace);
            }
            catch { /* ignore */ }
        }
    }

    private static string Speed(double bps) =>
        bps >= 1024 * 1024 ? L.F("{0:0.0} МБ/с", bps / 1024 / 1024) : L.F("{0:0} КБ/с", Math.Max(0, bps) / 1024);

    // ----- Музыка -----

    private GlobalSystemMediaTransportControlsSessionManager? _media;
    private GlobalSystemMediaTransportControlsSession? _session;

    private async Task InitMediaAsync()
    {
        try
        {
            if (_media == null)
            {
                _media = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _media.CurrentSessionChanged += (_, _) => Dispatcher.BeginInvoke(HookSession);
            }
            HookSession();
        }
        catch { /* медиа-API недоступен — виджет просто не появится */ }
    }

    private void HookSession()
    {
        var s = _media?.GetCurrentSession();
        if (s != _session)
        {
            if (_session != null)
            {
                _session.MediaPropertiesChanged -= OnMediaChanged;
                _session.PlaybackInfoChanged -= OnMediaChanged;
            }
            _session = s;
            if (s != null)
            {
                s.MediaPropertiesChanged += OnMediaChanged;
                s.PlaybackInfoChanged += OnMediaChanged;
            }
        }
        _ = UpdateMusicAsync();
    }

    private void OnMediaChanged(GlobalSystemMediaTransportControlsSession sender, object args) =>
        Dispatcher.BeginInvoke(() => _ = UpdateMusicAsync());

    private string _musicTitle = "", _musicArtist = "";

    private async Task UpdateMusicAsync()
    {
        if (_musicButton == null || _musicText == null || _musicGlyph == null) return;
        var s = _session;
        if (s == null)
        {
            _musicButton.Visibility = Visibility.Collapsed;
            return;
        }
        try
        {
            var props = await s.TryGetMediaPropertiesAsync();
            var playing = s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            _musicTitle = props?.Title ?? "";
            _musicArtist = props?.Artist ?? "";
            if (_musicTitle.Length == 0)
            {
                _musicButton.Visibility = Visibility.Collapsed;
                return;
            }
            _musicGlyph.Text = playing ? "" : "";
            _musicText.Text = _musicArtist.Length > 0 ? $"{_musicArtist} — {_musicTitle}" : _musicTitle;
            _musicButton.Opacity = playing ? 1 : 0.7;
            _musicButton.Visibility = Visibility.Visible;
        }
        catch
        {
            _musicButton.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowMusicMenu()
    {
        if (_musicButton == null) return;
        ToggleMenu(_musicButton, () =>
        {
            var s = _session;
            bool playing = s?.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var m = new MacMenu();
            m.Header(_musicArtist.Length > 0 ? $"{_musicTitle} · {_musicArtist}" : _musicTitle);
            m.Item(playing ? L.T("Пауза") : L.T("Воспроизвести"), () => _ = s?.TryTogglePlayPauseAsync());
            m.Item(L.T("Следующий трек"), () => _ = s?.TrySkipNextAsync());
            m.Item(L.T("Предыдущий трек"), () => _ = s?.TrySkipPreviousAsync());
            return m;
        });
    }

    // ----- Win32 -----

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
}
