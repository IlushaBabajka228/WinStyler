using System.Windows;
using System.Windows.Controls;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using static WinStyler.Core.Controls.FlyoutUi;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.MenuBar.Flyouts;

/// <summary>Звук: громкость, без звука, устройство.</summary>
public sealed class VolumeFlyout : FlyoutWindow
{
    public VolumeFlyout(Action onChanged)
    {
        var state = AudioService.Get();
        var root = new StackPanel { Width = 300 };
        root.Children.Add(Header(L.T("Звук")));

        if (state == null)
        {
            root.Children.Add(Row(null, L.T("Устройство вывода не найдено")));
        }
        else
        {
            var muteButton = new Button { Style = (Style)FindResource("ListRow"), Padding = new Thickness(4) };
            void RefreshMute(bool muted) => muteButton.Content = IconCircle(muted ? "" : "", !muted, 30);
            RefreshMute(state.Muted);

            var slider = new Slider { Style = (Style)FindResource("MacSlider"), Value = state.Muted ? 0 : state.Volume, VerticalAlignment = VerticalAlignment.Center };
            var percent = Text($"{Math.Round(slider.Value * 100)}%", 12, sub: true);
            percent.Width = 38;
            percent.TextAlignment = TextAlignment.Right;

            bool muted = state.Muted;
            slider.ValueChanged += (_, e) =>
            {
                AudioService.SetVolume((float)e.NewValue);
                muted = e.NewValue < 0.005;
                RefreshMute(muted);
                percent.Text = $"{Math.Round(e.NewValue * 100)}%";
                onChanged();
            };
            muteButton.Click += (_, _) =>
            {
                muted = !muted;
                AudioService.SetMute(muted);
                RefreshMute(muted);
                onChanged();
            };

            var line = new DockPanel { Margin = new Thickness(0, 0, 4, 0) };
            DockPanel.SetDock(muteButton, Dock.Left);
            DockPanel.SetDock(percent, Dock.Right);
            line.Children.Add(muteButton);
            line.Children.Add(percent);
            slider.Margin = new Thickness(8, 0, 0, 0);
            line.Children.Add(slider);

            var volume = new StackPanel();
            var caption = Text(L.T("Громкость"), 12.5, bold: true);
            caption.Margin = new Thickness(6, 0, 0, 2);
            volume.Children.Add(caption);
            volume.Children.Add(line);
            root.Children.Add(Module(volume));

            if (!string.IsNullOrEmpty(state.DeviceName))
            {
                var device = new StackPanel();
                device.Children.Add(Section(L.T("Устройство вывода")));
                device.Children.Add(Row(IconCircle("\uE7F5", true, 26), state.DeviceName, right: Glyph("\uE73E", 12)));
                root.Children.Add(Module(device, new Thickness(4, 0, 4, 4)));
            }
        }

        root.Children.Add(Divider());
        root.Children.Add(Link(L.T("Микшер громкости…"), () => { ShellActions.Open("ms-settings:apps-volume"); Close(); }));
        root.Children.Add(Link(L.T("Настройки звука…"), () => { ShellActions.Open("ms-settings:sound"); Close(); }));
        Body = root;
    }
}
