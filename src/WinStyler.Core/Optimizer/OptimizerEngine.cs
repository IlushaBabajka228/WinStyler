using WinStyler.Core.Archives;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>Ход набора операций: какая по счёту и насколько готова (null — Windows не сообщает).</summary>
public sealed record OpProgress(int Index, int Total, OptimizerOp Op, double? Percent);

/// <summary>
/// Единственное место, через которое что-то меняется. Для каждой операции: проверка → запись исходного состояния в журнал →
/// выполнение → проверка, что Windows действительно применила изменение → итог в журнал.
/// </summary>
public sealed class OptimizerEngine
{
    private readonly IOptimizerSystem _system;
    private readonly SemaphoreSlim _one = new(1);

    public OptimizerEngine(IOptimizerSystem system, Journal journal) => (_system, Journal) = (system, journal);

    public Journal Journal { get; }
    public IOptimizerSystem System => _system;

    /// <summary>Посмотреть, что установлено и включено. Ошибка в одной части не мешает остальным — она попадёт в Errors.</summary>
    /// <param name="old">Прошлый результат: части, которых нет в <paramref name="parts"/>, берутся из него.</param>
    public Snapshot Scan(ScanPart parts, CancellationToken ct, Action<string>? stage = null, Snapshot? old = null)
    {
        old ??= new Snapshot();
        var errors = old.Errors.Where(e => !parts.HasFlag(e.Part)).ToList();
        T Read<T>(ScanPart part, string what, Func<T> read, T before, T empty)
        {
            if (!parts.HasFlag(part)) return before;
            ct.ThrowIfCancellationRequested();
            stage?.Invoke(what);
            try { return read(); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                errors.Add(new ScanError(part, $"{what}: {ex.Message.Trim()}"));
                if (!_system.IsMock) ArchiveErrors.Log("Windows Optimizer, " + what, ex);
                return empty;
            }
        }
        return new Snapshot
        {
            Info = Read(ScanPart.Info, L.T("Компьютер"), _system.ReadInfo, old.Info, new SystemInfo()),
            Apps = Read(ScanPart.Apps, L.T("Приложения"), () => _system.ReadApps(ct), old.Apps, Array.Empty<AppItem>()),
            Startup = Read(ScanPart.Startup, L.T("Автозагрузка"), _system.ReadStartup, old.Startup, Array.Empty<StartupItem>()),
            Services = Read(ScanPart.Services, L.T("Службы"), _system.ReadServices, old.Services, Array.Empty<ServiceItem>()),
            Tweaks = Read(ScanPart.Tweaks, L.T("Фоновые функции"), _system.ReadTweaks, old.Tweaks, Array.Empty<TweakItem>()),
            Features = Read(ScanPart.Features, L.T("Компоненты Windows"), _system.ReadFeatures, old.Features, Array.Empty<FeatureItem>()),
            Junk = Read(ScanPart.Junk, L.T("Временные файлы"), () => MeasureJunk(ct), old.Junk, Array.Empty<JunkSize>()),
            Errors = errors,
        };
    }

    /// <summary>Что перечитать после таких операций.</summary>
    public static ScanPart Touched(IEnumerable<OpKind> kinds) => kinds.Aggregate(ScanPart.Info, (p, k) => p | k switch
    {
        OpKind.RemoveApp or OpKind.RestoreApp or OpKind.UninstallProgram => ScanPart.Apps | ScanPart.Startup | ScanPart.Services, // программа уносит с собой автозагрузку
        OpKind.Deprovision => ScanPart.Apps,
        OpKind.Feature or OpKind.Capability => ScanPart.Features,
        OpKind.Service => ScanPart.Services,
        OpKind.Startup => ScanPart.Startup,
        OpKind.Tweak => ScanPart.Tweaks,
        OpKind.Clean => ScanPart.Junk,
        _ => ScanPart.None,
    });

    public IReadOnlyList<JunkSize> MeasureJunk(CancellationToken ct) => JunkCatalog.All.Select(c =>
    {
        ct.ThrowIfCancellationRequested();
        return _system.MeasureJunk(c.Id, ct);
    }).ToList();

    /// <summary>
    /// Выполнить набор операций. Сначала то, что требует прав администратора (один запрос UAC), потом остальное.
    /// Точка восстановления — первой: если её просили, а она не получилась, ничего не меняем.
    /// </summary>
    public async Task<IReadOnlyList<(OptimizerOp Op, OpResult Result)>> ApplyAsync(IEnumerable<OptimizerOp> wanted, bool restorePoint, IProgress<OpProgress>? progress, CancellationToken ct, bool isUndo = false)
    {
        await _one.WaitAsync(ct);
        try
        {
            var ops = wanted.ToList();
            if (restorePoint && ops.Count > 0) ops.Insert(0, new OptimizerOp(OpKind.RestorePoint, "", L.T("Точка восстановления Windows")));
            var results = new OpResult?[ops.Count];
            var entries = new JournalEntry?[ops.Count];
            var begun = new bool[ops.Count];
            int build = _system.ReadInfo().Build;

            // Проверка и исходное состояние — до любых изменений.
            for (int i = 0; i < ops.Count; i++)
            {
                var op = ops[i];
                if (SafetyPolicy.Check(op, build) is { } why) { Finish(i, OpResult.Fail(why)); continue; }
                string? old;
                try { old = await Task.Run(() => _system.ReadState(op)); }
                catch (Exception ex) { Finish(i, OpResult.Fail(L.F("Не удалось прочитать текущее состояние, поэтому ничего не меняю: {0}", ex.Message))); continue; }
                if (old != null && Matches(op, old)) { results[i] = new OpResult(true, Note: L.T("Уже так и было")); continue; }
                // Прежнее значение, которое помощник потом откажется записать, вернуть было бы нельзя — такое не трогаем.
                if (op.Kind == OpKind.Tweak && old != null && SafetyPolicy.Check(op with { Value = old }, build) != null)
                {
                    Finish(i, OpResult.Fail(L.T("Сейчас здесь необычное значение (возможно, его задала организация), вернуть его потом не получится — поэтому не меняю")));
                    continue;
                }
                entries[i] = new JournalEntry { Kind = op.Kind, Target = op.Target, Title = op.Title, Old = old, Status = JournalStatus.Started, IsUndo = isUndo };
            }

            void Begin(int i)
            {
                begun[i] = true;
                progress?.Report(new OpProgress(i, ops.Count, ops[i], null));
            }

            void Finish(int i, OpResult r)
            {
                var op = ops[i];
                string? now = null;
                if (r.Ok && entries[i]?.Old != null && !r.NeedsRestart)
                {
                    try
                    {
                        now = _system.ReadState(op);
                        // Служба могла остаться в другом состоянии запуска — тип запуска всё равно сверяем.
                        if (now != null && !Matches(op, now)) r = OpResult.Fail(L.T("Windows не применила изменение. Возможно, его вернула сама система или политика организации"));
                    }
                    catch (Exception ex) { r = r with { Note = (r.Note + " " + L.F("Проверить результат не удалось: {0}", ex.Message)).Trim() }; }
                }
                results[i] = r;
                var e = entries[i] ?? new JournalEntry { Kind = op.Kind, Target = op.Target, Title = op.Title, IsUndo = isUndo };
                bool known = entries[i] != null && Journal.Entries.Contains(e);
                void Fill()
                {
                    e.New = now ?? (op.Value.Length > 0 ? op.Value : null);
                    e.Status = r.Ok ? JournalStatus.Done : r.Cancelled ? JournalStatus.Cancelled : JournalStatus.Failed;
                    e.Error = r.Error; e.Note = r.Note == AppScanner.StoreHint ? "" : r.Note; e.NeedsRestart = r.NeedsRestart; e.Freed = r.Freed;
                }
                if (known && r is { Ok: false, Cancelled: true } && !begun[i]) Journal.Remove(e); // до неё дело не дошло
                else if (known) Journal.Update(Fill);
                else if (!r.Cancelled) { Fill(); Journal.Add(e); }
            }

            var todo = Enumerable.Range(0, ops.Count).Where(i => results[i] == null).ToList();
            var admin = todo.Where(i => _system.NeedsAdmin(ops[i])).ToList();
            // Исходное состояние — в журнал раньше самого изменения: если программу закроют посередине, вернуть всё равно можно.
            // Не удалось записать журнал — исключение уйдёт наверх, и ничего не изменится.
            if (admin.Count > 0 && !ct.IsCancellationRequested) foreach (int i in admin) Journal.Add(entries[i]!);
            if (admin.Count > 0 && !ct.IsCancellationRequested)
                await _system.RunElevatedAsync(admin.Select(i => ops[i]).ToList(), n => Begin(admin[n]), (n, r) => Finish(admin[n], r), ct);

            bool noPoint = restorePoint && ops.Count > 0 && results[0] is not { Ok: true };
            foreach (int i in todo.Except(admin))
            {
                if (noPoint) { results[i] = new OpResult(false, L.T("Не выполнялось: нет точки восстановления"), Cancelled: true); continue; }
                if (ct.IsCancellationRequested) { results[i] = OpResult.Cancel; continue; }
                Journal.Add(entries[i]!);
                Begin(i);
                OpResult r;
                try { r = await _system.RunAsync(ops[i], new Progress<double>(p => progress?.Report(new OpProgress(i, ops.Count, ops[i], p))), ct); }
                catch (OperationCanceledException) { r = OpResult.Cancel; }
                catch (Exception ex) { r = OpResult.Fail(ex.Message); }
                await Task.Run(() => Finish(i, r));
            }
            return ops.Select((op, i) => (op, results[i] ?? OpResult.Cancel)).ToList();
        }
        finally { _one.Release(); }
    }

    /// <summary>Вернуть как было.</summary>
    public async Task<OpResult> UndoAsync(JournalEntry e, IProgress<OpProgress>? progress, CancellationToken ct)
    {
        if (!Journal.CanUndo(e) || Journal.UndoOp(e) is not { } op) return OpResult.Fail(L.T("Эту операцию вернуть нельзя"));
        var r = (await ApplyAsync(new[] { op }, false, progress, ct, isUndo: true))[0].Result;
        if (r.Ok) Journal.Update(() => e.Undone = true);
        return r;
    }

    /// <summary>Состояние уже такое, какого хотим. Сравниваем по смыслу: у автозагрузки «включено» бывает записано по-разному.</summary>
    public static bool Matches(OptimizerOp op, string state) => op.Kind switch
    {
        OpKind.RemoveApp or OpKind.Deprovision or OpKind.UninstallProgram => state == "absent",
        OpKind.RestoreApp => state == "installed",
        OpKind.Startup when op.Value is "on" or "off" => StartupMarks.IsOn(op.Target, state) == (op.Value == "on"),
        OpKind.Tweak when op.Value == "on" => TweakRules.Find(op.Target) is { } t && state == TweakRules.LightRaw(t),
        // Запущена служба или нет, решает и сама Windows (по событиям), поэтому итог судим по типу запуска.
        OpKind.Service => ServiceRules.Parse(state)?.Start == ServiceRules.Parse(op.Value)?.Start,
        _ => state == op.Value,
    };
}
