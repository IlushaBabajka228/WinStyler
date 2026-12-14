using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Помощник с правами администратора: тот же WinStyler.exe, запущенный как <c>--optimizer-worker канал</c>.
/// Сама программа остаётся обычной (иначе в Dock не перетащить файлы, а всё из него запускалось бы от администратора).
/// По каналу передаются не команды, а операции <see cref="OptimizerOp"/>; помощник заново проверяет каждую по <see cref="SafetyPolicy"/>,
/// выполняет, отвечает и закрывается.
/// </summary>
public static class ElevatedWorker
{
    public const string Argument = "--optimizer-worker";
    private const string Prefix = "WinStyler.Optimizer.";

    private sealed record Request(string Sid, string Language, List<OptimizerOp> Ops);
    private sealed record Reply(int Index, OpResult? Result);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    // ---------- Сторона программы ----------

    public static Task RunAsync(IReadOnlyList<OptimizerOp> ops, Action<int> started, Action<int, OpResult> done, CancellationToken ct) =>
        RunAsync(ops, started, done, ct, name => Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", ArgumentList = { Argument, name } }));

    /// <param name="launch">Запустить помощника с этим именем канала (в тестах — без окна UAC).</param>
    internal static async Task RunAsync(IReadOnlyList<OptimizerOp> ops, Action<int> started, Action<int, OpResult> done, CancellationToken ct, Func<string, Process?> launch)
    {
        var answered = new bool[ops.Count];
        void Finish(OpResult r)
        {
            for (int i = 0; i < ops.Count; i++) if (!answered[i]) { answered[i] = true; done(i, r); }
        }

        string name = Prefix + Guid.NewGuid().ToString("N");
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Process worker;
        try
        {
            // Окно UAC держит вызов, пока пользователь не ответит, — ждём в фоне.
            worker = await Task.Run(() => launch(name)) ?? throw new InvalidOperationException("worker did not start");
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
                using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30))) await pipe.WaitForConnectionAsync(wait.Token);
                // К каналу должен подключиться именно наш помощник, а не посторонняя программа.
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || pid != worker.Id) throw new IOException("unexpected pipe client");

                using var reader = new StreamReader(pipe, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                string sid = WindowsIdentity.GetCurrent().User?.Value ?? "";
                await writer.WriteLineAsync(JsonSerializer.Serialize(new Request(sid, L.Language, ops.ToList())));
                // Отмена не обрывает начатое (прерванный DISM — сломанная Windows): помощник доделает текущее и остановится.
                await using var cancel = ct.Register(() => { try { writer.WriteLine("cancel"); } catch { /* помощник уже закончил */ } });

                while (await reader.ReadLineAsync() is { } line)
                {
                    var r = JsonSerializer.Deserialize<Reply>(line);
                    if (r == null || r.Index < 0 || r.Index >= ops.Count || answered[r.Index]) continue;
                    if (r.Result == null) { started(r.Index); continue; }
                    answered[r.Index] = true;
                    done(r.Index, r.Result);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException)
            {
                Finish(OpResult.Fail(L.T("Помощник с правами администратора неожиданно закрылся. Обновите список и проверьте, что изменилось")));
                return;
            }
        }
        Finish(OpResult.Fail(L.T("Помощник с правами администратора неожиданно закрылся. Обновите список и проверьте, что изменилось")));
    }

    // ---------- Сторона помощника ----------

    /// <summary>Выполнить присланные операции и закончить.</summary>
    public static void Host(string pipeName)
    {
        if (Environment.IsPrivilegedProcess) Serve(pipeName, WindowsSystem.Execute, Environment.OSVersion.Version.Build);
    }

    internal static void Serve(string pipeName, Func<OptimizerOp, string?, CancellationToken, OpResult> execute, int build)
    {
        if (!pipeName.StartsWith(Prefix, StringComparison.Ordinal)) return;
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(10000);
        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        var request = JsonSerializer.Deserialize<Request>(reader.ReadLine() ?? "null");
        if (request == null) return;
        L.Init(request.Language);

        using var cts = new CancellationTokenSource();
        // «cancel» или закрытый канал (программу завершили) — новых операций не начинаем.
        _ = Task.Run(() =>
        {
            try { reader.ReadLine(); } catch { /* канал закрыт */ }
            try { cts.Cancel(); } catch (ObjectDisposedException) { /* уже закончили */ }
        });

        void Send(Reply r)
        {
            try { writer.WriteLine(JsonSerializer.Serialize(r)); } catch (IOException) { cts.Cancel(); }
        }

        RunAll(request.Ops, op => execute(op, request.Sid, cts.Token), build,
            i => Send(new Reply(i, null)), (i, r) => Send(new Reply(i, r)), cts.Token);
        try { pipe.WaitForPipeDrain(); } catch (IOException) { /* программа уже закрылась */ }
    }

    /// <summary>Порядок и правила помощника — отдельно от канала, чтобы проверять тестами.</summary>
    internal static void RunAll(IReadOnlyList<OptimizerOp> ops, Func<OptimizerOp, OpResult> execute, int build, Action<int> started, Action<int, OpResult> done, CancellationToken ct)
    {
        bool stop = false;
        for (int i = 0; i < ops.Count; i++)
        {
            if (stop) { done(i, new OpResult(false, L.T("Не выполнялось: нет точки восстановления"), Cancelled: true)); continue; }
            if (ct.IsCancellationRequested) { done(i, OpResult.Cancel); continue; }
            // Помощник берётся только за то, для чего он нужен, и только из списков.
            if (!SafetyPolicy.NeedsAdmin(ops[i])) { done(i, OpResult.Fail("not an admin operation")); continue; }
            if (SafetyPolicy.Check(ops[i], build) is { } why) { done(i, OpResult.Fail(why)); continue; }
            started(i);
            var r = execute(ops[i]);
            done(i, r);
            if (ops[i].Kind == OpKind.RestorePoint && !r.Ok) stop = true;
        }
    }
}
