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
}
