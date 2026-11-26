using System.Windows;
using System.Windows.Controls;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using static WinStyler.Core.Controls.FlyoutUi;

namespace WinStyler.Modules.MenuBar.Flyouts;

/// <summary>Звук: громкость, без звука, устройство.</summary>
public sealed class VolumeFlyout : FlyoutWindow
{
    public VolumeFlyout(Action onChanged)
    {
        var state = AudioService.Get();
        var root = new StackPanel { Width = 300 };
        root.Children.Add(Header("Звук"));

        if (state == null)
        {
            root.Children.Add(Row(null, "Устройство вывода не найдено"));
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

            var line = new DockPanel { Margin = new Thickness(2, 0, 6, 4) };
            DockPanel.SetDock(muteButton, Dock.Left);
            DockPanel.SetDock(percent, Dock.Right);
            line.Children.Add(muteButton);
            line.Children.Add(percent);
            slider.Margin = new Thickness(8, 0, 0, 0);
            line.Children.Add(slider);
            root.Children.Add(line);

            if (!string.IsNullOrEmpty(state.DeviceName))
            {
                root.Children.Add(Section("Устройство вывода"));
                root.Children.Add(Row(Glyph("", 15), state.DeviceName, right: Glyph("", 12)));
            }
        }

        root.Children.Add(Divider());
        root.Children.Add(Link("Микшер громкости…", () => { ShellActions.Open("ms-settings:apps-volume"); Close(); }));
        root.Children.Add(Link("Настройки звука…", () => { ShellActions.Open("ms-settings:sound"); Close(); }));
        Body = root;
    }
}
