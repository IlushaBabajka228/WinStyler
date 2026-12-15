using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using WinStyler.Core.Platform;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Быстрая конвертация файлов, как "Быстрые действия" в macOS:
/// документы Office → PDF (для печати или компактный), Word ↔ PDF, картинки в любой формат и в PDF,
/// аудио и видео — встроенным кодировщиком Windows. Без сторонних программ.
/// </summary>
public static class Converter
{
    /// <summary>Во что можно превратить файл. Run(исходный файл, папка) → путь к результату.</summary>
    public sealed record Target(string Title, string? Group, Func<string, Task<string>> Run);

    private static readonly HashSet<string> WordExt = Set(".doc", ".docx", ".docm", ".rtf", ".odt", ".txt", ".htm", ".html", ".dot", ".dotx", ".md");
    private static readonly HashSet<string> ExcelExt = Set(".xls", ".xlsx", ".xlsm", ".xlsb", ".csv", ".ods");
    private static readonly HashSet<string> PptExt = Set(".ppt", ".pptx", ".pptm", ".pps", ".ppsx", ".odp");
    private static readonly HashSet<string> ImageExt = Set(".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".heif", ".ico", ".jxr");
    private static readonly HashSet<string> AudioExt = Set(".mp3", ".wav", ".flac", ".m4a", ".aac", ".wma", ".ogg", ".opus");
    private static readonly HashSet<string> VideoExt = Set(".mp4", ".mov", ".m4v", ".avi", ".wmv", ".mkv", ".webm", ".3gp");

    private static HashSet<string> Set(params string[] e) => new(e, StringComparer.OrdinalIgnoreCase);

    private static bool Has(string progId) => Type.GetTypeFromProgID(progId) != null;

    public static bool IsImage(string p) => ImageExt.Contains(Path.GetExtension(p));

    /// <summary>Варианты конвертации для одного файла (для нескольких — то, что подходит всем).</summary>
    public static List<Target> TargetsFor(IReadOnlyList<string> files)
    {
        var list = new List<Target>();
        if (files.Count == 0 || files.Any(f => !File.Exists(f))) return list;
        var exts = files.Select(f => Path.GetExtension(f).ToLowerInvariant()).Distinct().ToList();
        bool All(HashSet<string> set) => exts.All(set.Contains);
        bool Not(string ext) => !(exts.Count == 1 && exts[0] == ext);

        if (All(WordExt) && Has("Word.Application"))
        {
            list.Add(new(L.T("PDF — для печати"), L.T("Документ"), f => Word(f, ".pdf", pdfPrint: true)));
            list.Add(new(L.T("PDF — компактный (почта, экран)"), L.T("Документ"), f => Word(f, ".pdf", pdfPrint: false)));
            if (Not(".docx")) list.Add(new("Word (.docx)", L.T("Документ"), f => Word(f, ".docx", fmt: 16)));
            if (Not(".rtf")) list.Add(new("RTF", L.T("Документ"), f => Word(f, ".rtf", fmt: 6)));
            if (Not(".odt")) list.Add(new("OpenDocument (.odt)", L.T("Документ"), f => Word(f, ".odt", fmt: 23)));
            if (Not(".txt")) list.Add(new(L.T("Простой текст (.txt)"), L.T("Документ"), f => Word(f, ".txt", fmt: 2, utf8: true)));
            if (Not(".html")) list.Add(new(L.T("Веб-страница (.html)"), L.T("Документ"), f => Word(f, ".html", fmt: 10)));
        }
        else if (exts.All(e => e == ".pdf") && Has("Word.Application"))
        {
            list.Add(new(L.T("Word (.docx) — для редактирования"), "PDF", f => Word(f, ".docx", fmt: 16)));
            list.Add(new(L.T("Простой текст (.txt)"), "PDF", f => Word(f, ".txt", fmt: 2, utf8: true)));
        }
        else if (All(ExcelExt) && Has("Excel.Application"))
        {
            list.Add(new(L.T("PDF — для печати"), L.T("Таблица"), f => Excel(f, ".pdf", pdfQuality: 0)));
            list.Add(new(L.T("PDF — компактный"), L.T("Таблица"), f => Excel(f, ".pdf", pdfQuality: 1)));
            if (Not(".xlsx")) list.Add(new("Excel (.xlsx)", L.T("Таблица"), f => Excel(f, ".xlsx", fmt: 51)));
            if (Not(".csv")) list.Add(new("CSV (UTF-8)", L.T("Таблица"), f => Excel(f, ".csv", fmt: 62)));
            if (Not(".ods")) list.Add(new("OpenDocument (.ods)", L.T("Таблица"), f => Excel(f, ".ods", fmt: 60)));
        }
        else if (All(PptExt) && Has("PowerPoint.Application"))
        {
            list.Add(new(L.T("PDF — для печати"), L.T("Презентация"), f => PowerPoint(f, ".pdf", pdfIntent: 2)));
            list.Add(new(L.T("PDF — компактный"), L.T("Презентация"), f => PowerPoint(f, ".pdf", pdfIntent: 1)));
            if (Not(".pptx")) list.Add(new("PowerPoint (.pptx)", L.T("Презентация"), f => PowerPoint(f, ".pptx", fmt: 24)));
            list.Add(new(L.T("Слайды в картинки (PNG)"), L.T("Презентация"), f => PowerPoint(f, "", fmt: 18)));
        }
        else if (All(ImageExt))
        {
            foreach (var (title, ext) in new[] { ("PNG", ".png"), ("JPEG", ".jpg"), ("BMP", ".bmp"), ("TIFF", ".tiff"), ("GIF", ".gif"), (L.T("Значок (.ico)"), ".ico") })
                if (Not(ext) && !(ext == ".jpg" && exts.All(e => e is ".jpg" or ".jpeg")))
                    list.Add(new(title, L.T("Картинка"), f => Image(f, ext)));
            list.Add(new("PDF", L.T("Картинка"), f => ImagesToPdf(new[] { f })));
            list.Add(new(L.T("Уменьшить для отправки (1920 px, JPEG)"), L.T("Размер"), f => Resize(f, 1920)));
            list.Add(new(L.T("Уменьшить сильнее (1280 px, JPEG)"), L.T("Размер"), f => Resize(f, 1280)));
        }
        else if (All(AudioExt))
        {
            if (Not(".mp3")) list.Add(new("MP3", L.T("Аудио"), f => Media(f, ".mp3", MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High))));
            if (Not(".m4a")) list.Add(new("M4A (AAC)", L.T("Аудио"), f => Media(f, ".m4a", MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High))));
            if (Not(".wav")) list.Add(new(L.T("WAV (без сжатия)"), L.T("Аудио"), f => Media(f, ".wav", MediaEncodingProfile.CreateWav(AudioEncodingQuality.High))));
            if (Not(".wma")) list.Add(new("WMA", L.T("Аудио"), f => Media(f, ".wma", MediaEncodingProfile.CreateWma(AudioEncodingQuality.High))));
        }
        else if (All(VideoExt))
        {
            list.Add(new("MP4 — 1080p", L.T("Видео"), f => Media(f, ".mp4", MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p))));
            list.Add(new(L.T("MP4 — 720p (меньше размер)"), L.T("Видео"), f => Media(f, ".mp4", MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p))));
            list.Add(new(L.T("Только звук — MP3"), L.T("Видео"), f => Media(f, ".mp3", MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High))));
            list.Add(new(L.T("Только звук — M4A"), L.T("Видео"), f => Media(f, ".m4a", MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High))));
        }
        return list;
    }

    private static string Dest(string src, string ext)
    {
        string dir = Path.GetDirectoryName(src)!;
        return Path.Combine(dir, FileOperations.UniqueName(dir, Path.GetFileNameWithoutExtension(src), ext));
    }

    // =====================================================================
    //  Microsoft Office (через COM — Office уже установлен)
    // =====================================================================

    /// <summary>COM Office работает только в STA-потоке.</summary>
    private static Task<string> Sta(Func<string> work)
    {
        var tcs = new TaskCompletionSource<string>();
        var t = new Thread(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex)
            {
                tcs.SetException(_watch?.Asked == true
                    ? new InvalidOperationException(L.T("Office задал вопрос об этом файле. Отвечать за вас небезопасно — конвертация остановлена. Откройте файл в Office сами."))
                    : _watch?.Fired == true
                    ? new TimeoutException(L.T("Office не ответил за 3 минуты — конвертация остановлена."))
                    : ex.InnerException is COMException c ? c : ex);
            }
            finally
            {
                _watch?.Dispose();
                _watch = null;
                // Промежуточные COM-объекты (app.Presentations и т. п.) держат Office открытым, пока их не соберёт GC:
                // PowerPoint после конвертации висел в фоне. Собираем сразу.
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        return tcs.Task;
    }

    /// <summary>
    /// Сторож для запущенного нами (невидимого) Office:
    /// — если Office показал вопрос, отвечать на него некому. Раньше сторож жал первую кнопку, но в чужом файле
    ///   это может быть «Включить содержимое» или «Запустить программу» (DDE). Теперь любой вопрос — отказ:
    ///   закрываем Office и сообщаем об этом (вопрос о PDF в Word выключен заранее, его здесь не бывает);
    /// — если Office завис без вопросов, через 3 минуты закрываем именно его процесс.
    /// Открытые пользователем окна Office не трогаем.
    /// </summary>
    private sealed class Watchdog : IDisposable
    {
        private readonly Timer _kill, _dialogs;
        private readonly uint _pid;
        public bool Fired { get; private set; }
        public bool Asked { get; private set; }

        public Watchdog(int pid)
        {
            _pid = (uint)pid;
            _kill = new Timer(_ =>
            {
                Fired = true;
                Kill();
            }, null, TimeSpan.FromMinutes(3), Timeout.InfiniteTimeSpan);
            _dialogs = new Timer(_ => { if (HasDialog()) { Asked = true; Kill(); } }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        private void Kill()
        {
            try { System.Diagnostics.Process.GetProcessById((int)_pid).Kill(); } catch { /* уже закрыт */ }
        }

        private bool HasDialog()
        {
            var found = new List<IntPtr>();
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint p);
                if (p == _pid && IsWindowVisible(h))
                {
                    var sb = new StringBuilder(64);
                    GetClassName(h, sb, sb.Capacity);
                    // Окна вопросов Office: новые (NUIDialog), стандартные (#32770) и старые (bosa_sdm_msword / bosa_sdm_XL9 — например, пароль).
                    string cls = sb.ToString();
                    if (cls is "NUIDialog" or "#32770" || cls.StartsWith("bosa_sdm_", StringComparison.Ordinal)) found.Add(h);
                }
                return true;
            }, IntPtr.Zero);

            return found.Count > 0;
        }

        public void Dispose()
        {
            _kill.Dispose();
            _dialogs.Dispose();
        }

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    }

    [ThreadStatic] private static Watchdog? _watch;

    private static dynamic CreateApp(string progId, string processName)
    {
        var type = Type.GetTypeFromProgID(progId) ?? throw new InvalidOperationException(L.T("Microsoft Office не установлен."));
        var before = System.Diagnostics.Process.GetProcessesByName(processName).Select(p => p.Id).ToHashSet();
        dynamic app = Activator.CreateInstance(type)!;
        // Сторожим только свой, новый процесс (уже открытый у пользователя Office не трогаем).
        var mine = System.Diagnostics.Process.GetProcessesByName(processName).FirstOrDefault(p => !before.Contains(p.Id));
        if (mine != null) _watch = new Watchdog(mine.Id);
        return app;
    }

    /// <summary>
    /// Открыть документ с выключенными макросами. Когда Office запускает другая программа, он по умолчанию их разрешает
    /// (msoAutomationSecurityLow) и выполнил бы код из чужого файла без вопросов. Не удалось выключить — не открываем.
    /// </summary>
    private static dynamic WithoutMacros(dynamic app, Func<dynamic> open)
    {
        int before = (int)app.AutomationSecurity;
        app.AutomationSecurity = 3; // msoAutomationSecurityForceDisable
        try { return open(); }
        finally { app.AutomationSecurity = before; } // PowerPoint мог быть уже открыт у пользователя
    }

    private static Task<string> Word(string src, string ext, int fmt = 0, bool pdfPrint = true, bool utf8 = false) => Sta(() =>
    {
        string dest = Dest(src, ext);
        dynamic app = CreateApp("Word.Application", "WINWORD");
        Action? restore = null;
        try
        {
            app.Visible = false;
            app.DisplayAlerts = 0;
            // Open(FileName, ConfirmConversions, ReadOnly, AddToRecentFiles).
            // PDF Word открывает с вопросом «Word преобразует PDF…» — в невидимом окне он повис бы навсегда.
            // На время открытия выключаем этот вопрос и сразу возвращаем настройку пользователя.
            dynamic doc;
            if (Path.GetExtension(src).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                string keyPath = $@"Software\Microsoft\Office\{(string)app.Version}\Word\Options";
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(keyPath);
                object? old = key.GetValue("DisableConvertPdfWarning");
                key.SetValue("DisableConvertPdfWarning", 1, Microsoft.Win32.RegistryValueKind.DWord);
                // Вернуть настройку можно только после выхода из Word — при выходе он сам перезаписывает свои параметры.
                restore = () =>
                {
                    using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(keyPath);
                    if (old == null) k.DeleteValue("DisableConvertPdfWarning", false);
                    else k.SetValue("DisableConvertPdfWarning", old, Microsoft.Win32.RegistryValueKind.DWord);
                };
                doc = WithoutMacros(app, (Func<dynamic>)(() => app.Documents.Open(src, false, true, false)));
            }
            else doc = WithoutMacros(app, (Func<dynamic>)(() => app.Documents.Open(src, false, true, false)));
            try
            {
                if (ext == ".pdf")
                    // ExportAsFixedFormat(OutputFileName, wdExportFormatPDF, OpenAfterExport, OptimizeFor: 0 — печать, 1 — экран)
                    doc.ExportAsFixedFormat(dest, 17, false, pdfPrint ? 0 : 1);
                else if (utf8)
                    doc.SaveAs2(FileName: dest, FileFormat: fmt, Encoding: 65001);
                else
                    doc.SaveAs2(dest, fmt);
            }
            finally
            {
                doc.Close(false);
                Marshal.FinalReleaseComObject(doc);
            }
        }
        finally
        {
            // Не закрываем Word, если пользователь в нём работает.
            try { if (app.Documents.Count == 0) app.Quit(false); } catch { /* ignore */ }
            Marshal.FinalReleaseComObject(app);
            if (restore != null)
            {
                // Word дописывает настройки ещё мгновение после Quit.
                Thread.Sleep(1500);
                try { restore(); } catch { /* ignore */ }
            }
        }
        return dest;
    });

    private static Task<string> Excel(string src, string ext, int fmt = 0, int pdfQuality = 0) => Sta(() =>
    {
        string dest = Dest(src, ext);
        dynamic app = CreateApp("Excel.Application", "EXCEL");
        try
        {
            app.Visible = false;
            app.DisplayAlerts = false;
            // События книги (Workbook_Open и т. п.) тоже выключаем; настройку возвращаем — Excel мог быть открыт у пользователя.
            bool events = (bool)app.EnableEvents;
            app.EnableEvents = false;
            dynamic wb;
            try { wb = WithoutMacros(app, (Func<dynamic>)(() => app.Workbooks.Open(src, 0, true))); }
            finally { app.EnableEvents = events; }
            try
            {
                // Старые макросы Excel 4.0 (листы XLM) не подчиняются выключателю макросов во всех версиях Office. Такие книги не трогаем.
                if ((int)wb.Excel4MacroSheets.Count > 0 || (int)wb.Excel4IntlMacroSheets.Count > 0)
                    throw new InvalidOperationException(L.T("В книге есть макросы Excel 4.0 — такой файл WinStyler не преобразует."));
                if (ext == ".pdf") wb.ExportAsFixedFormat(0, dest, pdfQuality);
                else wb.SaveAs(dest, fmt);
            }
            finally
            {
                wb.Close(false);
                Marshal.FinalReleaseComObject(wb);
            }
        }
        finally
        {
            try { if (app.Workbooks.Count == 0) app.Quit(); } catch { /* ignore */ }
            Marshal.FinalReleaseComObject(app);
        }
        return dest;
    });

    private static Task<string> PowerPoint(string src, string ext, int fmt = 0, int pdfIntent = 2) => Sta(() =>
    {
        // Для картинок PowerPoint сам создаёт папку с именем файла.
        string dest = ext.Length == 0
            ? Path.Combine(Path.GetDirectoryName(src)!, FileOperations.UniqueName(Path.GetDirectoryName(src)!, Path.GetFileNameWithoutExtension(src) + L.T(" — слайды")))
            : Dest(src, ext);
        dynamic app = CreateApp("PowerPoint.Application", "POWERPNT");
        try
        {
            // Open(FileName, ReadOnly, Untitled, WithWindow) — без окна.
            dynamic pres = WithoutMacros(app, (Func<dynamic>)(() => app.Presentations.Open(src, -1, 0, 0)));
            try
            {
                if (ext == ".pdf")
                {
                    // ExportAsFixedFormat(Path, FixedFormatType: PDF, Intent: 1 — экран, 2 — печать) — по именам,
                    // иначе PowerPoint спотыкается о необязательный PrintRange. Не вышло — обычное "Сохранить как PDF".
                    try
                    {
                        object p = pres;
                        p.GetType().InvokeMember("ExportAsFixedFormat", System.Reflection.BindingFlags.InvokeMethod, null, p,
                            new object[] { dest, 2, pdfIntent }, null, null, new[] { "Path", "FixedFormatType", "Intent" });
                    }
                    catch
                    {
                        pres.SaveAs(dest, 32 /* ppSaveAsPDF */);
                    }
                }
                else pres.SaveAs(dest, fmt);
            }
            finally
            {
                pres.Close();
                Marshal.FinalReleaseComObject(pres);
            }
        }
        finally
        {
            try { if (app.Presentations.Count == 0) app.Quit(); } catch { /* ignore */ }
            Marshal.FinalReleaseComObject(app);
        }
        return dest;
    });

    // =====================================================================
    //  Картинки
    // =====================================================================

    private static BitmapSource Load(string path)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(File.ReadAllBytes(path));
        img.EndInit();
        img.Freeze();
        return img;
    }

    /// <summary>Убрать прозрачность (на белом фоне) — для JPEG, BMP и PDF.</summary>
    private static BitmapSource Flatten(BitmapSource src)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, src.PixelWidth, src.PixelHeight));
            dc.DrawImage(src, new Rect(0, 0, src.PixelWidth, src.PixelHeight));
        }
        var rtb = new RenderTargetBitmap(src.PixelWidth, src.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        return new FormatConvertedBitmap(rtb, PixelFormats.Bgr24, null, 0);
    }

    private static Task<string> Image(string src, string ext) => Sta(() =>
    {
        string dest = Dest(src, ext);
        var img = Load(src);
        if (ext == ".ico")
        {
            WriteIco(img, dest);
            return dest;
        }
        BitmapEncoder enc = ext switch
        {
            ".jpg" => new JpegBitmapEncoder { QualityLevel = 92 },
            ".bmp" => new BmpBitmapEncoder(),
            ".tiff" => new TiffBitmapEncoder(),
            ".gif" => new GifBitmapEncoder(),
            _ => new PngBitmapEncoder(),
        };
        BitmapSource frame = ext is ".jpg" or ".bmp" ? Flatten(img) : img;
        enc.Frames.Add(BitmapFrame.Create(frame));
        using var fs = File.Create(dest);
        enc.Save(fs);
        return dest;
    });

    private static Task<string> Resize(string src, int max) => Sta(() =>
    {
        var img = Load(src);
        double k = Math.Min(1, (double)max / Math.Max(img.PixelWidth, img.PixelHeight));
        BitmapSource scaled = k < 1 ? new TransformedBitmap(img, new ScaleTransform(k, k)) : img;
        string dir = Path.GetDirectoryName(src)!;
        string dest = Path.Combine(dir, FileOperations.UniqueName(dir, Path.GetFileNameWithoutExtension(src) + $" ({max})", ".jpg"));
        var enc = new JpegBitmapEncoder { QualityLevel = 85 };
        enc.Frames.Add(BitmapFrame.Create(Flatten(scaled)));
        using var fs = File.Create(dest);
        enc.Save(fs);
        return dest;
    });

    /// <summary>ICO с PNG внутри (до 256×256) — так хранят значки в Windows Vista и новее.</summary>
    private static void WriteIco(BitmapSource img, string dest)
    {
        double k = Math.Min(1, 256.0 / Math.Max(img.PixelWidth, img.PixelHeight));
        int w = Math.Max(1, (int)Math.Round(img.PixelWidth * k)), h = Math.Max(1, (int)Math.Round(img.PixelHeight * k));
        int side = Math.Max(w, h);
        // Квадрат с прозрачными полями — значок не растягивается.
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            dc.DrawImage(img, new Rect((side - w) / 2.0, (side - h) / 2.0, w, h));
        var rtb = new RenderTargetBitmap(side, side, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);

        var png = new MemoryStream();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        enc.Save(png);
        var bytes = png.ToArray();

        using var fs = File.Create(dest);
        using var bw = new BinaryWriter(fs);
        bw.Write((short)0); bw.Write((short)1); bw.Write((short)1);
        bw.Write((byte)(side >= 256 ? 0 : side)); bw.Write((byte)(side >= 256 ? 0 : side));
        bw.Write((byte)0); bw.Write((byte)0);
        bw.Write((short)1); bw.Write((short)32);
        bw.Write(bytes.Length); bw.Write(6 + 16);
        bw.Write(bytes);
    }

    /// <summary>Картинки → один PDF: каждая картинка на своей странице, размер страницы по картинке.</summary>
    public static Task<string> ImagesToPdf(IReadOnlyList<string> images) => Sta(() =>
    {
        string first = images[0];
        string dir = Path.GetDirectoryName(first)!;
        string name = images.Count == 1 ? Path.GetFileNameWithoutExtension(first) : L.T("Картинки");
        string dest = Path.Combine(dir, FileOperations.UniqueName(dir, name, ".pdf"));

        var pages = new List<(byte[] Jpeg, int W, int H)>();
        foreach (var p in images)
        {
            var img = Flatten(Load(p));
            var enc = new JpegBitmapEncoder { QualityLevel = 90 };
            enc.Frames.Add(BitmapFrame.Create(img));
            var ms = new MemoryStream();
            enc.Save(ms);
            pages.Add((ms.ToArray(), img.PixelWidth, img.PixelHeight));
        }
        WritePdf(dest, pages);
        return dest;
    });

    private static void WritePdf(string dest, List<(byte[] Jpeg, int W, int H)> pages)
    {
        using var fs = File.Create(dest);
        var offsets = new List<long>();
        void W(string s) { var b = Encoding.ASCII.GetBytes(s); fs.Write(b, 0, b.Length); }
        void Obj(Action body) { offsets.Add(fs.Position); W($"{offsets.Count} 0 obj\n"); body(); W("\nendobj\n"); }

        W("%PDF-1.4\n");
        int n = pages.Count;
        // 1 — каталог, 2 — список страниц, далее на каждую страницу: страница, содержимое, картинка.
        Obj(() => W("<< /Type /Catalog /Pages 2 0 R >>"));
        Obj(() => W("<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, n).Select(i => $"{3 + i * 3} 0 R")) + $"] /Count {n} >>"));
        for (int i = 0; i < n; i++)
        {
            var (jpeg, pw, ph) = pages[i];
            // 96 точек на дюйм → пункты PDF (72 на дюйм); слишком большие страницы ужимаем до ~A3.
            double k = 0.75;
            double maxSide = 1190;
            if (Math.Max(pw, ph) * k > maxSide) k = maxSide / Math.Max(pw, ph);
            string w = (pw * k).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            string h = (ph * k).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            int page = 3 + i * 3, content = page + 1, image = page + 2;
            Obj(() => W($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>"));
            string ops = $"q {w} 0 0 {h} 0 0 cm /Im0 Do Q";
            Obj(() => W($"<< /Length {ops.Length} >>\nstream\n{ops}\nendstream"));
            Obj(() =>
            {
                W($"<< /Type /XObject /Subtype /Image /Width {pw} /Height {ph} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
                fs.Write(jpeg, 0, jpeg.Length);
                W("\nendstream");
            });
        }
        long xref = fs.Position;
        W($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }

    // =====================================================================
    //  Аудио и видео (кодировщик Windows)
    // =====================================================================

    private static async Task<string> Media(string src, string ext, MediaEncodingProfile profile)
    {
        var input = await StorageFile.GetFileFromPathAsync(src);
        string dir = Path.GetDirectoryName(src)!;
        var folder = await StorageFolder.GetFolderFromPathAsync(dir);
        var output = await folder.CreateFileAsync(FileOperations.UniqueName(dir, Path.GetFileNameWithoutExtension(src), ext), CreationCollisionOption.GenerateUniqueName);

        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        var prepared = await transcoder.PrepareFileTranscodeAsync(input, output, profile);
        if (!prepared.CanTranscode)
        {
            await output.DeleteAsync();
            throw new InvalidOperationException(prepared.FailureReason == TranscodeFailureReason.CodecNotFound
                ? L.T("В Windows нет кодека для этого файла.")
                : L.T("Windows не умеет перекодировать этот файл."));
        }
        await prepared.TranscodeAsync();
        return output.Path;
    }
}
