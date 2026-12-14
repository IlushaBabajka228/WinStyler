using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.ApplicationModel;
using Windows.Management.Deployment;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Установленные приложения: пакеты Store (тот же API, на котором стоят Get-AppxPackage и Remove-AppxPackage,
/// но без запуска PowerShell) и обычные программы из раздела Uninstall.
/// </summary>
public static class AppScanner
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Uninstall32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string ProvisionedKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications";

    // ---------- Store ----------

    private static string Safe(Func<string> read)
    {
        try { return read() ?? ""; } catch { return ""; }
    }

    private static IEnumerable<Package> UserPackages() => new PackageManager().FindPackagesForUser("").Where(p => !p.IsFramework && !p.IsResourcePackage);

    /// <summary>Название, издатель и значок всех пакетов (нужны и списку автозагрузки).</summary>
    public static Dictionary<string, (string Name, string Publisher, string Icon)> StoreNames()
    {
        var result = new Dictionary<string, (string, string, string)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in UserPackages())
        {
            try { result[p.Id.FamilyName] = (Name(p), Safe(() => p.PublisherDisplayName), Icon(p)); }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException) { /* повреждённый пакет */ }
        }
        return result;
    }

    private static string Name(Package p)
    {
        string name = Safe(() => p.DisplayName);
        return name.Length > 0 && !name.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase) ? name : p.Id.Name;
    }

    private static string Icon(Package p)
    {
        string aumid = Safe(() => p.GetAppListEntries().FirstOrDefault()?.AppUserModelId ?? "");
        return aumid.Length > 0 ? @"shell:AppsFolder\" + aumid : "";
    }

    public static List<AppItem> ReadStore(CancellationToken ct)
    {
        var provisioned = Provisioned().Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = UsageLog.Read();
        var result = new Dictionary<string, AppItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in UserPackages())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string family = p.Id.FamilyName;
                if (p.SignatureKind == PackageSignatureKind.System || AppRules.IsProtected(p.Id.Name) || !AppRules.IsFamilyName(family)) continue;
                var known = AppRules.Find(p.Id.Name);
                string icon = Icon(p);
                // Пакет без значка в «Пуске» — служебная часть другой программы. Показываем, только если знаем, что это.
                if (icon.Length == 0 && known == null) continue;
                string publisher = Safe(() => p.PublisherDisplayName);
                var guess = AppRules.Classify(Name(p), publisher);
                var v = p.Id.Version;
                result[family] = new AppItem
                {
                    Id = family, IsStore = true, Name = known?.Name.Length > 0 ? known.Name : Name(p),
                    Publisher = publisher, Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                    Description = known?.Description ?? (guess.Description.Length > 0 ? guess.Description : Safe(() => p.Description)), Caution = known?.Caution ?? guess.Caution,
                    Group = known?.Group ?? guess.Group,
                    Optional = known?.Optional ?? false, Provisioned = provisioned.Contains(family), IconPath = icon,
                    Location = Safe(() => p.InstalledPath), Installed = InstalledDate(p), LastUsed = used.ForFamily(family),
                };
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidOperationException) { /* пакет обновляется или повреждён */ }
        }
        return result.Values.ToList();
    }

    private static DateTime? InstalledDate(Package p)
    {
        try { return p.InstalledDate.LocalDateTime; } catch { return null; }
    }

    /// <summary>Заготовки для новых пользователей: PackageFamilyName → полное имя пакета.</summary>
    public static Dictionary<string, string> Provisioned()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hive.OpenSubKey(ProvisionedKey);
        foreach (var full in key?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            // Имя_версия_архитектура_ресурс_издатель
            var p = full.Split('_');
            if (p.Length == 5) result[p[0] + "_" + p[4]] = full;
        }
        return result;
    }

    public static bool IsInstalled(string family) => new PackageManager().FindPackagesForUser("", family).Any();

    public static async Task<OpResult> RemoveStore(string family, IProgress<double>? progress, CancellationToken ct)
    {
        var pm = new PackageManager();
        var packages = pm.FindPackagesForUser("", family).ToList();
        if (packages.Count == 0) return new OpResult(true, Note: L.T("Приложение уже удалено"));
        if (packages.Any(p => p.SignatureKind == PackageSignatureKind.System)) return OpResult.Fail(L.T("Это часть Windows — удалить нельзя"));
        foreach (var p in packages)
        {
            ct.ThrowIfCancellationRequested();
            var op = pm.RemovePackageAsync(p.Id.FullName);
            op.Progress = (_, x) => progress?.Report(x.percentage / 100.0);
            try
            {
                var r = await op.AsTask();
                if (r.ExtendedErrorCode is { } ex) return OpResult.Fail(Explain(ex, r.ErrorText));
            }
            catch (Exception ex) { return OpResult.Fail(Explain(ex, "")); }
        }
        return new OpResult(true);
    }

    /// <summary>Вернуть приложение, если его файлы ещё на диске (есть заготовка или другой пользователь). Иначе — только Microsoft Store.</summary>
    public static async Task<OpResult> RestoreStore(string family)
    {
        if (IsInstalled(family)) return new OpResult(true, Note: L.T("Приложение уже установлено"));
        try
        {
            var r = await new PackageManager().RegisterPackageByFamilyNameAsync(family, null, DeploymentOptions.None, null, null).AsTask();
            if (r.ExtendedErrorCode == null && IsInstalled(family)) return new OpResult(true);
        }
        catch { /* файлов на диске нет */ }
        return new OpResult(false, L.T("Файлов приложения на компьютере уже нет — его можно установить заново из Microsoft Store"), Note: StoreHint);
    }

    /// <summary>Пометка в результате: предложить открыть страницу приложения в Microsoft Store.</summary>
    public const string StoreHint = "store";

    private static string Explain(Exception ex, string text) => (uint)ex.HResult switch
    {
        0x80073CFA => L.T("Windows не даёт удалить это приложение (0x80073CFA). Возможно, оно занято или защищено системой"),
        0x80073D02 => L.T("Приложение сейчас работает. Закройте его и попробуйте ещё раз"),
        0x80070032 => L.T("Это часть Windows — удалить нельзя"),
        _ => $"{(text.Trim().Length > 0 ? text.Trim() : ex.Message.Trim())} (0x{ex.HResult:X8})",
    };

    /// <summary>Убрать заготовку для новых пользователей. Нужны права администратора.</summary>
    public static OpResult Deprovision(string family)
    {
        if (!Provisioned().TryGetValue(family, out var full)) return new OpResult(true, Note: L.T("Заготовки для новых пользователей уже нет"));
        return Dism(new[] { "/Online", "/Remove-ProvisionedAppxPackage", "/PackageName:" + full }, TimeSpan.FromMinutes(5));
    }

    /// <summary>DISM с разбором результата. 3010 — всё сделано, нужна перезагрузка.</summary>
    public static OpResult Dism(string[] args, TimeSpan timeout)
    {
        var r = CommandRunner.RunSystem("dism.exe", args, timeout);
        if (r.TimedOut) return OpResult.Fail(L.T("Windows не ответила за отведённое время"));
        if (r.Code is 0 or 3010) return new OpResult(true, NeedsRestart: r.Code == 3010);
        // Полезное — последние строки перед путём к журналу DISM.
        var lines = r.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.Contains("dism.log", StringComparison.OrdinalIgnoreCase) && !l.StartsWith('[')).ToList();
        return OpResult.Fail(L.F("DISM, код {0}: {1}", r.Code, string.Join(" ", lines.Skip(Math.Max(3, lines.Count - 2)))));
    }

    // ---------- Обычные программы ----------

    private static readonly (string Id, RegistryHive Hive, string Path)[] Places =
    {
        ("HKLM64", RegistryHive.LocalMachine, Uninstall), ("HKLM32", RegistryHive.LocalMachine, Uninstall32), ("HKCU", RegistryHive.CurrentUser, Uninstall),
    };

    private static RegistryKey? OpenProgram(string id)
    {
        int bar = id.IndexOf('|');
        if (bar <= 0) return null;
        var place = Places.FirstOrDefault(p => p.Id == id[..bar]);
        if (place.Id == null || id.IndexOf('\\', bar) >= 0) return null;
        using var hive = RegistryKey.OpenBaseKey(place.Hive, RegistryView.Registry64);
        return hive.OpenSubKey(place.Path + "\\" + id[(bar + 1)..]);
    }

    public static bool IsValidProgramId(string id)
    {
        int bar = id.IndexOf('|');
        return bar > 0 && bar < id.Length - 1 && Places.Any(p => p.Id == id[..bar]) && !id.Contains('\\');
    }

    public static bool ProgramExists(string id)
    {
        using var k = OpenProgram(id);
        return k?.GetValue("DisplayName") != null;
    }

    public static List<AppItem> ReadPrograms(CancellationToken ct)
    {
        var result = new List<AppItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (place, h, path) in Places)
        {
            using var hive = RegistryKey.OpenBaseKey(h, RegistryView.Registry64);
            using var root = hive.OpenSubKey(path);
            foreach (var sub in root?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                ct.ThrowIfCancellationRequested();
                using var k = root!.OpenSubKey(sub);
                if (k == null || sub.Contains('\\')) continue;
                string Text(string n) => k.GetValue(n)?.ToString()?.Trim() ?? "";
                string name = Text("DisplayName"), publisher = Text("Publisher");
                if (name.Length == 0 || Text("UninstallString").Length == 0) continue;
                // Служебные записи: части других программ и обновления Windows.
                if (k.GetValue("SystemComponent") is 1 || k.GetValue("NoRemove") is 1 || Text("ParentKeyName").Length > 0 || Text("ReleaseType").Contains("Update", StringComparison.OrdinalIgnoreCase)) continue;
                if (AppRules.IsProtectedProgram(name, publisher) || !seen.Add(name + "|" + Text("DisplayVersion"))) continue;
                var (group, optional, about, caution) = AppRules.Classify(name, publisher);
                if (sub.StartsWith("Steam App ", StringComparison.Ordinal)) group = AppGroup.Games;
                result.Add(new AppItem
                {
                    Id = place + "|" + sub, Name = name, Publisher = publisher, Version = Text("DisplayVersion"), Group = group, Optional = optional,
                    Description = about, Caution = caution, IconPath = IconFile(Text("DisplayIcon")), Location = Text("InstallLocation").Trim('"'),
                    Size = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : 0,
                    Installed = DateTime.TryParseExact(Text("InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null,
                });
            }
        }
        return result;
    }

    /// <summary>«C:\x.exe,0» → путь к файлу, если он есть.</summary>
    private static string IconFile(string s)
    {
        s = Environment.ExpandEnvironmentVariables(s.Trim());
        int comma = s.LastIndexOf(',');
        if (comma > 0 && int.TryParse(s[(comma + 1)..].Trim(), out _)) s = s[..comma];
        s = s.Trim().Trim('"');
        return s.Contains('\\') && File.Exists(s) ? s : "";
    }

    /// <summary>
    /// Запустить деинсталлятор самой программы и дождаться, пока он (и то, что он запустил) закончит.
    /// Он показывает свои окна и сам просит права, если нужно.
    /// </summary>
    public static async Task<OpResult> UninstallProgram(string id, CancellationToken ct)
    {
        string command, name, publisher;
        using (var k = OpenProgram(id))
        {
            if (k == null) return new OpResult(true, Note: L.T("Программа уже удалена"));
            command = k.GetValue("UninstallString")?.ToString() ?? "";
            name = k.GetValue("DisplayName")?.ToString() ?? "";
            publisher = k.GetValue("Publisher")?.ToString() ?? "";
        }
        if (AppRules.IsProtectedProgram(name, publisher)) return OpResult.Fail(L.T("Эта программа нужна Windows или другим программам"));
        if (command.Length == 0) return OpResult.Fail(L.T("У программы нет своего удаления"));

        var (file, args) = CommandRunner.Split(command);
        if (Path.GetFileNameWithoutExtension(file).Equals("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            // «/I{код}» открывает окно «Изменить / Исправить», а нам нужно удаление.
            int a = args.IndexOf('{'), b = args.IndexOf('}');
            if (a < 0 || b < a || !Guid.TryParse(args[a..(b + 1)], out var code)) return OpResult.Fail(L.T("Не удалось разобрать команду удаления"));
            file = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            args = "/X" + code.ToString("B").ToUpperInvariant();
        }

        int pid;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
            pid = p?.Id ?? 0;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return OpResult.Cancel; }
        catch (Exception ex) { return OpResult.Fail(L.F("Деинсталлятор не запустился: {0}", ex.Message)); }

        await ProcessTree.WaitAsync(pid, () => !ProgramExists(id), ct);
        return ProgramExists(id)
            ? OpResult.Fail(L.T("Программа пока на месте. Если окно удаления ещё открыто — закончите в нём и обновите список"))
            : new OpResult(true);
    }
}

/// <summary>Ожидание процесса вместе с потомками: деинсталляторы любят копировать себя во временную папку и закрываться.</summary>
internal static class ProcessTree
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr h, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr h, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    private static List<(uint Pid, uint Parent)> All()
    {
        var result = new List<(uint, uint)>();
        var h = CreateToolhelp32Snapshot(2, 0);
        if (h == new IntPtr(-1)) return result;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (bool ok = Process32FirstW(h, ref e); ok; ok = Process32NextW(h, ref e)) result.Add((e.th32ProcessID, e.th32ParentProcessID));
        }
        finally { CloseHandle(h); }
        return result;
    }

    /// <summary>Ждать, пока done() не станет истиной либо пока все потомки не закроются (и ещё три секунды).</summary>
    public static async Task WaitAsync(int pid, Func<bool> done, CancellationToken ct)
    {
        var family = new HashSet<uint> { (uint)pid };
        var quiet = Stopwatch.StartNew();
        while (!done() && quiet.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(300, ct);
            var all = All();
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var (p, parent) in all) if (p != 0 && family.Contains(parent) && family.Add(p)) grew = true;
            }
            if (pid != 0 && all.Any(a => family.Contains(a.Pid))) quiet.Restart();
        }
    }
}

/// <summary>
/// Когда приложение запускали в последний раз — по журналу Проводника (UserAssist).
/// Записи есть не для всех программ: нет записи — значит «неизвестно», а не «не пользовались».
/// </summary>
public sealed class UsageLog
{
    private readonly Dictionary<string, DateTime> _last = new(StringComparer.OrdinalIgnoreCase);

    public DateTime? ForFamily(string family) => _last.TryGetValue(family, out var d) ? d : null;

    public static UsageLog Read()
    {
        var log = new UsageLog();
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count");
        foreach (var coded in k?.GetValueNames() ?? Array.Empty<string>())
        {
            if (k!.GetValue(coded) is not byte[] { Length: >= 68 } data) continue;
            string name = Rot13(coded);
            int bang = name.IndexOf('!');
            if (bang <= 0) continue;
            long ft = BitConverter.ToInt64(data, 60);
            if (ft <= 0 || ft > DateTime.MaxValue.ToFileTimeUtc()) continue;
            var when = DateTime.FromFileTimeUtc(ft).ToLocalTime();
            string family = name[..bang];
            if (!log._last.TryGetValue(family, out var old) || when > old) log._last[family] = when;
        }
        return log;
    }

    private static string Rot13(string s) => string.Concat(s.Select(c =>
        c is >= 'a' and <= 'z' ? (char)('a' + (c - 'a' + 13) % 26) : c is >= 'A' and <= 'Z' ? (char)('A' + (c - 'A' + 13) % 26) : c));
}
