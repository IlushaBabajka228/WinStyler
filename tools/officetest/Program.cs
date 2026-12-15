// Проверка конвертера Finder с настоящим Microsoft Office: обычные файлы преобразуются,
// книга с макросами Excel 4.0 отклоняется, а вопрос Office (пароль) не получает ответа за пользователя.
// Запуск: dotnet run --project tools/officetest -c Release. Нужен установленный Office; файлы — во временной папке.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using WinStyler.Core.Localization;
using WinStyler.Modules.Finder;

L.Init("ru-RU");
foreach (var n in new[] { "WINWORD", "EXCEL", "POWERPNT" })
    if (Process.GetProcessesByName(n).Length > 0) { Console.WriteLine($"Закройте {n}: проверке нужен Office, в котором никто не работает."); return 2; }
string dir = Path.Combine(Path.GetTempPath(), "WinStyler-officetest-" + Environment.ProcessId);
Directory.CreateDirectory(dir);
int ok = 0, fail = 0;
var officeBefore = Office();

void Check(string name, bool cond, string why = "")
{
    if (cond) { ok++; Console.WriteLine($"  ok    {DateTime.Now:HH:mm:ss} {name}"); }
    else { fail++; Console.WriteLine($"  FAIL  {DateTime.Now:HH:mm:ss} {name} {why}"); }
}

async Task<(string? result, Exception? error, double sec)> Convert(string file, string title, string? group = null)
{
    var t = Converter.TargetsFor(new[] { file }).FirstOrDefault(x => x.Title == title && (group == null || x.Group == group))
        ?? throw new Exception($"нет варианта «{title}» для {Path.GetFileName(file)}");
    var sw = Stopwatch.StartNew();
    (string?, Exception?, double) res;
    try { res = (await t.Run(file), null, sw.Elapsed.TotalSeconds); }
    catch (Exception e) { res = (null, e, sw.Elapsed.TotalSeconds); }
    var left = Office().Except(officeBefore).ToList();
    for (int i = 0; i < 20 && left.Count > 0; i++) { Thread.Sleep(500); left = Office().Except(officeBefore).ToList(); }
    if (left.Count > 0) Console.WriteLine($"        после «{title}» ({Path.GetFileName(file)}) Office не закрылся: {string.Join(", ", left.Select(Describe))}");
    return res;
}

// --- Готовим файлы самим Office ---
string docx = Path.Combine(dir, "текст.docx"), locked = Path.Combine(dir, "с паролем.docx");
string xlsx = Path.Combine(dir, "таблица.xlsx"), xlm = Path.Combine(dir, "макрос XLM.xlsm"), pptx = Path.Combine(dir, "слайды.pptx");
StaRun(() =>
{
    dynamic w = Activator.CreateInstance(Type.GetTypeFromProgID("Word.Application")!)!;
    try
    {
        w.Visible = false;
        dynamic d = w.Documents.Add(); d.Content.Text = "Проверка WinStyler"; d.SaveAs2(docx, 16); d.Close(false);
        d = w.Documents.Add(); d.Content.Text = "Секрет"; d.Password = "x"; d.SaveAs2(locked, 16); d.Close(false);
    }
    finally { w.Quit(false); Marshal.FinalReleaseComObject(w); }

    dynamic x = Activator.CreateInstance(Type.GetTypeFromProgID("Excel.Application")!)!;
    try
    {
        x.Visible = false; x.DisplayAlerts = false;
        dynamic b = x.Workbooks.Add(); b.Worksheets[1].Range("A1").Value = 42; b.SaveAs(xlsx, 51); b.Close(false);
        b = x.Workbooks.Add(); b.Worksheets[1].Range("A1").Value = 1;
        dynamic m = b.Excel4MacroSheets.Add(); m.Range("A1").Formula = "=RETURN()";
        b.SaveAs(xlm, 52); b.Close(false);
    }
    finally { x.Quit(); Marshal.FinalReleaseComObject(x); }

    dynamic p = Activator.CreateInstance(Type.GetTypeFromProgID("PowerPoint.Application")!)!;
    try
    {
        dynamic pr = p.Presentations.Add(0); pr.Slides.Add(1, 1).Shapes[1].TextFrame.TextRange.Text = "Слайд";
        pr.SaveAs(pptx, 24); pr.Close();
    }
    finally { p.Quit(); Marshal.FinalReleaseComObject(p); }
});
Console.WriteLine($"Файлы: {dir}");

// --- Обычные преобразования работают ---
var r = await Convert(docx, "PDF — для печати");
Check("Word → PDF", r.result != null && new FileInfo(r.result).Length > 1000, r.error?.Message ?? "");
string? pdf = r.result;
if (pdf != null)
{
    r = await Convert(pdf, "Word (.docx) — для редактирования");
    Check("PDF → Word (вопрос о преобразовании PDF не мешает)", r.result != null && File.Exists(r.result), r.error?.Message ?? "");
}
r = await Convert(xlsx, "PDF — для печати");
Check("Excel → PDF", r.result != null && new FileInfo(r.result).Length > 1000, r.error?.Message ?? "");
r = await Convert(xlsx, "CSV (UTF-8)");
Check("Excel → CSV", r.result != null && File.ReadAllText(r.result).Contains("42"), r.error?.Message ?? "");
r = await Convert(pptx, "PDF — для печати");
Check("PowerPoint → PDF", r.result != null && new FileInfo(r.result).Length > 1000, r.error?.Message ?? "");

// --- Опасное отклоняется ---
r = await Convert(xlm, "PDF — для печати");
Check("книга с макросами Excel 4.0 — отказ, файла нет",
    r.error?.Message.Contains("Excel 4.0") == true && Directory.GetFiles(dir, "макрос XLM*.pdf").Length == 0, r.error?.Message ?? "преобразовано");
r = await Convert(locked, "PDF — для печати");
Check("Office спросил пароль — за пользователя не отвечаем, Office закрыт быстро",
    r.error?.Message.Contains("задал вопрос") == true && r.sec < 60 && Directory.GetFiles(dir, "с паролем*.pdf").Length == 0,
    $"{r.sec:0} с: {r.error?.Message ?? "преобразовано"}");

// Office закрывается не мгновенно — ждём до 30 секунд.
var left = Office().Except(officeBefore).ToList();
for (int i = 0; i < 30 && left.Count > 0; i++) { Thread.Sleep(1000); left = Office().Except(officeBefore).ToList(); }
Check("после проверок не осталось запущенного нами Office", left.Count == 0, string.Join(", ", left.Select(Describe)));
foreach (var id in left) try { Process.GetProcessById(id).Kill(); } catch { }

try { Directory.Delete(dir, true); } catch { Console.WriteLine($"Не удалось удалить {dir}"); }
Console.WriteLine($"Пройдено: {ok}, ошибок: {fail}");
return fail == 0 ? 0 : 1;

static HashSet<int> Office() =>
    new[] { "WINWORD", "EXCEL", "POWERPNT" }.SelectMany(Process.GetProcessesByName).Select(p => p.Id).ToHashSet();

static void StaRun(Action a)
{
    Exception? err = null;
    var t = new Thread(() => { try { a(); } catch (Exception e) { err = e; } finally { GC.Collect(); GC.WaitForPendingFinalizers(); } });
    t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
    if (err != null) throw new Exception("Не удалось подготовить файлы в Office", err);
}

static string Describe(int id)
{
    try { var p = Process.GetProcessById(id); return $"{p.ProcessName} {id}, запущен {p.StartTime:HH:mm:ss}"; } catch { return $"{id} (уже закрыт)"; }
}
