using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using WinStyler.Core.Interop;

namespace WinStyler.Core.Controls;

/// <summary>
/// Закрывает всплывающее окно, если нажали мышью где-то вне его — даже по рабочему
/// столу или в другой программе. Это страховка поверх обычного "потерял фокус —
/// закрылся": Windows не всегда отдаёт фокус нашим окнам.
/// </summary>
public sealed class OutsideClickWatcher : IDisposable
{
    private static readonly int[] Buttons = { 0x01, 0x02, 0x04 }; // левая, правая, средняя

    private readonly Window _window;
    private readonly Action _onOutside;
    private readonly DispatcherTimer _timer;
    private readonly bool[] _down = new bool[Buttons.Length];
    private readonly IntPtr _foregroundAtStart;

    public OutsideClickWatcher(Window window, Action onOutside)
    {
        _window = window;
        _onOutside = onOutside;
        // Кнопки, которые уже зажаты в момент открытия (например, правая — открыли меню), не считаем.
        for (int i = 0; i < Buttons.Length; i++) _down[i] = IsDown(Buttons[i]);
        _foregroundAtStart = NativeMethods.GetForegroundWindow();

        _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
    }

    private static bool IsDown(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

    private void Check()
    {
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero) return;

        for (int i = 0; i < Buttons.Length; i++)
        {
            bool now = IsDown(Buttons[i]);
            bool pressed = now && !_down[i];
            _down[i] = now;
            if (!pressed) continue;

            if (NativeMethods.GetCursorPos(out var p) && NativeMethods.GetWindowRect(hwnd, out var r) &&
                (p.X < r.Left || p.X >= r.Right || p.Y < r.Top || p.Y >= r.Bottom))
            {
                Fire();
                return;
            }
        }

        // Пользователь переключился на другое окно (Alt+Tab, Win и т.п.).
        var fg = NativeMethods.GetForegroundWindow();
        if (fg != hwnd && fg != _foregroundAtStart && fg != IntPtr.Zero && _window.IsActive == false && _wasActive)
            Fire();
        if (fg == hwnd) _wasActive = true;
    }

    private bool _wasActive;

    private void Fire()
    {
        Dispose();
        _onOutside();
    }

    public void Dispose() => _timer.Stop();
}
