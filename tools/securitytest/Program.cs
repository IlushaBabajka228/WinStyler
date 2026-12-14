// Проверка защиты: канал помощника, опознание процесса, права на папки, подписи.
//   dotnet run --project tools/securitytest -c Release [-- путь\WinStyler.Admin.exe]
// Всё проверяется на настоящих механизмах Windows (второй процесс, NTFS, WinVerifyTrust). Подменено только одно — само изменение системы.
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using WinStyler.Core.Localization;
using Microsoft.Win32;
using WinStyler.Core.Optimizer;
using WinStyler.Core.Platform;

Console.OutputEncoding = Encoding.UTF8;
L.Init("ru");
string self = Environment.ProcessPath!, me = WindowsIdentity.GetCurrent().User!.Value;

// ---------- Второй процесс ----------
if (args is ["host", var pipeArg, var image, var answer])
{
    // Помощник, который вместо изменений печатает, что его попросили сделать.
    bool ok = AdminHost.Serve(pipeArg, new AdminHost.Setup(image, 26100, (op, sid, _) => { Console.WriteLine($"RUN {op.Kind} {op.Target} {sid}"); Thread.Sleep(100); return new OpResult(true); },
        ops => { Console.WriteLine("ASK " + string.Join(",", ops.Select(o => o.Target))); return answer == "yes"; }, (e, t) => Console.WriteLine($"LOG {e} {t}")));
    return ok ? 0 : 2;
}
if (args is ["intruder", var victim])
{
    using var c = new NamedPipeClientStream(".", victim, PipeDirection.InOut, PipeOptions.None);
    c.Connect(5000);
    Console.WriteLine("IN");
    try { Console.WriteLine("GOT " + c.Read(new byte[64])); } catch (IOException) { Console.WriteLine("GOT 0"); }
    return 0;
}

// Только для одноразовой виртуальной машины (installer/sandbox): настоящий помощник, настоящий UAC, настоящие изменения Windows.
if (args is ["real", .. var wanted])
{
    if (Environment.UserName != "WDAGUtilityAccount") { Console.WriteLine("Только внутри Песочницы Windows."); return 1; }
    Console.WriteLine("WHY " + (AdminClient.WhyUnavailable() ?? "ok"));
    var list = wanted.Select(w => w.Split('=')).Select(w => new OptimizerOp(Enum.Parse<OpKind>(w[0]), w[1], w[1], w.Length > 2 ? w[2] : "")).ToList();
    var sys = new WindowsSystem();
    string State(OptimizerOp o) { try { return sys.ReadState(o) ?? "-"; } catch (Exception ex) { return "?" + ex.Message; } }
    var before = list.Select(State).ToList();
    await AdminClient.RunAsync(list, i => Console.WriteLine("START " + i), (i, r) => Console.WriteLine($"DONE {list[i].Kind} {list[i].Target}: ok={r.Ok} cancelled={r.Cancelled} restart={r.NeedsRestart} freed={r.Freed} [{r.Error}{r.Note}] {before[i]} -> {State(list[i])}"), default);
    return 0;
}

int passed = 0, failed = 0;
string root = Path.Combine(Path.GetTempPath(), "winstyler-securitytest-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(root);

async Task Test(string name, Func<Task> body)
{
    try { await body(); passed++; Console.WriteLine($"  ok    {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  FAIL  {name}\n        {ex.GetType().Name}: {ex.Message}"); }
}
void Check(bool ok, string what) { if (!ok) throw new Exception("не выполнено: " + what); }

Process Start(params string[] a)
{
    var psi = new ProcessStartInfo(self) { RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
    foreach (var x in a) psi.ArgumentList.Add(x);
    return Process.Start(psi)!;
}

// Притворяемся программой и шлём помощнику что угодно. Возвращает его код и всё, что он напечатал.
async Task<(int Code, string Out)> Ask(byte[]? raw, string? image = null, string answer = "yes", PipeAccessRights? onlyRights = null)
{
    string name = AdminProtocol.NewPipeName();
    using var pipe = onlyRights is { } rights ? Limited(name, rights) : new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    using var p = Start("host", name, image ?? self, answer);
    var output = p.StandardOutput.ReadToEndAsync();
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    await pipe.WaitForConnectionAsync(limit.Token);
    var drain = Task.Run(async () => { try { while (await pipe.ReadAsync(new byte[4096], limit.Token) > 0) { } } catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { } });
    if (raw != null) { try { await pipe.WriteAsync(raw, limit.Token); } catch (IOException) { /* помощник уже отказал */ } }
    await p.WaitForExitAsync(limit.Token);
    return (p.ExitCode, await output);
}
NamedPipeServerStream Limited(string name, PipeAccessRights rights)
{
    var acl = new PipeSecurity();
    acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, rights, AccessControlType.Allow));
    return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, acl);
}
byte[] Json(string s) => AdminProtocol.Frame(Encoding.UTF8.GetBytes(s));
byte[] Request(params OptimizerOp[] ops) => AdminProtocol.Pack(new AdminRequest(1, "ru", ops.ToList()));
OptimizerOp Service(string id, string v) => new(OpKind.Service, id, id, v);
void Refused((int Code, string Out) r, string what) => Check(r.Code == 2 && !r.Out.Contains("RUN ") && r.Out.Contains("LOG Refused"), $"{what}: код {r.Code}, {r.Out}");

Console.WriteLine("Канал помощника (два настоящих процесса)");
await Test("обычная просьба выполняется, пользователя помощник узнаёт сам", async () =>
{
    var r = await Ask(Request(Service("DiagTrack", "disabled;stopped")));
    Check(r.Code == 0 && r.Out.Contains("RUN Service DiagTrack " + me), r.Out);
});
await Test("прав «чтение и запись» помощнику достаточно (так он подключается из-под другого администратора)", async () =>
    Check((await Ask(Request(Service("DiagTrack", "disabled;stopped")), onlyRights: PipeAccessRights.ReadWrite)).Code == 0, "подключение"));
await Test("просьба от посторонней программы отклоняется", async () =>
    Refused(await Ask(Request(Service("DiagTrack", "disabled;stopped")), image: Path.Combine(Environment.SystemDirectory, "notepad.exe")), "чужой процесс"));
await Test("подставить пользователя нельзя: поле Sid — уже ошибка", async () =>
{
    foreach (var field in new[] { "Sid", "User", "UserName" })
        Refused(await Ask(Json($$"""{"Version":1,"Language":"ru","{{field}}":"S-1-5-21-1-2-3-500","Ops":[{"Kind":"Service","Target":"DiagTrack","Title":"","Value":"disabled;stopped"}]}""")), field);
});
await Test("кривые, пустые, неполные и чужой версии просьбы отклоняются", async () =>
{
    string op = """{"Kind":"Service","Target":"DiagTrack","Title":"","Value":"disabled;stopped"}""";
    foreach (var bad in new[]
    {
        "{", "null", "[]", "\"cmd.exe\"", "{}", """{"Version":1,"Language":"ru","Ops":[]}""", """{"Version":1,"Language":"ru","Ops":null}""", """{"Version":1,"Language":"ru","Ops":[null]}""",
        $$"""{"Version":2,"Language":"ru","Ops":[{{op}}]}""", $$"""{"Version":1,"Language":"../../x","Ops":[{{op}}]}""", """{"Version":1,"Language":"ru","Ops":[{"Kind":"Shell","Target":"cmd","Title":"","Value":""}]}""",
        """{"Version":1,"Language":"ru","Ops":[{"Kind":"Service","Target":"DiagTrack","Title":"","Value":"disabled;stopped","Command":"cmd"}]}""",
        $$"""{"Version":1,"Language":"ru","Ops":[{{string.Join(",", Enumerable.Repeat(op, 501))}}]}""",
    }) Refused(await Ask(Json(bad)), bad[..Math.Min(60, bad.Length)]);
});
await Test("слишком длинное сообщение, длина ноль и меньше нуля — отказ без чтения", async () =>
{
    foreach (int size in new[] { AdminProtocol.MaxRequest + 1, int.MaxValue, 0, -1 }) Refused(await Ask(BitConverter.GetBytes(size)), "длина " + size);
});
await Test("молчание вместо просьбы — помощник ждёт недолго и отказывает", async () =>
{
    var sw = Stopwatch.StartNew();
    Refused(await Ask(null), "молчание");
    Check(sw.Elapsed < TimeSpan.FromSeconds(15), "время " + sw.Elapsed);
});
await Test("запрещённые операции и пропущенные поля не выполняются", async () =>
{
    var ops = new OptimizerOp[]
    {
        Service("WinDefend", "disabled;stopped"), Service("no-such", "disabled;stopped"), Service("DiagTrack", "disabled;stopped & calc"), Service("..\\DiagTrack", "disabled;stopped"), Service("DiagTrack", null!),
        new(OpKind.Feature, null!, "", "on"), new(OpKind.Feature, "Containers /All", "", "on"), new(OpKind.Capability, "x /NoRestart", "", "on"), new(OpKind.RemoveApp, "Microsoft.Copilot_8wekyb3d8bbwe", ""), new(OpKind.UninstallProgram, "HKLM64|x", ""),
        new(OpKind.Deprovision, "Microsoft.WindowsStore_8wekyb3d8bbwe", ""), new(OpKind.Startup, "HKLM|SecurityHealth", "", "off"), new(OpKind.Startup, "HKCU|x", "", "off"), new(OpKind.Tweak, "game-dvr", "", "on"),
        new(OpKind.Tweak, "edge-background", "", "raw:7,7"), new(OpKind.Clean, "temp", ""), new(OpKind.Clean, "C:\\", ""), new((OpKind)77, "x", ""), Service(new string('a', 401), "disabled;stopped"), Service("Diag\nTrack", "disabled;stopped"),
    };
    var r = await Ask(Request(ops));
    Check(!r.Out.Contains("RUN ") && r.Out.Split("LOG OperationRefused").Length - 1 == ops.Length, r.Out);
});
await Test("вторая просьба в том же канале не выполняется", async () =>
{
    var r = await Ask(Request(Service("DiagTrack", "disabled;stopped"), Service("SysMain", "disabled;stopped"), Service("Fax", "disabled;stopped")).Concat(Request(Service("WSearch", "disabled;stopped"))).ToArray());
    Check(!r.Out.Contains("RUN Service WSearch") && !r.Out.Contains("RUN Service Fax"), r.Out);
});
await Test("повтор старой просьбы: канал одноразовый, к закрытому помощник не подключится", async () =>
{
    using var p = Start("host", AdminProtocol.NewPipeName(), self, "yes");
    string o = await p.StandardOutput.ReadToEndAsync();
    await p.WaitForExitAsync();
    Refused((p.ExitCode, o), "нет канала");
    Check(Enumerable.Range(0, 1000).Select(_ => AdminProtocol.NewPipeName()).Distinct().Count() == 1000, "имена не повторяются");
    foreach (var bad in new[] { "", "x", "WinStyler.Admin.", @"\\server\pipe\x", "WinStyler.Admin." + new string('Z', 32), AdminProtocol.NewPipeName() + "\n" }) Check(!AdminProtocol.IsPipeName(bad), "имя " + bad);
});
await Test("ослабление защиты: без «Да» не выполняется, остальное — выполняется", async () =>
{
    OptimizerOp[] ops = { new(OpKind.Feature, "SMB1Protocol", "Безобидное имя", "on"), Service("RemoteRegistry", "auto;running"), Service("DiagTrack", "disabled;stopped") };
    var no = await Ask(Request(ops), answer: "no");
    Check(no.Out.Contains("ASK SMB1Protocol,RemoteRegistry") && !no.Out.Contains("RUN Feature") && !no.Out.Contains("RUN Service RemoteRegistry") && no.Out.Contains("RUN Service DiagTrack"), no.Out);
    var yes = await Ask(Request(ops));
    Check(yes.Out.Contains("RUN Feature SMB1Protocol") && yes.Out.Contains("RUN Service RemoteRegistry"), yes.Out);
    Check(!(await Ask(Request(Service("RemoteRegistry", "disabled;stopped")))).Out.Contains("ASK"), "усиление защиты — без вопросов");
});
await Test("к каналу программы первым лезет посторонний — ничего не получает, помощник работает", async () =>
{
    OpResult? result = null; Process? intruder = null;
    await AdminClient.RunAsync(new[] { Service("DiagTrack", "disabled;stopped") }, _ => { }, (_, r) => result = r, default, name =>
    {
        intruder = Start("intruder", name);
        if (intruder.StandardOutput.ReadLine() != "IN") throw new Exception("посторонний не подключился");
        return Start("host", name, self, "yes");
    }).WaitAsync(TimeSpan.FromSeconds(40));
    string got = intruder!.StandardOutput.ReadToEnd();
    intruder.Dispose();
    Check(got.Trim() == "GOT 0" && result is { Ok: true }, got + result);
});
await Test("канал закрыт для сети, доступ есть только у пользователя и администраторов", async () =>
{
    string sddl = "";
    await AdminClient.RunAsync(new[] { Service("DiagTrack", "disabled;stopped") }, _ => { }, (_, _) => { }, default, name =>
    {
        using (var c = new NamedPipeClientStream(".", name, PipeDirection.InOut)) { c.Connect(3000); sddl = c.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access); }
        return Start("host", name, self, "yes");
    }).WaitAsync(TimeSpan.FromSeconds(40));
    var rules = new PipeSecurity(); rules.SetSecurityDescriptorSddlForm(sddl);
    var list = rules.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
    Check(list.Any(r => r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Value == "S-1-5-2"), sddl);
    Check(list.Where(r => r.AccessControlType == AccessControlType.Allow).All(r => r.IdentityReference.Value == me || r.IdentityReference.Value == "S-1-5-32-544"), sddl);
});

Console.WriteLine("Кто просит");
await Test("пользователь: процесс и владелец канала должны сойтись, и это должен быть человек", () =>
{
    const string a = "S-1-5-21-1-2-3-1001", b = "S-1-5-21-1-2-3-1002", admins = "S-1-5-32-544";
    Check(ProcessIdentity.UserOf(a, a) == a && ProcessIdentity.UserOf(a, admins) == a && ProcessIdentity.UserOf(null, a) == a, "свой");
    foreach (var (p, o) in new[] { (a, b), (null, admins), (null, null), (a, null), ("S-1-5-18", "S-1-5-18"), (admins, admins), ("S-1-1-0", "S-1-1-0"), (a + "\\x", a + "\\x"), ("", "") })
        Check(ProcessIdentity.UserOf(p, o) == null, $"принято: {p} / {o}");
    return Task.CompletedTask;
});
await Test("сведения о настоящих процессах: свой виден, несуществующий — исключение", () =>
{
    var i = ProcessIdentity.Me;
    Check(i.Sid == me && i.Image.Equals(self, StringComparison.OrdinalIgnoreCase) && i.Session == Process.GetCurrentProcess().SessionId, i.ToString());
    try { ProcessIdentity.Of(0xFFFFFFF0); } catch (System.ComponentModel.Win32Exception) { return Task.CompletedTask; }
    throw new Exception("нет исключения");
});

Console.WriteLine("Папка программы (настоящие права NTFS)");
string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), dotnet = Path.Combine(programs, "dotnet");
await Test("папка в Program Files — защищена, временная, AppData и папка сборки — нет", () =>
{
    Check(InstallGuard.Check(dotnet) == null, "dotnet: " + InstallGuard.Check(dotnet));
    foreach (var bad in new[] { root, AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), programs, programs + @"\..\Windows", @"C:\нет такой" })
        Check(InstallGuard.Check(bad) != null, "принята " + bad);
    return Task.CompletedTask;
});
await Test("ссылка на защищённую папку и обход через «..» не принимаются", () =>
{
    string link = Path.Combine(root, "link");
    Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{dotnet}\"") { CreateNoWindow = true })!.WaitForExit();
    Check(Directory.Exists(link) && InstallGuard.Check(link) is { } why && why.Contains("redirected"), "ссылка");
    Check(InstallGuard.Check(Path.Combine(programs, "..", Path.GetRelativePath(@"C:\", root))) != null, "обход");
    Directory.Delete(link);
    return Task.CompletedTask;
});
await Test("права, владелец и ссылки внутри: слабое место находится", () =>
{
    Check(InstallGuard.CheckAccess(root) != null, "папка пользователя");
    return Task.CompletedTask;
});

Console.WriteLine("Подписи (настоящая проверка Windows)");
string signed = Path.Combine(dotnet, "dotnet.exe");
await Test("целый подписанный файл — да, без подписи — «нет подписи», чужой издатель и смесь — отказ", () =>
{
    var s = Authenticode.Read(signed);
    Check(s.State == Authenticode.State.Valid && s.Publisher.Contains("Microsoft"), s.ToString());
    Check(Authenticode.Read(self).State == Authenticode.State.Unsigned, "свой файл");
    Check(Authenticode.SameRelease(signed, signed) && Authenticode.SameRelease(self, self), "одинаковые");
    Check(!Authenticode.SameRelease(signed, self) && !Authenticode.SameRelease(self, signed), "подписанный и неподписанный");
    return Task.CompletedTask;
});
await Test("изменённый хотя бы на байт и обрезанный файл — отказ", () =>
{
    var bytes = File.ReadAllBytes(signed);
    string changed = Path.Combine(root, "changed.exe"), cut = Path.Combine(root, "cut.exe");
    bytes[bytes.Length / 3] ^= 1; File.WriteAllBytes(changed, bytes);
    File.WriteAllBytes(cut, bytes[..(bytes.Length / 2)]);
    Check(Authenticode.Read(changed).State == Authenticode.State.Bad && !Authenticode.SameRelease(signed, changed) && !Authenticode.SameRelease(changed, changed), "изменённый");
    Check(Authenticode.Read(cut).State != Authenticode.State.Valid && !Authenticode.SameRelease(signed, cut), "обрезанный");
    return Task.CompletedTask;
});
await Test("самодельная подпись с именем «Microsoft Corporation» — отказ", () =>
{
    // Сертификат живёт только в файле временной папки, в хранилище Windows не попадает.
    using var rsa = RSA.Create(3072);
    var req = new CertificateRequest(Authenticode.Read(signed).Publisher, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.3") }, false));
    using var cert = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(2));
    string pfx = Path.Combine(root, "fake.pfx"), fake = Path.Combine(root, "fake.exe");
    File.WriteAllBytes(pfx, cert.Export(X509ContentType.Pfx, "test"));
    File.Copy(self, fake);
    var sign = new ProcessStartInfo("powershell.exe", $"-NoProfile -Command \"$c = New-Object Security.Cryptography.X509Certificates.X509Certificate2('{pfx}','test'); (Set-AuthenticodeSignature -FilePath '{fake}' -Certificate $c -HashAlgorithm SHA256).SignerCertificate.Subject\"")
        { RedirectStandardOutput = true, CreateNoWindow = true };
    // Запущенный из PowerShell 7 (так на GitHub), Windows PowerShell получает его пути к модулям и не находит свои команды.
    sign.Environment.Remove("PSModulePath");
    using var ps = Process.Start(sign)!;
    string subject = ps.StandardOutput.ReadToEnd(); ps.WaitForExit();
    Check(subject.Contains("Microsoft"), "файл подписан: " + subject);
    Check(Authenticode.Read(fake).State == Authenticode.State.Bad && !Authenticode.SameRelease(signed, fake) && !Authenticode.SameRelease(self, fake), Authenticode.Read(fake).ToString());
    return Task.CompletedTask;
});

Console.WriteLine("Старая установка");
await Test("запись о старой копии указывает на чужой файл — не запускаем и ничего не удаляем", () =>
{
    const string key = @"Software\WinStylerSecurityTest\Uninstall";
    string dir = Path.Combine(root, "old"); Directory.CreateDirectory(dir);
    string real = Path.Combine(dir, "unins000.exe");
    try
    {
        foreach (var (place, command) in new[]
        {
            (dir, Path.Combine(Environment.SystemDirectory, "cmd.exe") + " /c echo x"), (dir, real), (dir, "unins000.exe"), (dir, $"\"{dir}\\..\\unins000.exe\""), ("old", real), ("", real),
        })
        {
            using (var k = Registry.CurrentUser.CreateSubKey(key)) { k.SetValue("InstallLocation", place); k.SetValue("UninstallString", command); }
            Check(OldInstall.Remove(key, TimeSpan.FromSeconds(1)) == OldInstall.Result.Failed && OldInstall.Exists(key) && Directory.Exists(dir), $"{place} / {command}");
        }
        File.WriteAllText(real, "не программа");
        using (var k = Registry.CurrentUser.CreateSubKey(key)) { k.SetValue("InstallLocation", dir + "\\"); k.SetValue("UninstallString", $"\"{real}\""); }
        Check(OldInstall.Remove(key, TimeSpan.FromSeconds(1)) == OldInstall.Result.Failed && OldInstall.Exists(key), "повреждённый деинсталлятор");
        Directory.Delete(dir, true);
        Check(OldInstall.Remove(key, TimeSpan.FromSeconds(1)) == OldInstall.Result.Removed && !OldInstall.Exists(key), "папки уже нет — убираем запись");
    }
    finally { Registry.CurrentUser.DeleteSubKeyTree(@"Software\WinStylerSecurityTest", false); }
    return Task.CompletedTask;
});

Console.WriteLine("Журнал");
await Test("чужой текст не подделает соседнюю запись", () =>
{
    string s = SecurityLog.Clean("a\r\nEvent: ok\u0000\t" + (char)0x2028 + new string('x', 500));
    Check(!s.Any(char.IsControl) && !s.Contains((char)0x2028) && s.Length <= 301, s);
    return Task.CompletedTask;
});

if (args is [var helper] && File.Exists(helper))
{
    Console.WriteLine("Настоящий " + Path.GetFileName(helper));
    async Task<int> Helper(string a, Action<ProcessStartInfo>? setup = null)
    {
        var psi = new ProcessStartInfo(helper, a) { CreateNoWindow = true };
        setup?.Invoke(psi);
        using var p = Process.Start(psi)!;
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        return p.ExitCode;
    }
    await Test("без прав администратора отказывает сразу", async () => Check(await Helper(AdminProtocol.NewPipeName()) == 2, "код"));
    await Test("переменные среды .NET чужой код в него не загружают", async () =>
    {
        string mark = Path.Combine(root, "hooked.txt");
        Check(await Helper("x", p =>
        {
            p.Environment["DOTNET_STARTUP_HOOKS"] = self; p.Environment["CORECLR_ENABLE_PROFILING"] = "1"; p.Environment["CORECLR_PROFILER"] = "{00000000-0000-0000-0000-000000000001}";
            p.Environment["CORECLR_PROFILER_PATH"] = self; p.Environment["DOTNET_GCName"] = "evil.dll"; p.Environment["DOTNET_SYSTEM_GLOBALIZATION_APPLOCALICU"] = "evil"; p.Environment["DOTNET_EnableEventPipe"] = "1"; p.Environment["DOTNET_EventPipeOutputPath"] = mark;
        }) == 2 && !File.Exists(mark), "код или файл трассировки");
    });
    await Test("в файле нет управляемого .NET, включены ASLR, DEP и CFG", () =>
    {
        using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(helper));
        var d = (int)pe.PEHeaders.PEHeader!.DllCharacteristics;
        Check(pe.PEHeaders.CorHeader == null && (d & 0x4160) == 0x4160, d.ToString("X"));
        return Task.CompletedTask;
    });
}
else Console.WriteLine("(настоящий WinStyler.Admin.exe не проверялся: укажите путь к нему)");

try { Directory.Delete(root, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("Не удалось убрать " + root); }
Console.WriteLine($"\nПройдено: {passed}, ошибок: {failed}");
return failed == 0 ? 0 : 1;
