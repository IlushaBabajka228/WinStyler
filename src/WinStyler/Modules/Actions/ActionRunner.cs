using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Actions;

/// <summary>Запуск своих кнопок и биндов: файл, папка, ссылка, команда или встроенное действие.</summary>
public static class ActionRunner
{
    /// <summary>Готовые действия для выбора в настройках.</summary>
    public static readonly (string Title, string Label, string Target)[] Presets =
    {
        (L.T("Терминал"), "⌨", "wt.exe"),
        (L.T("Диспетчер задач"), "📊", "taskmgr.exe"),
        (L.T("Снимок области экрана"), "✂", "ms-screenclip:"),
        (L.T("Калькулятор"), "🧮", "calc.exe"),
        (L.T("Блокнот"), "📝", "notepad.exe"),
        (L.T("Проводник WinStyler"), "📁", "winstyler:finder"),
        (L.T("Загрузки"), "⬇", "winstyler:downloads"),
        (L.T("Корзина"), "🗑", "winstyler:trash"),
        (L.T("Настройки WinStyler"), "⚙", "winstyler:settings"),
        (L.T("Заблокировать экран"), "🔒", "winstyler:lock"),
        (L.T("Режим сна"), "🌙", "winstyler:sleep"),
        (L.T("Буфер обмена (история)"), "📋", "winstyler:clipboard"),
        (L.T("Эмодзи"), "😀", "winstyler:emoji"),
    };

    public static void Run(CustomAction a)
    {
        string t = a.Target.Trim();
        if (t.Length == 0) return;
        try
        {
            switch (t.ToLowerInvariant())
            {
                case "winstyler:finder": Finder.Finder.Open(); return;
                case "winstyler:downloads": Finder.Finder.Open(Finder.Places.Downloads); return;
                case "winstyler:trash": Finder.Finder.OpenTrash(); return;
                case "winstyler:settings": Shell.OpenSettings(); return;
                case "winstyler:lock": PowerActions.Lock(); return;
                case "winstyler:sleep": PowerActions.Sleep(); return;
                case "winstyler:clipboard": SendKeys(0x5B /* Win */, 0x56 /* V */); return;
                case "winstyler:emoji": SendKeys(0x5B, 0xBE /* . */); return;
            }

            if (Directory.Exists(t) && SettingsStore.Current.Explorer.ReplaceInDock)
            {
                Finder.Finder.Open(t);
                return;
            }
            if (File.Exists(t) || Directory.Exists(t) || t.Contains(':') && !t.Contains(' '))
            {
                ShellActions.Open(t, a.Arguments);
                return;
            }
            // Иначе — это команда (например, "wt.exe" или "code ." или "shutdown /h").
            try
            {
                Process.Start(new ProcessStartInfo(t, a.Arguments ?? "") { UseShellExecute = true });
            }
            catch
            {
                Process.Start(new ProcessStartInfo(SystemExe.Cmd, $"/c {t} {a.Arguments}") { UseShellExecute = false, CreateNoWindow = true });
            }
        }
        catch (Exception ex)
        {
            Core.Controls.MacDialog.Alert(null, L.F("Не удалось выполнить «{0}»", a.Title), ex.Message);
        }
    }

    private static void SendKeys(params byte[] keys)
    {
        foreach (var k in keys) keybd_event(k, 0, 0, UIntPtr.Zero);
        foreach (var k in keys.Reverse()) keybd_event(k, 0, 2, UIntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}

/// <summary>Глобальные горячие клавиши для своих действий (работают в любой программе).</summary>
public static class HotkeyService
{
    private static HwndSource? _source;
    private static string? _key;
    private static readonly Dictionary<int, CustomAction> _registered = new();
    private const int SpotlightId = 0x4FFF;
    private const int MenuBarId = 0x4FFE;
    private static bool _spotlight, _menuBar;

    /// <summary>Сочетание для строки меню нужно, только когда она прячется и выезжает по клавише.</summary>
    private static string? MenuBarHotkey => SettingsStore.Current.MenuBar is { Enabled: true, AutoHide: true } m && m.RevealMode != "hover"
        ? m.RevealHotkey : null;

    /// <summary>Сочетания, которые не удалось занять (уже заняты другой программой).</summary>
    public static HashSet<string> Failed { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static void Apply()
    {
        if (_source == null)
        {
            _source = new HwndSource(new HwndSourceParameters("WinStyler Hotkeys") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */ });
            _source.AddHook(WndProc);
        }
        // Перерегистрируем, только если сочетания или действия поменялись (Apply зовётся на каждое изменение настроек).
        string key = string.Join("|", SettingsStore.Current.MenuBar.Actions.Select(a => $"{a.Hotkey}>{a.Target}>{a.Arguments}"));
        var st = SettingsStore.Current.Start;
        key += $"|spotlight:{st.SpotlightEnabled}:{st.SpotlightHotkey}|menubar:{MenuBarHotkey}";
        if (key == _key) return;
        _key = key;
        foreach (var id in _registered.Keys) UnregisterHotKey(_source.Handle, id);
        if (_spotlight) UnregisterHotKey(_source.Handle, SpotlightId);
        if (_menuBar) UnregisterHotKey(_source.Handle, MenuBarId);
        _spotlight = _menuBar = false;
        _registered.Clear();
        Failed.Clear();

        if (st.SpotlightEnabled && TryParse(st.SpotlightHotkey, out uint sm, out uint sv))
        {
            if (RegisterHotKey(_source.Handle, SpotlightId, sm | 0x4000, sv)) _spotlight = true;
            else Failed.Add(st.SpotlightHotkey);
        }
        if (MenuBarHotkey is { } mk && TryParse(mk, out uint mm, out uint mv))
        {
            if (RegisterHotKey(_source.Handle, MenuBarId, mm | 0x4000, mv)) _menuBar = true;
            else Failed.Add(mk);
        }

        int next = 0x5000;
        foreach (var a in SettingsStore.Current.MenuBar.Actions)
        {
            if (!TryParse(a.Hotkey, out uint mods, out uint vk)) continue;
            int id = next++;
            if (RegisterHotKey(_source.Handle, id, mods | 0x4000 /* MOD_NOREPEAT */, vk)) _registered[id] = a;
            else Failed.Add(a.Hotkey);
        }
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam.ToInt32() == MenuBarId)
        {
            handled = true;
            Application.Current.Dispatcher.BeginInvoke(Shell.ToggleMenuBar);
            return IntPtr.Zero;
        }
        if (msg == 0x0312 && wParam.ToInt32() == SpotlightId)
        {
            handled = true;
            Application.Current.Dispatcher.BeginInvoke(() => Launcher.Launcher.ToggleSpotlight());
            return IntPtr.Zero;
        }
        if (msg == 0x0312 /* WM_HOTKEY */ && _registered.TryGetValue(wParam.ToInt32(), out var a))
        {
            handled = true;
            Application.Current.Dispatcher.BeginInvoke(() => ActionRunner.Run(a));
        }
        return IntPtr.Zero;
    }

    /// <summary>Текст сочетания по нажатию ("Ctrl+Alt+T"); null — нажат только модификатор.</summary>
    public static string? Format(ModifierKeys mods, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System)
            return null;
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(key));
        return string.Join("+", parts);
    }

    private static string KeyName(Key k) => k switch
    {
        >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(),
        _ => k.ToString(),
    };

    public static bool TryParse(string? text, out uint mods, out uint vk)
    {
        mods = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in parts.Take(parts.Length - 1))
        {
            switch (p.ToLowerInvariant())
            {
                case "ctrl": mods |= 2; break;
                case "alt": mods |= 1; break;
                case "shift": mods |= 4; break;
                case "win": mods |= 8; break;
                default: return false;
            }
        }
        string last = parts[^1];
        Key key;
        if (last.Length == 1 && char.IsDigit(last[0])) key = Key.D0 + (last[0] - '0');
        else if (!Enum.TryParse(last, true, out key)) return false;
        vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        return vk != 0 && mods != 0;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
