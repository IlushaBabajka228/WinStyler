using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Связь с помощником администратора (WinStyler.Admin.exe). Сама программа остаётся обычной: иначе в Dock не перетащить файлы,
/// а всё из него запускалось бы от администратора. По каналу идут не команды, а операции из списка <see cref="AdminPolicy"/>.
/// </summary>
public static class AdminClient
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    private static string Helper => Path.Combine(AppContext.BaseDirectory, AdminProtocol.HelperExe);

    /// <summary>Почему системные изменения сейчас недоступны; null — доступны.</summary>
    public static string? WhyUnavailable()
    {
        if (!File.Exists(Helper) || InstallGuard.Check(AppContext.BaseDirectory) != null)
            return L.T("Системные изменения работают, только когда WinStyler установлен в Program Files: там файлы программы нельзя подменить. Поставьте WinStyler установщиком");
        return Authenticode.SameRelease(Environment.ProcessPath!, Helper) ? null : L.T("Файл помощника WinStyler повреждён или подменён. Переустановите программу");
    }

    public static async Task RunAsync(IReadOnlyList<OptimizerOp> ops, Action<int> started, Action<int, OpResult> done, CancellationToken ct)
    {
        if (await Task.Run(WhyUnavailable) is { } why)
        {
            SecurityLog.Write(SecurityLog.Event.Untrusted, "Helper not started: " + (InstallGuard.Check(AppContext.BaseDirectory) ?? "helper file is missing or its signature does not match"));
            for (int i = 0; i < ops.Count; i++) done(i, OpResult.Fail(why));
            return;
        }
        await RunAsync(ops, started, done, ct, name => Process.Start(new ProcessStartInfo(Helper)
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory, ArgumentList = { name },
        }));
    }

    /// <summary>Канал: только для этого пользователя и администраторов, из сети не открыть.</summary>
    private static NamedPipeServerStream CreatePipe(string name)
    {
        var acl = new PipeSecurity();
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, acl);
    }

    /// <param name="launch">Запустить помощника с этим именем канала (в тестах — без окна UAC).</param>
    internal static async Task RunAsync(IReadOnlyList<OptimizerOp> ops, Action<int> started, Action<int, OpResult> done, CancellationToken ct, Func<string, Process?> launch)
    {
        var answered = new bool[ops.Count];
        void Finish(OpResult r)
        {
            for (int i = 0; i < ops.Count; i++) if (!answered[i]) { answered[i] = true; done(i, r); }
        }

        string name = AdminProtocol.NewPipeName();
        await using var pipe = CreatePipe(name);
        Process worker;
        try
        {
            // Окно UAC держит вызов, пока пользователь не ответит, — ждём в фоне.
            worker = await Task.Run(() => launch(name)) ?? throw new InvalidOperationException("helper did not start");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Finish(new OpResult(false, L.T("Вы не дали прав администратора — ничего не изменено"), Cancelled: true));
            return;
        }
        catch (Exception ex)
        {
            Finish(OpResult.Fail(L.F("Не удалось получить права администратора: {0}", ex.Message)));
            return;
        }

        using (worker)
        {
            try
            {
                using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                    while (true)
                    {
                        await pipe.WaitForConnectionAsync(wait.Token);
                        // Ждём именно своего помощника. Посторонний, подключившийся раньше, ничего не получит.
                        if (GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) && pid == worker.Id) break;
                        pipe.Disconnect();
                    }

                await pipe.WriteAsync(AdminProtocol.Pack(new AdminRequest(AdminProtocol.Version, L.Language, ops.ToList())), CancellationToken.None);
                // Отмена не обрывает начатое (прерванный DISM — сломанная Windows): помощник доделает текущее и остановится.
                await using var cancel = ct.Register(() =>
                {
                    try { pipe.Write(AdminProtocol.Frame(new[] { (byte)'x' })); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { /* помощник уже закончил */ }
                });

                while (await AdminProtocol.ReadAsync(pipe, AdminProtocol.MaxReply, CancellationToken.None) is { } body)
                {
                    var r = AdminProtocol.ParseReply(body);
                    if (r.Refused is { } why) { Finish(OpResult.Fail(L.F("Помощник администратора отклонил просьбу: {0}", why))); return; }
                    if (r.Index < 0 || r.Index >= ops.Count || answered[r.Index]) continue;
                    if (r.Result == null) { started(r.Index); continue; }
                    answered[r.Index] = true;
                    done(r.Index, r.Result);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or InvalidDataException) { /* ниже: всё, на что нет ответа, — неудача */ }
        }
        Finish(OpResult.Fail(L.T("Помощник с правами администратора неожиданно закрылся. Обновите список и проверьте, что изменилось")));
    }
}
