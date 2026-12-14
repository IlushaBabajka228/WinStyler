using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WinStyler.Core.Optimizer;

/// <summary>Запуск системных программ: только с полным путём и списком аргументов, с ожиданием и таймаутом.</summary>
public static class CommandRunner
{
    public sealed record Output(int Code, string Text, bool TimedOut);

    [DllImport("kernel32.dll")] private static extern int GetOEMCP();

    /// <summary>Программа из System32 без окна. Аргументы передаются списком — склеить из них другую команду нельзя.</summary>
    /// <param name="temp">Папка для временных файлов программы: помощник администратора даёт свою, закрытую от обычных пользователей.</param>
    public static Output RunSystem(string exe, IEnumerable<string> args, TimeSpan timeout, string temp)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var enc = Encoding.GetEncoding(GetOEMCP());
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = enc, StandardErrorEncoding = enc, WorkingDirectory = Environment.SystemDirectory,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // Переменные среды задаёт обычный пользователь — системной программе с правами администратора передаём только свои.
        string windows = Path.GetDirectoryName(Environment.SystemDirectory)!;
        psi.Environment.Clear();
        foreach (var (name, value) in new[]
        {
            ("SystemRoot", windows), ("windir", windows), ("SystemDrive", windows[..2]), ("ComSpec", Path.Combine(Environment.SystemDirectory, "cmd.exe")),
            ("PATH", Environment.SystemDirectory + ";" + windows), ("TEMP", temp), ("TMP", temp),
        }) psi.Environment[name] = value;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(exe);
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        bool exited = p.WaitForExit(timeout);
        if (!exited) { try { p.Kill(); p.WaitForExit(5000); } catch { /* уже закрылся */ } }
        Task.WaitAll(new Task[] { stdout, stderr }, 5000);
        string text = (stdout.IsCompletedSuccessfully ? stdout.Result : "") + (stderr.IsCompletedSuccessfully ? stderr.Result : "");
        return new Output(exited ? p.ExitCode : -1, text, !exited);
    }

    /// <summary>Разделить командную строку из реестра на программу и аргументы («C:\Program Files\x.exe -a» бывает и без кавычек).</summary>
    public static (string File, string Args) Split(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 0 ? (command[1..end], command[(end + 1)..].Trim()) : (command.Trim('"'), "");
        }
        for (int at = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); at >= 0; at = command.IndexOf(".exe", at + 4, StringComparison.OrdinalIgnoreCase))
        {
            int end = at + 4;
            if (end != command.Length && command[end] is not (' ' or ',')) continue;
            string file = command[..end];
            if (File.Exists(file) || !file.Contains('\\')) return (file, command[end..].Trim());
        }
        if (File.Exists(command)) return (command, "");
        int space = command.IndexOf(' ');
        return space < 0 ? (command, "") : (command[..space], command[(space + 1)..].Trim());
    }
}
