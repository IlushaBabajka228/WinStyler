using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Сторона помощника: узнать, кто просит, принять одну просьбу, выполнить и закончить. Что именно делает операция, решает
/// переданный <c>execute</c>, поэтому канал и проверки можно испытать настоящими, но без изменений в Windows.
/// </summary>
public static class AdminHost
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    /// <summary>Что помощнику нужно от окружения.</summary>
    /// <param name="AppImage">Полный путь программы, которой можно просить.</param>
    /// <param name="Execute">Выполнить проверенную операцию для пользователя с этим SID.</param>
    /// <param name="Confirm">Переспросить про операции, которые ослабляют защиту.</param>
    public sealed record Setup(string AppImage, int Build, Func<OptimizerOp, string, CancellationToken, OpResult> Execute, Func<IReadOnlyList<OptimizerOp>, bool> Confirm,
        Action<SecurityLog.Event, string> Log);

    /// <summary>Обслужить одну просьбу. false — отказ: ничего не выполнялось.</summary>
    public static bool Serve(string pipeName, Setup setup)
    {
        bool Refuse(string why) { setup.Log(SecurityLog.Event.Refused, "Request refused: " + SecurityLog.Clean(why)); return false; }
        if (!AdminProtocol.IsPipeName(pipeName)) return Refuse("bad pipe name");

        // Identification: программа на том конце может узнать, кто мы, но не может действовать с нашими правами.
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try { pipe.Connect((int)Wait.TotalMilliseconds); }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException) { return Refuse("cannot connect: " + ex.Message); }

        string sid;
        try { sid = Caller(pipe, setup.AppImage); }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException) { return Refuse("caller: " + ex.Message); }

        AdminRequest request;
        try
        {
            using var limit = new CancellationTokenSource(Wait);
            var body = AdminProtocol.ReadAsync(pipe, AdminProtocol.MaxRequest, limit.Token).GetAwaiter().GetResult() ?? throw new EndOfStreamException();
            request = AdminProtocol.ParseRequest(body);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or OperationCanceledException)
        {
            Send(pipe, new AdminReply(-1, null, "bad request"));
            return Refuse("request: " + ex.Message);
        }
        L.Init(request.Language);

        using var stop = new CancellationTokenSource();
        // Второе сообщение (какое бы ни было) или закрытый канал — новых операций не начинаем. Вторую просьбу помощник не принимает.
        _ = Task.Run(async () =>
        {
            try { await AdminProtocol.ReadAsync(pipe, 16); } catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or OperationCanceledException) { /* канал закрыт */ }
            try { stop.Cancel(); } catch (ObjectDisposedException) { /* уже закончили */ }
        });

        // Номер просьбы связывает записи журнала между собой.
        string id = Guid.NewGuid().ToString("N")[..8];
        setup.Log(SecurityLog.Event.Started, $"Request {id}: user {sid}, operations {request.Ops.Count}");
        var ran = new bool[request.Ops.Count];
        int ok = 0;
        AdminSession.RunAll(request.Ops, op => setup.Execute(op, sid, stop.Token), setup.Build, setup.Confirm,
            i => { ran[i] = true; if (!Send(pipe, new AdminReply(i, null))) Cancel(); },
            (i, r) =>
            {
                var op = request.Ops[i];
                if (r.Ok) ok++;
                var e = r.Ok ? SecurityLog.Event.OperationDone : ran[i] ? SecurityLog.Event.OperationFailed : SecurityLog.Event.OperationRefused;
                setup.Log(e, $"Request {id}, operation {i + 1}: {op.Kind} {SecurityLog.Clean(op.Target)} = {SecurityLog.Clean(op.Value, 80)}; "
                    + (r.Ok ? "ok" : r.Cancelled ? "cancelled" : "failed: " + SecurityLog.Clean(r.Error)) + (r.NeedsRestart ? "; restart needed" : ""));
                if (!Send(pipe, new AdminReply(i, r))) Cancel();
            }, stop.Token);
        setup.Log(SecurityLog.Event.Finished, $"Request {id}: {ok} of {request.Ops.Count} done");
        try { pipe.WaitForPipeDrain(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { /* программа уже закрылась */ }
        return true;

        void Cancel() { try { stop.Cancel(); } catch (ObjectDisposedException) { /* уже закончили */ } }
    }

    private static bool Send(Stream pipe, AdminReply r)
    {
        try { pipe.Write(AdminProtocol.Pack(r)); return true; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return false; }
    }

    /// <summary>
    /// Кто на том конце канала. Просить может только наша программа из той же папки и того же сеанса, а чей это пользователь,
    /// говорит Windows. Любое сомнение — исключение, то есть отказ.
    /// </summary>
    private static string Caller(NamedPipeClientStream pipe, string image)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid)) throw new Win32Exception();
        var who = ProcessIdentity.Of(pid);
        if (!who.Image.Equals(image, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("foreign process " + who.Image);
        if (who.Session != ProcessIdentity.Me.Session) throw new InvalidOperationException("another session");
        string? owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))?.Value;
        return ProcessIdentity.UserOf(who.Sid, owner) ?? throw new InvalidOperationException($"cannot tell the user: process {who.Sid}, pipe owner {owner}");
    }
}
