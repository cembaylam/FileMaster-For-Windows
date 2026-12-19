using System.Runtime.InteropServices;

namespace FileMaster.Services;

/// <summary>The apps Windows offers for a file type (the "Open with" list), through SHAssocEnumHandlers.</summary>
public static class OpenWith
{
    public sealed record Handler(string Name, string Path, bool Recommended, IAssocHandler Com);

    public static List<Handler> For(string file)
    {
        var list = new List<Handler>();
        var ext = System.IO.Path.GetExtension(file);
        if (ext.Length == 0) return list;
        if (SHAssocEnumHandlers(ext, ASSOC_FILTER.NONE, out var e) != 0 || e is null) return list;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var buf = new IAssocHandler[1];
        while (e.Next(1, buf, out var fetched) == 0 && fetched == 1)
        {
            var h = buf[0];
            try
            {
                h.GetUIName(out var name);
                h.GetName(out var path);
                bool rec = h.IsRecommended() == 0;
                if (name is null || !seen.Add(name)) continue;
                list.Add(new Handler(name, path ?? "", rec, h));
            }
            catch { }
        }
        return list.OrderByDescending(h => h.Recommended).ThenBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Open the files with one handler (works for desktop and Store apps alike).</summary>
    public static void Invoke(Handler h, IReadOnlyList<string> files)
    {
        foreach (var f in files)
        {
            SHCreateItemFromParsingName(f, IntPtr.Zero, typeof(IShellItem).GUID, out var item);
            var bhid = BHID_DataObject;
            var iid = typeof(IDataObject).GUID;
            item.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var data);
            h.Com.Invoke(data);
        }
    }

    /// <summary>Windows' own "Open with" dialog.</summary>
    public static void ShowDialog(string file, IntPtr owner)
    {
        var info = new OPENASINFO { pcszFile = file, oaifInFlags = OAIF_ALLOW_REGISTRATION | OAIF_EXEC | OAIF_HIDE_REGISTRATION };
        SHOpenWithDialog(owner, ref info);
    }

    private static readonly Guid BHID_DataObject = new("B8C0BD9F-ED24-455C-83E6-D5390C4FE8C4");

    private enum ASSOC_FILTER { NONE = 0, RECOMMENDED = 1 }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHAssocEnumHandlers(string pszExtra, ASSOC_FILTER afFilter, out IEnumAssocHandlers ppEnumHandler);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string pszPath, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHOpenWithDialog(IntPtr hwnd, ref OPENASINFO info);

    private const int OAIF_ALLOW_REGISTRATION = 1, OAIF_EXEC = 4, OAIF_HIDE_REGISTRATION = 32;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENASINFO
    {
        public string pcszFile;
        public string? pcszClass;
        public int oaifInFlags;
    }

    [ComImport, Guid("973810ae-9599-4b88-9e4d-6ee98c9552da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumAssocHandlers
    {
        [PreserveSig] int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IAssocHandler[] rgelt, out uint pceltFetched);
    }

    [ComImport, Guid("F04061AC-1659-4a3f-A954-775AA57FC083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAssocHandler
    {
        void GetName([MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
        void GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] out string ppszPath, out int pIndex);
        [PreserveSig] int IsRecommended();
        void MakeDefault([MarshalAs(UnmanagedType.LPWStr)] string pszDescription);
        void Invoke([MarshalAs(UnmanagedType.Interface)] object pdo);
        void CreateInvoker([MarshalAs(UnmanagedType.Interface)] object pdo, out IntPtr ppInvoker);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("0000010e-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataObject { }
}
