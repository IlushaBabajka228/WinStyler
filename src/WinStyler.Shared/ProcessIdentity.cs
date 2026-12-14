using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace WinStyler.Core.Optimizer;

/// <summary>Кто это на самом деле: сведения о процессе от самой Windows, а не с его слов.</summary>
public sealed record ProcessIdentity(string Image, string? Sid, int Session)
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle h, uint flags, [Out] char[] name, ref int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ProcessIdToSessionId(uint pid, out int session);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(SafeProcessHandle h, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr h, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll, ref TOKEN_PRIVILEGES state, int size, IntPtr old, IntPtr needed);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES { public int Count; public long Luid; public uint Attributes; }

    /// <summary>Исключение — узнать не удалось, значит, и доверять нельзя.</summary>
    public static ProcessIdentity Of(uint pid)
    {
        const uint query = 0x1000; // PROCESS_QUERY_LIMITED_INFORMATION
        var h = OpenProcess(query, false, pid);
        int error = Marshal.GetLastWin32Error();
        if (h.IsInvalid && error == 5)
        {
            // Помощник работает под другой учётной записью (права дал администратор своим паролем): процесс программы для него чужой.
            DebugPrivilege(true);
            try { h = OpenProcess(query, false, pid); error = Marshal.GetLastWin32Error(); }
            finally { DebugPrivilege(false); }
        }
        using (h)
        {
            if (h.IsInvalid) throw new Win32Exception(error);
            var buf = new char[2048];
            int size = buf.Length;
            if (!QueryFullProcessImageNameW(h, 0, buf, ref size) || !ProcessIdToSessionId(pid, out int session)) throw new Win32Exception();
            string? sid = null;
            if (OpenProcessToken(h, 0x0008 /* TOKEN_QUERY */, out var token))
            {
                using (token)
                using (var who = new WindowsIdentity(token.DangerousGetHandle())) sid = who.User?.Value;
            }
            return new ProcessIdentity(new string(buf, 0, size), sid, session);
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out int value, int size, out int needed);

    /// <summary>Этот процесс поднят до администратора через UAC, то есть у пользователя есть и обычные права. Без UAC — false.</summary>
    public static bool IsElevatedByUac
    {
        get
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x0008, out var token)) throw new Win32Exception();
            using (token) return GetTokenInformation(token, 18 /* TokenElevationType */, out int type, 4, out _) ? type == 2 /* Full */ : throw new Win32Exception();
        }
    }

    public static ProcessIdentity Me => Of((uint)Environment.ProcessId);

    private static void DebugPrivilege(bool on)
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x0028 /* ADJUST_PRIVILEGES | QUERY */, out var token)) return;
        using (token)
        {
            if (!LookupPrivilegeValueW(null, "SeDebugPrivilege", out long luid)) return;
            var p = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = on ? 2u : 0u };
            AdjustTokenPrivileges(token, false, ref p, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>
    /// Чьи настройки менять: пользователь процесса, а если Windows его не показала — владелец канала (назначить владельцем
    /// другого человека обычная программа не может). Не сошлось или это не учётная запись человека — null, то есть отказ.
    /// </summary>
    public static string? UserOf(string? processSid, string? pipeOwner)
    {
        // Когда UAC выключен, владельцем всего созданного становится группа «Администраторы».
        bool group = pipeOwner == "S-1-5-32-544";
        string? sid = processSid ?? (group ? null : pipeOwner);
        if (sid == null || pipeOwner == null || !group && sid != pipeOwner) return null;
        try
        {
            var s = new SecurityIdentifier(sid);
            return s.Value == sid && (s.IsAccountSid() || sid.StartsWith("S-1-12-1-", StringComparison.Ordinal)) ? sid : null;
        }
        catch (ArgumentException) { return null; }
    }
}
