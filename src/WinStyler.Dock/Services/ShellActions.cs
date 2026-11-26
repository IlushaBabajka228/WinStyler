using Microsoft.Win32;
using WinStyler.Dock.Interop;

namespace WinStyler.Dock.Services;

/// <summary>Действия с окнами и системой.</summary>
internal static class ShellActions
{
    public const string RecycleBinParsingName = "::{645FF040-5081-101B-9F08-00AA002F954E}";
    public const string RecycleBinLaunch = "shell:RecycleBinFolder";

    public static void FocusWindow(IntPtr h)
    {
        if (NativeMethods.IsIconic(h)) NativeMethods.ShowWindow(h, NativeMethods.SW_RESTORE);
        NativeMethods.SetForegroundWindow(h);
        if (NativeMethods.GetForegroundWindow() != h)
            NativeMethods.SwitchToThisWindow(h, true);
    }

    public static void Minimize(IntPtr h) => NativeMethods.ShowWindow(h, NativeMethods.SW_MINIMIZE);

    public static void Close(IntPtr h) => NativeMethods.PostMessage(h, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

    /// <summary>Открывает меню "Пуск" (нажатие клавиши Win).</summary>
    public static void OpenStartMenu()
    {
        const byte VK_LWIN = 0x5B;
        const uint KEYEVENTF_KEYUP = 0x2;
        NativeMethods.keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    /// <summary>Отправляет файлы в корзину (их можно будет восстановить).</summary>
    public static void MoveToRecycleBin(IEnumerable<string> files)
    {
        var list = files.ToList();
        if (list.Count == 0) return;
        var op = new NativeMethods.SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = string.Join("\0", list) + "\0",
            fFlags = 0x40 | 0x10, // FOF_ALLOWUNDO | FOF_NOCONFIRMATION
        };
        NativeMethods.SHFileOperation(ref op);
    }

    public static void EmptyRecycleBin(IntPtr owner) => NativeMethods.SHEmptyRecycleBin(owner, null, 0);
}

/// <summary>Автозапуск вместе с Windows (через реестр текущего пользователя).</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WinStyler Dock";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(ValueName, false);
    }
}
