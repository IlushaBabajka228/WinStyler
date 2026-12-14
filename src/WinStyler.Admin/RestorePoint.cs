using System.ComponentModel;
using System.Runtime.InteropServices;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;

namespace WinStyler.Admin;

/// <summary>Точка восстановления Windows через системную библиотеку srclient (раньше — WMI, которому нужен полный .NET).</summary>
internal static unsafe class RestorePoint
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct RESTOREPOINTINFO { public uint EventType, PointType; public long Sequence; public fixed char Description[256]; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct STATEMGRSTATUS { public uint Status; public long Sequence; }

    [DllImport("srclient.dll")] private static extern int SRSetRestorePointW(RESTOREPOINTINFO* info, STATEMGRSTATUS* status);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint mode);
    [DllImport("ole32.dll")] private static extern int CoInitializeSecurity(IntPtr sd, int count, IntPtr services, IntPtr reserved, uint authn, uint imp, IntPtr auth, uint caps, IntPtr reserved3);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr sd, IntPtr size);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool MakeAbsoluteSD(IntPtr self, byte* abs, ref uint absSize, byte* dacl, ref uint daclSize, byte* sacl, ref uint saclSize, byte* owner, ref uint ownerSize, byte* group, ref uint groupSize);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

    public static OpResult Create(string title)
    {
        AllowServicesToCallBack();
        var info = new RESTOREPOINTINFO { EventType = 100 /* BEGIN_SYSTEM_CHANGE */, PointType = 12 /* MODIFY_SETTINGS */ };
        title.AsSpan().CopyTo(new Span<char>(info.Description, 255));
        STATEMGRSTATUS status;
        if (SRSetRestorePointW(&info, &status) == 0)
        {
            if (status.Status == 1058) return OpResult.Fail(L.T("Защита системы выключена в Windows. Включить: «Параметры» → «Система» → «Защита системы»"));
            return OpResult.Fail(L.F("Windows не создала точку восстановления (код {0})", status.Status));
        }
        info.EventType = 101; // END_SYSTEM_CHANGE
        info.Sequence = status.Sequence;
        SRSetRestorePointW(&info, &status);
        // Windows делает не больше одной точки в сутки: на лишнюю просьбу отвечает «всё хорошо» и номером прежней (проверено), отличить нельзя.
        return new OpResult(true, Note: L.T("Если за последние сутки точка уже была, Windows оставляет её и новую не создаёт"));
    }

    private static bool _ready;

    /// <summary>Служба восстановления обращается к нам в ответ: разрешаем это только системным службам, себе и администраторам.</summary>
    private static void AllowServicesToCallBack()
    {
        if (_ready) return;
        int hr = CoInitializeEx(IntPtr.Zero, 0);
        if (hr < 0 && hr != unchecked((int)0x80010106)) Marshal.ThrowExceptionForHR(hr);
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW("O:BAG:BAD:(A;;3;;;LS)(A;;3;;;NS)(A;;3;;;PS)(A;;3;;;SY)(A;;3;;;BA)", 1, out var self, IntPtr.Zero)) throw new Win32Exception();
        try
        {
            uint a = 0, d = 0, s = 0, o = 0, g = 0;
            MakeAbsoluteSD(self, null, ref a, null, ref d, null, ref s, null, ref o, null, ref g);
            byte* abs = stackalloc byte[(int)a], dacl = stackalloc byte[(int)d], sacl = stackalloc byte[(int)s + 1], owner = stackalloc byte[(int)o], group = stackalloc byte[(int)g];
            if (!MakeAbsoluteSD(self, abs, ref a, dacl, ref d, sacl, ref s, owner, ref o, group, ref g)) throw new Win32Exception();
            hr = CoInitializeSecurity((IntPtr)abs, -1, IntPtr.Zero, IntPtr.Zero, 6 /* PKT_PRIVACY */, 2 /* IDENTIFY */, IntPtr.Zero, 0, IntPtr.Zero);
            if (hr < 0 && hr != unchecked((int)0x80010119)) Marshal.ThrowExceptionForHR(hr); // 0x80010119 — уже настроено
            _ready = true;
        }
        finally { LocalFree(self); }
    }
}
