// Проверка Windows Optimizer (src/WinStyler.Core/Optimizer) без окон:
//   dotnet run --project tools/optimizertest -c Release           — на выдуманной Windows (MockSystem), настоящую не трогает
//   dotnet run --project tools/optimizertest -c Release -- scan   — только прочитать настоящую Windows и напечатать, что нашлось
//   dotnet run --project tools/optimizertest -c Release -- live   — настоящие операции, но лишь над записями, которые тест сам создал и сам удалит
using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;

Console.OutputEncoding = Encoding.UTF8;
L.Init("ru");
int passed = 0, failed = 0;
string root = Path.Combine(Path.GetTempPath(), "winstyler-optimizertest-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(root);

async Task Test(string name, Func<Task> body)
{
    try { await body(); passed++; Console.WriteLine($"  ok    {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  FAIL  {name}\n        {ex.GetType().Name}: {ex.Message}\n        {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Program"))?.Trim()}"); }
}
void Check(bool ok, string what) { if (!ok) throw new Exception("не выполнено: " + what); }
void Equal<T>(T want, T got, string what = "") { if (!EqualityComparer<T>.Default.Equals(want, got)) throw new Exception($"{what}: ждали «{want}», получили «{got}»"); }

(MockSystem Sys, OptimizerEngine Eng) New(int build = 26100) { var m = new MockSystem(build); return (m, new OptimizerEngine(m, new Journal(null))); }
async Task<List<OpResult>> Run(OptimizerEngine e, bool point, params OptimizerOp[] ops) => (await e.ApplyAsync(ops, point, null, default)).Select(x => x.Result).ToList();
const string Copilot = "Microsoft.Copilot_8wekyb3d8bbwe", Skype = "Microsoft.SkypeApp_8wekyb3d8bbwe", Xbox = "Microsoft.GamingApp_8wekyb3d8bbwe";
OptimizerOp Remove(string f) => new(OpKind.RemoveApp, f, f);
OptimizerOp Service(string id, string v) => new(OpKind.Service, id, id, v);

// Второй процесс для проверки канала: помощник с выдуманной Windows вместо настоящей.
if (args is ["worker", var pipeName])
{
    AdminHost.Serve(pipeName, new AdminHost.Setup(Environment.ProcessPath!, 26100, (op, sid, ct) =>
    {
        if (op.Target == "MapsBroker") Environment.Exit(3); // «помощник упал»
        Thread.Sleep(250);
        return op.Target == "Fax" ? OpResult.Fail("ошибка «кавычки» \n и строки") : new OpResult(true, Note: sid, Freed: 42);
    }, _ => true, (_, _) => { }));
    return 0;
}
if (args.Contains("scan")) { ScanReal(); return 0; }

Console.WriteLine("Защита");
await Test("защищённые приложения, службы и мусор на входе отклоняются", () =>
{
    OptimizerOp[] bad =
    {
        Remove("Microsoft.WindowsStore_8wekyb3d8bbwe"), Remove("Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe"), Remove("Microsoft.SecHealthUI_8wekyb3d8bbwe"), Remove("Microsoft.Win32WebViewHost_cw5n1h2txyewy"),
        Remove("Microsoft.VCLibs.140.00_8wekyb3d8bbwe"), Remove("MicrosoftWindows.Client.CBS_cw5n1h2txyewy"), Remove("Microsoft.Windows.ShellExperienceHost_cw5n1h2txyewy"),
        Remove("x; shutdown /r"), Remove("..\\..\\x_8wekyb3d8bbwe"), Remove(""),
        new(OpKind.Deprovision, "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe", ""),
        Service("WinDefend", "disabled;stopped"), Service("wuauserv", "disabled;stopped"), Service("mpssvc", "manual;running"), Service("Dhcp", "disabled;stopped"), Service("NoSuchSvc", "disabled;stopped"),
        Service("DiagTrack", "kernel;stopped"), Service("DiagTrack", "disabled"), Service("DiagTrack", "disabled;stopped;x"),
        new(OpKind.Feature, "SearchEngine-Client-Package", "", "off"), new(OpKind.Feature, "Windows-Defender-Default-Definitions", "", "off"), new(OpKind.Feature, "NetFx3 /Remove", "", "off"), new(OpKind.Feature, "NetFx3", "", "maybe"),
        new(OpKind.Feature, "XPS.Viewer~~~~0.0.1.0", "", "off"), new(OpKind.Capability, "NetFx3", "", "off"),
        new(OpKind.Startup, "HKLM|SecurityHealth", "", "off"), new(OpKind.Startup, "HKLM|SecurityHealth", "", "raw:0300"), new(OpKind.Startup, "HKEY|x", "", "off"), new(OpKind.Startup, "HKCU|x", "", "raw:zz"), new(OpKind.Startup, "HKCU|", "", "off"),
        new(OpKind.Startup, "Store|Bad|Task", "", "off"), new(OpKind.Startup, @"Store|MSTeams_8wekyb3d8bbwe|a\b", "", "off"),
        new(OpKind.Tweak, "no-such", "", "on"), new(OpKind.Tweak, "game-dvr", "", "raw:1"), new(OpKind.Tweak, "game-dvr", "", "raw:1,evil"), new(OpKind.Tweak, "game-dvr", "", "off"),
        new(OpKind.Clean, @"C:\Users", ""), new(OpKind.UninstallProgram, @"HKCU|a\b", ""), new(OpKind.UninstallProgram, "cmd", ""), new((OpKind)99, "x", ""),
    };
    foreach (var op in bad) Check(SafetyPolicy.Check(op, 26100) != null, "отклонить " + op);
    return Task.CompletedTask;
});
await Test("обычные операции разрешены", () =>
{
    OptimizerOp[] good =
    {
        Remove(Copilot), Remove("Microsoft.Windows.DevHome_8wekyb3d8bbwe"), Remove("Microsoft.Windows.Photos_8wekyb3d8bbwe"), Remove("5319275A.WhatsAppDesktop_cv1g1gvanyjgm"), Service("DiagTrack", "disabled;stopped"), Service("XblGameSave", "manual;stopped"),
        new(OpKind.Feature, "NetFx3", "", "on"), new(OpKind.Capability, "XPS.Viewer~~~~0.0.1.0", "", "off"), new(OpKind.Startup, "HKCU|Steam", "", "off"), new(OpKind.Startup, "HKLM|SecurityHealth", "", "on"), new(OpKind.Startup, "HKCU|Steam", "", "raw:absent"),
        new(OpKind.Tweak, "game-dvr", "", "raw:1,-"), new(OpKind.Tweak, "window-animations", "", "raw:1"), new(OpKind.Clean, "temp", ""), new(OpKind.RestorePoint, "", ""),
    };
    foreach (var op in good) Equal(null, SafetyPolicy.Check(op, 26100), op.ToString());
    return Task.CompletedTask;
});
await Test("настройки подходят своей версии Windows", () =>
{
    var widgets = new OptimizerOp(OpKind.Tweak, "widgets", "", "on");
    var back = new OptimizerOp(OpKind.Tweak, "background-apps", "", "on");
    Check(SafetyPolicy.Check(widgets, 19045) != null && SafetyPolicy.Check(widgets, 26100) == null, "виджеты — только Windows 11");
    Check(SafetyPolicy.Check(back, 19045) == null && SafetyPolicy.Check(back, 26100) != null, "фоновые приложения — только Windows 10");
    Check(New(19045).Sys.ReadTweaks().All(t => t.Id != "widgets"), "в Windows 10 виджетов нет в списке");
    return Task.CompletedTask;
});
await Test("правила согласованы: нет дублей, «красные» не меняются, зависимости существуют", () =>
{
    Equal(ServiceRules.All.Count, ServiceRules.All.Select(s => s.Id.ToLowerInvariant()).Distinct().Count(), "службы");
    Equal(FeatureRules.All.Count, FeatureRules.All.Select(s => s.Id).Distinct().Count(), "компоненты");
    foreach (var s in ServiceRules.All.Where(s => s.Risk == RiskLevel.Red)) Check(SafetyPolicy.Check(Service(s.Id, "manual;stopped"), 26100) != null, s.Id);
    foreach (var n in FeatureRules.All.SelectMany(f => f.Needs)) Check(FeatureRules.Find(n) != null, n);
    foreach (var t in TweakRules.All) Check(TweakRules.ParseRaw(t, TweakRules.LightRaw(t)) != null, t.Id);
    return Task.CompletedTask;
});

Console.WriteLine("Операции (mock)");
await Test("находит установленные, не показывает отсутствующие", () =>
{
    var snap = New().Eng.Scan(ScanPart.All, default);
    Check(snap.Apps.Any(a => a.Id == Copilot) && snap.Apps.All(a => !a.Name.Contains("Cortana")), "Cortana не установлена — её нет");
    Equal(0, snap.Errors.Count, "ошибки");
    return Task.CompletedTask;
});
await Test("после изменения перечитывается только нужная часть", async () =>
{
    var (s, e) = New();
    var old = e.Scan(ScanPart.All, default);
    await Run(e, false, Service("DiagTrack", "disabled;stopped"), Remove(Copilot));
    var now = e.Scan(OptimizerEngine.Touched(new[] { OpKind.Service }), default, null, old);
    Check(now.Services.Single(x => x.Id == "DiagTrack").Start == ServiceStart.Disabled && ReferenceEquals(now.Apps, old.Apps), "службы новые, приложения прежние");
    Check(e.Scan(OptimizerEngine.Touched(new[] { OpKind.RemoveApp }), default, null, now).Apps.All(a => a.Id != Copilot), "приложения перечитаны");
});
await Test("удаление одного и нескольких приложений, без запроса прав", async () =>
{
    var (s, e) = New();
    Check((await Run(e, false, Remove(Copilot)))[0].Ok, "один");
    Check((await Run(e, false, Remove(Skype), Remove(Xbox))).All(r => r.Ok), "два");
    var left = s.ReadApps(default).Select(a => a.Id).ToHashSet();
    Check(!left.Contains(Copilot) && !left.Contains(Skype) && !left.Contains(Xbox) && left.Count > 3, "остальные на месте");
    Equal(0, s.ElevationRequests, "UAC");
    Equal(3, e.Journal.Entries.Count(x => x.Status == JournalStatus.Done), "журнал");
});
await Test("ошибка одного удаления не мешает другим и видна в журнале", async () =>
{
    var (s, e) = New();
    s.Fail.Add(Skype);
    var r = await Run(e, false, Remove(Copilot), Remove(Skype), Remove(Xbox));
    Check(r[0].Ok && !r[1].Ok && r[1].Error.Length > 0 && r[2].Ok, "итоги");
    Equal(JournalStatus.Failed, e.Journal.Entries.Single(x => x.Target == Skype).Status, "журнал");
    Check(!e.Journal.CanUndo(e.Journal.Entries.Single(x => x.Target == Skype)), "неудавшееся не возвращают");
});
await Test("Windows сказала «готово», но не применила — считаем ошибкой", async () =>
{
    var (s, e) = New();
    s.Ignore.Add(Copilot); s.Ignore.Add("DiagTrack");
    var r = await Run(e, false, Remove(Copilot), Service("DiagTrack", "disabled;stopped"));
    Check(!r[0].Ok && !r[1].Ok, "обе не удались");
});
await Test("отказ в UAC: системное не тронуто, обычное выполнено, в журнале нет лишнего", async () =>
{
    var (s, e) = New();
    s.DenyAdmin = true;
    var r = await Run(e, false, Service("DiagTrack", "disabled;stopped"), Remove(Copilot));
    Check(!r[0].Ok && r[0].Cancelled && r[1].Ok, "итоги");
    Equal(ServiceStart.Auto, s.ReadServices().Single(x => x.Id == "DiagTrack").Start, "служба");
    Equal(1, e.Journal.Entries.Count, "журнал");
});
await Test("на все системные операции — один запрос UAC; точка восстановления первой", async () =>
{
    var (s, e) = New();
    await Run(e, true, Remove(Copilot), Service("DiagTrack", "disabled;stopped"), new(OpKind.Feature, "WorkFolders-Client", "", "off"), new(OpKind.Startup, "HKLM32|Updater", "", "off"));
    Equal(1, s.ElevationRequests, "UAC");
    Equal(OpKind.RestorePoint, s.Executed[0].Kind, "первая операция");
    Equal(5, s.Executed.Count, "выполнено");
});
await Test("точка восстановления не создалась — ничего не меняем", async () =>
{
    var (s, e) = New();
    s.Fail.Add("RestorePoint");
    var r = await Run(e, true, Remove(Copilot), Service("DiagTrack", "disabled;stopped"));
    Check(r.All(x => !x.Ok), "всё остановлено");
    Equal(1, s.Executed.Count, "выполнена только попытка создать точку");
    Equal(1, e.Journal.Entries.Count, "журнал");
});
await Test("отмена посреди набора: начатое закончено, остальное не начато", async () =>
{
    var (s, e) = New();
    using var cts = new CancellationTokenSource();
    var progress = new Now(p => { if (p.Index == 1) cts.Cancel(); });
    var r = await e.ApplyAsync(new[] { Remove(Copilot), Remove(Skype), Remove(Xbox) }, false, progress, cts.Token);
    Check(r[0].Result.Ok && r[1].Result.Ok && r[2].Result is { Ok: false, Cancelled: true }, "итоги");
    Equal(2, s.Executed.Count, "выполнено");
});
await Test("повтор того же — ничего не делает и не засоряет журнал", async () =>
{
    var (s, e) = New();
    await Run(e, false, Service("DiagTrack", "disabled;stopped"));
    Check((await Run(e, false, Service("DiagTrack", "disabled;stopped")))[0].Ok, "ок");
    Equal(1, e.Journal.Entries.Count, "журнал"); Equal(1, s.Executed.Count, "выполнено");
});

Console.WriteLine("Помощник администратора (настоящий канал, второй процесс, Windows выдуманная)");
async Task<(OpResult?[] Results, List<int> Started)> Elevated(CancellationToken ct, Action<int>? onStart, params OptimizerOp[] ops)
{
    var results = new OpResult?[ops.Length]; var started = new List<int>();
    var run = AdminClient.RunAsync(ops, i => { started.Add(i); onStart?.Invoke(i); }, (i, r) => results[i] = r, ct, name => Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "worker", name }, CreateNoWindow = true }));
    await run.WaitAsync(TimeSpan.FromSeconds(30));
    return (results, started);
}
await Test("операции доходят, ответы и ошибки возвращаются, чужое отклоняется на той стороне", async () =>
{
    var (r, started) = await Elevated(default, null, Service("DiagTrack", "disabled;stopped"), Service("Fax", "disabled;stopped"), Service("WinDefend", "disabled;stopped"), Remove(Copilot));
    Check(r[0] is { Ok: true, Freed: 42 } && r[0]!.Note.StartsWith("S-1-"), "первая: " + r[0]);
    Check(r[1] is { Ok: false } && r[1]!.Error.Contains("«кавычки» \n"), "текст ошибки цел");
    Check(r[2] is { Ok: false } && r[3] is { Ok: false } && started.SequenceEqual(new[] { 0, 1 }), "Защитник и операция без прав не начинались");
});
await Test("отмена: помощник доделывает текущее и останавливается", async () =>
{
    using var cts = new CancellationTokenSource();
    var (r, started) = await Elevated(cts.Token, _ => cts.Cancel(), Service("DiagTrack", "disabled;stopped"), Service("SysMain", "disabled;stopped"), Service("WSearch", "disabled;stopped"));
    Check(r[0]!.Ok && r[2] is { Ok: false, Cancelled: true } && started.Count < 3, "итоги: " + string.Join(", ", r.Select(x => x!.Ok)));
});
await Test("помощник упал посередине — оставшееся считается неудачей, программа не виснет", async () =>
{
    var (r, _) = await Elevated(default, null, Service("DiagTrack", "disabled;stopped"), Service("MapsBroker", "disabled;stopped"), Service("SysMain", "disabled;stopped"));
    Check(r[0]!.Ok && r[1] is { Ok: false, Cancelled: false } && r[2] is { Ok: false }, "итоги");
});

Console.WriteLine("Возврат");
await Test("служба, компонент, автозагрузка, настройка возвращаются точь-в-точь", async () =>
{
    var (s, e) = New();
    OptimizerOp[] ops =
    {
        Service("DiagTrack", "disabled;stopped"), new(OpKind.Feature, "WorkFolders-Client", "", "off"), new(OpKind.Startup, "HKCU|Steam", "", "off"), new(OpKind.Startup, "HKCU|Discord", "", "off"),
        new(OpKind.Startup, "Store|MSTeams_8wekyb3d8bbwe|TeamsTfwStartupTask", "", "off"), new(OpKind.Startup, "HKCU|Spotify", "", "on"), new(OpKind.Tweak, "game-dvr", "", "on"), new(OpKind.Tweak, "edge-background", "", "on"), new(OpKind.Tweak, "window-animations", "", "on"),
    };
    var before = ops.Select(s.ReadState).ToList();
    Check((await Run(e, false, ops)).All(r => r.Ok), "применить");
    for (int i = 0; i < ops.Length; i++) Check(s.ReadState(ops[i]) != before[i], "изменилось " + ops[i].Target);
    foreach (var x in e.Journal.Entries.Where(x => !x.IsUndo).ToList()) Check((await e.UndoAsync(x, null, default)).Ok, "вернуть " + x.Target);
    for (int i = 0; i < ops.Length; i++) Equal(before[i], s.ReadState(ops[i]), ops[i].Target);
    Check(e.Journal.Entries.All(x => !e.Journal.CanUndo(x)), "второй раз возвращать нечего");
});
await Test("необычное прежнее значение, которое потом не вернуть, не трогаем", async () =>
{
    var (s, e) = New();
    OptimizerOp edge = new(OpKind.Tweak, "edge-background", "", "raw:1,2");
    Check(SafetyPolicy.Check(edge, 26100) != null && SafetyPolicy.Check(edge with { Value = "raw:1,-" }, 26100) == null, "с правами администратора — только 0, 1 или «не было»");
    Check(SafetyPolicy.Check(new(OpKind.Tweak, "game-dvr", "", "raw:5,1"), 26100) == null, "свои настройки пользователя возвращаются любыми");
    Check((await Run(e, false, edge with { Value = "on" }))[0].Ok && s.Executed.Count == 1, "обычное значение меняется");
});
await Test("вернуть можно только последнее изменение цели, потом — предыдущее", async () =>
{
    var (s, e) = New();
    await Run(e, false, Service("DiagTrack", "manual;running"));
    await Run(e, false, Service("DiagTrack", "disabled;stopped"));
    var last = e.Journal.Entries[0]; var first = e.Journal.Entries[1];
    Check(e.Journal.CanUndo(last) && !e.Journal.CanUndo(first), "порядок");
    Check(!(await e.UndoAsync(first, null, default)).Ok, "первое пока нельзя");
    await e.UndoAsync(last, null, default);
    Equal(ServiceStart.Manual, s.ReadServices().Single(x => x.Id == "DiagTrack").Start);
    Check(e.Journal.CanUndo(first), "теперь можно");
    await e.UndoAsync(first, null, default);
    Equal("auto;running", s.ReadState(Service("DiagTrack", "")));
});
await Test("приложение: возврат с диска, а если файлов нет — подсказка про Store", async () =>
{
    var (s, e) = New();
    await Run(e, false, Remove(Copilot), Remove(Skype));
    Check((await e.UndoAsync(e.Journal.Entries.Single(x => x.Target == Copilot), null, default)).Ok, "вернулось");
    s.NoLocalRestore = true;
    var x = e.Journal.Entries.First(x => x.Target == Skype);
    var r = await e.UndoAsync(x, null, default);
    Check(!r.Ok && r.Note == AppScanner.StoreHint && !x.Undone && e.Journal.CanUndo(x), "можно попробовать ещё раз");
});
await Test("очистка: сколько освобождено — в журнале, вернуть нельзя", async () =>
{
    var (s, e) = New();
    var r = await Run(e, false, new OptimizerOp(OpKind.Clean, "temp", "temp"));
    Equal(1_800_000_000L, r[0].Freed); Equal(1_800_000_000L, e.Journal.Entries[0].Freed);
    Check(!e.Journal.CanUndo(e.Journal.Entries[0]), "не возвращается");
});
await Test("журнал переживает перезапуск; оборванную операцию можно вернуть; битый файл не теряется", async () =>
{
    string file = Path.Combine(root, "history.json");
    var m = new MockSystem(); var e = new OptimizerEngine(m, new Journal(file));
    await Run(e, false, new OptimizerOp(OpKind.Startup, "HKCU|Steam", "Steam", "off"));
    e.Journal.Add(new JournalEntry { Kind = OpKind.Service, Target = "SysMain", Title = "SysMain", Old = "auto;running", Status = JournalStatus.Started });
    var e2 = new OptimizerEngine(m, new Journal(file));
    Equal(2, e2.Journal.Entries.Count);
    Check(e2.Journal.CanUndo(e2.Journal.Entries[0]) && e2.Journal.CanUndo(e2.Journal.Entries[1]), "обе");
    Check((await e2.UndoAsync(e2.Journal.Entries[1], null, default)).Ok, "возврат из файла");
    Equal("raw:absent", m.ReadState(new(OpKind.Startup, "HKCU|Steam", "")));
    File.WriteAllText(file, "{ битый");
    Equal(0, new Journal(file).Entries.Count); Check(File.Exists(file + ".broken"), "копия");
});
await Test("журнал нельзя записать — Windows не меняем", async () =>
{
    string file = Path.Combine(root, "locked.json");
    Directory.CreateDirectory(file); // на месте файла — папка: запись невозможна
    var m = new MockSystem(); var e = new OptimizerEngine(m, new Journal(file));
    foreach (var op in new[] { Remove(Copilot), Service("DiagTrack", "disabled;stopped") })
    {
        bool threw = false;
        try { await Run(e, false, op); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { threw = true; }
        Check(threw, "исключение для " + op.Kind);
    }
    Equal(0, m.Executed.Count, "выполнено");
});
await Test("подправленный руками журнал не проходит защиту", async () =>
{
    var (s, e) = New();
    foreach (var (kind, target, old) in new[] { (OpKind.Service, "WinDefend", "disabled;stopped"), (OpKind.Tweak, "edge-background", "raw:1,2,3"), (OpKind.Startup, "HKLM|SecurityHealth", "raw:03") })
    {
        var x = new JournalEntry { Kind = kind, Target = target, Old = old, Status = JournalStatus.Done };
        e.Journal.Add(x);
        Check(!(await e.UndoAsync(x, null, default)).Ok, target);
    }
    Equal(0, s.Executed.Count);
});

Console.WriteLine("Советы и профили");
await Test("зависимости компонентов: платформу не выключить, пока включён WSL", () =>
{
    var f = New().Sys.ReadFeatures();
    Check(f.Single(x => x.Id == "VirtualMachinePlatform").Blocked.Length > 0 && f.Single(x => x.Id == "Microsoft-Windows-Subsystem-Linux").Blocked == "", "Blocked");
    return Task.CompletedTask;
});
await Test("профили: чем сильнее, тем больше; приложения не отмечены; красных и защищённых нет", () =>
{
    var snap = New().Eng.Scan(ScanPart.All, default);
    var plans = Enum.GetValues<LightProfile>().Select(p => Advisor.Plan(snap, p)).ToList();
    Check(plans[0].Count < plans[1].Count && plans[1].Count < plans[2].Count, "растёт: " + string.Join(" ", plans.Select(p => p.Count)));
    foreach (var p in plans)
    {
        Check(p.Count > 0 && p.All(i => SafetyPolicy.Check(i.Op, 26100) == null), "все операции разрешены");
        Check(p.Where(i => i.Op.Kind is OpKind.RemoveApp or OpKind.UninstallProgram).All(i => !i.Checked), "удаление — только по выбору");
        Check(p.Where(i => i.Checked).All(i => i.CanUndo || i.Op.Kind == OpKind.Clean), "отмеченное можно вернуть");
        Check(p.All(i => i.Op.Target is not ("WSearch" or "SysMain" or "HKLM|SecurityHealth")), "на жёстком диске SysMain не предлагаем");
    }
    Equal(LightProfile.Minimal, Advisor.Suggest(snap.Info));
    Equal(LightProfile.Balanced, Advisor.Suggest(snap.Info with { RamTotal = 32L << 30, Cores = 8, Disk = DiskKind.Ssd }));
    return Task.CompletedTask;
});
await Test("рекомендации: основаны на найденном, отклонённые не показываются", () =>
{
    var snap = New().Eng.Scan(ScanPart.All, default);
    var all = Advisor.Recommend(snap, Array.Empty<string>());
    Check(all.Any(r => r.Id == "junk") && all.Any(r => r.Id == "unused") && all.Any(r => r.Id == "startup-missing"), string.Join(",", all.Select(r => r.Id)));
    Check(all.All(r => r.Problem.Length > 0 && r.Solution.Length > 0 && r.Benefit.Length > 0 && r.Risk.Length > 0), "всё заполнено");
    Check(Advisor.Recommend(snap, new[] { "junk" }).All(r => r.Id != "junk"), "отклонено");
    Equal(0, Advisor.Recommend(new Snapshot(), Array.Empty<string>()).Count, "пустая система — нет советов");
    return Task.CompletedTask;
});

Console.WriteLine("Файлы и разбор строк");
await Test("очистка: старое удаляется, свежее, занятое и чужое за ссылкой — нет", () =>
{
    string d = Path.Combine(root, "junk"), outside = Path.Combine(root, "outside");
    Directory.CreateDirectory(Path.Combine(d, "sub")); Directory.CreateDirectory(outside);
    string Put(string p, int days) { File.WriteAllText(p, new string('x', 1000)); File.SetLastWriteTime(p, DateTime.Now.AddDays(-days)); return p; }
    string old = Put(Path.Combine(d, "sub", "old.tmp"), 3), fresh = Put(Path.Combine(d, "fresh.tmp"), 0), busy = Put(Path.Combine(d, "busy.tmp"), 3), alien = Put(Path.Combine(outside, "alien.txt"), 3);
    Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(d, "link")}\" \"{outside}\"") { CreateNoWindow = true })!.WaitForExit();
    Check(Directory.Exists(Path.Combine(d, "link")), "ссылка создана");
    Equal(2000L, JunkCatalog.Size(new[] { d }, default, TimeSpan.FromHours(6)), "размер");
    using (File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.None)) Equal(1000L, JunkCatalog.Delete(new[] { d }, default, TimeSpan.FromHours(6)), "удалено");
    Check(!File.Exists(old) && File.Exists(fresh) && File.Exists(busy) && File.Exists(alien), "файлы");
    // Системная очистка: путь формально внутри папки, а на деле ведёт наружу.
    Check(!SystemJunk.DeleteInside(Path.Combine(d, "link", "alien.txt"), d) && File.Exists(alien), "за ссылку не ходим");
    Check(SystemJunk.DeleteInside(busy, d) && !File.Exists(busy), "обычный файл удаляется");
    return Task.CompletedTask;
});
await Test("командная строка: кавычки, пробелы без кавычек, аргументы", () =>
{
    string exe = Path.Combine(root, "My App", "tool.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(exe)!); File.WriteAllText(exe, "");
    Equal((exe, "-a b"), CommandRunner.Split($"\"{exe}\" -a b"));
    Equal((exe, "-a b"), CommandRunner.Split($"{exe} -a b"));
    Equal(("MsiExec.exe", "/I{1}"), CommandRunner.Split("MsiExec.exe /I{1}"));
    Equal(("winget", "uninstall x"), CommandRunner.Split("winget uninstall x"));
    return Task.CompletedTask;
});

if (args.Contains("live")) await Live();

try { Directory.Delete(Path.Combine(root, "junk", "link")); Directory.Delete(root, true); } catch { /* ignore */ }
Console.WriteLine($"\nПройдено: {passed}, ошибок: {failed}");
return failed == 0 ? 0 : 1;

async Task Live()
{
    Console.WriteLine("Настоящая Windows (только свои записи)");
    const string run = @"Software\Microsoft\Windows\CurrentVersion\Run", approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinStylerOptimizerTest", mark = "WinStylerOptimizerTest", title = "OptimizerTest Program"; // программы на «WinStyler…» оптимизатор сам прячет

    var sys = new WindowsSystem(); var e = new OptimizerEngine(sys, new Journal(Path.Combine(root, "live.json")));
    await Test("автозагрузка: найти, выключить, вернуть", async () =>
    {
        using var k = Registry.CurrentUser.CreateSubKey(run);
        k.SetValue(mark, "\"" + Path.Combine(Environment.SystemDirectory, "where.exe") + "\" /?");
        try
        {
            StartupItem Item() => sys.ReadStartup().Single(i => i.Id == "HKCU|" + mark);
            Check(Item() is { Enabled: true, FileMissing: false } i && i.Publisher.Contains("Microsoft"), "найдена: " + Item());
            Check((await Run(e, false, Item().SetOp(false)))[0].Ok && !Item().Enabled && k.GetValue(mark) != null, "выключена, запись на месте");
            Check((await e.UndoAsync(e.Journal.Entries[0], null, default)).Ok && Item().Enabled, "возвращена");
            using var a = Registry.CurrentUser.OpenSubKey(approved);
            Check(a?.GetValue(mark) == null, "отметки снова нет, как и было");
        }
        finally { k.DeleteValue(mark, false); using var a = Registry.CurrentUser.OpenSubKey(approved, true); a?.DeleteValue(mark, false); }
    });
    await Test("обычная программа: найти, удалить её деинсталлятором", async () =>
    {
        using (var k = Registry.CurrentUser.CreateSubKey(uninstall))
        {
            k.SetValue("DisplayName", title); k.SetValue("Publisher", "Test");
            k.SetValue("UninstallString", "\"" + Path.Combine(Environment.SystemDirectory, "reg.exe") + $"\" delete \"HKCU\\{uninstall}\" /f");
        }
        try
        {
            var app = sys.ReadApps(default).Single(a => a.Name == title);
            var r = (await Run(e, false, app.RemoveOp))[0];
            Check(r.Ok, r.Error); Check(sys.ReadApps(default).All(a => a.Name != title), "исчезла из списка");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(uninstall, false); }
    });
    await Test("деинсталлятор ничего не удалил — честно говорим", async () =>
    {
        using (var k = Registry.CurrentUser.CreateSubKey(uninstall))
        {
            k.SetValue("DisplayName", title);
            k.SetValue("UninstallString", "\"" + Path.Combine(Environment.SystemDirectory, "where.exe") + "\" /?");
        }
        try { Check(!(await Run(e, false, new OptimizerOp(OpKind.UninstallProgram, "HKCU|WinStylerOptimizerTest", mark)))[0].Ok, "ошибка"); }
        finally { Registry.CurrentUser.DeleteSubKeyTree(uninstall, false); }
    });
}

void ScanReal()
{
    var e = new OptimizerEngine(new WindowsSystem(), new Journal(null));
    var sw = Stopwatch.StartNew();
    var s = e.Scan(ScanPart.All, default, x => Console.WriteLine($"[{sw.ElapsedMilliseconds,6} мс] {x}"));
    Console.WriteLine($"[{sw.ElapsedMilliseconds,6} мс] готово\n{s.Info}\n");
    foreach (var a in s.Apps.OrderBy(a => a.IsStore).ThenBy(a => a.Group)) Console.WriteLine($"APP {(a.Optional ? "*" : " ")} {a.Group,-9} {a.Name} | {a.Publisher} | {a.Id} | заготовка={a.Provisioned} | запуск={a.LastUsed:d} | значок={a.IconPath}");
    foreach (var f in s.Features) Console.WriteLine($"FEATURE {(f.Enabled ? "ВКЛ " : "выкл")} {f.Name} {f.Blocked}");
    foreach (var v in s.Services) Console.WriteLine($"SERVICE {v.Risk,-6} {v.Start,-8} {(v.Running ? "работает" : "-"),-8} {v.Id}: {v.Name}");
    foreach (var u in s.Startup) Console.WriteLine($"STARTUP {(u.Enabled ? "ВКЛ " : "выкл")} {u.Name} | {u.Publisher} | {u.Source} | {u.FilePath} {(u.FileMissing ? "НЕТ ФАЙЛА" : "")} {u.Locked}");
    foreach (var t in s.Tweaks) Console.WriteLine($"TWEAK {(t.Applied ? "облегчено" : "обычно   ")} {t.Name}");
    foreach (var j in s.Junk) Console.WriteLine($"JUNK {j.Id,-12} {(j.Bytes is { } b ? (b / 1_000_000) + " МБ" : "нужны права")}");
    foreach (var h in Advisor.Health(s)) Console.WriteLine($"HEALTH {h.State} {h.Title}: {h.Value}");
    foreach (var r in Advisor.Recommend(s, Array.Empty<string>())) Console.WriteLine($"ADVICE {r.Title} — {r.Problem}");
    foreach (var x in s.Errors) Console.WriteLine("ERROR " + x.Text);
}

sealed class Now(Action<OpProgress> on) : IProgress<OpProgress> { public void Report(OpProgress p) => on(p); }
