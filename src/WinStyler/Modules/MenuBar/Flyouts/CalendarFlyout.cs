using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using static WinStyler.Core.Controls.FlyoutUi;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.MenuBar.Flyouts;

/// <summary>Календарь на месяц, как в macOS.</summary>
public sealed class CalendarFlyout : FlyoutWindow
{
    private readonly StackPanel _root = new() { Width = 292 };
    private DateTime _month;

    public CalendarFlyout()
    {
        _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        Body = _root;
        Render();
    }

    private void Render()
    {
        var culture = CultureInfo.CurrentCulture;
        var today = DateTime.Today;
        _root.Children.Clear();

        // Большая дата сверху
        var big = Text(culture.TextInfo.ToTitleCase(today.ToString("dddd, d MMMM", culture)), 15, bold: true);
        big.Margin = new Thickness(8, 2, 8, 10);
        _root.Children.Add(big);

        // Заголовок месяца с кнопками
        var head = new DockPanel { Margin = new Thickness(8, 0, 4, 6) };
        var next = NavButton("", () => { _month = _month.AddMonths(1); Render(); });
        var prev = NavButton("", () => { _month = _month.AddMonths(-1); Render(); });
        DockPanel.SetDock(next, Dock.Right);
        DockPanel.SetDock(prev, Dock.Right);
        head.Children.Add(next);
        head.Children.Add(prev);
        head.Children.Add(Text(culture.TextInfo.ToTitleCase(_month.ToString("MMMM yyyy", culture)), 13.5, bold: true));
        _root.Children.Add(head);

        // Сетка 7×6
        var grid = new UniformGridLite(7);
        int firstDay = (int)culture.DateTimeFormat.FirstDayOfWeek;
        for (int i = 0; i < 7; i++)
        {
            var dayName = culture.DateTimeFormat.ShortestDayNames[(firstDay + i) % 7];
            var t = Text(dayName, 11.5, sub: true);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            grid.Add(t);
        }

        int offset = ((int)_month.DayOfWeek - firstDay + 7) % 7;
        var start = _month.AddDays(-offset);
        for (int i = 0; i < 42; i++)
        {
            var day = start.AddDays(i);
            bool isToday = day == today;
            bool inMonth = day.Month == _month.Month;

            var label = Text(day.Day.ToString(), 13, bold: isToday);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            if (!inMonth) label.Opacity = 0.35;
            if (isToday) label.Foreground = Brushes.White;

            var cell = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Child = label, Margin = new Thickness(1) };
            if (isToday) cell.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
            grid.Add(cell);
        }
        _root.Children.Add(grid.Panel);

        _root.Children.Add(Divider());
        _root.Children.Add(Link(L.T("Настройки даты и времени…"), () => { ShellActions.Open("ms-settings:dateandtime"); Close(); }));
    }

    private Button NavButton(string glyph, Action click)
    {
        var b = new Button { Content = Glyph(glyph, 11), Style = (Style)FindResource("ListRow"), Padding = new Thickness(8, 4, 8, 4) };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Простая сетка по N колонок.</summary>
    private sealed class UniformGridLite
    {
        public readonly System.Windows.Controls.Primitives.UniformGrid Panel;
        public UniformGridLite(int columns) => Panel = new System.Windows.Controls.Primitives.UniformGrid { Columns = columns, Margin = new Thickness(4, 0, 4, 2) };
        public void Add(UIElement e) => Panel.Children.Add(e);
    }
}
