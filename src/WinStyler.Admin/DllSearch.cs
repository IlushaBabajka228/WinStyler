using System.Runtime.InteropServices;

// Системные библиотеки берём только из System32: подложенная рядом с программой dll с тем же именем не загрузится.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
