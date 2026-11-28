using System.Runtime.InteropServices;
using System.Windows;

namespace WinStyler.Modules.Launcher;

/// <summary>
/// Перехват клавиши Windows: одиночное нажатие открывает «Пуск» WinStyler вместо системного,
/// а сочетания (Win+E, Win+D, Win+Shift+S…) продолжают работать как обычно.
///
/// Как это устроено (тот же приём, что в AutoHotkey и Open-Shell): нажатие Win пропускаем,
/// а когда её отпускают и между этим не было других клавиш — глушим отпускание и сами
/// отправляем «пустую» клавишу и отпускание Win. Windows видит сочетание Win+(пустая клавиша)
/// и свой «Пуск» не открывает.
///
/// Хук живёт в отдельном потоке: если окно WinStyler чем-то занято, клавиатура не тормозит.
/// </summary>
public static class StartKeyHook
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_ESCAPE = 0x1B, VK_CONTROL = 0x11;
    private const ushort VK_MASK = 0xE8; // клавиши с таким кодом нет — ничего не делает
    private const uint LLKHF_INJECTED = 0x10;

    private static Thread? _thread;
    private static uint _threadId;
    private static IntPtr _hook;
    private static HookProc? _proc;

    private const int VK_E = 0x45;

    private static bool _winDown, _combo, _maskOnRelease, _eSwallowed;
    private static volatile bool _start, _ctrlEsc, _winE;

    /// <summary>Нажали и отпустили одну клавишу Win (или Ctrl+Esc).</summary>
    public static event Action? StartPressed;

    /// <summary>Нажали Win+E — открыть Проводник WinStyler.</summary>
    public static event Action? ExplorerPressed;

    public static bool Running => _thread != null;

    /// <param name="start">Win и Ctrl+Esc открывают «Пуск» WinStyler.</param>
    /// <param name="winE">Win+E открывает Проводник WinStyler.</param>
    public static void Apply(bool start, bool ctrlEsc, bool winE)
    {
        _start = start;
        _ctrlEsc = ctrlEsc;
        _winE = winE;
        bool needed = start || winE;
        if (needed && _thread == null) Start();
        else if (!needed && _thread != null) Stop();
    }

    private static void Start()
    {
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            _proc = Proc;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            ready.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }) { IsBackground = true, Name = "StartKeyHook", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        ready.Wait(2000);
    }

    public static void Stop()
    {
        if (_thread == null) return;
        PostThreadMessage(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1000);
        _thread = null;
        _winDown = false;
    }

    private static IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0) return CallNextHookEx(_hook, code, wParam, lParam);
        var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
        if ((k.flags & LLKHF_INJECTED) != 0) return CallNextHookEx(_hook, code, wParam, lParam);

        int msg = wParam.ToInt32();
        bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        bool up = msg is WM_KEYUP or WM_SYSKEYUP;

        if (k.vkCode is VK_LWIN or VK_RWIN)
        {
            if (down)
            {
                if (!_winDown) { _combo = false; _maskOnRelease = false; }
                _winDown = true;
            }
            else if (up)
            {
                bool alone = _start && _winDown && !_combo;
                _winDown = false;
                // Win+E мы перехватили — Windows не видела никакой клавиши между нажатием и отпусканием Win,
                // и без «пустой» клавиши открыла бы свой «Пуск».
                if (_maskOnRelease)
                {
                    _maskOnRelease = false;
                    if (SendMaskedRelease((ushort)k.vkCode)) return (IntPtr)1;
                    return CallNextHookEx(_hook, code, wParam, lParam);
                }
                // Окну «от администратора» Windows не даёт присылать нажатия (UIPI). Если там заглушить
                // отпускание Win, наше повторное не дойдёт — и Win «залипнет». Поэтому в таких окнах
                // не вмешиваемся: откроется обычный «Пуск» Windows.
                if (alone && !ForegroundIsElevated())
                {
                    // Глушим отпускание Win и повторяем его сами — уже после «пустой» клавиши.
                    if (SendMaskedRelease((ushort)k.vkCode))
                    {
                        Raise();
                        return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        if (down && _winDown) _combo = true;

        // Win+E → Проводник WinStyler (в окнах «от администратора» не трогаем — см. выше про залипание).
        if (k.vkCode == VK_E)
        {
            if (down && !_eSwallowed && _winDown && _winE && !ForegroundIsElevated())
            {
                _eSwallowed = true;
                _maskOnRelease = true;
                var app = Application.Current;
                app?.Dispatcher.BeginInvoke(() => ExplorerPressed?.Invoke());
                return (IntPtr)1;
            }
            if (_eSwallowed)
            {
                if (up) _eSwallowed = false;
                return (IntPtr)1; // автоповтор и отпускание той же E — тоже глушим
            }
        }

        if (down && k.vkCode == VK_ESCAPE && _start && _ctrlEsc && !_winDown && (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0)
        {
            Raise();
            return (IntPtr)1;
        }

        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static void Raise()
    {
        var app = Application.Current;
        app?.Dispatcher.BeginInvoke(() => StartPressed?.Invoke());
    }

    private static bool SendMaskedRelease(ushort win)
    {
        var inputs = new INPUT[3];
        inputs[0] = Key(VK_MASK, 0);
        inputs[1] = Key(VK_MASK, 2 /* KEYEVENTF_KEYUP */);
        inputs[2] = Key(win, 2 | 1 /* KEYUP | EXTENDEDKEY */);
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
    }

    /// <summary>Активное окно запущено от администратора (а мы — нет).</summary>
    private static bool ForegroundIsElevated()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return false;
        IntPtr process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (process == IntPtr.Zero) return true; // не пускают даже спросить — значит, процесс «выше» нас
        try
        {
            if (!OpenProcessToken(process, 0x0008 /* TOKEN_QUERY */, out var token)) return true;
            try
            {
                return GetTokenInformation(token, 20 /* TokenElevation */, out int elevated, sizeof(int), out _) && elevated != 0 && !SelfElevated;
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    private static readonly bool SelfElevated = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
        .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int len, out int ret);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    private static INPUT Key(ushort vk, uint flags) => new()
    {
        type = 1,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } },
    };

    // ----- WinAPI -----

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public int x, y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    // Размер объединения должен совпадать с самым большим вариантом (MOUSEINPUT), иначе SendInput отказывается работать.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
