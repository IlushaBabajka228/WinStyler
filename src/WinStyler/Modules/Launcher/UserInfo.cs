using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace WinStyler.Modules.Launcher;

/// <summary>Имя и аватарка текущего пользователя Windows.</summary>
public static class UserInfo
{
    private static string? _name;
    private static ImageSource? _picture;
    private static bool _pictureLoaded;

    public static string Name => _name ??= LoadName();

    public static string FirstName => Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? Name;

    public static string Initials
    {
        get
        {
            var parts = Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string s = string.Concat(parts.Take(2).Select(p => char.ToUpper(p[0])));
            return s.Length > 0 ? s : "?";
        }
    }

    public static ImageSource? Picture
    {
        get
        {
            if (!_pictureLoaded) { _pictureLoaded = true; _picture = LoadPicture(); }
            return _picture;
        }
    }

    private static string LoadName()
    {
        try
        {
            var sb = new StringBuilder(256);
            uint size = (uint)sb.Capacity;
            if (GetUserNameEx(3 /* NameDisplay */, sb, ref size) && sb.Length > 0) return sb.ToString();
        }
        catch { /* ignore */ }
        return Environment.UserName;
    }

    private static ImageSource? LoadPicture()
    {
        try
        {
            string? sid = WindowsIdentity.GetCurrent().User?.Value;
            if (sid != null)
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
                foreach (var name in new[] { "Image192", "Image240", "Image448", "Image96" })
                    if (key?.GetValue(name) is string path && File.Exists(path)) return Load(path);
            }
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\AccountPictures");
            if (Directory.Exists(dir))
            {
                var file = new DirectoryInfo(dir).EnumerateFiles().Where(f => f.Extension.ToLowerInvariant() is ".jpg" or ".png")
                    .OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
                if (file != null) return Load(file.FullName);
            }
        }
        catch { /* ignore */ }
        return null;
    }

    private static ImageSource Load(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = 128;
        bmp.UriSource = new Uri(path);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    [DllImport("secur32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserNameEx(int format, StringBuilder name, ref uint size);
}
