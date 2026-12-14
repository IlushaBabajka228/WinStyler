using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>Сведения о компьютере и системные параметры (только документированные вызовы Windows).</summary>
public static class SystemApi
{
    // ---------- Анимации ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, ref ANIMATIONINFO info, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, IntPtr value, uint flags);

    private const uint UpdateAndNotify = 0x1 | 0x2; // SPIF_UPDATEINIFILE | SPIF_SENDCHANGE

    public static bool WindowAnimations
    {
        get
        {
            var i = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>() };
            return SystemParametersInfoW(0x0048, i.cbSize, ref i, 0) && i.iMinAnimate != 0;
        }
        set
        {
            var i = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>(), iMinAnimate = value ? 1 : 0 };
            if (!SystemParametersInfoW(0x0049, i.cbSize, ref i, UpdateAndNotify)) throw new System.ComponentModel.Win32Exception();
        }
    }

    public static bool ControlAnimations
    {
        get => SystemParametersInfoW(0x1042, 0, out int on, 0) && on != 0;
        set
        {
            if (!SystemParametersInfoW(0x1043, 0, (IntPtr)(value ? 1 : 0), UpdateAndNotify)) throw new System.ComponentModel.Win32Exception();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);

    /// <summary>Сообщить программам, что системная настройка поменялась.</summary>
    public static void Broadcast(string area) =>
        SendMessageTimeoutW((IntPtr)0xFFFF, 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, area, 0x0002 /* SMTO_ABORTIFHUNG */, 100, out _);

    // ---------- Компьютер ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    public static SystemInfo ReadInfo()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref mem);
        string drive = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        long total = 0, free = 0;
        try { var d = new DriveInfo(drive); total = d.TotalSize; free = d.AvailableFreeSpace; } catch { /* покажем «—» */ }

        return new SystemInfo
        {
            Windows = WindowsName(), Build = Environment.OSVersion.Version.Build,
            Cpu = CpuName(), Cores = PhysicalCores(),
            RamTotal = (long)mem.ullTotalPhys, RamUsed = (long)(mem.ullTotalPhys - mem.ullAvailPhys),
            DiskTotal = total, DiskFree = free, DiskName = drive, Disk = DiskType(drive),
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
            RestartPending = RestartPending(), HasPrinters = HasPrinters(),
        };
    }

    private static RegistryKey? Machine(string key)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return root.OpenSubKey(key);
    }

    private static string WindowsName()
    {
        using var k = Machine(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        int build = Environment.OSVersion.Version.Build;
        string name = k?.GetValue("ProductName") as string ?? "Windows";
        // В реестре Windows 11 до сих пор написано «Windows 10» — так решила Microsoft.
        if (build >= 22000) name = name.Replace("Windows 10", "Windows 11");
        string version = k?.GetValue("DisplayVersion") as string ?? "";
        return $"{name} {version}".Trim() + " · " + L.F("сборка {0}", build + "." + (k?.GetValue("UBR") ?? 0));
    }

    private static string CpuName()
    {
        using var k = Machine(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        var name = k?.GetValue("ProcessorNameString") as string ?? "—";
        return string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relation, IntPtr buffer, ref int length);

    private static int PhysicalCores()
    {
        int len = 0;
        GetLogicalProcessorInformationEx(0 /* RelationProcessorCore */, IntPtr.Zero, ref len);
        if (len == 0) return Environment.ProcessorCount;
        var buf = Marshal.AllocHGlobal(len);
        try
        {
            if (!GetLogicalProcessorInformationEx(0, buf, ref len)) return Environment.ProcessorCount;
            int count = 0;
            for (int at = 0; at < len; at += Marshal.ReadInt32(buf, at + 4)) count++;
            return count;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, int[] input, int inSize, byte[] output, int outSize, out int returned, IntPtr overlapped);

    /// <summary>SSD или обычный диск: спрашиваем, тратит ли накопитель время на перемещение головок.</summary>
    private static DiskKind DiskType(string drive)
    {
        using var h = CreateFileW(@"\\.\" + drive, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) return DiskKind.Unknown;
        var result = new byte[12];
        bool ok = DeviceIoControl(h, 0x002D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, new[] { 7 /* SeekPenalty */, 0, 0 }, 12, result, result.Length, out int n, IntPtr.Zero);
        return !ok || n < 9 ? DiskKind.Unknown : result[8] != 0 ? DiskKind.Hdd : DiskKind.Ssd;
    }

    private static bool RestartPending()
    {
        using var a = Machine(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        using var b = Machine(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        return a != null || b != null;
    }

    private static bool HasPrinters()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Devices");
        if (k == null) return false;
        string[] virtualOnes = { "Microsoft Print to PDF", "Microsoft XPS", "OneNote", "Fax", "Факс" };
        return k.GetValueNames().Any(n => !virtualOnes.Any(v => n.Contains(v, StringComparison.OrdinalIgnoreCase)));
    }

    // ---------- Компоненты (через WMI — читается без прав администратора) ----------

    public static Dictionary<string, bool> ReadFeatures()
    {
        dynamic wmi = Marshal.BindToMoniker(@"winmgmts:{impersonationLevel=impersonate}!\\.\root\cimv2");
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        // У объектов этого класса «dynamic» падает с E_FAIL на любом свойстве, а обычный вызов по имени работает.
        static object? Get(object item, string name) => item.GetType().InvokeMember(name, System.Reflection.BindingFlags.GetProperty, null, item, null);
        foreach (object f in wmi.ExecQuery("SELECT Name, InstallState FROM Win32_OptionalFeature"))
        {
            int state = Convert.ToInt32(Get(f, "InstallState"));
            if (state is 1 or 2 && Get(f, "Name") is string name) result[name] = state == 1; // 3 — удалён с диска, 4 — неизвестно
        }
        return result;
    }

    /// <summary>Установлена ли дополнительная возможность: есть ли её пакет в состоянии «Установлен» (0x70).</summary>
    public static Dictionary<string, bool> ReadCapabilities(IEnumerable<FeatureRules.Rule> rules)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        using var k = Machine(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages");
        if (k == null) return result;
        var names = k.GetSubKeyNames();
        foreach (var r in rules)
        {
            bool on = false;
            foreach (var n in names)
            {
                if (!n.StartsWith(r.Package, StringComparison.OrdinalIgnoreCase)) continue;
                using var p = k.OpenSubKey(n);
                if (p?.GetValue("CurrentState") is int s && s == 0x70) { on = true; break; }
            }
            result[r.Id] = on;
        }
        return result;
    }

    // ---------- Точка восстановления ----------

    /// <summary>Создать точку восстановления Windows. Нужны права администратора.</summary>
    public static OpResult CreateRestorePoint(string title)
    {
        static int Count()
        {
            dynamic wmi = Marshal.BindToMoniker(@"winmgmts:{impersonationLevel=impersonate}!\\.\root\default");
            int n = 0;
            foreach (dynamic _ in wmi.InstancesOf("SystemRestore")) n++;
            return n;
        }
        try
        {
            int before = Count();
            dynamic sr = Marshal.BindToMoniker(@"winmgmts:{impersonationLevel=impersonate}!\\.\root\default:SystemRestore");
            int code = Convert.ToInt32(sr.CreateRestorePoint(title, 12 /* MODIFY_SETTINGS */, 100 /* BEGIN_SYSTEM_CHANGE */));
            if (code == 1058) return OpResult.Fail(L.T("Защита системы выключена в Windows. Включить: «Параметры» → «Система» → «Защита системы»"));
            if (code != 0) return OpResult.Fail(L.F("Windows не создала точку восстановления (код {0})", code));
            // Windows делает не больше одной точки в сутки и при этом отвечает «всё хорошо».
            return Count() > before ? new OpResult(true) : new OpResult(true, Note: L.T("Новая точка не понадобилась: Windows уже создавала точку за последние сутки"));
        }
        catch (Exception ex)
        {
            return OpResult.Fail(L.F("Windows не создала точку восстановления: {0}", ex.Message));
        }
    }
}

/// <summary>Запуск системных программ: только с полным путём и списком аргументов, с ожиданием и таймаутом.</summary>
public static class CommandRunner
{
    public sealed record Output(int Code, string Text, bool TimedOut);

    [DllImport("kernel32.dll")] private static extern int GetOEMCP();

    /// <summary>Программа из System32 без окна. Аргументы передаются списком — склеить из них другую команду нельзя.</summary>
    public static Output RunSystem(string exe, IEnumerable<string> args, TimeSpan timeout)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var enc = Encoding.GetEncoding(GetOEMCP());
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = enc, StandardErrorEncoding = enc, WorkingDirectory = Environment.SystemDirectory,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(exe);
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        bool exited = p.WaitForExit(timeout);
        if (!exited) { try { p.Kill(); p.WaitForExit(5000); } catch { /* уже закрылся */ } }
        Task.WaitAll(new Task[] { stdout, stderr }, 5000);
        string text = (stdout.IsCompletedSuccessfully ? stdout.Result : "") + (stderr.IsCompletedSuccessfully ? stderr.Result : "");
        return new Output(exited ? p.ExitCode : -1, text, !exited);
    }

    /// <summary>Разделить командную строку из реестра на программу и аргументы («C:\Program Files\x.exe -a» бывает и без кавычек).</summary>
    public static (string File, string Args) Split(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 0 ? (command[1..end], command[(end + 1)..].Trim()) : (command.Trim('"'), "");
        }
        for (int at = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); at >= 0; at = command.IndexOf(".exe", at + 4, StringComparison.OrdinalIgnoreCase))
        {
            int end = at + 4;
            if (end != command.Length && command[end] is not (' ' or ',')) continue;
            string file = command[..end];
            if (File.Exists(file) || !file.Contains('\\')) return (file, command[end..].Trim());
        }
        if (File.Exists(command)) return (command, "");
        int space = command.IndexOf(' ');
        return space < 0 ? (command, "") : (command[..space], command[(space + 1)..].Trim());
    }
}
