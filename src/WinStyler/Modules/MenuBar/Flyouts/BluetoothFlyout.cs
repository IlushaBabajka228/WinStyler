using System.Windows.Controls;
using Windows.Devices.Radios;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using static WinStyler.Core.Controls.FlyoutUi;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.MenuBar.Flyouts;

/// <summary>Bluetooth: вкл/выкл и сопряжённые устройства.</summary>
public sealed class BluetoothFlyout : FlyoutWindow
{
    private readonly StackPanel _root = new() { Width = 300 };
    private readonly Radio? _radio;

    public BluetoothFlyout(Radio? radio)
    {
        _radio = radio;
        Body = _root;
        _ = RenderAsync();
    }

    private async Task RenderAsync()
    {
        bool on = _radio?.State == RadioState.On;
        _root.Children.Clear();

        var toggle = Toggle(on, async v =>
        {
            if (_radio != null) await NetworkService.SetRadioAsync(_radio, v);
            await Task.Delay(500);
            await RenderAsync();
        });
        toggle.IsEnabled = _radio != null;
        _root.Children.Add(Header("Bluetooth", toggle));

        if (on)
        {
            _root.Children.Add(Section(L.T("Устройства")));
            var list = new StackPanel();
            list.Children.Add(Row(null, L.T("Загрузка…")));
            _root.Children.Add(list);
            AddFooter();

            var devices = await BluetoothService.GetPairedAsync();
            list.Children.Clear();
            foreach (var d in devices.Take(12))
            {
                list.Children.Add(Row(IconCircle("", d.Connected, 26), d.Name,
                    d.Connected ? L.T("Подключено") : L.T("Не подключено"),
                    click: () => { ShellActions.Open("ms-settings:bluetooth"); Close(); }));
            }
            if (devices.Count == 0) list.Children.Add(Row(null, L.T("Нет сопряжённых устройств")));
        }
        else
        {
            var off = Text(_radio == null ? L.T("Bluetooth-адаптер не найден") : L.T("Bluetooth выключен"), 12.5, sub: true);
            off.Margin = new System.Windows.Thickness(8, 0, 8, 6);
            _root.Children.Add(off);
            AddFooter();
        }
    }

    private void AddFooter()
    {
        _root.Children.Add(Divider());
        _root.Children.Add(Link(L.T("Добавить устройство…"), () => { ShellActions.Open("ms-settings:connecteddevices"); Close(); }));
        _root.Children.Add(Link(L.T("Настройки Bluetooth…"), () => { ShellActions.Open("ms-settings:bluetooth"); Close(); }));
    }
}
