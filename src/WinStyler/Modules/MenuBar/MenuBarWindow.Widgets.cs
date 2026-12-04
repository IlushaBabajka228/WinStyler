using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.Windows.Shapes.Path;
using Shape = System.Windows.Shapes.Shape;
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
    private Button? _musicButton, _prevButton, _playButton, _nextButton;
    private Path? _playIcon;
    private Border? _musicCover;
    private StackPanel? _musicPanel;
    private string _widgetKey = "";

    private void BuildWidgets()
    {
        // Пересобираем, только если набор виджетов или кнопок поменялся.
        string key = string.Join("|", IsVertical, M.WidgetNowPlaying, M.NowPlayingButtons, M.NowPlayingCover, M.WidgetCpu, M.WidgetRam, M.WidgetNetSpeed, M.WidgetDisk,
            string.Join(";", M.Actions.Select(a => $"{a.Title}/{a.Label}/{a.Target}/{a.Hotkey}/{a.ShowInMenuBar}")));
        if (key == _widgetKey) return;
        _widgetKey = key;

        ActionsPanel.Children.Clear();
        foreach (var a in M.Actions.Where(a => a.ShowInMenuBar && a.Target.Length > 0))
        {
            var action = a;
            string label = string.IsNullOrWhiteSpace(a.Label) ? a.Title : a.Label;
            // В вертикальной строке слово поворачиваем, а значок (эмодзи, пара букв) оставляем прямо.
            var b = WidgetButton(new SidewaysBox(new TextBlock
            {
                Text = label,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI Emoji, Segoe UI Symbol"),
                FontSize = 13.5,
                MaxWidth = 200,
                TextTrimming = TextTrimming.CharacterEllipsis,
            }, IsVertical && new System.Globalization.StringInfo(label).LengthInTextElements > 2), a.Title + (a.Hotkey.Length > 0 ? $"  ({a.Hotkey})" : ""));
            b.Click += (_, _) => ActionRunner.Run(action);
            ActionsPanel.Children.Add(b);
        }

        WidgetsPanel.Children.Clear();
        _cpuText = _ramText = _netText = _diskText = _musicText = null;
        _musicButton = _prevButton = _playButton = _nextButton = null;
        _musicGlyph = null;
        _playIcon = null;
        _musicCover = null;
        _musicPanel = null;
        _coverKey = _coverHash = null;

        if (M.WidgetNowPlaying) BuildMusicWidget();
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

    /// <summary>
    /// «Сейчас играет»: обложка и название (клик — меню с подробностями), рядом кнопки «назад / пауза / вперёд»,
    /// которые срабатывают сразу, без меню.
    /// </summary>
    private void BuildMusicWidget()
    {
        var o = IsVertical ? Orientation.Vertical : Orientation.Horizontal;
        _musicPanel = new StackPanel { Orientation = o, Visibility = Visibility.Collapsed };
        var sp = new StackPanel { Orientation = o };
        if (M.NowPlayingCover)
        {
            _musicCover = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(4), Margin = IsVertical ? new Thickness(0, 0, 0, 7) : new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed,
            };
            sp.Children.Add(_musicCover);
        }
        if (!M.NowPlayingButtons)
        {
            // Без кнопок состояние видно по значку слева, как раньше.
            _musicGlyph = new TextBlock { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = IsVertical ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 6, 0) };
            sp.Children.Add(_musicGlyph);
        }
        _musicText = new TextBlock
        {
            MaxWidth = IsVertical ? 180 : 220, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        };
        sp.Children.Add(new SidewaysBox(_musicText, IsVertical) { HorizontalAlignment = HorizontalAlignment.Center });
        _musicButton = WidgetButton(sp, L.T("Сейчас играет"));
        Wire(_musicButton, (_, _) => ShowMusicMenu());
        _musicPanel.Children.Add(_musicButton);

        if (M.NowPlayingButtons)
        {
            _prevButton = MediaButton(PrevShape, L.T("Предыдущий трек"), s => s.TrySkipPreviousAsync().AsTask(), out _);
            _playButton = MediaButton(PauseShape, L.T("Пауза"), s => s.TryTogglePlayPauseAsync().AsTask(), out _playIcon);
            _nextButton = MediaButton(NextShape, L.T("Следующий трек"), s => s.TrySkipNextAsync().AsTask(), out _);
            _musicButton.Padding = new Thickness(7, 0, 3, 0);
            if (IsVertical) Orient(_musicButton, new Thickness(7, 0, 3, 0));
            _musicPanel.Children.Add(_prevButton);
            _musicPanel.Children.Add(_playButton);
            _musicPanel.Children.Add(_nextButton);
        }
        WidgetsPanel.Children.Add(_musicPanel);
        _ = InitMediaAsync();
    }

    // Залитые значки плеера (как в macOS), рисуются в поле 12×12.
    private static readonly Geometry PrevShape = Freeze(Geometry.Parse("M1.5,1.5 h1.6 v9 h-1.6 z M10.5,1.6 L3.6,6 L10.5,10.4 z"));
    private static readonly Geometry NextShape = Freeze(Geometry.Parse("M8.9,1.5 h1.6 v9 h-1.6 z M1.5,1.6 L8.4,6 L1.5,10.4 z"));
    private static readonly Geometry PlayShape = Freeze(Geometry.Parse("M2.5,1.2 L10.5,6 L2.5,10.8 z"));
    private static readonly Geometry PauseShape = Freeze(Geometry.Parse("M2.2,1.5 h2.6 v9 h-2.6 z M7.2,1.5 h2.6 v9 h-2.6 z"));

    private static Geometry Freeze(Geometry g)
    {
        g.Freeze();
        return g;
    }

    private Button MediaButton(Geometry shape, string tip, Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action, out Path icon)
    {
        icon = new Path
        {
            Data = shape, Width = 12, Height = 12, Stretch = Stretch.None,
            VerticalAlignment = VerticalAlignment.Center, StrokeLineJoin = PenLineJoin.Round, StrokeThickness = 0.6,
        };
        // Цвет — как у текста строки меню (его можно поменять в настройках стиля).
        var color = new System.Windows.Data.Binding(nameof(Control.Foreground))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1),
        };
        icon.SetBinding(Shape.FillProperty, color);
        icon.SetBinding(Shape.StrokeProperty, color);   // тонкая обводка скругляет острые углы треугольников
        var b = WidgetButton(icon, tip);
        b.Padding = new Thickness(5, 0, 5, 0);
        if (IsVertical) Orient(b, new Thickness(5, 0, 5, 0));
        b.Click += async (_, _) =>
        {
            if (_session is not { } s) return;
            try { await action(s); } catch { /* плеер закрылся */ }
        };
        return b;
    }

    private Button WidgetButton(UIElement content, string tip)
    {
        var b = new Button
        {
            Style = (Style)FindResource("MenuBarItem"),
            Content = content,
            ToolTip = tip,
            Padding = new Thickness(7, 0, 7, 0),
        };
        if (IsVertical) Orient(b);
        return b;
    }

    private Button StatWidget(string glyph, string tip, out TextBlock text, Action click)
    {
        bool v = IsVertical;
        var sp = new StackPanel { Orientation = v ? Orientation.Vertical : Orientation.Horizontal };
        sp.Children.Add(new TextBlock
        {
            Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12.5, Opacity = 0.85,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = v ? new Thickness(0, 0, 0, 5) : new Thickness(0, 0, 5, 0),
        });
        text = new TextBlock
        {
            FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        sp.Children.Add(new SidewaysBox(text, v) { HorizontalAlignment = HorizontalAlignment.Center });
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
                var d = new DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory)!);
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
        if (_musicPanel == null || _musicText == null) return;
        var panel = _musicPanel;
        var s = _session;
        if (s == null)
        {
            panel.Visibility = Visibility.Collapsed;
            return;
        }
        try
        {
            var props = await s.TryGetMediaPropertiesAsync();
            if (panel != _musicPanel) return;   // виджет пересобрали, пока ждали
            var info = s.GetPlaybackInfo();
            bool playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            _musicTitle = props?.Title ?? "";
            _musicArtist = props?.Artist ?? "";
            if (_musicTitle.Length == 0)
            {
                panel.Visibility = Visibility.Collapsed;
                return;
            }
            if (_musicGlyph != null) _musicGlyph.Text = playing ? "" : "";
            _musicText.Text = _musicArtist.Length > 0 ? $"{_musicArtist} — {_musicTitle}" : _musicTitle;
            _musicText.Opacity = playing ? 1 : 0.7;

            if (_playButton != null && _playIcon != null)
            {
                // На кнопке — то, что она сделает: играет — «пауза», на паузе — «играть».
                _playIcon.Data = playing ? PauseShape : PlayShape;
                _playButton.ToolTip = playing ? L.T("Пауза") : L.T("Воспроизвести");
                var c = info?.Controls;
                SetEnabled(_prevButton, c?.IsPreviousEnabled ?? true);
                SetEnabled(_playButton, c == null || c.IsPlayEnabled || c.IsPauseEnabled || c.IsPlayPauseToggleEnabled);
                SetEnabled(_nextButton, c?.IsNextEnabled ?? true);
            }
            panel.Visibility = Visibility.Visible;
            if (_musicCover != null) await UpdateCoverAsync(props, _musicCover);
        }
        catch
        {
            panel.Visibility = Visibility.Collapsed;
        }
    }

    private static void SetEnabled(Button? b, bool enabled)
    {
        if (b == null) return;
        b.IsEnabled = enabled;
        b.Opacity = enabled ? 1 : 0.35;
    }

    private string? _coverKey;            // трек, для которого обложка уже проверялась
    private string? _coverHash;           // какая картинка сейчас показана (по содержимому)
    private int _coverRetry;              // номер перепроверки — старые отложенные проверки не мешают новым
    private int _coverSeq;                // номер загрузки обложки — применяется только последняя

    /// <summary>
    /// Обложка трека. Плееры (Spotify и др.) при смене трека сначала присылают новое название
    /// со СТАРОЙ картинкой, а настоящую — следующим событием (или вообще без события).
    /// Поэтому картинку сравниваем по содержимому при каждом обновлении, а после смены трека
    /// перепроверяем её ещё дважды. Раньше обложка «залипала» от прошлой песни.
    /// </summary>
    private async Task UpdateCoverAsync(GlobalSystemMediaTransportControlsSessionMediaProperties? props, Border cover)
    {
        string key = $"{_musicArtist}|{_musicTitle}|{props?.AlbumTitle}";
        int seq = ++_coverSeq;   // применяем только самый свежий запрос: старая картинка могла догрузиться позже новой
        bool newTrack = key != _coverKey;
        _coverKey = key;
        if (newTrack) ScheduleCoverRecheck();

        byte[]? bytes = null;
        if (props?.Thumbnail is { } thumb)
        {
            try
            {
                using var ras = await thumb.OpenReadAsync();
                using var stream = ras.AsStreamForRead();
                var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                bytes = ms.ToArray();
            }
            catch { /* у трека нет обложки или плеер её не отдал */ }
        }
        if (seq != _coverSeq || key != _coverKey || cover != _musicCover) return;   // пока грузили, пришло обновление новее
        if (bytes == null || bytes.Length == 0)
        {
            _coverHash = null;
            cover.Visibility = Visibility.Collapsed;
            return;
        }
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes));
        if (hash == _coverHash && cover.Visibility == Visibility.Visible) return;   // та же картинка
        ImageSource image;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 64;   // 18 px × запас на масштаб экрана
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            image = bmp;
        }
        catch
        {
            cover.Visibility = Visibility.Collapsed;
            return;
        }
        _coverHash = hash;
        var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        cover.Background = brush;
        cover.Visibility = Visibility.Visible;
    }

    /// <summary>Через 1 и 3 секунды после смены трека ещё раз берём обложку у плеера — к этому времени он отдаёт новую.</summary>
    private async void ScheduleCoverRecheck()
    {
        int id = ++_coverRetry;
        foreach (int delay in new[] { 1000, 2000 })
        {
            await Task.Delay(delay);
            if (id != _coverRetry || _musicCover == null || _session == null) return;
            await UpdateMusicAsync();
        }
    }

    private void ShowMusicMenu()
    {
        if (_musicButton == null) return;
        // Кнопки уже есть в строке — меню нужно только для подробностей.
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
