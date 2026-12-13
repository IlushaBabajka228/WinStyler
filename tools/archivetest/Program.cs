// Проверка работы с архивами (src/WinStyler.Core/Archives) без окон:
//   dotnet run --project tools/archivetest -c Release            — все быстрые тесты
//   dotnet run --project tools/archivetest -c Release -- big     — ещё и файл больше 4 ГБ (нужно ~10 ГБ на диске)
// Архивы сверяются с независимыми программами: ZipArchive из .NET и tar.exe из Windows.
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using WinStyler.Core.Archives;
using WinStyler.Core.Localization;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
Console.OutputEncoding = Encoding.UTF8;
L.Init("ru");
string root = Path.Combine(Path.GetTempPath(), "winstyler-archivetest-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(root);
ArchiveErrors.LogFile = Path.Combine(root, "errors.log"); // не засоряем журнал настоящей программы
int passed = 0, failed = 0, counter = 0;
string dir = "";

void Test(string name, Action body)
{
    dir = Path.Combine(root, (++counter).ToString("000"));
    Directory.CreateDirectory(dir);
    try
    {
        body();
        passed++;
        Console.WriteLine($"  ok    {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"  FAIL  {name}\n        {ex.GetType().Name}: {ex.Message}\n        {ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Program"))?.Trim()}");
    }
}

// ----- Помощники -----

string P(string relative) => Path.Combine(dir, relative);
string Put(string relative, string text = "данные", DateTime? time = null)
{
    string path = P(relative);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, text);
    if (time is { } t) File.SetLastWriteTime(path, t);
    return path;
}
void Check(bool ok, string what) { if (!ok) throw new Exception("не выполнено: " + what); }
void Equal<T>(T want, T got, string what = "") { if (!EqualityComparer<T>.Default.Equals(want, got)) throw new Exception($"{what}: ждали «{want}», получили «{got}»"); }
T Throws<T>(Action a) where T : Exception
{
    try { a(); }
    catch (T ex) { return ex; }
    throw new Exception($"ожидалось исключение {typeof(T).Name}");
}
// Архив с любыми именами, в том числе опасными, средствами .NET.
string MakeZip(string name, params (string Name, string? Text)[] entries)
{
    string path = P(name);
    using var z = ZipFile.Open(path, ZipArchiveMode.Create, Encoding.UTF8);
    foreach (var (n, text) in entries)
    {
        var e = z.CreateEntry(n);
        if (text == null) continue;
        using var w = new StreamWriter(e.Open());
        w.Write(text);
    }
    return path;
}
ArchiveProgress Prog() => new();
var none = CancellationToken.None;
ExtractResult ExtractAll(string zip, string target, ConflictResolver? r = null, bool ro = false)
{
    var index = ArchiveCache.Get(zip);
    return ArchiveExtractor.Extract(index, index.Root.Children, target, r, Prog(), none, ro);
}
ExtractResult ExtractSome(string zip, string target, params string[] inner)
{
    var index = ArchiveCache.Get(zip);
    return ArchiveExtractor.Extract(index, ArchiveExtractor.Select(index, inner), target, null, Prog(), none);
}
string Names(string zip) => string.Join("|", ArchiveCache.Get(zip).Root.SelfAndDescendants().Skip(1).Select(n => n.Path + (n.IsFolder ? "\\" : "")).Order(StringComparer.Ordinal));
string Tree(string d) => string.Join("|", Directory.EnumerateFileSystemEntries(d, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
    .Select(f => Path.GetRelativePath(d, f) + (Directory.Exists(f) ? "\\" : "")).Order(StringComparer.Ordinal));
string Tar(params string[] args)
{
    var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe")) { RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = dir };
    foreach (var a in args) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var errors = p.StandardError.ReadToEndAsync(); // оба потока сразу — иначе tar встанет, заполнив один из них
    string text = p.StandardOutput.ReadToEnd(), err = errors.Result;
    p.WaitForExit();
    if (p.ExitCode != 0) throw new Exception("tar: " + err);
    return text;
}
// Независимая проверка: .NET читает каждый файл, tar.exe проходит архив целиком.
void Verify(string zip)
{
    using (var z = ZipFile.OpenRead(zip))
        foreach (var e in z.Entries.Where(e => !e.IsEncrypted))
        {
            using var s = e.Open();
            var ms = new MemoryStream();
            s.CopyTo(ms);
            Equal(e.Length, ms.Length, "длина " + e.FullName);
            Equal(e.Crc32, Crc(ms.ToArray()), "CRC " + e.FullName);
        }
    if (new FileInfo(zip).Length > 22) Tar("-tf", zip);
    Check(!Directory.EnumerateFiles(Path.GetDirectoryName(zip)!, "*.wstmp", new EnumerationOptions { AttributesToSkip = 0 }).Any(), "черновиков не осталось");
}
static uint Crc(byte[] data)
{
    uint c = ~0u;
    foreach (byte b in data)
    {
        c ^= b;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
    }
    return ~c;
}
byte[] Random(int size) { var b = new byte[size]; new Random(size).NextBytes(b); return b; }

// =====================================================================
Console.WriteLine("Пути");
// =====================================================================

Test("имена из архива: опасные отбрасываются, странные подправляются", () =>
{
    foreach (var bad in new[] { "../a", "a/../../b", "..\\a", "/etc/passwd", "\\\\srv\\x", "C:\\a", "c:a", "a/..", ".. /a", "", "/", "./" })
        Equal(null, ArchivePath.Sanitize(bad), bad);
    Equal(null, ArchivePath.Sanitize(string.Concat(Enumerable.Repeat("a/", 5000))), "глубокая вложенность");
    Equal("a\\b.txt", ArchivePath.Sanitize("./a//b.txt"));
    Equal("файл.txt_поток", ArchivePath.Sanitize("файл.txt:поток"));
    Equal("_CON", ArchivePath.Sanitize("CON"));
    Equal("_nul.txt", ArchivePath.Sanitize("nul.txt"));
    Equal("a\\_", ArchivePath.Sanitize("a/..."));
    Equal("x", ArchivePath.Sanitize("x. . "));
    Equal("что_", ArchivePath.Sanitize("что?"));
});
Test("путь внутри архива и папка с именем «x.zip»", () =>
{
    string zip = MakeZip("a.zip", ("b/c.txt", "1"));
    Check(ArchivePath.TrySplit(zip + "\\b\\c.txt", out var f, out var i) && f == zip && i == "b\\c.txt", "файл внутри");
    Check(ArchivePath.TrySplit(zip, out _, out i) && i == "", "корень");
    Directory.CreateDirectory(P("папка.zip\\x"));
    Check(!ArchivePath.IsInArchive(P("папка.zip\\x")), "обычная папка");
    Check(!ArchivePath.IsInArchive("::computer"), "виртуальная папка");
    Equal("фото", ArchivePath.Stem("C:\\x\\фото.tar.gz"));
});

// =====================================================================
Console.WriteLine("Оглавление");
// =====================================================================

Test("пустой архив", () => { var i = ArchiveCache.Get(MakeZip("a.zip")); Equal(0, i.FileCount); Equal(0, i.FolderCount); });
Test("один файл", () =>
{
    var i = ArchiveCache.Get(MakeZip("a.zip", ("readme.txt", "привет")));
    Equal(1, i.FileCount);
    Equal(12L, i.Find("readme.txt")!.Size);
    Check((DateTime.Now - i.Find("README.TXT")!.Modified).TotalMinutes < 1, "дата");
});
Test("вложенные папки без своих записей, размеры папок", () =>
{
    var i = ArchiveCache.Get(MakeZip("a.zip", ("a/b/c/1.txt", "123"), ("a/2.txt", "12"), ("d/", null)));
    Equal("a\\|a\\2.txt|a\\b\\|a\\b\\c\\|a\\b\\c\\1.txt|d\\", Names(i.File));
    Equal(5L, i.Find("a")!.Size);
    Equal(2, i.Find("a")!.FileCount);
    Equal(4, i.FolderCount);
    Check(i.Find("a\\нет") == null, "несуществующий путь");
});
Test("кириллица: UTF-8, DOS 866, macOS без флага", () =>
{
    foreach (var (cp, name) in new[] { (65001, "u.zip"), (866, "o.zip") })
    {
        using (var z = new ZipArchive(File.Create(P(name)), ZipArchiveMode.Create, false, Encoding.GetEncoding(cp)))
            z.CreateEntry("Папка/Отчёт раб — копия.txt".Replace("—", "-"));
        if (cp == 65001)
        {
            // macOS: имя в UTF-8, но флаг UTF-8 не стоит.
            var b = File.ReadAllBytes(P(name));
            for (int i = 0; i < b.Length - 4; i++)
            {
                if (BitConverter.ToUInt32(b, i) == 0x04034b50) b[i + 7] &= 0xF7;
                if (BitConverter.ToUInt32(b, i) == 0x02014b50) b[i + 9] &= 0xF7;
            }
            File.WriteAllBytes(P(name), b);
        }
        Check(ArchiveCache.Get(P(name)).Find("Папка\\Отчёт раб - копия.txt") != null, $"кодировка {cp}: {Names(P(name))}");
    }
});
Test("одинаковые имена и «файл/папка с одним именем» не теряются", () =>
{
    string zip = MakeZip("a.zip", ("x.txt", "1"), ("x.txt", "22"), ("X.TXT", "333"), ("a", "f"), ("a/b.txt", "4"));
    Equal(5, ArchiveCache.Get(zip).FileCount);
    Equal(5, ExtractAll(zip, P("out")).Files);
    Equal(5, Directory.GetFiles(P("out"), "*", SearchOption.AllDirectories).Length);
});
Test("оглавление кэшируется и обновляется после изменения файла", () =>
{
    string zip = MakeZip("a.zip", ("1.txt", "1"));
    var first = ArchiveCache.Get(zip);
    Check(ReferenceEquals(first, ArchiveCache.Get(zip)), "кэш");
    File.Delete(zip);
    MakeZip("a.zip", ("1.txt", "1"), ("2.txt", "2"));
    Equal(2, ArchiveCache.Get(zip).FileCount);
    Throws<ArchiveException>(() => ArchiveExtractor.Extract(first, first.Root.Children, P("out"), null, Prog(), none));
});
Test("70 000 файлов: оглавление и zip64", () =>
{
    string zip = P("many.zip");
    using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        for (int i = 0; i < 70_000; i++) z.CreateEntry($"d{i % 100}/f{i}.txt");
    var sw = Stopwatch.StartNew();
    Equal(70_000, ArchiveCache.Get(zip).FileCount);
    Check(sw.ElapsedMilliseconds < 3000, $"быстро ({sw.ElapsedMilliseconds} мс)");
    ArchiveEditor.Delete(zip, new[] { "d0" }, Prog(), none);
    Equal(69_300, ArchiveCache.Get(zip).FileCount);
    Verify(zip);
});

// =====================================================================
Console.WriteLine("Распаковка");
// =====================================================================

Test("весь архив: структура, пустые папки, даты, содержимое", () =>
{
    var time = new DateTime(2021, 5, 6, 7, 8, 9);
    Put("src/Документы/отчёт & копия (1).txt", "текст", time);
    Put("src/Документы/вложенная/b.bin", "b");
    Directory.CreateDirectory(P("src/пустая"));
    ArchiveEditor.Create(P("a.zip"), new[] { P("src") }, CompressionLevel.Optimal, Prog(), none);
    Verify(P("a.zip"));
    var r = ExtractAll(P("a.zip"), P("out"));
    Equal(0, r.Problems.Count);
    Equal(P("out\\src"), r.Created.Single());
    Equal(Tree(P("src")), Tree(P("out/src")));
    Equal("текст", File.ReadAllText(P("out/src/Документы/отчёт & копия (1).txt")));
    Equal(time, File.GetLastWriteTime(P("out/src/Документы/отчёт & копия (1).txt")));
});
Test("выбранные файлы и папка из глубины", () =>
{
    string zip = MakeZip("a.zip", ("x/y/1.txt", "1"), ("x/y/z/2.txt", "2"), ("x/3.txt", "3"), ("4.txt", "4"));
    ExtractSome(zip, P("out"), "x\\y", "4.txt");
    Equal("4.txt|y\\|y\\1.txt|y\\z\\|y\\z\\2.txt", Tree(P("out")));
});
Test("совпадение имён: заменить / пропустить / оставить оба / для всех", () =>
{
    string zip = MakeZip("a.zip", ("1.txt", "новый"), ("2.txt", "новый"));
    foreach (var (action, want, tree) in new[] { (ConflictAction.Replace, "новый", "1.txt|2.txt"), (ConflictAction.Skip, "старый", "1.txt|2.txt"), (ConflictAction.KeepBoth, "старый", "1 2.txt|1.txt|2 2.txt|2.txt") })
    {
        string o = "out" + action;
        Put(o + "/1.txt", "старый");
        Put(o + "/2.txt", "старый");
        File.SetAttributes(P(o + "/1.txt"), FileAttributes.ReadOnly);
        int asked = 0;
        ExtractAll(zip, P(o), new ConflictResolver(_ => { asked++; return (action, true); }));
        Equal(1, asked, "вопросов");
        Equal(tree, Tree(P(o)));
        Equal(want, File.ReadAllText(P(o + "/1.txt")));
    }
    ExtractAll(zip, P("outSkip"));
    Equal("старый", File.ReadAllText(P("outSkip/1.txt")), "без вопроса ничего не заменяется");
});
Test("файл вместо папки и папка вместо файла в месте назначения", () =>
{
    string zip = MakeZip("a.zip", ("d/1.txt", "1"), ("f", "2"));
    Put("out/d", "файл");
    Directory.CreateDirectory(P("out/f"));
    Equal(0, ExtractAll(zip, P("out"), new ConflictResolver(_ => (ConflictAction.Replace, true))).Problems.Count);
    Equal("d|d 2\\|d 2\\1.txt|f 2|f\\", Tree(P("out")));
});
Test("отмена: недописанных файлов не остаётся", () =>
{
    File.WriteAllBytes(P("big.bin"), Random(30_000_000));
    ArchiveEditor.Create(P("a.zip"), new[] { P("big.bin") }, CompressionLevel.Fastest, Prog(), none);
    var index = ArchiveCache.Get(P("a.zip"));
    var cts = new CancellationTokenSource();
    var p = Prog();
    var t = Task.Run(() => ArchiveExtractor.Extract(index, index.Root.Children, P("out"), null, p, cts.Token));
    while (p.Done < 1_000_000 && !t.IsCompleted) Thread.Yield();
    cts.Cancel();
    try { t.Wait(); throw new Exception("не отменилось"); } catch (AggregateException ex) { Check(ex.InnerException is OperationCanceledException, "отмена"); }
    Equal("", Tree(P("out")));
});
Test("пометка «из интернета» переходит на распакованные файлы", () =>
{
    string zip = MakeZip("a.zip", ("setup.exe", "x"));
    File.WriteAllText(zip + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
    ExtractAll(zip, P("out"));
    Check(File.ReadAllText(P("out/setup.exe:Zone.Identifier")).Contains("ZoneId=3"), "Zone.Identifier");
});
Test("«одним нажатием»: без лишней вложенности", () =>
{
    string one = MakeZip("one.zip", ("папка/1.txt", "1")), many = MakeZip("many.zip", ("1.txt", "1"), ("2.txt", "2"));
    Equal(dir, ArchiveExtractor.SmartTarget(ArchiveCache.Get(one), dir));
    Equal(P("many"), ArchiveExtractor.SmartTarget(ArchiveCache.Get(many), dir));
    Directory.CreateDirectory(P("папка"));
    Equal(P("one"), ArchiveExtractor.SmartTarget(ArchiveCache.Get(one), dir));
});

// =====================================================================
Console.WriteLine("Безопасность");
// =====================================================================

Test("zip slip: ничего не выходит за пределы папки", () =>
{
    string zip = MakeZip("a.zip", ("../evil1.txt", "x"), ("..\\..\\evil2.txt", "x"), ("a/../../evil3.txt", "x"), ("C:\\evil4.txt", "x"), ("/evil5.txt", "x"),
        ("\\\\host\\share\\evil6.txt", "x"), ("ok.txt:evil7", "x"), ("ok.txt", "хорошо"));
    string target = P("deep/out");
    var r = ExtractAll(zip, target);
    Equal("ok.txt|ok.txt_evil7", Tree(target));
    Equal(6, ArchiveCache.Get(zip).UnsafeCount);
    Check(r.Problems.Any(p => p.Contains('6')), "о пропущенных сказано");
    Equal("a.zip|deep\\|deep\\out\\|deep\\out\\ok.txt|deep\\out\\ok.txt_evil7", Tree(dir));
});
Test("символическая ссылка не распаковывается", () =>
{
    string zip = P("a.zip");
    using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
    {
        var e = z.CreateEntry("link");
        e.ExternalAttributes = unchecked((int)0xA1FF0000);
        using (var w = new StreamWriter(e.Open())) w.Write("C:\\Windows");
        z.CreateEntry("ok.txt");
    }
    var b = File.ReadAllBytes(zip);
    for (int i = 0; i < b.Length - 4; i++) if (BitConverter.ToUInt32(b, i) == 0x02014b50) b[i + 5] = 3; // «создан в Linux»
    File.WriteAllBytes(zip, b);
    var r = ExtractAll(zip, P("out"));
    Equal("ok.txt", Tree(P("out")));
    Equal(1, r.Problems.Count);
});
Test("подозрительная степень сжатия и наложение данных", () =>
{
    string bomb = P("bomb.zip");
    using (var z = ZipFile.Open(bomb, ZipArchiveMode.Create))
    using (var s = z.CreateEntry("0.bin", CompressionLevel.SmallestSize).Open())
        for (int i = 0; i < 1100; i++) s.Write(new byte[1_000_000]);
    var index = ArchiveCache.Get(bomb);
    Check(ArchiveExtractor.Suspicion(index, index.Root.Children) != null, "степень сжатия");
    string normal = MakeZip("n.zip", ("1.txt", new string('a', 100_000)));
    Check(ArchiveExtractor.Suspicion(ArchiveCache.Get(normal), ArchiveCache.Get(normal).Root.Children) == null, "обычный архив");
    // Все записи каталога указывают на одни и те же данные.
    string overlap = MakeZip("o.zip", ("1.txt", "одинаково"), ("2.txt", "одинаково"));
    var b = File.ReadAllBytes(overlap);
    for (int i = 0; i < b.Length - 4; i++) if (BitConverter.ToUInt32(b, i) == 0x02014b50) BitConverter.TryWriteBytes(b.AsSpan(i + 42), 0);
    File.WriteAllBytes(overlap, b);
    Check(ArchiveCache.Get(overlap).Overlapping, "наложение");
});
Test("обманный размер: распаковка не пишет больше обещанного", () =>
{
    string zip = MakeZip("a.zip", ("1.txt", new string('a', 500_000)));
    var b = File.ReadAllBytes(zip);
    for (int i = 0; i < b.Length - 4; i++) if (BitConverter.ToUInt32(b, i) == 0x02014b50) BitConverter.TryWriteBytes(b.AsSpan(i + 24), 10);
    File.WriteAllBytes(zip, b);
    Equal(1, ExtractAll(zip, P("out")).Problems.Count);
    Equal("", Tree(P("out")));
});
Test("нехватка места видна до начала", () =>
{
    string zip = MakeZip("a.zip", ("1.txt", "1"));
    long old = ArchiveExtractor.FreeSpaceReserve;
    ArchiveExtractor.FreeSpaceReserve = long.MaxValue / 2;
    try { Throws<ArchiveException>(() => ExtractAll(zip, P("out"))); } finally { ArchiveExtractor.FreeSpaceReserve = old; }
    Check(!Directory.Exists(P("out")), "папка не создана");
});
Test("битые файлы: любая порча — ошибка, а не падение", () =>
{
    File.WriteAllBytes(P("empty.zip"), Array.Empty<byte>());
    File.WriteAllText(P("text.zip"), "это не архив, а текст, и довольно длинный текст");
    Throws<ArchiveException>(() => ArchiveCache.Get(P("empty.zip")));
    Throws<ArchiveException>(() => ArchiveCache.Get(P("text.zip")));
    Throws<ArchiveException>(() => ArchiveCache.Get(P("нет.zip")));
    var good = File.ReadAllBytes(MakeZip("good.zip", ("папка/1.txt", new string('ы', 3000)), ("2.txt", "2"), ("3.bin", "3")));
    File.WriteAllBytes(P("cut.zip"), good[..(good.Length / 2)]);
    Throws<ArchiveException>(() => ArchiveCache.Get(P("cut.zip")));

    // Случайная порча 3000 раз: допустимы только «понятные» исключения.
    var rnd = new Random(1);
    long reserve = ArchiveExtractor.FreeSpaceReserve;
    for (int i = 0; i < 3000; i++)
    {
        var b = (byte[])good.Clone();
        for (int k = rnd.Next(1, 6); k > 0; k--) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
        if (i % 3 == 0) b = b[..rnd.Next(b.Length)];
        File.WriteAllBytes(P("fuzz.zip"), b);
        ArchiveCache.Forget(P("fuzz.zip"));
        try { ArchiveExtractor.Test(ArchiveCache.Get(P("fuzz.zip")), Prog(), none); }
        catch (ArchiveException) { }
    }
});
Test("порча содержимого ловится контрольной суммой", () =>
{
    Put("src/1.txt", "раз два три четыре пять");
    Put("src/2.txt", "целый");
    ArchiveEditor.Create(P("a.zip"), new[] { P("src/1.txt"), P("src/2.txt") }, CompressionLevel.NoCompression, Prog(), none);
    var b = File.ReadAllBytes(P("a.zip"));
    b[60] ^= 0x55;
    File.WriteAllBytes(P("a.zip"), b);
    var r = ArchiveExtractor.Test(ArchiveCache.Get(P("a.zip")), Prog(), none);
    Equal(1, r.Problems.Count);
    Equal(1, r.Files);
    r = ExtractAll(P("a.zip"), P("out"));
    Equal("2.txt", Tree(P("out")), "повреждённый файл не появился, целый — да");
});
Test("неподдерживаемый способ сжатия", () =>
{
    string zip = MakeZip("a.zip", ("1.txt", "1"), ("2.txt", "2"));
    var b = File.ReadAllBytes(zip);
    int c = Enumerable.Range(0, b.Length - 4).First(i => BitConverter.ToUInt32(b, i) == 0x02014b50);
    b[c + 10] = 98;
    File.WriteAllBytes(zip, b);
    var r = ExtractAll(zip, P("out"));
    Check(r.Problems.Single().Contains("PPMd"), r.Problems.Single());
    Equal("2.txt", Tree(P("out")));
});
Test("Deflate64 (большие файлы «Сжатой папки» Windows)", () =>
{
    // Поток Deflate без самых длинных повторов одинаков в обоих форматах — достаточно поменять номер метода.
    string zip = MakeZip("a.zip", ("1.txt", "abc"));
    var b = File.ReadAllBytes(zip);
    for (int i = 0; i < b.Length - 4; i++)
    {
        if (BitConverter.ToUInt32(b, i) == 0x04034b50) b[i + 8] = 9;
        if (BitConverter.ToUInt32(b, i) == 0x02014b50) b[i + 10] = 9;
    }
    File.WriteAllBytes(zip, b);
    Equal(0, ExtractAll(zip, P("out")).Problems.Count);
    Equal("abc", File.ReadAllText(P("out/1.txt")));
});

// =====================================================================
Console.WriteLine("Пароли");
// =====================================================================

foreach (var (mode, password) in new[] { ("traditional", "secret"), ("aes128", "secret"), ("aes256", "secret") })
    Test($"архив с паролем ({mode})", () =>
    {
        Put("1.txt", "тайна");
        File.WriteAllBytes(P("2.bin"), Random(300_000));
        Tar("-a", "--options", "zip:encryption=" + mode, "--passphrase", password, "-cf", "p.zip", "1.txt", "2.bin");
        string zip = P("p.zip");
        Check(ArchiveCache.Get(zip).HasEncrypted, "видно, что нужен пароль");
        Throws<ArchivePasswordException>(() => ExtractAll(zip, P("out")));
        for (int i = 0; i < 40; i++) Check(!ArchivePasswords.TryUnlock(zip, "неверный" + i), "неверный пароль");
        Check(ArchivePasswords.TryUnlock(zip, password), "верный пароль");
        Equal(0, ExtractAll(zip, P("out")).Problems.Count);
        Equal("тайна", File.ReadAllText(P("out/1.txt")));
        Check(File.ReadAllBytes(P("out/2.bin")).AsSpan().SequenceEqual(Random(300_000)), "содержимое");
        // Правка не должна ломать зашифрованные файлы.
        ArchiveEditor.Rename(zip, "1.txt", "переименован.txt", Prog(), none);
        Put("3.txt", "открытый");
        ArchiveEditor.Add(zip, "", new[] { P("3.txt") }, CompressionLevel.Optimal, null, Prog(), none);
        Equal(0, ExtractAll(zip, P("out2")).Problems.Count);
        Equal("тайна", File.ReadAllText(P("out2/переименован.txt")));
        Tar("--passphrase", password, "-xOf", "p.zip", "2.bin");
    });

// =====================================================================
Console.WriteLine("Создание и правка");
// =====================================================================

Test("все степени сжатия и одинаковые имена из разных папок", () =>
{
    Put("a/x.txt", new string('я', 50_000));
    Put("b/x.txt", "другой");
    long previous = long.MaxValue;
    foreach (var level in new[] { CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.Optimal, CompressionLevel.SmallestSize })
    {
        string zip = P(level + ".zip");
        ArchiveEditor.Create(zip, new[] { P("a/x.txt"), P("b/x.txt") }, level, Prog(), none);
        Verify(zip);
        Equal("x (2).txt|x.txt", Names(zip));
        long size = new FileInfo(zip).Length;
        Check(size <= previous, "чем сильнее, тем меньше");
        previous = size;
    }
});
Test("архив внутри сжимаемой папки не попадает сам в себя", () =>
{
    Put("src/1.txt");
    for (int i = 0; i < 2; i++) ArchiveEditor.Create(P("src/a.zip"), new[] { P("src") }, CompressionLevel.Optimal, Prog(), none);
    Equal("src\\|src\\1.txt", Names(P("src/a.zip")));
    var r = ArchiveEditor.Add(P("src/a.zip"), "", new[] { P("src") }, CompressionLevel.Optimal, new(_ => (ConflictAction.Replace, true)), Prog(), none);
    Equal(0, r.Added.Count, "папку с архивом при «вырезать» не удаляем");
    Throws<ArchiveException>(() => ArchiveEditor.Add(P("src/a.zip"), "", new[] { P("src/a.zip") }, CompressionLevel.Optimal, null, Prog(), none));
    Verify(P("src/a.zip"));
});
Test("занятый файл пропускается, остальные — в архиве", () =>
{
    Put("s/1.txt", "1");
    Put("s/2.txt", "2");
    Put("s/3.txt", "3");
    using (new FileStream(P("s/2.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var r = ArchiveEditor.Create(P("a.zip"), new[] { P("s") }, CompressionLevel.Optimal, Prog(), none);
        Equal(1, r.Problems.Count);
    }
    Equal("s\\|s\\1.txt|s\\3.txt", Names(P("a.zip")));
    Verify(P("a.zip"));
});
Test("ссылка на папку (junction) по кругу не зацикливает", () =>
{
    Put("s/1.txt");
    using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{P("s\\loop")}\" \"{P("s")}\"") { CreateNoWindow = true })!) p.WaitForExit();
    var r = ArchiveEditor.Create(P("a.zip"), new[] { P("s") }, CompressionLevel.Optimal, Prog(), none);
    Directory.Delete(P("s/loop"));
    Equal("s\\|s\\1.txt", Names(P("a.zip")));
    Equal(1, r.Problems.Count);
});
Test("добавить файл и папку, объединение папок, совпадения", () =>
{
    string zip = MakeZip("a.zip", ("папка/1.txt", "старый"), ("2.txt", "2"));
    Put("n/папка/1.txt", "новый");
    Put("n/папка/глубже/3.txt", "3");
    var asked = new List<string>();
    var r = ArchiveEditor.Add(zip, "", new[] { P("n/папка") }, CompressionLevel.Optimal, new(c => { asked.Add(c.Name); return (ConflictAction.Replace, false); }), Prog(), none);
    Equal("папка\\1.txt", string.Join("|", asked));
    Equal("2.txt|папка\\|папка\\1.txt|папка\\глубже\\|папка\\глубже\\3.txt", Names(zip));
    Equal(1, r.Added.Count);
    r = ArchiveEditor.Add(zip, "папка", new[] { P("n/папка/1.txt") }, CompressionLevel.Optimal, new(_ => (ConflictAction.Skip, false)), Prog(), none);
    Equal(0, r.Added.Count);
    ArchiveEditor.Add(zip, "папка", new[] { P("n/папка/1.txt") }, CompressionLevel.Optimal, null, Prog(), none);
    Verify(zip);
    ExtractAll(zip, P("out"));
    Equal("новый", File.ReadAllText(P("out/папка/1.txt")));
    Equal("новый", File.ReadAllText(P("out/папка/1 (2).txt")));
});
Test("переименовать файл и папку", () =>
{
    string zip = MakeZip("a.zip", ("a/", null), ("a/1.txt", "1"), ("a/b/2.txt", "2"), ("ab.txt", "3"));
    ArchiveEditor.Rename(zip, "a", "Новая папка", Prog(), none);
    ArchiveEditor.Rename(zip, "Новая папка\\1.txt", "Раз.md", Prog(), none);
    ArchiveEditor.Rename(zip, "ab.txt", "AB.txt", Prog(), none);
    Equal("AB.txt|Новая папка\\|Новая папка\\b\\|Новая папка\\b\\2.txt|Новая папка\\Раз.md", Names(zip));
    Throws<ArchiveException>(() => ArchiveEditor.Rename(zip, "AB.txt", "Новая папка", Prog(), none));
    Throws<ArchiveException>(() => ArchiveEditor.Rename(zip, "AB.txt", "..", Prog(), none));
    Throws<ArchiveException>(() => ArchiveEditor.Rename(zip, "AB.txt", "a\\b", Prog(), none));
    Throws<ArchiveException>(() => ArchiveEditor.Rename(zip, "нет", "b", Prog(), none));
    Verify(zip);
});
Test("удалить файлы и папку; опустевшая папка остаётся", () =>
{
    string zip = MakeZip("a.zip", ("a/1.txt", "1"), ("a/2.txt", "2"), ("b/c/3.txt", "3"), ("b/", null), ("b/", null), ("4.txt", "4"));
    ArchiveEditor.Delete(zip, new[] { "a\\1.txt", "a\\2.txt" }, Prog(), none);
    Equal("4.txt|a\\|b\\|b\\c\\|b\\c\\3.txt", Names(zip));
    ArchiveEditor.Delete(zip, new[] { "b" }, Prog(), none);
    Equal("4.txt|a\\", Names(zip));
    ArchiveEditor.Delete(zip, Array.Empty<string>(), Prog(), none);
    Equal("4.txt|a\\", Names(zip));
    ArchiveEditor.Delete(zip, new[] { "a", "4.txt" }, Prog(), none);
    Equal("", Names(zip));
    Verify(zip);
});
Test("переместить и скопировать внутри архива", () =>
{
    string zip = MakeZip("a.zip", ("a/1.txt", "1"), ("b/1.txt", "другой"), ("c/", null));
    ArchiveEditor.Transfer(zip, new[] { "a\\1.txt" }, "b", move: true, Prog(), none);
    Equal("a\\|b\\|b\\1 (2).txt|b\\1.txt|c\\", Names(zip));
    ArchiveEditor.Transfer(zip, new[] { "b" }, "c", move: false, Prog(), none);
    Equal("a\\|b\\|b\\1 (2).txt|b\\1.txt|c\\|c\\b\\|c\\b\\1 (2).txt|c\\b\\1.txt", Names(zip));
    Throws<ArchiveException>(() => ArchiveEditor.Transfer(zip, new[] { "c" }, "c\\b", true, Prog(), none));
    ArchiveEditor.Transfer(zip, new[] { "c\\b\\1.txt" }, "", true, Prog(), none);
    Verify(zip);
    ExtractAll(zip, P("out"));
    Equal("другой", File.ReadAllText(P("out/1.txt")));
});
Test("новая папка", () =>
{
    string zip = MakeZip("a.zip", ("1.txt", "1"));
    ArchiveEditor.NewFolder(zip, "", "Новая папка", Prog(), none);
    Equal("Новая папка\\Новая папка", ArchiveEditor.NewFolder(zip, "Новая папка", "Новая папка", Prog(), none).Created.Single());
    Equal("Новая папка 2", ArchiveEditor.NewFolder(zip, "", "Новая папка", Prog(), none).Created.Single());
    Verify(zip);
});
Test("нетронутые файлы копируются без изменений (данные, дата, комментарий, дата создания)", () =>
{
    string zip = P("a.zip");
    File.WriteAllBytes(P("1.bin"), Random(200_000));
    using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
    {
        z.Comment = "комментарий архива";
        var e = z.CreateEntryFromFile(P("1.bin"), "1.bin", CompressionLevel.SmallestSize);
        e.Comment = "о файле";
        z.CreateEntry("2.txt");
    }
    var created = new DateTime(2020, 1, 2, 3, 4, 5);
    File.SetCreationTime(zip, created);
    var before = ArchiveCache.Get(zip).Find("1.bin")!.Entry!;
    ArchiveEditor.Delete(zip, new[] { "2.txt" }, Prog(), none);
    var after = ArchiveCache.Get(zip).Find("1.bin")!.Entry!;
    Equal((before.PackedSize, before.Crc, before.Modified), (after.PackedSize, after.Crc, after.Modified));
    using (var z = ZipFile.OpenRead(zip))
    {
        Equal("комментарий архива", z.Comment);
        Equal("о файле", z.Entries[0].Comment);
    }
    Equal(created, File.GetCreationTime(zip));
    Check((File.GetAttributes(zip) & FileAttributes.Hidden) == 0, "архив не стал скрытым");
    Verify(zip);
});
Test("архив с размерами после данных (потоковая запись)", () =>
{
    string zip = P("a.zip");
    using (var z = new ZipArchive(new OneWay(File.Create(zip)), ZipArchiveMode.Create))
    {
        using (var w = new StreamWriter(z.CreateEntry("1.txt").Open())) w.Write("раз");
        using (var w = new StreamWriter(z.CreateEntry("2.txt").Open())) w.Write("два");
    }
    ArchiveEditor.Rename(zip, "1.txt", "один.txt", Prog(), none);
    Verify(zip);
    Equal(0, ExtractAll(zip, P("out")).Problems.Count);
    Equal("раз", File.ReadAllText(P("out/один.txt")));
});
Test("архив с приписанным спереди содержимым (самораспаковка)", () =>
{
    var b = File.ReadAllBytes(MakeZip("a.zip", ("1.txt", "1"), ("2.txt", "2")));
    File.WriteAllBytes(P("sfx.zip"), Random(5000).Concat(b).ToArray());
    Equal(0, ExtractAll(P("sfx.zip"), P("out")).Problems.Count);
    Equal("1.txt|2.txt", Tree(P("out")));
    Check(!ArchiveCache.Get(P("sfx.zip")).Overlapping, "не бомба");
});
Test("отмена и ошибки правки оставляют архив нетронутым", () =>
{
    string zip = MakeZip("a.zip", ("1.txt", "1"), ("2.txt", "2"));
    File.WriteAllBytes(P("big.bin"), Random(60_000_000));
    var before = File.ReadAllBytes(zip);
    var cts = new CancellationTokenSource();
    var p = Prog();
    var t = Task.Run(() => ArchiveEditor.Add(zip, "", new[] { P("big.bin") }, CompressionLevel.SmallestSize, null, p, cts.Token));
    while (p.Done < 1_000_000 && !t.IsCompleted) Thread.Yield();
    cts.Cancel();
    try { t.Wait(); throw new Exception("не отменилось"); } catch (AggregateException ex) { Check(ex.InnerException is OperationCanceledException, "отмена"); }
    Check(File.ReadAllBytes(zip).AsSpan().SequenceEqual(before), "после отмены");
    // Отмена прямо во время вопроса о замене.
    Put("1.txt", "новый");
    Throws<OperationCanceledException>(() => ArchiveEditor.Add(zip, "", new[] { P("1.txt") }, CompressionLevel.Optimal, new(_ => throw new OperationCanceledException()), Prog(), none));
    // Архив держит другая программа.
    using (new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read))
        Throws<IOException>(() => ArchiveEditor.Delete(zip, new[] { "1.txt" }, Prog(), none));
    using (new FileStream(zip, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        ArchiveCache.Forget(zip);
        Check(ArchiveErrors.Describe(Throws<IOException>(() => ArchiveCache.Get(zip))).Contains("занят"), "понятный текст");
    }
    File.SetAttributes(zip, FileAttributes.ReadOnly);
    Throws<ArchiveException>(() => ArchiveEditor.Delete(zip, new[] { "1.txt" }, Prog(), none));
    File.SetAttributes(zip, FileAttributes.Normal);
    Check(File.ReadAllBytes(zip).AsSpan().SequenceEqual(before), "после ошибок");
    Verify(zip);
});
Test("остатки прерванной правки убираются", () =>
{
    string zip = MakeZip("a.zip", ("1.txt", "1"), ("2.txt", "2"));
    File.WriteAllText(P("~a.zip.12345678.wstmp"), "черновик");
    ArchiveEditor.Delete(zip, new[] { "1.txt" }, Prog(), none);
    Verify(zip);
});
Test("20 одновременных правок одного архива", () =>
{
    string zip = MakeZip("a.zip", ("0.txt", "0"));
    for (int i = 1; i <= 20; i++) Put($"f{i}.txt", i.ToString());
    Parallel.For(1, 21, i => ArchiveEditor.Add(zip, "", new[] { P($"f{i}.txt") }, CompressionLevel.Optimal, null, Prog(), none));
    Equal(21, ArchiveCache.Get(zip).FileCount);
    Verify(zip);
});

// =====================================================================
Console.WriteLine("Другие форматы (только чтение)");
// =====================================================================

foreach (var ext in new[] { "tar", "tar.gz", "tgz", "tar.bz2", "tar.xz", "tar.zst", "7z" })
    Test(ext, () =>
    {
        Put("Папка/Отчёт 1.txt", "привет");
        Put("Папка/в/2.txt", "два");
        Put("3.txt", "три");
        Tar("-a", "-cf", "a." + ext, "Папка", "3.txt");
        string f = P("a." + ext);
        Equal("3.txt|Папка\\|Папка\\Отчёт 1.txt|Папка\\в\\|Папка\\в\\2.txt", Names(f));
        Check(!ArchiveCache.Get(f).CanEdit, "только чтение");
        ExtractSome(f, P("some"), "Папка\\в", "3.txt");
        Equal("3.txt|в\\|в\\2.txt", Tree(P("some")));
        Equal(0, ExtractAll(f, P("out")).Problems.Count);
        Equal("привет", File.ReadAllText(P("out/Папка/Отчёт 1.txt")));
        Equal(0, ArchiveExtractor.Test(ArchiveCache.Get(f), Prog(), none).Problems.Count);
        Throws<ArchiveException>(() => ArchiveEditor.Delete(f, new[] { "3.txt" }, Prog(), none));
        File.WriteAllBytes(f, Random(5000));
        Throws<ArchiveException>(() => ArchiveCache.Get(f));
    });
Test("tar с опасными путями и ссылкой", () =>
{
    using (var w = new TarWriter(File.Create(P("a.tar"))))
    {
        foreach (var name in new[] { "../../evil.txt", "/evil2.txt", "ok.txt" })
            w.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(new byte[] { 65 }) });
        w.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "link") { LinkName = "C:\\Windows" });
        w.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "hard") { LinkName = "../../x" });
    }
    Equal(2, ArchiveCache.Get(P("a.tar")).UnsafeCount);
    ExtractAll(P("a.tar"), P("deep/out"));
    Equal("a.tar|deep\\|deep\\out\\|deep\\out\\ok.txt", Tree(dir));
});

// =====================================================================

if (args.Contains("big"))
{
    Console.WriteLine("Большие файлы");
    Test("файл 4,5 ГБ: zip64, память, правка без пересжатия", () =>
    {
        var chunk = Random(1 << 20);
        using (var fs = File.Create(P("big.bin"))) for (int i = 0; i < 4500; i++) { chunk[0] = (byte)i; fs.Write(chunk); }
        Put("small.txt", "маленький");
        var sw = Stopwatch.StartNew();
        ArchiveEditor.Create(P("a.zip"), new[] { P("big.bin"), P("small.txt") }, CompressionLevel.NoCompression, Prog(), none);
        Console.WriteLine($"        создание {sw.Elapsed.TotalSeconds:0.0} с");
        Equal(new FileInfo(P("big.bin")).Length, ArchiveCache.Get(P("a.zip")).Find("big.bin")!.Size);
        File.Delete(P("big.bin"));
        Tar("-tf", "a.zip");
        sw.Restart();
        ArchiveEditor.Rename(P("a.zip"), "small.txt", "s.txt", Prog(), none);
        Console.WriteLine($"        переименование {sw.Elapsed.TotalSeconds:0.0} с");
        sw.Restart();
        Equal(0, ArchiveExtractor.Test(ArchiveCache.Get(P("a.zip")), Prog(), none).Problems.Count);
        Console.WriteLine($"        проверка {sw.Elapsed.TotalSeconds:0.0} с");
        using (var z = ZipFile.OpenRead(P("a.zip"))) Equal("s.txt", z.Entries[1].Name);
        ExtractSome(P("a.zip"), P("out"), "s.txt");
        Equal("маленький", File.ReadAllText(P("out/s.txt")));
        long peak = Process.GetCurrentProcess().PeakWorkingSet64 / 1_000_000;
        Console.WriteLine($"        пик памяти {peak} МБ");
    });
}

try
{
    foreach (var f in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })) File.SetAttributes(f, FileAttributes.Normal);
    Directory.Delete(root, true);
}
catch (Exception ex) { Console.WriteLine($"Не удалось убрать {root}: {ex.Message}"); }
Console.WriteLine($"\nПройдено: {passed}, не пройдено: {failed}");
return failed == 0 ? 0 : 1;

/// <summary>Поток без перемотки: ZipArchive тогда пишет размеры после данных.</summary>
sealed class OneWay(Stream inner) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
}
