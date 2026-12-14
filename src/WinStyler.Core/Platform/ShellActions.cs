using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinStyler.Core.Interop;

namespace WinStyler.Core.Platform;

/// <summary>Действия с окнами и системой.</summary>
public static class ShellActions
{
    public const string RecycleBinParsingName = "::{645FF040-5081-101B-9F08-00AA002F954E}";
    public const string RecycleBinLaunch = "shell:RecycleBinFolder";

    public static void Open(string target, string? args = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, Arguments = args ?? "", UseShellExecute = true });
        }
        catch
        {
            // Например, пользователь отменил запрос UAC.
        }
    }

    public static void FocusWindow(IntPtr h)
    {
        if (NativeMethods.IsIconic(h)) NativeMethods.ShowWindow(h, NativeMethods.SW_RESTORE);
        NativeMethods.SetForegroundWindow(h);
        if (NativeMethods.GetForegroundWindow() != h) NativeMethods.SwitchToThisWindow(h, true);
    }

    public static void Minimize(IntPtr h) => NativeMethods.ShowWindow(h, NativeMethods.SW_MINIMIZE);

    public static void Close(IntPtr h) => NativeMethods.PostMessage(h, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

    public static void OpenStartMenu()
    {
        const byte VK_LWIN = 0x5B;
        NativeMethods.keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(VK_LWIN, 0, 2, UIntPtr.Zero);
    }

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

    /// <summary>Завершить процессы. Возвращает false, если на что-то не хватило прав.</summary>
    public static bool Kill(IEnumerable<int> pids)
    {
        bool ok = true;
        foreach (var pid in pids)
        {
            try { Process.GetProcessById(pid).Kill(); }
            catch (ArgumentException) { /* уже завершился */ }
            catch { ok = false; }
        }
        return ok;
    }
}

/// <summary>Питание и сеанс.</summary>
public static class PowerActions
{
    public static void Sleep() => NativeMethods.SetSuspendState(false, false, false);
    public static void Lock() => NativeMethods.LockWorkStation();
    public static void Restart() => RunShutdown("/r /t 0");
    public static void ShutDown() => RunShutdown("/s /t 0");
    public static void SignOut() => RunShutdown("/l");

    private static void RunShutdown(string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(SystemExe.Shutdown, args) { CreateNoWindow = true, UseShellExecute = false });
        }
        catch
        {
            // ignore
        }
    }
}

/// <summary>Раскладка клавиатуры активного окна.</summary>
public static class KeyboardLayout
{
    /// <summary>Окно, в котором сейчас фокус ввода (внутри активной программы).</summary>
    private static IntPtr FocusTarget(IntPtr window, out uint threadId)
    {
        threadId = NativeMethods.GetWindowThreadProcessId(window, out _);
        var info = new NativeMethods.GUITHREADINFO { cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>() };
        if (threadId != 0 && NativeMethods.GetGUIThreadInfo(threadId, ref info) && info.hwndFocus != IntPtr.Zero)
            return info.hwndFocus;
        return window;
    }

    private static IntPtr CurrentHkl(IntPtr window)
    {
        FocusTarget(window, out uint tid);
        return NativeMethods.GetKeyboardLayout(tid);
    }

    public static string NameOf(IntPtr hkl)
    {
        int lang = (int)(hkl.ToInt64() & 0xFFFF);
        try { return new CultureInfo(lang).TwoLetterISOLanguageName.ToUpperInvariant(); }
        catch { return "??"; }
    }

    /// <summary>Раскладка в окне (по умолчанию — в активном).</summary>
    public static string Current(IntPtr window = default) =>
        NameOf(CurrentHkl(window == IntPtr.Zero ? NativeMethods.GetForegroundWindow() : window));

    /// <summary>
    /// Переключить окно на следующую раскладку из списка Windows.
    /// Запрос отправляется в элемент с фокусом ввода — так он срабатывает и в браузерах, и в терминале.
    /// Возвращает название новой раскладки.
    /// </summary>
    public static string Next(IntPtr window)
    {
        int count = NativeMethods.GetKeyboardLayoutList(0, null);
        var list = new IntPtr[Math.Max(count, 1)];
        count = NativeMethods.GetKeyboardLayoutList(list.Length, list);
        if (count <= 1 || window == IntPtr.Zero) return Current(window);

        var current = CurrentHkl(window);
        int idx = Array.IndexOf(list, current);
        var next = list[(idx + 1) % count];

        var target = FocusTarget(window, out _);
        NativeMethods.PostMessage(target, NativeMethods.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, next);
        if (target != window)
            NativeMethods.PostMessage(window, NativeMethods.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, next);
        return NameOf(next);
    }
}

/// <summary>Автозапуск вместе с Windows.</summary>
public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WinStyler";
    private const string LegacyValueName = "WinStyler Dock";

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

    /// <summary>Переносим автозапуск со старого WinStyler.Dock.exe и обновляем путь к программе.</summary>
    public static void Migrate()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            bool legacy = key.GetValue(LegacyValueName) is string;
            if (legacy) key.DeleteValue(LegacyValueName, false);
            if (legacy || key.GetValue(ValueName) is string) Set(true);
        }
        catch
        {
            // ignore
        }
    }
}
