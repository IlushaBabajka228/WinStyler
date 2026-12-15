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
- `src/WinStyler.Shared` — общее для программы и помощника: списки разрешённого, `AdminPolicy`, канал, `InstallGuard`, `ProcessIdentity`, `Authenticode`, `SecurityLog`, `L`. Без WPF и рефлексии (собирается NativeAOT)
- `src/WinStyler.Admin` — помощник администратора, нативный exe (см. «Безопасность»)
- `app/` — собранная версия для запуска (в .gitignore). Операции с правами администратора в ней не работают — папка не защищена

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

## «Пуск» и поиск (v0.7.0)
`Modules/Launcher`: `StartKeyHook` — низкоуровневый хук клавиатуры в своём потоке: одиночное нажатие Win глушится «пустой» клавишей (VK 0xE8) и открывает наш «Пуск», сочетания Win+… проходят. Инжектированный ввод (SendInput, Windows-MCP) хук пропускает — проверять Win можно только настоящей клавиатурой.
`AppCatalog` (Core) — программы из shell:AppsFolder + ярлыки с рабочего стола + Dock. `SearchEngine` — программы, настройки/команды (`Catalog`), калькулятор, раскладка (`Layout.Swap`), файлы из индекса Windows через ADODB (путь брать из System.ItemUrl — ItemPathDisplay «русифицирован»). Окна прячутся, а не закрываются (`LauncherWindow`). Поиск — Alt+Space (RegisterHotKey в `HotkeyService`; Windows-MCP Shortcut шлёт пробел символом, хоткей не срабатывает — тестировать через keybd_event).

## v0.8.0 (правки по отзыву тестировщика)
- «Пуск»: вкладки Главная / Группы / Все программы, виджеты (система, быстрые действия, группы), вид «во весь экран» (`Start.Layout` = menu/full), прозрачность (`Start.Transparency`).
  Группы — `Launcher/StartGroups.cs`: пока `Start.Groups == null`, раскладка автоматическая по типу программ; первое изменение сохраняет группы в настройки.
- Поиск находит любой exe на диске: `Core/Platform/ExeIndex.cs` (App Paths, PATH, Program Files, Steam и папки игр).
- `WinStyler.exe --start` / `--spotlight` открывают «Пуск» / поиск в запущенной копии — так и тестировать (хук пропускает инжектированный Win).
- `Finder/ExplorerRedirect.cs` — окна Проводника Windows из других программ («Показать в папке») открываются в нашем; системные места остаются в Windows.
- Архивы в Проводнике (ZIP как папка): движок `Core/Archives` (свой разбор и запись ZIP, 7z/RAR/TAR только чтение через Windows `archiveint.dll`), окно — `Finder/FinderWindow.Archive.cs`, диалоги `ArchiveDialogs.cs`, фон и отмена `ArchiveJobs.cs`, буфер и перетаскивание наружу `ArchiveDataObject.cs`.
  - Путь внутри архива — продолжение пути: `C:\…\a.zip\Папка\x.txt`. Для родителя и показа брать `FolderAbove`/`Shown`, а не `Directory.GetParent`: архив в архиве лежит во временной папке.
  - Правка архива: рядом пишется `~имя.*.wstmp`, проверяется и только потом заменяет оригинал. Любая новая правка — только через `ArchiveEditor`.
  - Проверка движка: `dotnet run --project tools/archivetest -c Release` (аргумент `big` — архив больше 4 ГБ, нужно ~5 ГБ места).
- `Modules/Cleaner` — очистка диска (Spotify\Data — отдельный пункт, выключен: там скачанная музыка).
- Dock: выбор окна с миниатюрами DWM (`Docking/WindowPicker.cs`), выезжает в полноэкранных программах, Корзину можно убрать.
- Строка меню: автоскрытие, 12-часовой формат (`Shell.FormatTime`). Core: `AutoScroll` (нажатие колеса), `DragGhost` (картинка при перетаскивании), `MacDialog.Prompt`.

## v0.9.0 (правки по чешскому отзыву, 2026-12-03)
- Кнопки окон — общий `Core/Controls/CaptionButtons`: кладётся поверх всего окна (корневая сетка, на все колонки), сам встаёт слева (кружки macOS, `MacMargin`) или справа (`WinCaptionButton`, 46×32) по `Appearance.WindowButtons` = mac/windows, переключается на лету; окно освобождает место справа по `ReservedRight` / `StyleChanged`. Новые окна со своим заголовком — только через него.
- Поиск: углы/рамка/прозрачность (`Start.Spotlight*`). Скругление > 8 px Windows не умеет: такое окно layered (`LauncherWindow.UseLayered`) + стекло отдельным `GlassBackdropWindow` под ним. **Размытие DWM (accent и лист DwmExtendFrame) игнорирует SetWindowRgn и прозрачность пикселей — заливает прямоугольник.**
- Dock: край `Top`, `Dock.AlongEdge` (0…1, через `Docking/EdgeSlot`), `Dock.FromEdge` (0…1; дальше 48 DIP — «парит»: без резервации края, прячется растворением).
- Строка меню: `MenuBar.RevealMode` (hover/hotkey/both) + `RevealHotkey` (по умолчанию Ctrl+Alt+B — Ctrl+Alt+M занят), кнопки ⏮⏯⏭ и обложка трека (GSMTC). Поле сочетания — `SettingsUi/HotkeyBox`.
- Иконки: `IconLoader.IsFramedSmallIcon` (значок без большого размера → берём 48 px), `IconStyler.OpticalScale` (выравнивание по «весу»), картинки в «Пуске»/поиске — миниатюрой (`LauncherUi.PictureTile`).
- Автоскрытие строки меню: анимация по `CompositionTarget.Rendering`, таймер (Render, 16 мс) только проверяет курсор; время — Stopwatch. Проверять скриптом, который двигает курсор `SetCursorPos` и пишет `GetWindowRect` (строка не должна «дышать» 0↔−3).
- Строка меню у любого края: `MenuBar.Position` (DockPosition, по умолчанию Top). Всё положение — через `Place(hidden)` от `BaseRect()` (экран; без видимой панели задач Windows, если строка не прячется), автоскрытие — сдвиг за свой край. Слева/справа (`SideWidth` 46) — столбик: `ApplyOrientation`, стиль `MenuBarItemV`, `Orient(button)` переводит отступы; длинные надписи поворачивает `MenuBar/SidewaysBox` (LayoutTransform при бесконечной высоте ужимает текст до «Win…»). Панели — `FlyoutWindow.ShowFrom(left/top/right/bottom, slide)`, меню — `MacMenu.ShowFromBar(anchor, edge)`. Dock отступает от строки через `Shell.MenuBarInset`.
- Тест полноэкранного режима: окно из фонового PowerShell не становится активным — по нему надо кликнуть, иначе `IsForegroundFullscreen` его не видит.
- `--settings [страница]` (appearance, dock, menubar, start, optimizer, optimizer-apps…), `--cleaner`. Пункты `MacMenu` видны UI Automation (Invoke) — так их и нажимать в тестах.

## v0.9.1 (второй чешский отзыв, 2026-12-04)
- `MacMenu.IsOpenFrom(window)`: строка меню выезжает только ради своих меню (раньше — от любого `MacMenu`, например выпадающего списка в настройках или меню Dock). Меню шлёт владельцу `WM_NCACTIVATE(1)` — его стекло (акрил) не становится «неактивным» тёмным; при уходе фокуса в чужое окно — `WM_NCACTIVATE(0)`. Настройки переприменяют стекло только при смене темы/стекла.
- Dock: волна увеличения считается от центра «спокойного» Dock (`EdgeSlot.StaticCenter`), а не от центра окна; `EdgeSlot.Growth` — увеличение раздаётся поровну в обе стороны, у края экрана сдвиг (`Shift`) вычитается из курсора. Раньше у сдвинутого вдоль края Dock увеличивалась не та иконка.
- `CardBuilder.CenteredSlider` — риска и подпись «По центру», прилипание к 0,5 (±0,035).
- `WindowTracker.IsShellOverlay`: Alt+Tab (`XamlExplorerHostIslandWindow`, Win10 `MultitaskingViewFrame`), «Пуск»/поиск Windows — не полноэкранные программы (Alt+Tab снимал закреп строки меню).
- Обложка трека: сравнивается по SHA1 байтов при каждом событии + перепроверка через 1 и 3 с после смены трека (плееры сначала шлют новое название со старой картинкой).
- `Core/Icons/AppIconSource`: если Windows дала плитку (`IsPlated` — сплошная плашка) или крошечный значок, либо у программы есть `*.VisualElementsManifest.xml` (Office) — Store-приложение берёт картинку из пакета (`AppxManifest` → `targetsize-*_altform-unplated`), обычная — иконку exe из `System.Link.TargetParsingPath`. Плитки — Windows 10.
- `Glass.SystemTransparency` (`EnableTransparency` в реестре). Выключены «Эффекты прозрачности» → DWM рисует accent-размытие/прозрачность **сплошным чёрным**. Поиск тогда становится layered (честная прозрачность), «Пуск» — с плотным фоном и скруглением 8 px. Тест: `EnableTransparency=0` + `WM_SETTINGCHANGE "ImmersiveColorSet"`.
- Своё сочетание для строки меню уже было (v0.9.0, «Строка меню → Сочетание клавиш», нужен режим «По сочетанию» или «И так, и так»).

- Тотальный тест (2026-12-04): найдена и исправлена регрессия иконок — подмена на иконку exe теперь только для плитки на плашке или самой программы Office (`AppIconSource.NeedsReplacement` / `IsTileApp`: рядом с exe есть VisualElementsManifest И имя exe есть в ID). Иначе ярлыки со своей иконкой (Windows Kits, AutoHotkey WindowSpy, Spreadsheet Compare, OneNote Memory Preview) получали общую иконку exe. Скан всех 157 программ «Пуска» — 0 нежелательных замен.
- «Пуск» без эффектов прозрачности: нижние углы подвала теперь берут радиус окна (были 16 при окне 8 — торчали углы).
- Проверено: поиск 5 форм × прозрачность 0/0,5/1 × стекло вкл/выкл × эффекты Windows вкл/выкл (34 снимка), живое переключение эффектов, контекстное меню «Пуска» (Esc / клик мимо), Finder, английский интерфейс.

## v0.9.2 (2026-12-05)
- Игры: в полноэкранном режиме Dock и строка меню больше не выезжают от края (в Ready or Not при обзоре мышью курсор упирался в край). Появляются по Win: «Пуск» забирает фокус → `FullscreenActive` = false; перед показом `Launcher.Raising` → `Shell` поднимает Dock/строку (`BringOnTop`) над игрой «поверх всех». Старое поведение — `Dock.EdgeRevealInFullscreen` («В полноэкранных программах выезжать от края экрана», по умолчанию выкл). Сочетание строки меню в игре работает как раньше.

## Windows Optimizer (v0.11.0, 2026-12-14)
Раздел настроек «Windows Optimizer» и 8 вложенных страниц (`Page.Group` в `SettingsWindow`). Логика — `Core/Optimizer`, интерфейс — `SettingsUi/Optimizer`.
- Слои: страницы → `OptimizerHub` (снимок, ход, итог) → `OptimizerEngine` → `IOptimizerSystem` (`WindowsSystem` / `MockSystem`). Менять Windows — **только через `OptimizerEngine.ApplyAsync`**: он проверяет по `SafetyPolicy`, пишет прежнее значение в журнал (`%APPDATA%\WinStyler\optimizer-history.json`), выполняет и сверяет результат.
- Разрешено только то, что есть в списках `AppRules`, `ServiceRules`, `FeatureRules`, `TweakRules`, `JunkCatalog`. Новый пункт — строка в списке с описанием «что перестанет работать».
- Программа работает без прав администратора (иначе ломается перетаскивание в Dock, а всё из него запускалось бы от администратора). Системные операции выполняет `WinStyler.Admin.exe` (`AdminClient` → `AdminHost`): один запрос UAC на набор, по каналу идут операции, а не команды, помощник перепроверяет каждую.
- `WinStyler.exe --optimizer-mock [страница] [light|dark] [en]` — отдельное окно на выдуманной Windows: так и проверять интерфейс. Нажимать «Удалить/Применить» на настоящей системе в тестах нельзя.
- Проверка движка: `dotnet run --project tools/optimizertest -c Release` (`scan` — прочитать настоящую Windows, ничего не меняя; `live` — настоящие операции, но только над своими тестовыми записями).
- `JunkCatalog` — общий для этого раздела и окна «Очистка диска» (`Modules/Cleaner`).
- Не охвачено: автозапуск через «Планировщик заданий».

## Безопасность (v0.12.0)
Проверка безопасности — обязательный шаг перед каждым выпуском: `securitytest` + прогон в Песочнице + `tools/officetest` (конвертер с настоящим Office, если менялся Finder/Converter) + ревизия нового кода, который касается помощника, установщика или запуска программ.
- Помощник: NativeAOT (обычный .NET слушается переменных среды пользователя — это чужой код с правами администратора). Нужны VS Build Tools с C++. Новая операция = вид в `OpKind` + проверка в `AdminPolicy.Check` + `Operations.Run` + `Operations.Applied` (сверка) + тест.
- Помощник не верит программе: пользователя узнаёт у Windows (`ProcessIdentity`), просителем может быть только `WinStyler.exe` из той же папки, папка должна быть защищена (`InstallGuard`). Любое сомнение — отказ. Не добавлять в просьбу имя/SID пользователя, пути и команды.
- Операции, которые ослабляют защиту (`AdminPolicy.Weakens`), помощник переспрашивает своим окном.
- Программы запускать только полным путём (`SystemExe`), аргументы — списком. DISM — только через `Dism` (чистая среда, своя Temp).
- Установщик — права администратора, только `C:\Program Files\WinStyler`. В папки и реестр пользователя с правами администратора не писать: это делает `WinStyler.exe --migrate` от имени пользователя (`OldInstall`).
- Журнал: «Просмотр событий» → «Приложение», источник WinStyler.
- Проверки: `dotnet run --project tools/securitytest -c Release -- путь\WinStyler.Admin.exe`; установка, переход и настоящий помощник — `installer/sandbox/prepare.ps1 -Old <старый установщик>`, затем открыть `.wsb` (итог в `installer/out/sandbox/out/result.txt`). На рабочем компьютере такое не запускать. Открытой Песочницей можно управлять командой `wsb exec`. UAC в ней выключен; настоящий UAC: `EnableLUA=1` + перезапуск внутри, затем `sandbox/uac.ps1` (кнопки нажимает человек).
- Подпись: `WINSTYLER_SIGN_THUMBPRINT` для `installer/build.ps1`. Сертификата пока нет, выпуски не подписаны.

## Языки (v0.6.0)
Весь текст интерфейса пишется по-русски и оборачивается в `L.T("…")` (с подстановками — `L.F("… {0}", x)`), в XAML — `{loc:T '…'}`
(`xmlns:loc="clr-namespace:WinStyler.Core.Localization;assembly=WinStyler.Core"`). Русская фраза — ключ; английский перевод — `src/WinStyler.Core/Localization/en.json` (встроенный ресурс).
Язык: `Appearance.Language` = auto / ru / en; auto — русский для русской Windows, иначе английский. Выбирается при запуске (`L.Init(SettingsStore.PeekLanguage())`), смена — через перезапуск (`App.Restart`, `--after <pid>`).
После добавления строк: `dotnet tools/loctool/bin/Release/net8.0/loctool.dll keys src out.json src/WinStyler.Core/Localization/en.json` — покажет, сколько переводов не хватает;
`loctool check en.json` — сверяет {0}-подстановки; `loctool wrap src` — сам оборачивает новые русские строки. Склонения — `FileOperations.Plural` (в английском 1 item / N items).

## Где остановились (2026-11-27, v0.5.0)
v0.5.0 (проверено вживую): стиль панелей — `SurfaceStyle` у Dock, строки меню и Проводника (`Core/Theming/SurfacePainter.cs`):
классика / стекло / цвет / градиент / своя картинка / размытые обои, видимость и размытие картинки, слой «читаемость», рамки (нет / акцент / свой цвет),
свечение и скругление Dock, готовые темы; страница настроек «Стиль» (`SettingsUi/StylePage.cs`).
Строка меню: виджеты (сейчас играет — GSMTC, CPU, RAM, сеть, диск) и свои кнопки + глобальные бинды (`Modules/Actions/ActionRunner.cs`, `HotkeyService`).
Проводник: «Конвертировать» (`Finder/Converter.cs`): Word/Excel/PowerPoint → PDF для печати или компактный (через COM Office), PDF → Word,
картинки → PNG/JPEG/BMP/TIFF/GIF/ICO/PDF, уменьшение, картинки → один PDF (свой мини-писатель PDF), аудио/видео — MediaTranscoder Windows.
Позже в 0.5.0: стиль «Прозрачный» (у Проводника — layered-окно, при смене режима окна переоткрываются `Finder.ReopenAll`), рамка Проводника любой толщины (оверлей `FrameBorder`),
раздел «Текст» (цвет авто/светлый/тёмный/свой, шрифт, начертание, размер; `SurfacePainter.ApplyFont`), Проводник сам подбирает светлую/тёмную палитру под фон (`ApplyWindowPalette`).
Конвертер проверен тестом на всех вариантах (Word, Excel, PowerPoint, PDF→Word, картинки, WAV→MP3/M4A/WMA). Office-сторож (`Converter.Watchdog`): на вопросы Office
(NUIDialog, #32770, bosa_sdm_*) НЕ отвечает — закрывает свой Office и сообщает (в чужом файле первая кнопка может быть «Включить содержимое»/DDE);
через 3 мин убивает только свой процесс; макросы выключены (AutomationSecurity=3, у Excel ещё EnableEvents=false), книги с листами Excel 4.0 отклоняются;
проверка с настоящим Office: `dotnet run --project tools/officetest -c Release` (Office должен быть закрыт); ключ DisableConvertPdfWarning возвращается после Quit. PowerPoint → PDF через SaveAs 32, если ExportAsFixedFormat не принят.
Не проверено руками: видео, свечение Dock.
MacMenu теперь закрывается после смены активного окна и возвращает фокус окну-владельцу (баг «Проводник уходит назад»).

v0.4.1 (проверено вживую): строка меню и Dock прячутся в полноэкранном режиме (видео F11, игры — `WindowTracker.IsForegroundFullscreen` + `ABN_FULLSCREENAPP`);
своя Корзина в Проводнике (`Places.Trash`, `Core/Platform/RecycleBin.cs` читает `\.Bin` напрямую: вернуть / удалить навсегда / очистить, из Dock тоже);
меню диска как в Проводнике + системные пункты Windows в нашем стиле (`Core/Platform/ShellContextMenu.cs`; «Отправить» не достаётся — его строит окно Проводника);
пробел на папке/диске — сводка с живым подсчётом (`QuickLookFolder.cs`); `MacDialog` вместо MessageBox; подписи дисков в «Значках» не обрезаются.

v0.4.0:
Сделан свой Проводник в стиле Finder (`Modules/Finder`): значки / список / колонки, Quick Look, панель сведений,
цветные теги (`%APPDATA%\WinStyler\tags.json`), «Недавние», размеры папок, быстрые действия (ZIP, поворот/конвертация
картинок, обои), пакетное переименование, «пружинящие» папки, анимация переходов, окно запоминает положение.
Вживую проверены: значки, список, колонки, Quick Look, размеры папок, боковая панель с тегами.
**Ещё не проверено руками:** панель сведений (Ctrl+Shift+P), меню тегов, пакетное переименование (Ctrl+Shift+R),
быстрые действия, перетаскивание / пружинящие папки, извлечение флешки, светлая тема Проводника.
Идеи дальше: вкладки, группировка по типу/дате, просмотр «Галерея», поиск по содержимому и тегам, превью в Quick Look для PDF/Office.

## Установщик (v0.7.1)
- `powershell -ExecutionPolicy Bypass -File installer\build.ps1` → `installer\out\WinStyler-Setup-<Version>.exe` (~50 МБ).
  Версия берётся из `<Version>` в WinStyler.csproj. Нужен Inno Setup 6 (`winget install JRSoftware.InnoSetup --scope user`).
- Программа публикуется self-contained (win-x64) — пользователю .NET ставить не нужно.
- Ставится без админа в `%LOCALAPPDATA%\Programs\WinStyler`, ярлык в «Пуске», запись в «Приложениях», автозапуск (галочка).
- Перед установкой/удалением установщик закрывает WinStyler так же, как `WinStyler.exe --exit` (request.txt = "exit" + событие
  WinStyler.OpenSettings), чтобы программа сама вернула панель задач. Принудительно (taskkill) — только если за 10 с не закрылась.
- Иконка: `installer\make-icon.ps1 <out.ico>` рисует src\WinStyler\WinStyler.ico.
- Удаление: настройки в %APPDATA%\WinStyler удаляются только если пользователь согласится (в тихом режиме — остаются).

## Уроки проекта
@.claude/lessons.md
