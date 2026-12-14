using System.IO;

namespace WinStyler.Core.Platform;

/// <summary>
/// Полный путь к программам самой Windows. Имя без пути («cmd.exe») Windows ищет и рядом с программой, и в текущей папке —
/// туда могли подложить чужой файл, а часть таких программ мы запускаем с правами администратора.
/// </summary>
public static class SystemExe
{
    public static string Cmd => InSystem32("cmd.exe");
    public static string Rundll32 => InSystem32("rundll32.exe");
    public static string Shutdown => InSystem32("shutdown.exe");
    public static string Explorer => Path.Combine(Path.GetDirectoryName(Environment.SystemDirectory)!, "explorer.exe");

    public static string InSystem32(string name) => Path.Combine(Environment.SystemDirectory, name);
}
