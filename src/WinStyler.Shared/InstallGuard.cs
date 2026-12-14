using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Защищена ли папка программы: лежит ли она в Program Files и не может ли менять её кто-то без прав администратора.
/// Из незащищённой папки помощник не запускаем и сам он не работает: файл рядом с ним мог подложить кто угодно.
/// </summary>
public static class InstallGuard
{
    // Запись данных, дозапись, расширенные атрибуты, удаление вложенного, DELETE, WRITE_DAC, WRITE_OWNER, GENERIC_WRITE, GENERIC_ALL.
    private const int Change = 0x2 | 0x4 | 0x10 | 0x40 | 0x10000 | 0x40000 | 0x80000 | 0x40000000 | 0x10000000;
    // Для папок выше важно одно: нельзя ли подменить сам путь — удалить, переименовать или раздать на него права.
    private const int Replace = 0x40 | 0x10000 | 0x40000 | 0x80000 | 0x10000000;

    private static readonly HashSet<string> Trusted = new()
    {
        "S-1-5-18", "S-1-5-32-544", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", // SYSTEM, Администраторы, TrustedInstaller
    };

    /// <summary>null — папка защищена, иначе — что не так (для журнала).</summary>
    public static string? Check(string dir)
    {
        try
        {
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!FinalPath(dir).Equals(dir, StringComparison.OrdinalIgnoreCase)) return "path is redirected: " + dir;
            if (programs.Length == 0 || !dir.StartsWith(programs + "\\", StringComparison.OrdinalIgnoreCase)) return "not in Program Files: " + dir;
            return CheckAccess(dir);
        }
        catch (Exception ex) { return $"cannot check {dir}: {ex.Message}"; } // не смогли проверить — значит, не защищена
    }

    /// <summary>Только права: сама папка, всё внутри неё и все папки выше.</summary>
    internal static string? CheckAccess(string dir)
    {
        const AccessControlSections parts = AccessControlSections.Access | AccessControlSections.Owner;
        for (var up = Directory.GetParent(dir); up != null; up = up.Parent)
            // Корень диска удалить или переименовать нельзя никому, поэтому право DELETE на нём ничего не даёт (в Песочнице Windows оно есть у всех).
            if (Weak(up.GetAccessControl(parts), up.Parent == null ? Replace & ~0x10000 : Replace) is { } who) return $"{who} can replace {up.FullName}";
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", all).Prepend(new DirectoryInfo(dir)))
        {
            if ((e.Attributes & FileAttributes.ReparsePoint) != 0) return "link inside: " + e.FullName;
            FileSystemSecurity acl = e is DirectoryInfo d ? d.GetAccessControl(parts) : ((FileInfo)e).GetAccessControl(parts);
            if (Weak(acl, Change) is { } who) return $"{who} can change {e.FullName}";
        }
        return null;
    }

    private static string? Weak(FileSystemSecurity acl, int rights)
    {
        // Владелец всегда может раздать права, даже если сейчас их нет.
        string owner = acl.GetOwner(typeof(SecurityIdentifier))?.Value ?? "?";
        if (!Trusted.Contains(owner)) return "owner " + owner;
        foreach (FileSystemAccessRule r in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (r.AccessControlType != AccessControlType.Allow || (r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
            if (((int)r.FileSystemRights & rights) != 0 && !Trusted.Contains(r.IdentityReference.Value)) return r.IdentityReference.Value;
        }
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, [Out] char[] path, uint size, uint flags);

    /// <summary>Настоящий путь: ссылки и точки соединения раскрыты.</summary>
    private static string FinalPath(string dir)
    {
        using var h = CreateFileW(dir, 0, 7, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x02000000 /* BACKUP_SEMANTICS */, IntPtr.Zero);
        if (h.IsInvalid) throw new Win32Exception();
        var buf = new char[2048];
        uint n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 0);
        if (n == 0 || n >= buf.Length) throw new Win32Exception();
        string s = new(buf, 0, (int)n);
        return s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..] : s;
    }
}
