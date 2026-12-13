using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WinStyler.Core.Archives;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;
using WinStyler.Core.Theming;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Долгие операции с архивами: работа идёт в фоне, Проводником в это время можно пользоваться.
/// Если не успели за полсекунды — появляется окошко с ходом работы и кнопкой «Отмена».
/// </summary>
internal static class ArchiveJobs
{
    private sealed record Job(CancellationTokenSource Cancel, Task Work);

    private static readonly List<Job> Running = new();

    /// <summary>Выполнить в фоне. Отмена — <see cref="OperationCanceledException"/>. Вызывать из потока интерфейса.</summary>
    public static async Task<T> Run<T>(Window owner, string title, Func<ArchiveProgress, CancellationToken, T> work)
    {
        using var cts = new CancellationTokenSource();
        var progress = new ArchiveProgress();
        var task = Task.Run(() => work(progress, cts.Token));
        var job = new Job(cts, task);
        Running.Add(job);
        ArchiveProgressWindow? window = null;
        try
        {
            if (await Task.WhenAny(task, Task.Delay(450)) != task)
            {
                window = new ArchiveProgressWindow(owner, title, progress, cts.Cancel);
                window.Show();
            }
            return await task;
        }
        finally
        {
            Running.Remove(job);
            window?.Finish();
        }
    }

    /// <summary>Выход из программы: останавливаем всё и даём операциям убрать за собой недописанные файлы.</summary>
    public static void CancelAll()
    {
        if (Running.Count == 0) return;
        foreach (var j in Running) j.Cancel.Cancel();
        try { Task.WaitAll(Running.Select(j => j.Work).ToArray(), 3000); } catch { /* так и должно быть: операции отменены */ }
    }

    /// <summary>
    /// Дождаться задачи, не замораживая окна. Нужно там, где Windows требует ответ сразу:
    /// другая программа вставляет или принимает файлы, которых ещё нет на диске.
    /// </summary>
    public static T Wait<T>(Func<Task<T>> start)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        // Сюда попадают из вызова Windows — продолжения async должны вернуться в этот же поток.
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            var task = start();
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                task.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }
            return task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }
}

/// <summary>Окошко с ходом операции: что делается, текущий файл, полоса и «Отмена».</summary>
internal sealed class ArchiveProgressWindow : Window
{
    private readonly ArchiveProgress _progress;
    private readonly Window _owner;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly TextBlock _file = Sub(), _amount = Sub();
    private readonly Border _bar = new() { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly Border _track = new() { Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 10, 0, 10) };
    private bool _finished;

    public ArchiveProgressWindow(Window owner, string title, ArchiveProgress progress, Action cancel)
    {
        _progress = progress;
        _owner = owner;
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ShowActivated = false;
        ArchiveDialog.Dress(this);

        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis });
        _file.Margin = new Thickness(0, 4, 0, 0);
        _file.Text = L.T("Подготовка…");
        panel.Children.Add(_file);
        _track.SetResourceReference(Border.BackgroundProperty, "Theme.SliderTrack");
        _bar.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
        _track.Child = _bar;
        panel.Children.Add(_track);

        var button = new Button { Content = L.T("Отмена"), Style = (Style)FindResource("MacButton"), MinWidth = 90 };
        void Cancel()
        {
            cancel();
            button.IsEnabled = false;
            button.Content = L.T("Останавливаю…");
        }
        button.Click += (_, _) => Cancel();
        var row = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        _amount.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(_amount);
        panel.Children.Add(row);
        Content = panel;

        // Закрыли окошко — значит, отменили; само оно закрывается, когда операция действительно остановилась.
        Closing += (_, e) =>
        {
            if (_finished) return;
            e.Cancel = true;
            if (button.IsEnabled) Cancel();
        };
        // Окно Проводника можно закрыть — операция продолжится, и её ход останется на экране.
        if (owner.IsVisible)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            owner.Closing += Detach;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _timer.Tick += (_, _) => Update();
        _timer.Start();
        Loaded += (_, _) => Update();
    }

    private void Detach(object? sender, System.ComponentModel.CancelEventArgs e) => Owner = null;

    private void Update()
    {
        if (_progress.Current.Length > 0) _file.Text = _progress.Current;
        long total = _progress.Total, done = Math.Min(_progress.Done, total);
        if (total <= 0) return;
        _bar.Width = _track.ActualWidth * done / total;
        _amount.Text = L.F("{0} из {1}", FileOperations.FormatSize(done), FileOperations.FormatSize(total));
    }

    public void Finish()
    {
        _finished = true;
        _timer.Stop();
        _owner.Closing -= Detach;
        Close();
    }

    private static TextBlock Sub() =>
        new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText");
}
