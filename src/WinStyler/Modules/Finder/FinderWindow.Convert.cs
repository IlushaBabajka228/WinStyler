using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>Меню "Конвертировать" и запуск конвертации с ходом в строке состояния.</summary>
public partial class FinderWindow
{
    /// <summary>Файлы выделения, если для них есть хоть один вариант конвертации.</summary>
    private static List<string>? ConvertibleFiles(List<FileEntry> sel)
    {
        if (sel.Count == 0 || sel.Any(s => s.IsFolder || s.IsDrive || s.IsTrashed || s.IsArchived || Places.IsVirtual(s.Path))) return null;
        var files = sel.Select(s => s.Path).ToList();
        return Converter.TargetsFor(files).Count > 0 ? files : null;
    }

    private void ShowConvertMenu(List<string> files)
    {
        var m = new MacMenu();
        string? group = null;
        m.Header(files.Count == 1 ? L.F("Конвертировать «{0}» в", Path.GetFileName(files[0])) : L.F("Конвертировать {0} файла(ов) в", files.Count));
        foreach (var t in Converter.TargetsFor(files))
        {
            if (t.Group != group && group != null) m.Separator();
            group = t.Group;
            var target = t;
            m.Item(t.Title, () => RunConvert(files, target));
        }
        if (files.Count > 1 && files.All(Converter.IsImage))
            m.Separator().Item(L.T("Все картинки — в один PDF"), () => RunQuick(() => Converter.ImagesToPdf(files)));
        m.ShowAtCursor(ContentHost);
    }

    private async void RunConvert(List<string> files, Converter.Target target)
    {
        Cursor = Cursors.Wait;
        string? last = null;
        var errors = new List<string>();
        for (int i = 0; i < files.Count; i++)
        {
            StatusText.Text = files.Count == 1
                ? L.F("Конвертация «{0}»…", Path.GetFileName(files[i]))
                : L.F("Конвертация {0} из {1}: «{2}»…", i + 1, files.Count, Path.GetFileName(files[i]));
            try
            {
                last = await target.Run(files[i]);
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(files[i])}: {Friendly(ex)}");
            }
        }
        Cursor = null;
        FinderIcons.Clear();
        if (last != null) SelectAfterChange(last);
        UpdateStatus();
        if (errors.Count > 0)
            MacDialog.Alert(this, L.T("Не всё получилось сконвертировать"), string.Join("\n", errors.Take(6)));
    }

    private static string Friendly(Exception ex) => ex switch
    {
        COMException c when (uint)c.HResult == 0x80080005 => L.T("Office не отвечает — закройте открытые окна Word/Excel и попробуйте снова."),
        COMException => L.T("Office не смог открыть файл (он повреждён или защищён паролем)."),
        _ => ex.Message,
    };
}
