using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace WinStyler.Core.Optimizer;

/// <summary>Проверка цифровой подписи файла средствами самой Windows (WinVerifyTrust): целостность, цепочка, отзыв.</summary>
public static class Authenticode
{
    public enum State { Valid, Unsigned, Bad }
    public sealed record Signature(State State, string Publisher);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO { public int Size; public IntPtr Path, File, Subject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public int Size;
        public IntPtr PolicyData, SipData;
        public uint UiChoice, Revocation, UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData, Url;
        public uint Flags, UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll")] private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    public static Signature Read(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        var name = Marshal.StringToHGlobalUni(path);
        var p = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(new WINTRUST_FILE_INFO { Size = Marshal.SizeOf<WINTRUST_FILE_INFO>(), Path = name }, p, false);
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            var data = new WINTRUST_DATA
            {
                Size = Marshal.SizeOf<WINTRUST_DATA>(), UiChoice = 2 /* без окон */, Revocation = 1 /* вся цепочка */, UnionChoice = 1 /* файл */, File = p,
                StateAction = 1, Flags = 0x80 /* отзыв — всей цепочки, кроме корня */,
            };
            int code = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            data.StateAction = 2;
            WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            if (code != 0) return new(HasSignature(path) ? State.Bad : State.Unsigned, "");
        }
        finally
        {
            Marshal.FreeHGlobal(p);
            Marshal.FreeHGlobal(name);
        }
        using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
        return new(State.Valid, cert.Subject);
    }

    /// <summary>Подпись в файле есть, даже если Windows её не признала: испорченная подпись — не то же самое, что её отсутствие.</summary>
    private static bool HasSignature(string path)
    {
        try { using var c = X509Certificate.CreateFromSignedFile(path); return true; }
        catch (CryptographicException) { return false; }
    }

    /// <summary>
    /// Можно ли доверять файлу, который выпустили вместе с нашим. Наш подписан — второй обязан быть подписан тем же издателем.
    /// Наш без подписи (сертификата пока нет) — второй тоже должен быть без неё; тогда защищает только папка Program Files.
    /// </summary>
    public static bool SameRelease(string mine, string other)
    {
        var a = Read(mine);
        var b = Read(other);
        return a.State != State.Bad && a == b;
    }
}
