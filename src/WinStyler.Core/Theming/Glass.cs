using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using WinStyler.Core.Interop;

namespace WinStyler.Core.Theming;

/// <summary>Эффект "стекла" (размытие того, что под окном) и прочие штуки DWM.</summary>
public static class Glass
{
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_DISABLED = 0;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;

    /// <summary>
    /// Делает обычное (не layered) окно WPF прозрачным для DWM,
    /// чтобы сквозь него было видно размытие.
    /// </summary>
    public static void PrepareTransparent(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var source = HwndSource.FromHwnd(hwnd);
        if (source?.CompositionTarget != null)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        var margins = new NativeMethods.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        NativeMethods.DwmExtendFrameIntoClientArea(hwnd, ref margins);
    }

    /// <summary>
    /// Окно со своей «шапкой» и системным стеклом на всю площадь: без этого Windows рисует
    /// поверх полупрозрачные системные кнопки «свернуть / развернуть / закрыть» в правом верхнем углу.
    /// </summary>
    public static void HideSystemCaptionButtons(IntPtr hwnd) => NativeMethods.RemoveStyle(hwnd, 0x00080000 /* WS_SYSMENU */);

    /// <summary>
    /// Включены ли «Эффекты прозрачности» Windows (Параметры → Персонализация → Цвета).
    /// Если выключены, DWM рисует размытие и прозрачный фон окна (accent) сплошным чёрным —
    /// тогда прозрачность делаем сами (layered-окно) или фон оставляем плотным.
    /// </summary>
    public static bool SystemTransparency
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("EnableTransparency") is not int v || v != 0;
            }
            catch { return true; }
        }
    }

    public static void SetBlur(IntPtr hwnd, bool enabled) => SetAccent(hwnd, enabled ? ACCENT_ENABLE_BLURBEHIND : ACCENT_DISABLED, 0);

    /// <summary>
    /// Совсем прозрачный фон окна без размытия (режим "Прозрачный"): сквозь окно видно то, что за ним.
    /// Без этого Windows заливает прозрачные места обычного окна чёрным.
    /// </summary>
    public static void SetClear(IntPtr hwnd, bool enabled) => SetAccent(hwnd, enabled ? 2 /* ACCENT_ENABLE_TRANSPARENTGRADIENT */ : ACCENT_DISABLED, 0);

    private static void SetAccent(IntPtr hwnd, int state, uint color)
    {
        var accent = new NativeMethods.ACCENT_POLICY
        {
            AccentState = state,
            AccentFlags = state == 2 ? 2 : 0,
            GradientColor = color,
        };
        int size = Marshal.SizeOf(accent);
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new NativeMethods.WINDOWCOMPOSITIONATTRIBDATA
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size,
            };
            NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    /// <summary>
    /// Windows сама скругляет углы окон (Windows 11). В Windows 10 окна квадратные — свои рамки
    /// и подложки тогда тоже должны быть квадратными, иначе из-под скругления торчат углы окна.
    /// </summary>
    public static bool SystemRoundsCorners { get; } = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    /// <summary>Радиус скругления окна Windows 11 (в DIP — Windows масштабирует его вместе с экраном).</summary>
    public const double SystemCornerRadius = 8;

    /// <summary>Скругление углов окна средствами Windows 11.</summary>
    public static void SetRoundCorners(IntPtr hwnd, bool round) => SetCorners(hwnd, round ? 2 /* DWMWCP_ROUND */ : 1 /* DWMWCP_DONOTROUND */);

    /// <summary>Небольшое скругление Windows 11 (как у меню, 4 px).</summary>
    public static void SetSmallCorners(IntPtr hwnd) => SetCorners(hwnd, 3 /* DWMWCP_ROUNDSMALL */);

    private static void SetCorners(IntPtr hwnd, int value) =>
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref value, sizeof(int));

    public static void SetDarkFrame(IntPtr hwnd, bool dark)
    {
        int value = dark ? 1 : 0;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
    }

    /// <summary>Цвет тонкой рамки окна Windows 11 (null — без рамки).</summary>
    public static void SetBorderColor(IntPtr hwnd, Color? color)
    {
        int value = color is Color c ? c.R | (c.G << 8) | (c.B << 16) : unchecked((int)0xFFFFFFFE);
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref value, sizeof(int));
    }

    /// <summary>Вернуть рамке окна системный цвет.</summary>
    public static void ResetBorderColor(IntPtr hwnd)
    {
        int value = unchecked((int)0xFFFFFFFF);
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref value, sizeof(int));
    }

    /// <summary>Системная подложка Windows 11: 2 = Mica, 3 = Acrylic.</summary>
    public static void SetBackdrop(IntPtr hwnd, int type)
    {
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int));
    }
}
