using System.IO;
using System.Security.Cryptography;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Archives;

/// <summary>Поток только для чтения вперёд — общая часть для потоков ниже.</summary>
internal abstract class ForwardStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public abstract override int Read(Span<byte> buffer);
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Кусок файла: от <paramref name="start"/>, ровно <paramref name="length"/> байт.</summary>
internal sealed class SliceStream(Stream file, long start, long length) : ForwardStream
{
    private long _pos = start;
    private readonly long _end = start + length;

    public override int Read(Span<byte> buffer)
    {
        int n = (int)Math.Min(buffer.Length, _end - _pos);
        if (n <= 0) return 0;
        file.Position = _pos;
        n = file.Read(buffer[..n]);
        _pos += n;
        return n;
    }
}

/// <summary>
/// Проверяет распакованное: ровно столько байт, сколько обещано (иначе это повреждение или «zip-бомба»),
/// и совпадает контрольная сумма.
/// </summary>
internal sealed class CheckedStream(Stream inner, long size, uint? crc, Action? atEnd = null) : ForwardStream
{
    private long _left = size;
    private uint _crc;
    private bool _finished;

    public override int Read(Span<byte> buffer)
    {
        if (_finished || buffer.Length == 0) return 0;
        int n = inner.Read(buffer);
        if (n > _left) throw ZipDirectory.Damaged();
        if (n == 0)
        {
            if (_left != 0 || crc is { } want && want != _crc) throw ZipDirectory.Damaged();
            atEnd?.Invoke();
            _finished = true;
            return 0;
        }
        _left -= n;
        _crc = Crc32.Append(_crc, buffer[..n]);
        return n;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Старое шифрование ZIP (ZipCrypto). Ненадёжное, поэтому только читаем.</summary>
internal sealed class ZipCryptoStream : ForwardStream
{
    private readonly Stream _inner;
    private uint _k0 = 0x12345678, _k1 = 0x23456789, _k2 = 0x34567890;

    public ZipCryptoStream(Stream inner, byte[] password, byte check)
    {
        _inner = inner;
        foreach (byte b in password) Update(b);
        Span<byte> head = stackalloc byte[12];
        inner.ReadExactly(head);
        Decrypt(head);
        if (head[11] != check) throw new WrongPasswordException();
    }

    private void Update(byte b)
    {
        var t = Crc32.Tables[0];
        _k0 = t[(_k0 ^ b) & 255] ^ (_k0 >> 8);
        _k1 = (_k1 + (_k0 & 255)) * 134775813 + 1;
        _k2 = t[(_k2 ^ (_k1 >> 24)) & 255] ^ (_k2 >> 8);
    }

    private void Decrypt(Span<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            uint t = (_k2 | 2) & 0xFFFF;
            data[i] ^= (byte)((t * (t ^ 1)) >> 8);
            Update(data[i]);
        }
    }

    public override int Read(Span<byte> buffer)
    {
        int n = _inner.Read(buffer);
        Decrypt(buffer[..n]);
        return n;
    }
}

/// <summary>Шифрование AES (WinZip, 7-Zip): AES-CTR + проверка подлинности HMAC-SHA1.</summary>
internal sealed class ZipAesStream : ForwardStream
{
    private readonly Stream _inner;
    private readonly ICryptoTransform _aes;
    private readonly IncrementalHash _mac;
    private readonly byte[] _counter = new byte[4096], _pad = new byte[4096];
    private int _padPos = 4096;
    private ulong _block = 1;
    private long _left;
    private bool _verified;

    public ZipAesStream(Stream inner, long packed, byte[] password, int strength)
    {
        if (strength is < 1 or > 3) throw ZipDirectory.Damaged();
        int key = 8 + strength * 8, saltLength = key / 2;
        _inner = inner;
        _left = packed - saltLength - 2 - 10;
        if (_left < 0) throw ZipDirectory.Damaged();
        var salt = new byte[saltLength + 2];
        inner.ReadExactly(salt);
        var derived = Rfc2898DeriveBytes.Pbkdf2(password, salt.AsSpan(0, saltLength), 1000, HashAlgorithmName.SHA1, key * 2 + 2);
        if (derived[^2] != salt[^2] || derived[^1] != salt[^1]) throw new WrongPasswordException();
        using var aes = Aes.Create();
        aes.Mode = CipherMode.ECB; // счётчик (CTR) ведём сами: в .NET готового нет
        aes.Padding = PaddingMode.None;
        aes.Key = derived[..key];
        _aes = aes.CreateEncryptor();
        _mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, derived.AsSpan(key, key));
    }

    public override int Read(Span<byte> buffer)
    {
        int n = (int)Math.Min(buffer.Length, _left);
        if (n <= 0) return 0;
        n = _inner.Read(buffer[..n]);
        if (n == 0) throw ZipDirectory.Damaged();
        _left -= n;
        _mac.AppendData(buffer[..n]);
        for (int i = 0; i < n; i++)
        {
            if (_padPos == _pad.Length) NextPad();
            buffer[i] ^= _pad[_padPos++];
        }
        return n;
    }

    private void NextPad()
    {
        for (int i = 0; i < _counter.Length; i += 16) BitConverter.TryWriteBytes(_counter.AsSpan(i), _block++);
        _aes.TransformBlock(_counter, 0, _counter.Length, _pad, 0);
        _padPos = 0;
    }

    /// <summary>Дочитать до конца и сверить подпись: данные не подменили и не повредили.</summary>
    public void Verify()
    {
        if (_verified) return;
        _verified = true;
        var rest = new byte[4096];
        while (Read(rest) > 0) { }
        Span<byte> want = stackalloc byte[10];
        _inner.ReadExactly(want);
        if (!CryptographicOperations.FixedTimeEquals(_mac.GetHashAndReset().AsSpan(0, 10), want)) throw ZipDirectory.Damaged();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _aes.Dispose();
            _mac.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Пароль не подошёл к этой записи.</summary>
internal sealed class WrongPasswordException : ArchiveException
{
    public WrongPasswordException() : base(L.T("Пароль не подходит к этому файлу.")) { }
}
