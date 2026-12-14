# WinStyler

**macOS-style Dock, menu bar, Finder, Start and Spotlight for Windows 10/11.**

WinStyler hides the Windows taskbar and gives you a glassy Dock with springy animations, a menu bar with widgets, its own Finder-like file manager, a Spotlight-style search and a redesigned Start menu. Free, runs without admin rights, no .NET install needed.

[⬇️ Download the latest release](https://github.com/IlushaBabajka228/WinStyler/releases/latest) · [Описание на русском](#по-русски)

---

## ✨ Features

### 🚢 Dock
- Real glass (acrylic / HostBackdrop) with a soft outline and highlight
- Drag any icon in the Dock — neighbours slide apart on a spring and the icon gently settles into place
- Running apps, pinned apps, folders and the Trash (the Trash can be hidden)
- Several windows of one app? You get a window picker with **live thumbnails**
- Auto-hide with an adjustable delay; hides in fullscreen videos and games, or slides out over them if you want
- Glow, corner radius and any style you like (see **Styles** below)

### 🍏 Menu bar
- Clock (24h or 12h), volume, Wi-Fi, Bluetooth, calendar and running apps — each with its own macOS-style flyout
- Widgets: **Now Playing** (music/video controls), CPU, RAM, network and disk
- Your own buttons and **global hotkeys**: run a program, open a site or a folder, run a command
- Auto-hide, and it hides itself in fullscreen apps

### 📁 Finder (its own file manager)
- Icons / list / columns views, smooth transitions, path bar, remembers the window position
- **Quick Look** — press Space to preview a file; on a folder or a drive you get a live size summary
- Colour tags, "Recents", folder sizes, info panel, batch rename, spring-loaded folders, drag image while dragging
- Its own Trash: restore, delete forever, empty
- Disk menu and Windows context-menu items, restyled to match
- **Archives**: open ZIP files like folders, add, rename, delete and extract files inside; 7z, RAR and TAR open read-only
- **Quick actions**: ZIP, rotate or convert images, set as wallpaper
- **Converter**: Word/Excel/PowerPoint → PDF (print or compact), PDF → Word, images → PNG/JPEG/BMP/TIFF/GIF/ICO/PDF, many images → one PDF, audio/video conversion
- Opens instead of Windows Explorer: from the Dock, with **Win+E** (can be turned off), and when other apps ask to "Show in folder"

### 🚀 Start menu
- Press **Win** and you get the WinStyler Start (Win+… shortcuts keep working)
- Home / Groups / All apps tabs, widgets (system, quick actions, groups)
- Groups are set up automatically by app type — add **any** program to a group, no pinning needed
- Compact menu or **fullscreen** view, adjustable transparency

### 🔍 Spotlight search (Alt+Space)
- Finds apps, settings, files (via the Windows index) and **any .exe on your disk** — Program Files, Steam and game folders included
- Built-in calculator
- Typed in the wrong keyboard layout? It fixes `ghbdtn` → `привет` for you

### 🧹 Disk cleanup
- Temp files, Recycle Bin, browser caches (passwords and tabs stay), app caches (Discord, Steam, Teams, VS Code…), crash dumps, thumbnail and shader caches
- Shows how much space you get back before deleting anything
- Spotify cache is a separate, unchecked item — it contains your downloaded music

### ⚡ Windows Optimizer
- Remove apps you don't use: Copilot, Skype, Xbox, Bing apps, trial software — one by one or several at once
- Turn off optional Windows features, background services and startup apps; each item says what will stop working
- Light Mode profiles and recommendations for slower PCs — you see the list first, only checked items are applied
- History with undo, plus Windows restore points. Deleted files and regular programs can't be brought back
- Windows security, updates, Edge and system components are protected. Admin rights are requested only when a change needs them

### 🎨 Styles
For the Dock, the menu bar and Finder separately:
- Classic, glass, transparent, solid colour, gradient, your own picture or **blurred wallpaper**
- Borders (none / accent / any colour, any thickness), readability layer, text colour, font, weight and size
- Ready-made themes, light and dark mode; Finder picks a light or dark palette to match the background

### 🎮 Small things that matter
- Steam notifications sit at the bottom of the screen instead of floating where the hidden taskbar used to be
- Middle-click auto-scroll, thicker scrollbars
- macOS-style menus and dialogs everywhere
- Russian and English interface (auto-detected, switchable in Settings → Language)
- Run `WinStyler.exe` again to open Settings

---

## 📦 Install

1. Download **WinStyler-Setup-….exe** from [Releases](https://github.com/IlushaBabajka228/WinStyler/releases/latest).
2. Run it. If Windows shows "Windows protected your PC", click **More info → Run anyway** (the file isn't signed with a paid certificate).
3. "Next" → "Install". WinStyler starts on its own. Updates install the same way — over the old version.

Windows asks for administrator permission once, during setup: WinStyler is installed to Program Files so that other programs can't tamper with it. WinStyler itself runs without admin rights. No .NET needed. Requires Windows 10 (2004+) or Windows 11, 64-bit.
Upgrading from 0.11 or earlier: the old copy is removed automatically, your settings stay.
To uninstall: Settings → Apps → WinStyler — your taskbar comes back.

## ⌨️ Shortcuts

| Keys | What it does |
|---|---|
| **Win** | WinStyler Start |
| **Alt+Space** | Spotlight search |
| **Win+E** | WinStyler Finder |
| **Space** (in Finder) | Quick Look |
| **Ctrl+Shift+P** (in Finder) | Info panel |
| **Ctrl+Shift+R** (in Finder) | Batch rename |

Command line: `WinStyler.exe --settings`, `--finder [folder]`, `--start`, `--spotlight`, `--exit`.

## 🛠 Build from source

Needs the .NET 8 SDK on Windows.

```
dotnet build WinStyler.sln -c Release
dotnet publish src/WinStyler/WinStyler.csproj -c Release -o app --self-contained false
app\WinStyler.exe
```

Installer: `powershell -ExecutionPolicy Bypass -File installer\build.ps1` (needs Inno Setup 6 and Visual Studio Build Tools with C++ for the native admin helper).

Optimizer changes that need admin rights only work in the installed copy: the helper refuses to run from a folder that regular programs can write to.

Made with WPF and .NET 8.

---

## По-русски

**Dock, строка меню, Finder, «Пуск» и Spotlight в стиле macOS для Windows 10/11.**

WinStyler прячет панель задач Windows и ставит вместо неё стеклянный Dock с пружинистыми анимациями, строку меню с виджетами, свой Проводник в стиле Finder, поиск как Spotlight и новый «Пуск». Бесплатно, без прав администратора, .NET ставить не нужно.

[⬇️ Скачать последнюю версию](https://github.com/IlushaBabajka228/WinStyler/releases/latest)

### Что умеет
- **Dock** — настоящее стекло, перетаскивание иконок на пружинах, выбор окна с живыми миниатюрами, Корзина (можно убрать), автоскрытие с задержкой, работает и в полноэкранных программах.
- **Строка меню** — часы (24/12 ч), звук, Wi-Fi, Bluetooth, календарь, программы; виджеты «Сейчас играет», CPU, RAM, сеть, диск; свои кнопки и глобальные бинды; автоскрытие.
- **Проводник в стиле Finder** — значки / список / колонки, Quick Look по пробелу, цветные теги, «Недавние», размеры папок, пакетное переименование, своя Корзина, быстрые действия и **конвертер** (Office → PDF, PDF → Word, картинки в любые форматы и в один PDF, аудио и видео). Открывается по Win+E и вместо Проводника Windows из других программ.
- **«Пуск»** — по клавише Win: вкладки, виджеты, автоматические группы (в группу можно добавить любую программу), компактный вид или во весь экран, прозрачность.
- **Поиск (Alt+Space)** — программы, настройки, файлы, любой exe на диске (и игры в Steam), калькулятор, исправляет раскладку: `ghbdtn` → `привет`.
- **Очистка диска** — временные файлы, кэши браузеров и программ, дампы ошибок; сначала показывает, сколько освободится. Кэш Spotify отдельно и выключен — там скачанная музыка.
- **Стили** — классика, стекло, прозрачный, цвет, градиент, своя картинка, размытые обои; рамки, шрифты, готовые темы, светлая и тёмная тема.
- **Мелочи** — уведомления Steam опускаются к низу экрана, а не висят там, где была панель задач, автопрокрутка колесом, меню и диалоги в стиле macOS, русский и английский интерфейс.

### Как установить
1. Скачайте **WinStyler-Setup-….exe** в разделе [Releases](https://github.com/IlushaBabajka228/WinStyler/releases/latest).
2. Запустите. Если Windows покажет «Windows защитила ваш компьютер» — нажмите **Подробнее → Выполнить в любом случае** (файл не подписан платным сертификатом).
3. «Далее» → «Установить». WinStyler запустится сам. Обновление ставится так же — поверх старой версии.

При установке Windows один раз спросит права администратора: программа ставится в Program Files, чтобы её файлы не могли подменить другие программы. Сам WinStyler работает без прав администратора. .NET ставить не нужно. Требуется Windows 10 (2004+) или Windows 11, 64-бит.
Переход с 0.11 и старше: старая копия удалится сама, настройки останутся.
Удалить: Параметры → Приложения → WinStyler — панель задач вернётся.
