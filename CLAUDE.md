# WinStyler

Dock и строка меню в стиле macOS для Windows. WPF, .NET 8 (`net8.0-windows10.0.22621.0`, минимум 10.0.19041).

## Структура
- `src/WinStyler.Core` — переиспользуемое ядро без модулей:
  - `Controls/` — свои контролы: `MacMenu`, `FlyoutWindow`/`FlyoutUi`, `GlassBackdropWindow`, `OutsideClickWatcher`, `SettingsPage`
  - `Interop/` — P/Invoke (`NativeMethods`), `CoreAudio`
  - `Platform/` — панель задач (`TaskbarService`), окна (`WindowTracker`), процессы, статус системы, `AppIdentity`
  - `Settings/` — `AppSettings` + `SettingsStore` (JSON в `%APPDATA%\WinStyler\settings.json`, событие `Changed`)
  - `Theming/` — `ThemeManager` (светлая/тёмная), `Glass` (акрил/HostBackdrop)
  - `Icons/`, `Animation/Spring.cs`, `Themes/Controls.xaml`
- `src/WinStyler` — приложение:
  - `Shell.cs` — дирижёр: запускает модули и раздаёт изменения настроек (`ApplyAll`)
  - `Modules/Docking` — Dock; `Modules/MenuBar` — строка меню и флайауты (звук, сеть, Bluetooth, календарь, приложения)
  - `Modules/Finder` — свой Проводник в стиле Finder (`FinderWindow`: навигация / виды / действия в трёх partial-файлах, `QuickLookWindow`, `FinderIcons`); открывается из Dock вместо explorer.exe и через `WinStyler.exe --finder [папка]`
  - `SettingsUi/` — окно настроек
  - `App.xaml.cs` — single instance (mutex), `--settings` открывает настройки в запущенной копии
- `app/` — собранная версия для запуска (в .gitignore)

## Команды
- Сборка: `dotnet build WinStyler.sln -c Release`
- Сборка в `app/`: остановить запущенный `WinStyler.exe`, затем `dotnet publish src/WinStyler/WinStyler.csproj -c Release -o app --self-contained false`
- Запуск: `app/WinStyler.exe` (повторный запуск = открыть настройки, `--finder [папка]` = Проводник). Повторная копия не должна сохранять настройки — она их не загружала

## Правила
- Комментарии и тексты UI — на русском.
- Новый модуль: папка в `src/WinStyler/Modules/`, подключение в `Shell.Start`/`ApplyAll`. Общий код — в Core.
- WinStyler скрывает панель задач Windows. Перед тем как убить процесс, учти, что панель может остаться скрытой (это обрабатывается в `Shell`).
- Версия в `src/WinStyler/WinStyler.csproj` (`<Version>`). Коммит: `vX.Y.Z: что изменилось через запятую`. Тег `vX.Y.Z` запускает релиз в GitHub Actions.
- После визуальных правок проверять результат скриншотом (Windows-MCP или скриншот через PowerShell).

## Где остановились (2026-11-27, v0.4.0)
Сделан свой Проводник в стиле Finder (`Modules/Finder`): значки / список / колонки, Quick Look, панель сведений,
цветные теги (`%APPDATA%\WinStyler\tags.json`), «Недавние», размеры папок, быстрые действия (ZIP, поворот/конвертация
картинок, обои), пакетное переименование, «пружинящие» папки, анимация переходов, окно запоминает положение.
Вживую проверены: значки, список, колонки, Quick Look, размеры папок, боковая панель с тегами.
**Ещё не проверено руками:** панель сведений (Ctrl+Shift+P), меню тегов, пакетное переименование (Ctrl+Shift+R),
быстрые действия, перетаскивание / пружинящие папки, извлечение флешки, светлая тема Проводника.
Идеи дальше: вкладки, группировка по типу/дате, просмотр «Галерея», поиск по содержимому и тегам, превью в Quick Look для PDF/Office.
