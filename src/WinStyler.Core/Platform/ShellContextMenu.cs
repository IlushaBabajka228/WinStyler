using System.Runtime.InteropServices;

namespace WinStyler.Core.Platform;

/// <summary>
/// Пункты системного контекстного меню Проводника для файла / папки / диска
/// (BitLocker, Microsoft Defender, «Предоставить доступ», Git, 7-Zip и т.д.) —
/// чтобы показать их в своём меню, а не в старом меню Windows.
/// Живёт, пока не вызван Dispose: выполнять команды можно только пока объект жив.
/// </summary>
public sealed class ShellContextMenu : IDisposable
{
    /// <summary>Пункт меню. Text == "" — разделитель.</summary>
    public sealed record Entry(string Text, uint Id, string Verb, bool Enabled, bool Checked, IReadOnlyList<Entry> Children)
    {
        public bool IsSeparator => Text.Length == 0;
        public bool IsSubmenu => Children.Count > 0;
    }

    private const uint FirstId = 1, LastId = 0x7FFF;
    private IContextMenu? _cm;
    private IContextMenu2? _cm2;
    private IContextMenu3? _cm3;
    private IntPtr _hmenu;
    private readonly IntPtr _owner;
    private readonly List<IntPtr> _pidls = new();

    public IReadOnlyList<Entry> Entries { get; private set; } = Array.Empty<Entry>();

    private ShellContextMenu(IntPtr owner) => _owner = owner;

    /// <summary>Меню для одного или нескольких объектов из одной папки. null — если не получилось.</summary>
    public static ShellContextMenu? Create(IntPtr owner, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return null;
        var m = new ShellContextMenu(owner);
        try
        {
            if (!m.Build(paths)) { m.Dispose(); return null; }
            return m;
        }
        catch
        {
            m.Dispose();
            return null;
        }
    }

    private bool Build(IReadOnlyList<string> paths)
    {
        foreach (var p in paths)
        {
            if (SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero) return false;
            _pidls.Add(pidl);
        }
        var iidFolder = typeof(IShellFolder).GUID;
        if (SHBindToParent(_pidls[0], ref iidFolder, out var parent, out _) != 0 || parent == null) return false;
        try
        {
            var children = _pidls.Select(ILFindLastID).ToArray();
            var iidMenu = typeof(IContextMenu).GUID;
            if (parent.GetUIObjectOf(_owner, (uint)children.Length, children, ref iidMenu, IntPtr.Zero, out var unk) != 0 || unk == IntPtr.Zero)
                return false;
            try { _cm = (IContextMenu)Marshal.GetObjectForIUnknown(unk); }
            finally { Marshal.Release(unk); }
        }
        finally
        {
            Marshal.ReleaseComObject(parent);
        }

        _cm2 = _cm as IContextMenu2;
        _cm3 = _cm as IContextMenu3;
        _hmenu = CreatePopupMenu();
        if (_cm.QueryContextMenu(_hmenu, 0, FirstId, LastId, CMF_NORMAL) < 0) return false;
        // Как при настоящем показе меню: часть обработчиков («Отправить», «Открыть с помощью») достраивает пункты только сейчас.
        try { _cm2?.HandleMenuMsg(WM_INITMENUPOPUP, _hmenu, IntPtr.Zero); } catch { /* ignore */ }
        Entries = Read(_hmenu);
        return true;
    }

    private List<Entry> Read(IntPtr hmenu)
    {
        var list = new List<Entry>();
        int count = GetMenuItemCount(hmenu);
        for (int i = 0; i < count; i++)
        {
            var info = new MENUITEMINFO { cbSize = Marshal.SizeOf<MENUITEMINFO>(), fMask = MIIM_FTYPE | MIIM_ID | MIIM_STATE | MIIM_SUBMENU | MIIM_STRING };
            if (!GetMenuItemInfo(hmenu, (uint)i, true, ref info)) continue;
            if ((info.fType & MFT_SEPARATOR) != 0)
            {
                if (list.Count > 0 && !list[^1].IsSeparator) list.Add(new Entry("", 0, "", false, false, Array.Empty<Entry>()));
                continue;
            }

            string text = "";
            if (info.cch > 0)
            {
                info.cch++;
                info.dwTypeData = Marshal.AllocHGlobal((int)info.cch * 2);
                try
                {
                    info.fMask = MIIM_STRING;
                    if (GetMenuItemInfo(hmenu, (uint)i, true, ref info)) text = Marshal.PtrToStringUni(info.dwTypeData) ?? "";
                }
                finally
                {
                    Marshal.FreeHGlobal(info.dwTypeData);
                }
            }
            text = CleanText(text);
            if (text.Length == 0) continue; // пункты, которые рисуют себя сами, без текста — пропускаем

            // Подменю берём через GetSubMenu: в MENUITEMINFO оно у пунктов оболочки приходит пустым.
            IntPtr sub = GetSubMenu(hmenu, i);
            IReadOnlyList<Entry> children = Array.Empty<Entry>();
            if (sub != IntPtr.Zero)
            {
                // Многие подменю («Отправить», «Открыть с помощью») заполняются только при открытии.
                try
                {
                    if (_cm3 != null) _cm3.HandleMenuMsg2(WM_INITMENUPOPUP, sub, (IntPtr)i, out _);
                    else _cm2?.HandleMenuMsg(WM_INITMENUPOPUP, sub, (IntPtr)i);
                }
                catch { /* ignore */ }
                children = Read(sub);
                if (children.Count == 0) continue;
            }

            string verb = info.wID >= FirstId && info.wID <= LastId ? VerbOf(info.wID - FirstId) : "";
            bool enabled = (info.fState & MFS_DISABLED) == 0;
            list.Add(new Entry(text, info.wID, verb, enabled, (info.fState & MFS_CHECKED) != 0, children));
        }
        while (list.Count > 0 && list[^1].IsSeparator) list.RemoveAt(list.Count - 1);
        return list;
    }

    /// <summary>"&amp;Открыть\tEnter" → "Открыть".</summary>
    private static string CleanText(string s)
    {
        int tab = s.IndexOf('\t');
        if (tab >= 0) s = s[..tab];
        s = s.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&");
        return s.Trim();
    }

    private string VerbOf(uint offset)
    {
        if (_cm == null) return "";
        IntPtr buf = Marshal.AllocHGlobal(512);
        try
        {
            Marshal.WriteInt16(buf, 0);
            return _cm.GetCommandString((UIntPtr)offset, GCS_VERBW, IntPtr.Zero, buf, 256) == 0 ? (Marshal.PtrToStringUni(buf) ?? "") : "";
        }
        catch
        {
            return "";
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    /// <summary>Выполнить пункт меню.</summary>
    public void Invoke(Entry entry)
    {
        if (_cm == null || entry.Id < FirstId) return;
        var ci = new CMINVOKECOMMANDINFOEX
        {
            cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
            fMask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE | CMIC_MASK_ASYNCOK,
            hwnd = _owner,
            lpVerb = (IntPtr)(entry.Id - FirstId),
            lpVerbW = (IntPtr)(entry.Id - FirstId),
            nShow = 1, // SW_SHOWNORMAL
        };
        if (GetCursorPos(out var pt)) { ci.ptX = pt.X; ci.ptY = pt.Y; }
        try { _cm.InvokeCommand(ref ci); }
        catch { /* пользователь отменил UAC и т.п. */ }
    }

    public void Dispose()
    {
        if (_hmenu != IntPtr.Zero) { DestroyMenu(_hmenu); _hmenu = IntPtr.Zero; }
        if (_cm != null) { try { Marshal.ReleaseComObject(_cm); } catch { /* ignore */ } _cm = null; _cm2 = null; _cm3 = null; }
        foreach (var p in _pidls) Marshal.FreeCoTaskMem(p);
        _pidls.Clear();
    }

    // =====================================================================
    //  Interop
    // =====================================================================

    // Как у самого Проводника: меню объекта в окне (CMF_EXPLORE | CMF_CANRENAME | CMF_ITEMMENU).
    private const uint CMF_NORMAL = 0x4 | 0x10 | 0x80;
    private const uint GCS_VERBW = 4;
    private const uint CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_PTINVOKE = 0x20000000, CMIC_MASK_ASYNCOK = 0x100000;
    private const uint MIIM_STATE = 0x1, MIIM_ID = 0x2, MIIM_SUBMENU = 0x4, MIIM_STRING = 0x40, MIIM_FTYPE = 0x100;
    private const uint MFT_SEPARATOR = 0x800, MFS_DISABLED = 0x3, MFS_CHECKED = 0x8;
    private const uint WM_INITMENUPOPUP = 0x117;

    [StructLayout(LayoutKind.Sequential)]
    private struct MENUITEMINFO
    {
        public int cbSize;
        public uint fMask, fType, fState, wID;
        public IntPtr hSubMenu, hbmpChecked, hbmpUnchecked, dwItemData, dwTypeData;
        public uint cch;
        public IntPtr hbmpItem;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpParameters, lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon, lpTitle;
        public IntPtr lpVerbW, lpParametersW, lpDirectoryW, lpTitleW;
        public int ptX, ptY;
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr eaten, out IntPtr pidl, IntPtr attrs);
        [PreserveSig] int EnumObjects(IntPtr hwnd, int flags, out IntPtr list);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        [PreserveSig] int CreateViewObject(IntPtr hwnd, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref uint attrs);
        [PreserveSig] int GetUIObjectOf(IntPtr hwnd, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref Guid riid, IntPtr reserved, out IntPtr ppv);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr id, uint type, IntPtr reserved, IntPtr name, uint max);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr id, uint type, IntPtr reserved, IntPtr name, uint max);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11d0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr id, uint type, IntPtr reserved, IntPtr name, uint max);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindCtx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellFolder ppv, out IntPtr pidlLast);

    [DllImport("shell32.dll")] private static extern IntPtr ILFindLastID(IntPtr pidl);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hmenu);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr hmenu);
    [DllImport("user32.dll")] private static extern IntPtr GetSubMenu(IntPtr hmenu, int pos);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMenuItemInfo(IntPtr hmenu, uint item, bool byPosition, ref MENUITEMINFO info);
}
