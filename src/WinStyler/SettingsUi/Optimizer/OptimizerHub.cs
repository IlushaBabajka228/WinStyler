using System.IO;
using System.Windows;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;
using WinStyler.Core.Platform;

namespace WinStyler.SettingsUi.Optimizer;

/// <summary>
/// Посредник между страницами оптимизатора и движком: общий результат сканирования, подтверждения, ход операций, итоги.
/// Сканирует только при открытом разделе; в фоне ничего не работает. Страницы Windows сами не трогают.
/// </summary>
internal static class OptimizerHub
{
    private static OptimizerEngine? _engine;
    private static CancellationTokenSource _scanStop = new();
    private static Task _scan = Task.CompletedTask;

    public static OptimizerEngine Engine => _engine ??= new OptimizerEngine(new WindowsSystem(), new Journal(Journal.DefaultFile));

    /// <summary>Тестовый режим: выдуманная Windows в памяти, история нигде не хранится.</summary>
    public static void UseMock() => _engine = new OptimizerEngine(new MockSystem { DelayMs = 700 }, new Journal(null));

    /// <summary>Последний результат сканирования; null — ещё не смотрели.</summary>
    public static Snapshot? Snap { get; private set; }
    public static bool Scanning { get; private set; }
    public static string Stage { get; private set; } = "";
    /// <summary>Идут изменения — окно настроек закрывать нельзя.</summary>
    public static bool Busy { get; private set; }

    /// <summary>Появились новые данные или изменилось состояние сканирования.</summary>
    public static event Action? Changed;

    // ---------- Сканирование ----------

    /// <summary>Просканировать, если ещё не сканировали.</summary>
    public static void Need()
    {
        if (Snap == null && !Scanning) _ = ScanAsync(ScanPart.All);
    }

    public static Task ScanAsync(ScanPart parts)
    {
        if (Scanning) return _scan;
        return _scan = ScanCore(parts);
    }

    private static async Task ScanCore(ScanPart parts)
    {
        var ct = _scanStop.Token;
        Scanning = true;
        Stage = "";
        Changed?.Invoke();
        var dispatcher = Application.Current.Dispatcher;
        void OnStage(string s) => dispatcher.BeginInvoke(() => { if (ct.IsCancellationRequested) return; Stage = s; Changed?.Invoke(); });
        try
        {
            // Размер временных файлов иногда считается долго — сначала показываем остальное.
            foreach (var step in new[] { parts & ~ScanPart.Junk, parts & ScanPart.Junk })
            {
                if (step == ScanPart.None) continue;
                var old = Snap;
                var fresh = await Task.Run(() => Engine.Scan(step, ct, OnStage, old), ct);
                if (ct.IsCancellationRequested) return;
                Snap = fresh;
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) { /* окно закрыли */ }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                Scanning = false;
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Окно настроек закрыли: остановить сканирование и освободить память.</summary>
    public static void Reset()
    {
        _scanStop.Cancel();
        _scanStop = new CancellationTokenSource();
        Scanning = false;
        Snap = null;
        OptimizerIcons.Clear();
    }

    // ---------- Изменения ----------

    public static string RestorePointLabel => L.T("Сначала создать точку восстановления Windows");

    /// <summary>Список для окна подтверждения: что именно произойдёт.</summary>
    public static string ListText(IEnumerable<(string Title, string Effect)> items) =>
        string.Join("\n", items.Select(i => "•  " + i.Title + (i.Effect.Length > 0 ? "\n     " + i.Effect : "")));

    /// <summary>Выполнить операции, показать ход и итог. true — всё получилось.</summary>
    public static Task<bool> ApplyAsync(Window owner, string title, IReadOnlyList<OptimizerOp> ops, bool restorePoint = false) =>
        Perform(owner, title, ops.Select(o => o.Kind).ToList(), (progress, ct) => Engine.ApplyAsync(ops, restorePoint, progress, ct));

    /// <summary>Вернуть как было.</summary>
    public static async Task UndoAsync(Window owner, JournalEntry e)
    {
        if (Journal.UndoOp(e) is not { } op) return;
        OpResult? result = null;
        await Perform(owner, L.T("Возвращаю как было"), new[] { op.Kind }, async (progress, ct) =>
        {
            result = await Engine.UndoAsync(e, progress, ct);
            return new[] { (op, result) };
        }, quietErrors: e.Kind == OpKind.RemoveApp);

        if (result is not { Ok: false, Cancelled: false } || e.Kind != OpKind.RemoveApp) return;
        // Файлов приложения на диске уже нет — честный путь один: установить заново из Store.
        if (result.Note != AppScanner.StoreHint) MacDialog.Alert(owner, L.F("Не удалось вернуть «{0}»", e.Title), result.Error);
        else if (MacDialog.Confirm(owner, L.F("Установить «{0}» заново?", e.Title),
                     L.T("Файлов приложения на этом компьютере уже нет, поэтому вернуть его может только Microsoft Store. Откроется страница приложения — нажмите там «Получить» или «Установить»."), L.T("Открыть Store")))
        {
            if (Engine.System.IsMock) MacDialog.Alert(owner, L.T("Тестовый режим"), L.T("Здесь открылся бы Microsoft Store"));
            else ShellActions.Open("ms-windows-store://pdp/?PFN=" + e.Target);
        }
    }

    private static async Task<bool> Perform(Window owner, string title, IReadOnlyList<OpKind> kinds,
        Func<IProgress<OpProgress>, CancellationToken, Task<IReadOnlyList<(OptimizerOp Op, OpResult Result)>>> work, bool quietErrors = false)
    {
        if (Busy) return false;
        Busy = true;
        using var cts = new CancellationTokenSource();
        var overlay = new RunOverlay(owner, title, cts.Cancel);
        IReadOnlyList<(OptimizerOp Op, OpResult Result)> results = Array.Empty<(OptimizerOp, OpResult)>();
        string crash = "";
        try
        {
            await _scan; // сканирование и изменения одновременно дали бы старые данные
            results = await work(new Progress<OpProgress>(overlay.Show), cts.Token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            crash = L.F("Не удалось записать историю изменений, а без неё ничего нельзя будет вернуть. Поэтому дальше ничего не делалось.\n\n{0}", ex.Message);
        }
        catch (Exception ex) { crash = ex.Message; }
        overlay.Finishing();
        // Что получилось на самом деле, покажет новое сканирование — даже если часть операций не удалась.
        await ScanAsync(OptimizerEngine.Touched(kinds));
        overlay.Close();
        Busy = false;

        if (crash.Length > 0) { MacDialog.Alert(owner, L.T("Не получилось"), crash); return false; }
        return Report(owner, results, quietErrors);
    }

    private static bool Report(Window owner, IReadOnlyList<(OptimizerOp Op, OpResult Result)> results, bool quietErrors)
    {
        int ok = results.Count(r => r.Result.Ok);
        var failed = results.Where(r => r.Result is { Ok: false, Cancelled: false }).ToList();
        var skipped = results.Where(r => r.Result is { Ok: false, Cancelled: true }).ToList();
        long freed = results.Sum(r => r.Result.Freed);
        bool restart = results.Any(r => r.Result is { Ok: true, NeedsRestart: true });
        var notes = results.Where(r => r.Result.Ok && r.Result.Note.Length > 0).Select(r => r.Result.Note).Distinct().ToList();
        if (restart) notes.Add(L.T("Чтобы закончить, перезагрузите компьютер"));

        if (failed.Count == 0 && skipped.Count == 0)
        {
            string done = freed > 0 ? L.F("Готово, освобождено {0}", FileOperations.FormatSize(freed)) : L.T("Готово");
            Toast.Show(owner, done + (notes.Count > 0 ? ". " + string.Join(". ", notes) : ""), notes.Count > 0 ? 7 : 3.5);
            return true;
        }
        if (quietErrors && results.Count == 1) return false;

        var parts = new List<string>();
        if (ok > 0) parts.Add(L.F("Выполнено: {0} из {1}", ok, results.Count) + (freed > 0 ? ", " + L.F("освобождено {0}", FileOperations.FormatSize(freed)) : ""));
        if (failed.Count > 0) parts.Add(L.T("Не получилось:") + "\n" + ListText(failed.Select(f => (f.Op.Title, f.Result.Error))));
        if (skipped.Count > 0)
        {
            string why = string.Join(". ", skipped.Select(s => s.Result.Error).Where(e => e.Length > 0).Distinct());
            parts.Add((why.Length > 0 ? why : L.T("Остановлено, эти пункты не выполнялись")) + ":\n" + ListText(skipped.Select(s => (s.Op.Title, ""))));
        }
        parts.AddRange(notes);
        MacDialog.Alert(owner, failed.Count > 0 ? L.T("Получилось не всё") : L.T("Выполнено не всё"), string.Join("\n\n", parts));
        return false;
    }

    // ---------- Подписи ----------

    public static string KindName(OpKind k) => k switch
    {
        OpKind.RemoveApp or OpKind.UninstallProgram => L.T("Удаление приложения"),
        OpKind.RestoreApp => L.T("Возврат приложения"),
        OpKind.Deprovision => L.T("Установка новым пользователям"),
        OpKind.Feature or OpKind.Capability => L.T("Компонент Windows"),
        OpKind.Service => L.T("Служба"),
        OpKind.Startup => L.T("Автозагрузка"),
        OpKind.Tweak => L.T("Фоновая функция"),
        OpKind.Clean => L.T("Очистка"),
        _ => L.T("Точка восстановления"),
    };

    /// <summary>Состояние из журнала — словами.</summary>
    public static string StateName(JournalEntry e, string? state)
    {
        if (string.IsNullOrEmpty(state)) return "";
        string on = L.T("Включено"), off = L.T("Выключено");
        return e.Kind switch
        {
            OpKind.Service => ServiceRules.Parse(state) is { } s ? ServiceRules.StartName(s.Start) : "",
            OpKind.Startup => state is "on" or "off" ? state == "on" ? on : off : StartupScanner.IsOn(e.Target, state) ? on : off,
            OpKind.Tweak => state == "on" || TweakRules.Find(e.Target) is { } t && state == TweakRules.LightRaw(t) ? L.T("Облегчено") : L.T("Как было раньше"),
            _ => state switch { "installed" => L.T("Установлено"), "absent" => L.T("Нет"), "on" => on, "off" => off, _ => "" },
        };
    }
}
