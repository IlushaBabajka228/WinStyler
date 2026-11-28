using System.Windows;
using System.Windows.Controls;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using static WinStyler.Core.Controls.FlyoutUi;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.MenuBar.Flyouts;

/// <summary>Wi-Fi: вкл/выкл, текущая сеть, список сетей, подключение с паролем. Или Ethernet.</summary>
public sealed class NetworkFlyout : FlyoutWindow
{
    private readonly StackPanel _root = new() { Width = 320 };
    private readonly StackPanel _list = new();
    private WiFiAdapter? _adapter;
    private Radio? _radio;
    private string? _expandedSsid;

    public NetworkFlyout()
    {
        Body = _root;
        _root.Children.Add(Header(L.T("Сеть")));
        _root.Children.Add(Row(null, L.T("Загрузка…"), subtitle: null));
        _ = LoadAsync();
    }

    private static string BarsGlyph(int bars) => bars <= 1 ? "" : bars == 2 ? "" : bars == 3 ? "" : "";

    private async Task LoadAsync()
    {
        _adapter = await NetworkService.GetWifiAdapterAsync();
        _radio = await NetworkService.GetRadioAsync(RadioKind.WiFi);
        Render();
        if (_adapter != null && _radio?.State != RadioState.Off) await ScanAsync();
    }

    private void Render()
    {
        _root.Children.Clear();
        var status = NetworkService.GetStatus();

        if (_adapter == null && _radio == null)
        {
            // Wi-Fi нет — показываем проводное подключение.
            _root.Children.Add(Header(L.T("Сеть")));
            string title = status.Kind switch
            {
                NetKind.Ethernet => "Ethernet",
                NetKind.Wifi => status.Ssid ?? "Wi-Fi",
                NetKind.Other => L.T("Подключение"),
                _ => L.T("Нет подключения"),
            };
            string sub = status.Kind == NetKind.None ? L.T("Сеть не подключена") : status.Internet ? L.T("Подключено к Интернету") : L.T("Без доступа к Интернету");
            _root.Children.Add(Row(IconCircle(status.Kind == NetKind.Wifi ? "" : "", status.Kind != NetKind.None), title, sub));
        }
        else
        {
            bool on = _radio?.State != RadioState.Off;
            var toggle = Toggle(on, async v =>
            {
                if (_radio != null) await NetworkService.SetRadioAsync(_radio, v);
                await Task.Delay(400);
                Render();
                if (v) await ScanAsync();
            });
            _root.Children.Add(Header("Wi-Fi", toggle));

            if (on && status.Kind == NetKind.Wifi)
            {
                string name = string.IsNullOrEmpty(status.Ssid) ? "Wi-Fi" : status.Ssid!;
                _root.Children.Add(Row(IconCircle(BarsGlyph(status.Bars), true), name,
                    status.Internet ? L.T("Подключено") : L.T("Без доступа к Интернету"), bold: true,
                    right: MiniButton(L.T("Отключить"), () => { _adapter?.Disconnect(); Render(); })));
            }

            if (on)
            {
                _root.Children.Add(Section(L.T("Другие сети")));
                _root.Children.Add(_list);
                if (_list.Children.Count == 0) _list.Children.Add(Row(null, L.T("Поиск сетей…")));
            }

            if (_adapter == null)
            {
                _root.Children.Add(Divider());
                var hint = Text(L.T("Чтобы видеть список сетей, Windows требует разрешить приложениям доступ к расположению."), 12, sub: true);
                hint.TextWrapping = TextWrapping.Wrap;
                hint.Margin = new Thickness(8, 0, 8, 4);
                _root.Children.Add(hint);
                _root.Children.Add(Link(L.T("Открыть настройки расположения…"), () => { ShellActions.Open("ms-settings:privacy-location"); Close(); }));
            }
        }

        _root.Children.Add(Divider());
        _root.Children.Add(Link(L.T("Настройки сети и Интернета…"), () => { ShellActions.Open("ms-settings:network"); Close(); }));
    }

    private Button MiniButton(string text, Action click)
    {
        var b = new Button { Content = text, Style = (Style)FindResource("MacButton"), Padding = new Thickness(10, 3, 10, 3), FontSize = 12 };
        b.SetResourceReference(BackgroundProperty, "Glass.Control");
        b.SetResourceReference(ForegroundProperty, "Glass.Text");
        b.Click += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private async Task ScanAsync()
    {
        if (_adapter == null) return;
        var networks = await NetworkService.ScanAsync(_adapter);
        string? current = NetworkService.GetStatus().Ssid;

        _list.Children.Clear();
        foreach (var n in networks.Where(n => n.Ssid != current).Take(12))
            _list.Children.Add(NetworkRow(n));
        if (_list.Children.Count == 0) _list.Children.Add(Row(null, L.T("Сети не найдены")));
    }

    private UIElement NetworkRow(WifiNetwork n)
    {
        var panel = new StackPanel();
        var right = n.Secured ? Glyph("", 12) : null;
        panel.Children.Add(Row(IconCircle(BarsGlyph(n.Bars), false, 26), n.Ssid, right: right, click: () => _ = ConnectAsync(n, null, panel)));

        if (_expandedSsid == n.Ssid) panel.Children.Add(PasswordPanel(n, panel));
        return panel;
    }

    private UIElement PasswordPanel(WifiNetwork n, StackPanel host)
    {
        var box = new PasswordBox { Style = (Style)FindResource("GlassPasswordBox"), Margin = new Thickness(0, 0, 8, 0) };
        var connect = new Button { Content = L.T("Подключиться"), Style = (Style)FindResource("AccentButton"), FontSize = 12.5 };
        connect.Click += (_, _) => _ = ConnectAsync(n, box.Password, host);
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) _ = ConnectAsync(n, box.Password, host); };

        var dp = new DockPanel { Margin = new Thickness(44, 2, 8, 8) };
        DockPanel.SetDock(connect, Dock.Right);
        dp.Children.Add(connect);
        dp.Children.Add(box);
        Dispatcher.BeginInvoke(() => box.Focus());
        return dp;
    }

    private async Task ConnectAsync(WifiNetwork n, string? password, StackPanel host)
    {
        if (_adapter == null) return;
        host.Children.Clear();
        host.Children.Add(Row(IconCircle(BarsGlyph(n.Bars), false, 26), n.Ssid, L.T("Подключение…")));

        var result = await NetworkService.ConnectAsync(_adapter, n, password);
        if (result == WiFiConnectionStatus.Success)
        {
            _expandedSsid = null;
            await Task.Delay(500);
            Render();
            await ScanAsync();
            return;
        }

        // Нужен пароль (или он неверный) — показываем поле ввода.
        _expandedSsid = n.Ssid;
        host.Children.Clear();
        string sub = password != null ? L.T("Неверный пароль") : L.T("Введите пароль");
        host.Children.Add(Row(IconCircle(BarsGlyph(n.Bars), false, 26), n.Ssid, n.Secured ? sub : L.T("Не удалось подключиться")));
        if (n.Secured) host.Children.Add(PasswordPanel(n, host));
    }
}
