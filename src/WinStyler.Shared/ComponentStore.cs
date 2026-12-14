using Microsoft.Win32;

namespace WinStyler.Core.Optimizer;

/// <summary>Что записано в реестре Windows о заготовках приложений и дополнительных возможностях. Только чтение.</summary>
public static class ComponentStore
{
    private static RegistryKey? Open(string path)
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return hive.OpenSubKey(path);
    }

    /// <summary>Заготовки для новых пользователей: PackageFamilyName → полное имя пакета.</summary>
    public static Dictionary<string, string> Provisioned()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var key = Open(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications");
        foreach (var full in key?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            // Имя_версия_архитектура_ресурс_издатель
            var p = full.Split('_');
            if (p.Length == 5) result[p[0] + "_" + p[4]] = full;
        }
        return result;
    }

    /// <summary>Установлена ли дополнительная возможность: есть ли её пакет в состоянии «Установлен» (0x70).</summary>
    public static Dictionary<string, bool> ReadCapabilities(IEnumerable<FeatureRules.Rule> rules)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        using var k = Open(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages");
        if (k == null) return result;
        var names = k.GetSubKeyNames();
        foreach (var r in rules)
        {
            bool on = false;
            foreach (var n in names)
            {
                if (!n.StartsWith(r.Package, StringComparison.OrdinalIgnoreCase)) continue;
                using var p = k.OpenSubKey(n);
                if (p?.GetValue("CurrentState") is int s && s == 0x70) { on = true; break; }
            }
            result[r.Id] = on;
        }
        return result;
    }
}
