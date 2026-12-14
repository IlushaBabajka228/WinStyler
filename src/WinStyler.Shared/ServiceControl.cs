using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>Службы Windows: чтение без прав администратора, изменение — с ними.</summary>
public static class ServiceControl
{
    private const uint SC_MANAGER_CONNECT = 1, QUERY_CONFIG = 1, CHANGE_CONFIG = 2, QUERY_STATUS = 4, ENUM_DEPENDENTS = 8, START = 0x10, STOP = 0x20;
    private const uint NoChange = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS { public uint Type, State, Accepted, Win32Exit, SpecificExit, CheckPoint, WaitHint; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ENUM_SERVICE_STATUS
    {
        public IntPtr Name, DisplayName;
        public SERVICE_STATUS Status;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenSCManagerW(string? machine, string? db, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenServiceW(IntPtr scm, string name, uint access);
    [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool QueryServiceStatus(IntPtr h, out SERVICE_STATUS status);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool ControlService(IntPtr h, uint control, out SERVICE_STATUS status);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool StartServiceW(IntPtr h, uint argc, IntPtr argv);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfigW(IntPtr h, uint type, uint start, uint error, string? path, string? group, IntPtr tag, string? deps, string? user, string? password, string? display);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool ChangeServiceConfig2W(IntPtr h, uint level, ref int delayed);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryServiceConfig2W(IntPtr h, uint level, IntPtr buffer, int size, out int needed);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetServiceDisplayNameW(IntPtr scm, string name, char[] buffer, ref int size);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool EnumDependentServicesW(IntPtr h, uint state, IntPtr buffer, int size, out int needed, out int count);

    private static T With<T>(string name, uint access, Func<IntPtr, IntPtr, T> body)
    {
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var h = OpenServiceW(scm, name, access);
            if (h == IntPtr.Zero) throw new Win32Exception();
            try { return body(scm, h); }
            finally { CloseServiceHandle(h); }
        }
        finally { CloseServiceHandle(scm); }
    }

    public static ServiceStart ReadStart(string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
        return k?.GetValue("Start") switch
        {
            2 => k.GetValue("DelayedAutostart") is 1 ? ServiceStart.Delayed : ServiceStart.Auto,
            3 => ServiceStart.Manual,
            4 => ServiceStart.Disabled,
            _ => ServiceStart.Other,
        };
    }

    public static bool Exists(string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
        return k != null;
    }

    public static bool IsRunning(string name) =>
        With(name, QUERY_STATUS, (_, h) => QueryServiceStatus(h, out var s) ? s.State is not (1 or 3) : throw new Win32Exception());

    /// <summary>Прочитать службу. null — такой службы в этой Windows нет.</summary>
    public static ServiceItem? Read(ServiceRules.Rule rule)
    {
        if (!Exists(rule.Id)) return null;
        string name = rule.Id, about = "";
        bool running = false;
        try
        {
            With(rule.Id, QUERY_STATUS | QUERY_CONFIG, (scm, h) =>
            {
                var buf = new char[256];
                int size = buf.Length;
                if (GetServiceDisplayNameW(scm, rule.Id, buf, ref size)) name = new string(buf, 0, size);
                running = QueryServiceStatus(h, out var s) && s.State is not (1 or 3);
                about = Description(h);
                return true;
            });
        }
        catch (Win32Exception) { /* защищённая служба: покажем то, что видно в реестре */ }
        return new ServiceItem(rule.Id, name, about, rule.Effect, rule.Risk, ReadStart(rule.Id), running);
    }

    private static string Description(IntPtr h)
    {
        QueryServiceConfig2W(h, 1, IntPtr.Zero, 0, out int needed);
        if (needed == 0) return "";
        var p = Marshal.AllocHGlobal(needed);
        try { return QueryServiceConfig2W(h, 1, p, needed, out _) ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(p)) ?? "" : ""; }
        finally { Marshal.FreeHGlobal(p); }
    }

    private static List<string> ActiveDependents(IntPtr h)
    {
        var result = new List<string>();
        EnumDependentServicesW(h, 1 /* SERVICE_ACTIVE */, IntPtr.Zero, 0, out int needed, out _);
        if (needed == 0) return result;
        var p = Marshal.AllocHGlobal(needed);
        try
        {
            if (!EnumDependentServicesW(h, 1, p, needed, out _, out int count)) return result;
            int step = Marshal.SizeOf<ENUM_SERVICE_STATUS>();
            for (int i = 0; i < count; i++)
                result.Add(Marshal.PtrToStringUni(Marshal.PtrToStructure<ENUM_SERVICE_STATUS>(p + i * step).DisplayName) ?? "?");
            return result;
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    /// <summary>Поставить тип запуска и запустить / остановить. Нужны права администратора.</summary>
    public static OpResult Set(string name, ServiceStart start, bool run) => With(name, QUERY_CONFIG | CHANGE_CONFIG | QUERY_STATUS | ENUM_DEPENDENTS | START | STOP, (_, h) =>
    {
        if (start == ServiceStart.Disabled || !run)
        {
            var need = ActiveDependents(h);
            if (need.Count > 0) return OpResult.Fail(L.F("Служба нужна другим работающим службам: {0}", string.Join(", ", need)));
        }

        uint type = start switch { ServiceStart.Auto or ServiceStart.Delayed => 2, ServiceStart.Manual => 3, ServiceStart.Disabled => 4, _ => NoChange };
        if (!ChangeServiceConfigW(h, NoChange, type, NoChange, null, null, IntPtr.Zero, null, null, null, null)) throw new Win32Exception();
        if (type == 2)
        {
            int delayed = start == ServiceStart.Delayed ? 1 : 0;
            if (!ChangeServiceConfig2W(h, 3 /* DELAYED_AUTO_START_INFO */, ref delayed)) throw new Win32Exception();
        }

        if (!QueryServiceStatus(h, out var status)) throw new Win32Exception();
        bool running = status.State is not (1 or 3);
        if (run && !running)
        {
            if (!StartServiceW(h, 0, IntPtr.Zero) && Marshal.GetLastWin32Error() != 1056)
                return new OpResult(true, Note: L.F("Тип запуска изменён, но служба сейчас не запустилась: {0}", new Win32Exception().Message));
        }
        else if (!run && running)
        {
            if (!ControlService(h, 1 /* STOP */, out status) && Marshal.GetLastWin32Error() != 1062)
                return new OpResult(true, Note: L.T("Служба остановится после перезагрузки"), NeedsRestart: true);
            for (int i = 0; i < 80 && status.State != 1; i++)
            {
                Thread.Sleep(250);
                if (!QueryServiceStatus(h, out status)) break;
            }
            if (status.State != 1) return new OpResult(true, Note: L.T("Служба остановится после перезагрузки"), NeedsRestart: true);
        }
        return new OpResult(true);
    });
}
