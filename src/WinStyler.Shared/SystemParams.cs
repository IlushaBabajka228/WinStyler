using System.Runtime.InteropServices;

namespace WinStyler.Core.Optimizer;

/// <summary>Системные параметры Windows: анимации и рассылка «настройка поменялась».</summary>
public static class SystemParams
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, ref ANIMATIONINFO info, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, IntPtr value, uint flags);

    private const uint UpdateAndNotify = 0x1 | 0x2; // SPIF_UPDATEINIFILE | SPIF_SENDCHANGE

    public static bool WindowAnimations
    {
        get
        {
            var i = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>() };
            return SystemParametersInfoW(0x0048, i.cbSize, ref i, 0) && i.iMinAnimate != 0;
        }
        set
        {
            var i = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>(), iMinAnimate = value ? 1 : 0 };
            if (!SystemParametersInfoW(0x0049, i.cbSize, ref i, UpdateAndNotify)) throw new System.ComponentModel.Win32Exception();
        }
    }

    public static bool ControlAnimations
    {
        get => SystemParametersInfoW(0x1042, 0, out int on, 0) && on != 0;
        set
        {
            if (!SystemParametersInfoW(0x1043, 0, (IntPtr)(value ? 1 : 0), UpdateAndNotify)) throw new System.ComponentModel.Win32Exception();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);

    /// <summary>Сообщить программам, что системная настройка поменялась.</summary>
    public static void Broadcast(string area) =>
        SendMessageTimeoutW((IntPtr)0xFFFF, 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, area, 0x0002 /* SMTO_ABORTIFHUNG */, 100, out _);
}
