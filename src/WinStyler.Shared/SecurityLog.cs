using System.Runtime.InteropServices;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Журнал безопасности: «Просмотр событий» → «Журналы Windows» → «Приложение», источник WinStyler.
/// Дату и пользователя ставит сама Windows, а изменить или стереть запись без прав администратора нельзя.
/// </summary>
public static class SecurityLog
{
    public const string Source = "WinStyler";

    // Номера до 1000: текст для них берётся из системного EventCreate.exe, своя библиотека сообщений не нужна.
    public enum Event { Started = 100, Refused = 110, OperationDone = 120, OperationFailed = 121, OperationRefused = 122, Finished = 130, Untrusted = 140, Installed = 150 }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr RegisterEventSourceW(string? server, string source);
    [DllImport("advapi32.dll")] private static extern bool DeregisterEventSource(IntPtr log);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ReportEventW(IntPtr log, ushort type, ushort category, uint id, IntPtr sid, ushort strings, uint dataSize, IntPtr[] text, IntPtr data);

    /// <summary>Записать событие. false — журнал не принял запись (например, отключён).</summary>
    public static bool Write(Event id, string text)
    {
        ushort type = id switch { Event.Refused or Event.OperationRefused or Event.OperationFailed => 2, Event.Untrusted => 1, _ => 4 }; // предупреждение, ошибка, сведения
        var log = RegisterEventSourceW(null, Source);
        if (log == IntPtr.Zero) return false;
        var p = Marshal.StringToHGlobalUni(Clean(text, 8000));
        try { return ReportEventW(log, type, 0, (uint)id, IntPtr.Zero, 1, 0, new[] { p }, IntPtr.Zero); }
        finally
        {
            Marshal.FreeHGlobal(p);
            DeregisterEventSource(log);
        }
    }

    /// <summary>Чужой текст — одной строкой и ограниченной длины: подделать им соседнюю запись нельзя.</summary>
    public static string Clean(string? s, int max = 300)
    {
        s = new string((s ?? "").Select(c => char.IsControl(c) || (int)c is 0x2028 or 0x2029 ? ' ' : c).ToArray());
        return s.Length > max ? s[..max] + "…" : s;
    }
}
