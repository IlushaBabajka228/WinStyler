using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;

namespace WinStyler.SettingsUi.Optimizer;

/// <summary>Обзор: что за компьютер, измеренные показатели и сколько чего нашлось.</summary>
internal sealed class DashboardPage : OptimizerPage
{
    public DashboardPage() : base("Windows Optimizer", L.T("Убирает лишнее из Windows и облегчает её. Ничего не меняется, пока вы сами не подтвердите")) { }

    protected override ScanPart Parts => ScanPart.All;

    protected override void Build(Snapshot s, StackPanel panel)
    {
        var i = s.Info;
        var dismissed = SettingsStore.Current.Optimizer.Dismissed;
        var advice = Advisor.Recommend(s, dismissed);

        var tiles = new UniformGrid { Columns = 3, Margin = new Thickness(-5, 0, -5, 13) };
        string Size(long b) => b > 0 ? FileOperations.FormatSize(b) : "—";
        tiles.Children.Add(Tile("\uE7F4", Ui.Blue, "Windows", i.Windows.Split(" · ")[0], i.Build > 0 ? L.F("сборка {0}", i.Build) : ""));
        tiles.Children.Add(Tile("\uE950", "#5E5CE6", L.T("Процессор"), i.Cpu, i.Cores > 0 ? FileOperations.Plural(i.Cores, L.T("ядро"), L.T("ядра"), L.T("ядер")) : ""));
        tiles.Children.Add(Tile("\uE964", "#BF5AF2", L.T("Оперативная память"), Ui.Ram(i.RamTotal), i.RamTotal > 0 ? L.F("занято {0:0}%", 100.0 * i.RamUsed / i.RamTotal) : ""));
        tiles.Children.Add(Tile("\uEDA2", "#30B0C7", L.F("Диск {0}", i.DiskName), L.F("свободно {0}", Size(i.DiskFree)), L.F("из {0}", Size(i.DiskTotal)) + i.Disk switch { DiskKind.Ssd => ", SSD", DiskKind.Hdd => ", HDD", _ => "" }, "optimizer-junk"));
        tiles.Children.Add(Tile("\uE71D", Ui.Yellow, L.T("Приложения"), s.Apps.Count.ToString(), L.T("установлено"), "optimizer-apps"));
        tiles.Children.Add(Tile("\uE7E8", Ui.Green, L.T("Автозагрузка"), s.Startup.Count(x => x.Enabled).ToString(), L.F("включено из {0}", s.Startup.Count), "optimizer-startup"));
        panel.Children.Add(tiles);

        // Только то, что измерено прямо сейчас; общей «оценки в баллах» намеренно нет.
        panel.Children.Add(Ui.Section(L.T("Состояние системы")));
        panel.Children.Add(Ui.Card(Advisor.Health(s).Select(h =>
        {
            var (glyph, color) = Ui.State(h.State);
            return Ui.Row(Ui.Tile(glyph, color, 24), h.Title, null, new[] { h.Advice }, Ui.Text(h.Value, sub: true));
        })));

        panel.Children.Add(Ui.Section(L.T("Что можно облегчить")));
        var (apps, services, tweaks) = Advisor.Opportunities(s);
        bool counting = OptimizerHub.Scanning && s.Junk.Count == 0;
        long junk = s.Junk.Where(j => JunkCatalog.Find(j.Id) is { Default: true }).Sum(j => j.Bytes ?? 0);
        panel.Children.Add(Ui.Card(
            Line(L.T("Рекомендации"), L.T("С объяснением, что это даст и чем грозит"), advice.Count.ToString(), "optimizer-advice"),
            Line(L.T("Необязательные приложения"), L.T("Предустановленные программы, без которых Windows работает"), apps.ToString(), "optimizer-apps"),
            Line(L.T("Необязательные службы"), L.T("Работают или запускаются с Windows, но нужны немногим"), services.ToString(), "optimizer-services"),
            Line(L.T("Фоновые функции"), L.T("Запись игр, реклама, виджеты и другое"), tweaks.ToString(), "optimizer-light"),
            Line(L.T("Временные файлы"), L.T("Можно удалить без вреда для программ"), counting ? L.T("считаю…") : FileOperations.FormatSize(junk), "optimizer-junk")));

        panel.Children.Add(Ui.Hint(L.F("Проверено: {0}. Без вашей команды оптимизатор ничего не проверяет и не меняет.", FileOperations.FormatDate(s.Taken))));
    }

    private UIElement Line(string title, string hint, string value, string page)
    {
        var right = Ui.Horizontal(Ui.Text(value, bold: true), Ui.Button(L.T("Открыть"), () => Go(page), name: L.F("Открыть: {0}", title)));
        ((FrameworkElement)right.Children[0]).VerticalAlignment = VerticalAlignment.Center;
        ((FrameworkElement)right.Children[1]).Margin = new Thickness(14, 0, 0, 0);
        return Ui.Row(null, title, null, new[] { hint }, right);
    }

    private FrameworkElement Tile(string glyph, string color, string title, string value, string note, string? page = null)
    {
        var sp = new StackPanel();
        var head = Ui.Horizontal(Ui.Tile(glyph, color, 22), Ui.Text(title, 12.5, sub: true));
        ((FrameworkElement)head.Children[1]).VerticalAlignment = VerticalAlignment.Center;
        sp.Children.Add(head);
        var v = Ui.Text(value, 15, bold: true);
        v.Margin = new Thickness(0, 9, 0, 1);
        v.TextWrapping = TextWrapping.NoWrap;
        v.TextTrimming = TextTrimming.CharacterEllipsis;
        v.ToolTip = value;
        sp.Children.Add(v);
        sp.Children.Add(Ui.Text(note, 12, sub: true));
        var card = new Border { Style = SettingsPage.Res<Style>("Card"), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(5), Child = sp };
        if (page == null) return card;
        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonUp += (_, _) => Go(page);
        card.MouseEnter += (_, _) => card.Opacity = 0.85;
        card.MouseLeave += (_, _) => card.Opacity = 1;
        return card;
    }
}
