using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>Просьба помощнику. Кто просит, здесь намеренно нет: это помощник узнаёт у самой Windows.</summary>
public sealed record AdminRequest(int Version, string Language, List<OptimizerOp> Ops);

/// <summary>Ответ: Result == null — операция началась; Refused — просьба отклонена целиком.</summary>
public sealed record AdminReply(int Index, OpResult? Result, string? Refused = null);

[JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(AdminRequest))]
[JsonSerializable(typeof(AdminReply))]
internal sealed partial class AdminJson : JsonSerializerContext
{
}

/// <summary>Сообщения канала: 4 байта длины и JSON. Длина ограничена с обеих сторон.</summary>
public static class AdminProtocol
{
    public const int Version = 1, MaxRequest = 256 * 1024, MaxReply = 64 * 1024;
    public const string HelperExe = "WinStyler.Admin.exe", AppExe = "WinStyler.exe";
    private const string Prefix = "WinStyler.Admin.";

    /// <summary>Имя канала — новое на каждый запуск, поэтому старую просьбу повторить некому.</summary>
    public static string NewPipeName() => Prefix + Guid.NewGuid().ToString("N");

    public static bool IsPipeName(string s) =>
        s.Length == Prefix.Length + 32 && s.StartsWith(Prefix, StringComparison.Ordinal) && s[Prefix.Length..].All(char.IsAsciiHexDigitLower);

    public static byte[] Pack(AdminRequest r) => Pack(r, AdminJson.Default.AdminRequest);
    public static byte[] Pack(AdminReply r) => Pack(r, AdminJson.Default.AdminReply);

    private static byte[] Pack<T>(T value, JsonTypeInfo<T> type) => Frame(JsonSerializer.SerializeToUtf8Bytes(value, type));

    public static byte[] Frame(byte[] body)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    /// <summary>Разобрать просьбу. Исключение — это не наше сообщение.</summary>
    public static AdminRequest ParseRequest(byte[] body)
    {
        var r = JsonSerializer.Deserialize(body, AdminJson.Default.AdminRequest);
        if (r is not { Version: Version, Language: "ru" or "en", Ops: { Count: > 0 and <= AdminPolicy.MaxOps } } || r.Ops.Any(o => o is null)) throw new InvalidDataException("bad request");
        return r;
    }

    public static AdminReply ParseReply(byte[] body) => JsonSerializer.Deserialize(body, AdminJson.Default.AdminReply) ?? throw new InvalidDataException("bad reply");

    /// <summary>Прочитать одно сообщение. null — канал закрыт.</summary>
    public static async Task<byte[]?> ReadAsync(Stream s, int max, CancellationToken ct = default)
    {
        var head = new byte[4];
        int n = await s.ReadAtLeastAsync(head, 4, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        if (n == 0) return null;
        if (n < 4) throw new EndOfStreamException();
        int size = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (size <= 0 || size > max) throw new InvalidDataException("message size " + size);
        var body = new byte[size];
        await s.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        return body;
    }
}

/// <summary>Порядок и правила выполнения набора — отдельно от канала, чтобы проверять тестами.</summary>
public static class AdminSession
{
    /// <param name="confirm">Переспросить про операции, которые ослабляют защиту.</param>
    public static void RunAll(IReadOnlyList<OptimizerOp> ops, Func<OptimizerOp, OpResult> execute, int build, Func<IReadOnlyList<OptimizerOp>, bool> confirm,
        Action<int> started, Action<int, OpResult> done, CancellationToken ct)
    {
        // Сначала проверяем всё, потом спрашиваем, и только затем начинаем менять.
        var refused = ops.Select(o => AdminPolicy.Check(o, build)).ToList();
        var weak = ops.Where((o, i) => refused[i] == null && AdminPolicy.Weakens(o)).ToList();
        bool allowed = weak.Count == 0 || confirm(weak);
        bool stop = false;
        for (int i = 0; i < ops.Count; i++)
        {
            if (stop) { done(i, new OpResult(false, L.T("Не выполнялось: нет точки восстановления"), Cancelled: true)); continue; }
            if (ct.IsCancellationRequested) { done(i, OpResult.Cancel); continue; }
            if (refused[i] is { } why) { done(i, OpResult.Fail(why)); continue; }
            if (!allowed && AdminPolicy.Weakens(ops[i])) { done(i, OpResult.Cancel); continue; }
            started(i);
            var r = execute(ops[i]);
            done(i, r);
            if (ops[i].Kind == OpKind.RestorePoint && !r.Ok) stop = true;
        }
    }
}
