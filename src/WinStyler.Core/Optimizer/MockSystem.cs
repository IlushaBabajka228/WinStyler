namespace WinStyler.Core.Optimizer;

/// <summary>
/// Выдуманная Windows в памяти: для автотестов и для запуска <c>WinStyler.exe --optimizer-mock</c>.
/// Настоящую систему не читает и не меняет вообще.
/// </summary>
public sealed class MockSystem : IOptimizerSystem
{
    private readonly Dictionary<string, AppItem> _apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _provisioned = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _features = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (ServiceStart Start, bool Running)> _services = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (StartupItem Item, string Raw)> _startup = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _tweaks = new();
    private readonly Dictionary<string, long> _junk = new();
    private readonly HashSet<string> _removed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Цели, операции с которыми «сломаны».</summary>
    public HashSet<string> Fail { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Цели, у которых Windows отвечает «готово», но ничего не меняет.</summary>
    public HashSet<string> Ignore { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Пользователь нажал «Нет» в окне UAC.</summary>
    public bool DenyAdmin { get; set; }
    /// <summary>Приложения, файлов которых на диске уже нет: вернуть можно только из Store.</summary>
    public bool NoLocalRestore { get; set; }
    public int DelayMs { get; set; }
    public SystemInfo Info { get; set; }
    /// <summary>Что и в каком порядке выполнялось.</summary>
    public List<OptimizerOp> Executed { get; } = new();
    public int ElevationRequests { get; private set; }

    public bool IsMock => true;

    public MockSystem(int build = 26100)
    {
        Info = new SystemInfo
        {
            Windows = build >= 22000 ? "Windows 11 Home (mock)" : "Windows 10 Home (mock)", Build = build, Cpu = "Intel Celeron N4020 @ 1.10GHz", Cores = 2, RamTotal = 4L << 30, RamUsed = 35L * (1L << 30) / 10,
            DiskTotal = 120_000_000_000, DiskFree = 9_000_000_000, Disk = DiskKind.Hdd, Uptime = TimeSpan.FromDays(20),
        };

        void App(string package, string name, string publisher = "Microsoft Corporation", bool provisioned = true, DateTime? used = null)
        {
            string family = package + "_8wekyb3d8bbwe";
            var k = AppRules.Find(package);
            _apps[family] = new AppItem
            {
                Id = family, Name = name, Publisher = publisher, IsStore = true, Version = "1.0.0.0", Description = k?.Description ?? "", Caution = k?.Caution ?? "",
                Group = k?.Group ?? AppGroup.Other, Optional = k?.Optional ?? false, Provisioned = provisioned, LastUsed = used,
            };
            if (provisioned) _provisioned.Add(family);
        }
        App("Microsoft.Copilot", "Microsoft Copilot");
        App("Microsoft.SkypeApp", "Skype", used: DateTime.Now.AddDays(-400));
        App("Microsoft.GamingApp", "Xbox");
        App("Microsoft.XboxGamingOverlay", "Xbox Game Bar");
        App("Microsoft.BingNews", "Microsoft News");
        App("Microsoft.MicrosoftSolitaireCollection", "Solitaire & Casual Games");
        App("Clipchamp.Clipchamp", "Microsoft Clipchamp", used: DateTime.Now.AddDays(-120));
        App("Microsoft.WindowsCalculator", "Калькулятор", used: DateTime.Now.AddDays(-1));
        App("5319275A.WhatsAppDesktop", "WhatsApp", "WhatsApp Inc.", provisioned: false, used: DateTime.Now.AddHours(-3));

        void Program(string key, string name, string publisher, long size)
        {
            var (group, optional, about, caution) = AppRules.Classify(name, publisher);
            _apps["HKLM64|" + key] = new AppItem { Id = "HKLM64|" + key, Name = name, Publisher = publisher, Group = group, Optional = optional, Description = about, Caution = caution, Size = size, Version = "5.2" };
        }
        Program("McAfee", "McAfee LiveSafe", "McAfee, LLC", 900_000_000);
        Program("7zip", "7-Zip", "Igor Pavlov", 6_000_000);
        Program("LenovoVantage", "Lenovo Vantage Service", "Lenovo", 120_000_000);

        foreach (var f in FeatureRules.All) _features[f.Id] = f.Id is "WindowsMediaPlayer" or "WorkFolders-Client" or "Printing-PrintToPDFServices-Features" or "Microsoft-Windows-Subsystem-Linux" or "VirtualMachinePlatform" or "Browser.InternetExplorer~~~~0.0.11.0";
        foreach (var s in ServiceRules.All) _services[s.Id] = s.Risk == RiskLevel.Red || s.Id is "DiagTrack" or "SysMain" or "Spooler" or "MapsBroker" ? (ServiceStart.Auto, true) : (ServiceStart.Manual, false);

        void Start(string id, string name, string publisher, string raw, bool missing = false) => _startup[id] = (new StartupItem
        {
            Id = id, Name = name, Publisher = publisher, Source = "mock", Command = $@"C:\mock\{name}.exe", FilePath = $@"C:\mock\{name}.exe", NeedsAdmin = StartupMarks.NeedsAdmin(id), Locked = StartupMarks.LockReason(id), FileMissing = missing,
        }, raw);
        Start("HKCU|Steam", "Steam", "Valve", "raw:absent");
        Start("HKCU|Discord", "Discord", "Discord Inc.", "raw:020000000000000000000000");
        Start("HKCU|OldTool", "OldTool", "", "raw:absent", missing: true);
        Start("HKLM|SecurityHealth", "SecurityHealth", "Microsoft", "raw:060000000000000000000000");
        Start("HKLM32|Updater", "Updater", "Contoso", "raw:020000000000000000000000");
        Start("Store|MSTeams_8wekyb3d8bbwe|TeamsTfwStartupTask", "Microsoft Teams", "Microsoft", "raw:2");
        Start("HKCU|Spotify", "Spotify", "Spotify AB", "raw:0300000087030000913EC101");

        foreach (var t in TweakRules.All) _tweaks[t.Id] = "raw:" + string.Join(",", t.Values.Select(v => v.Root == TweakRules.Root.User ? "1" : "-").Concat(t.Param != TweakRules.Spi.None ? new[] { "1" } : Array.Empty<string>()));
        if (_tweaks.ContainsKey("background-apps")) _tweaks["background-apps"] = "raw:0";

        foreach (var c in JunkCatalog.All) _junk[c.Id] = 150_000_000;
        _junk["temp"] = 1_800_000_000;
    }

    public SystemInfo ReadInfo() => Info;
    public IReadOnlyList<AppItem> ReadApps(CancellationToken ct) { Wait(); return _apps.Values.Where(a => !_removed.Contains(a.Id)).Select(a => a with { Provisioned = _provisioned.Contains(a.Id) }).ToList(); }
    public IReadOnlyList<FeatureItem> ReadFeatures() => WindowsSystem.DescribeFeatures(_features);
    public IReadOnlyList<ServiceItem> ReadServices() => ServiceRules.All.Select(r => new ServiceItem(r.Id, r.Id, "", r.Effect, r.Risk, _services[r.Id].Start, _services[r.Id].Running)).ToList();
    public IReadOnlyList<StartupItem> ReadStartup() => _startup.Values.Select(x => x.Item with { Enabled = StartupMarks.IsOn(x.Item.Id, x.Raw) }).ToList();
    public IReadOnlyList<TweakItem> ReadTweaks() => TweakRules.All.Where(r => r.Fits(Info.Build)).Select(r => new TweakItem(r.Id, r.Name, r.Description, r.Effect, r.Risk, _tweaks[r.Id] == TweakRules.LightRaw(r), r.NeedsAdmin)).ToList();
    public JunkSize MeasureJunk(string id, CancellationToken ct) => new(id, id == "system-temp" ? null : _junk[id]);

    public string? ReadState(OptimizerOp op) => op.Kind switch
    {
        OpKind.RemoveApp or OpKind.RestoreApp or OpKind.UninstallProgram => _apps.ContainsKey(op.Target) && !_removed.Contains(op.Target) ? "installed" : "absent",
        OpKind.Deprovision => _provisioned.Contains(op.Target) ? "installed" : "absent",
        OpKind.Feature or OpKind.Capability => _features[op.Target] ? "on" : "off",
        OpKind.Service => ServiceRules.State(_services[op.Target].Start, _services[op.Target].Running),
        OpKind.Startup => _startup[op.Target].Raw,
        OpKind.Tweak => _tweaks[op.Target],
        _ => null,
    };

    public bool NeedsAdmin(OptimizerOp op) => SafetyPolicy.NeedsAdmin(op);

    private void Wait() { if (DelayMs > 0) Thread.Sleep(DelayMs); }

    public async Task<OpResult> RunAsync(OptimizerOp op, IProgress<double>? progress, CancellationToken ct)
    {
        if (DelayMs > 0)
            for (int i = 1; i <= 5; i++) { await Task.Delay(DelayMs / 5, ct); progress?.Report(i / 5.0); }
        return Execute(op);
    }

    public Task RunElevatedAsync(IReadOnlyList<OptimizerOp> ops, Action<int> started, Action<int, OpResult> done, CancellationToken ct) => Task.Run(() =>
    {
        ElevationRequests++;
        if (DenyAdmin)
        {
            for (int i = 0; i < ops.Count; i++) done(i, new OpResult(false, "UAC", Cancelled: true));
            return;
        }
        AdminSession.RunAll(ops, op => { Wait(); return Execute(op); }, Info.Build, _ => true, started, done, ct);
    });

    private OpResult Execute(OptimizerOp op)
    {
        Executed.Add(op);
        if (Fail.Contains(op.Target) || op.Kind == OpKind.RestorePoint && Fail.Contains("RestorePoint")) return OpResult.Fail("mock failure");
        if (Ignore.Contains(op.Target)) return new OpResult(true);
        switch (op.Kind)
        {
            case OpKind.RemoveApp or OpKind.UninstallProgram: _removed.Add(op.Target); break;
            case OpKind.RestoreApp:
                if (NoLocalRestore) return new OpResult(false, "mock: no files", Note: AppScanner.StoreHint);
                _removed.Remove(op.Target);
                break;
            case OpKind.Deprovision: _provisioned.Remove(op.Target); break;
            case OpKind.Feature or OpKind.Capability: _features[op.Target] = op.Value == "on"; break;
            case OpKind.Service: _services[op.Target] = ServiceRules.Parse(op.Value)!.Value; break;
            case OpKind.Startup:
                bool store = op.Target.StartsWith("Store|", StringComparison.Ordinal);
                string raw = op.Value switch { "on" => store ? "raw:2" : "raw:020000000000000000000000", "off" => store ? "raw:1" : "raw:030000000102030405060708", _ => op.Value };
                _startup[op.Target] = (_startup[op.Target].Item, raw);
                break;
            case OpKind.Tweak: _tweaks[op.Target] = op.Value == "on" ? TweakRules.LightRaw(TweakRules.Find(op.Target)!) : op.Value; break;
            case OpKind.Clean:
                long freed = _junk[op.Target];
                _junk[op.Target] = 0;
                return new OpResult(true, Freed: freed);
        }
        return new OpResult(true);
    }
}
