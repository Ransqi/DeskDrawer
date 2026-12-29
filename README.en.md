# DeskDrawer

> Like an Android phone's home screen, DeskDrawer gathers the icons scattered across your Windows desktop into named, resizable, collapsible "drawers" — **no need to open one: just double-click an icon inside to launch it**. Each drawer is backed by a real folder on disk, and contents stay in sync both ways.

简体中文 | English

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-blue)
![.NET](https://img.shields.io/badge/.NET-10.0-purple)
![Release](https://img.shields.io/github/v/release/Ransqi/DeskDrawer)
![License](https://img.shields.io/badge/license-MIT-blue)
![Made with GLM](https://img.shields.io/badge/Made%20with-GLM%205.4-6d5ce7)

**This project was built with the [GLM 5.4](https://z.ai) large language model (Zhipu Z.ai)**: feature design, all of the C# / WPF / PowerShell code, and the automated verification scripts were written by ZCode powered by GLM 5.4.

| Drawer panel | Band-select in blank area |
|---|---|
| <img src="docs/img/panel.png" width="520" alt="Drawer panel: dark translucent, rounded corners, double-click an icon to launch it"> | <img src="docs/img/band-select.gif" width="520" alt="Drag in the blank area of a panel to band-select multiple icons"> |

| Collapsed to a small icon | Empty-drawer guide | Panel context menu |
|---|---|---|
| <img src="docs/img/collapsed.png" width="135" alt="When collapsed, a compact glass-style tile"> | <img src="docs/img/empty.png" width="200" alt="An empty drawer shows a dashed guide box"> | <img src="docs/img/menu.png" width="220" alt="Panel context menu"> |

## Download & Install

Download the zip and extract it into a folder; it contains the self-contained single-file `DeskDrawer.exe`:

| File | Notes |
|---|---|
| `DeskDrawer-<version>-win-x64.zip` | Extract and run: double-click `DeskDrawer.exe` inside — no installation and no .NET runtime needed; settings live in `%APPDATA%\DeskDrawer`, never inside the program folder |

1. Run `DeskDrawer.exe`. On first launch, a sample drawer named "常用" (Favorites) is created at the top-right corner of the primary display; if `config.json` does not exist yet, it is created under `%APPDATA%\DeskDrawer` and a tray balloon tells you where it is;
2. Drag desktop icons into the drawer — they are **moved** into the drawer's backing folder, and your desktop gets tidy again.

> Windows SmartScreen may show the "Windows protected your PC" prompt (typical for unsigned apps). Click "More info → Run anyway".

Launching the app again (or double-clicking its tray icon) opens the Settings window. When upgrading from the old `DesktopFolders` app, settings are migrated automatically from `%APPDATA%\DesktopFolders`. If you previously installed the v1.2.0 setup, simply switch to the zip build; your settings carry over.

**Uninstall**: delete the program folder. If autostart or the shell context menu is enabled, turn the corresponding switches off in the Settings window first, so no orphaned autostart entry / context-menu item is left behind; files inside drawer folders are left untouched, and user settings are kept.

## Platform Support

| Platform | Status |
|---|---|
| Windows 10 / 11 (x64) | ✅ Supported |
| macOS | ❌ **Not supported** |
| Linux | ❌ Not supported |

**Why macOS isn't supported**: this project is built on WPF + Win32 — desktop icon layering, mouse click-through, the tray icon, and registry-based autostart all rely on Windows-specific mechanisms, and WPF itself only runs on Windows. **Packaging from source is likewise Windows-only** (requires the .NET 10 SDK); this project cannot be compiled into a macOS app on macOS, and there are no cross-platform porting plans.

## Feature Overview

| What you want | How it's done |
|---|---|
| Gather many icons into one drawer | Rounded, translucent panels on the desktop; create as many as you like. **Drag** files, shortcuts, and folders from the desktop or Explorer **into a panel** to stow them |
| Named areas that can grow and shrink | Right-click the title bar to rename; drag any of the 8 edges/corners to resize freely with WYSIWYG sizing; while dragging or resizing, edges and center lines snap to other panels with visible guides (hold Alt to bypass); **collapse** into a small Android-style icon |
| Start with Windows | An "auto-start with Windows" toggle writes to the current user's startup entries; no administrator rights needed |
| Choose each drawer's storage folder | When creating a drawer, enter a name + folder (default under `Documents\Desktop Drawers\`), or bind any existing folder |
| Cover / not cover the desktop | Each panel can be either **floating overlay** or **click-through** (panel stays visible, but clicks on blank areas fall through to the desktop) |
| Launch without opening | Icons in a panel launch on double-click; single-click selects, Enter opens |
| **Filenames look and rename like the Windows desktop** | Labels are measured and wrapped with the system icon title font: breaks at spaces first (CJK breaks between characters), over-long words split between characters, at most two lines with `...` at the end of the second line. Clicking the filename of an already-selected icon opens an in-place rename box with only the base name selected (Enter commits, Esc cancels, clicking elsewhere commits; double-click still opens) |
| **List view** | Switch a panel to a compact single-column list from its menu under "View ▸ List" (small icon + filename + modification time on the right) — handy when a folder holds many items. One-click sorting by name / modification time, or drag rows to rearrange freely (saved as a custom order). Selection, band-select, in-place rename, drag in / out and dropping onto subfolders all keep working; "View ▸ Icon" returns to the icon grid with your manual placements preserved. The **view-cycle button** in the title bar (left of `⋯`) steps through icon → list → to-do in one click, no menu needed |
| **To-do view** | Create a to-do panel from the tray menu, the Settings window, the "New to-do…" entry in the shell context menu of blank areas, or the `--new-todo` command line; the list lives in `待办.md` (a Markdown task list) inside the drawer folder, kept in sync both ways; items can be checked off, edited in place, added, and reordered by dragging; the title bar shows "completed/total" progress |
| **Band-select inside panels** | Hold the left button on a panel's blank area and drag to band-select multiple icons, just like Explorer; Ctrl+A selects all, Delete batch-deletes, Enter batch-opens |
| **Customizable drag in / drag out** | A global default plus per-panel overrides: move / copy / create shortcut / ask every time (drag in) |
| **Shell context-menu integration** | Right-click a file / folder / blank desktop area → "DeskDrawer ▸" to stow files and folders into a chosen drawer, put a folder on the desktop, or show/hide all panels in one click |
| Other | Light / dark / follow-system themes, tray icon, single instance (a newly launched instance closes older ones), real-time folder sync, multi-monitor & high-DPI support, automatic restore after Explorer restarts |

## Quick Start

1. Run `DeskDrawer.exe` (see "Download & Install" above).
2. Drag desktop icons into a drawer to stow them.
3. Double-click an icon in the drawer to launch it.

## Usage

### Drawer Panels

| Action | Effect |
|---|---|
| Drag the title bar | Move the panel; within about 6px of another panel's edge / center line it snaps and shows a guide; hold Alt to bypass temporarily |
| Drag any edge / corner | Resize freely; the dragged edge also snaps to other panels' edges / center lines, with no correction on release |
| Double-click the title bar | Open the drawer's storage folder in File Explorer |
| Click `˅` in the top-right (or "Collapse" in the panel menu) | Collapse into a small glass-style tile (a preview of up to 4 icons + the name centered below) |
| Double-click the collapsed icon | Expand back to the previous size |
| Click the view-cycle button in the top-right (left of `⋯`) | Switch to the next view in one click (icon → list → to-do → icon); the button's glyph shows the view you will get (list rows / a check mark / a grid), and the tooltip names it |
| Click `⋯` in the top-right | Opens the panel menu below the button (same as right-clicking the title bar) |
| Right-click title bar / blank area | Panel menu: open in Explorer, new subfolder, paste, rename, change folder, display mode, view (icons / list / to-do), icon size, auto arrange icons, background opacity, drag behavior, collapse, settings, remove from desktop |
| F2 | Rename the drawer (renames the selected icon if one is selected) |
| Ctrl + V | Paste files from the clipboard into the folder |

Position, size, collapsed state, display mode, view (icons / list / to-do), list sort order, to-do view settings (hide completed), icon size, and background opacity are all saved automatically and restored on restart.
"Remove from desktop" only removes the panel — files in the folder are **not deleted**.

Snap rules:

- Each panel exposes 6 alignment lines: left / right edge and horizontal center, top / bottom edge and vertical center. The two axes snap independently, nearest wins (at equal distance edge-to-edge beats edge-to-center, which beats center-to-center).
- Placed end to end, the two window rectangles overlap by one 10px shadow margin so the visible gap is 10px; neither visible area nor resize grips cover the other panel.
- Guides are 1px accent-colored solid lines spanning the visible extent of both panels: same-side edge alignment draws on the visible edge, end-to-end draws in the middle of the gap, center alignment draws on the center line.
- Collapsed panels participate (they can snap and be snapped to); hidden panels do not. No overlap prevention, equal spacing, release correction, or screen-edge snapping.
- The "Align with other panels while dragging or resizing" setting can be turned off, and holding Alt bypasses it temporarily.

### Icons

| Action | Effect |
|---|---|
| Double-click | Open (programs, files, shortcuts, folders, URL shortcuts) |
| Single click | Select; Ctrl+click toggles multi-select, Shift+click range-selects, arrow keys move (Shift+arrow extends) |
| Left-click the filename of a selected icon | **Rename in place**, just like the Windows desktop: the first click on an unselected icon only selects it; clicking the selected icon's filename again opens an edit box with the base name selected (extension excluded); the edit box is as wide as the label and wraps long names onto multiple lines, centered. Enter commits, Esc cancels, clicking elsewhere commits; double-clicking the filename still opens the item |
| Hold and drag on blank area | **Band-select** (like Explorer); hold Ctrl while dragging from blank area to add to the selection |
| Click the desktop | Clears the panel's selection (just like Explorer clearing its icon selection on a desktop click); also applies when a blank-area click passes through in click-through mode |
| Ctrl + A | Select all |
| Ctrl + X | Cut all selected items (icons turn translucent, Esc cancels), just like Explorer |
| Ctrl + C | Copy all selected items to the clipboard |
| Ctrl + V | Paste clipboard files into the panel: items that were **cut** (Ctrl+X in a panel, or cut in Explorer) are **moved** in; copied ones are copied |
| Enter | Open all selected items (asks for confirmation above 10) |
| Delete | Move all selected items to the Recycle Bin (recoverable) |
| Right-click | Open (opens all selected) / Open file location / Rename / Delete N items / Properties (the last three change with single vs. multi-select) |
| Drag an icon onto another cell inside the panel | **Move it there**; the placement is remembered (dropping onto an occupied cell swaps the two). New files land on the first free cell. Icons that no longer fit when the panel gets narrower or the icons get bigger shift temporarily and return once they fit again. Tick "Auto arrange icons" in the panel menu for name order instead |
| Drag an icon onto a **subfolder icon** inside the panel | **Drop it into that subfolder** (just like Explorer; the same works when dragging in from outside. Ctrl = copy, Ctrl+Shift = create shortcut) |
| Drag to desktop or Explorer | Drags **all selected items** out of the panel together |

### List View

The panel menu's "View ▸ List" switches a panel to a compact single-column list: each row is a 20px small icon + filename (ellipsis when too long) + the local modification time shown in muted grey on the right (`yyyy/MM/dd HH:mm`, minute precision, refreshed automatically by the folder watcher when file contents change), shown in the order chosen under the "Sort" menu (by name / by modification time / custom drag order), independent of the icon size presets; "Icon size" and "Auto arrange icons" are disabled in list view. The choice is saved per panel and restored on restart.

- Click / Ctrl / Shift multi-select, band-select on blank areas, Ctrl+A, cut / copy / paste, context menu, Delete, Enter, double-click to open and clicking a filename to rename in place all work just like in icon view.
- Dragging an item onto a **subfolder row** moves it into that subfolder, both when organizing inside the panel and when dragging in from outside.
- **Sorting**: switching to list view shows two sort buttons in the title bar — the name button shows an A/Z letter glyph and the time button a clock face, sized to match; click to sort at once, click the same one again to flip ascending / descending (the ↑↓ arrow shows the current direction); the menu's "Sort ▸ By name / By modification time" does the same. Dragging an item to the insertion line between rows rearranges it freely, after which the list switches to the saved "custom" order (kept across renames); you can switch back to name / modification time sorting at any time.

### To-do View

The tray menu's "New to-do…", the "New to-do…" button in Settings under "Folders on the desktop", the "DeskDrawer ▸ New to-do…" entry in the shell context menu of a blank desktop area or a blank area in an Explorer folder, and the `--new-todo` command line all open the same dialog as "New folder…" (name + storage folder); confirming it creates a to-do panel. An existing drawer can switch in via its panel menu's "View ▸ To-do" and back out via "View ▸ Icon / List"; the choice is saved per panel. The list is a Markdown task list stored as `待办.md` in the drawer folder, one item per line: `- [ ] text` is open, `- [x] text` is completed. The file is created only when the first item is added, and in icon / list view it is just an ordinary file (double-click to open it, delete it like any file). Edit it in any editor (Notepad, VS Code, …) and the panel catches up within about 0.6 seconds; changes made in the panel are written back to the file after about 0.3 seconds (written immediately when the app closes or the view switches).

| Action | Effect |
|---|---|
| Click the checkbox at the start of a row | Check off / uncheck; selects the row |
| Click a row | Selects it (single selection) |
| Click the text of the selected row again / double-click the text / F2 / Enter | Edit in place: Enter commits and selects the next row (from the last row it jumps to the add box), Esc cancels, losing focus commits; committing empty text deletes the item |
| Type in the add box and press Enter | Appends to the end, clears the box, and keeps focus there so you can keep typing; Esc clears it and returns to the list |
| Delete / "Delete" in a row's context menu / the "×" that appears next to the folder icon on a hovered row | Deletes the selected row |
| Click the folder icon pinned at the end of a row (workspace) | Opens the folder named after the item in Explorer (it lives in the drawer folder; a missing one is created first, then opened) |
| Ctrl + Z | Undo the most recent delete or "Clear completed" |
| Hold a row and drag | Reorder: an insertion line shows the drop position, with auto-scrolling near the top / bottom edges; the order is written back to the file |
| Alt + ↑ / Alt + ↓, "Move up / Move down" in a row's context menu | Move the selected row |
| Click blank space / Esc | Clear the selection |

- Completed items get a strikethrough and turn muted, staying **in place** (they don't sink to the bottom).
- **Workspace**: every to-do item has a folder of the same name inside the drawer folder, kept in sync automatically — created with the item, renamed with it, moved to the Recycle Bin when the item is deleted (including "Clear completed"), and re-created empty by Ctrl + Z. The folder name is the item text with **Windows-illegal filename characters removed** (`\ / : * ? " < > |`, control characters, and trailing dots / spaces); an item whose text has no legal character left gets no workspace button. Loading an existing `待办.md` at startup does not mass-create folders — a missing folder is only created when its button is clicked.
- The panel menu gains two entries in to-do view: "Clear completed" and "Hide completed" (a checkable item, saved per panel).
- The title bar shows "completed/total" on the right; when collapsed, the small tile shows a check icon and the same progress instead of a file-icon preview.
- The to-do view **accepts no drag & drop at all** (a file dropped onto its folder won't even show up — easy to mistake for success); menu entries such as drag behavior, new subfolder, paste, icon size, and auto arrange icons are hidden or disabled in to-do view.
- A to-do view panel **never appears** in the shell context menu's "Move to "xx"" target list.
- In click-through mode: rows, checkboxes, the "×", the add box, and the scrollbar respond normally, while blank areas still pass through.

### Drag & Drop Rules

Drag in and drag out are both customizable: **Settings holds the global default, and each panel can override it via its own context menu under "Drag behavior ▸"**.

| Direction | Global default | Hold Ctrl | Hold Shift | Hold Ctrl + Shift |
|---|---|---|---|---|
| Drag **into** a panel | Move (default; can be changed to copy / create shortcut / ask every time) | Copy | Move | Create shortcut |
| Drag **out of** a panel | Copy (default; can be changed to move / create shortcut) | Copy | Move | Create shortcut |

- When drag-in is "ask every time", releasing the mouse pops up a menu to choose what happens this time.
- Dropping onto a **subfolder icon** inside a panel moves the items into that subfolder — both when dragging within the panel and when dragging in from the desktop or Explorer (Ctrl = copy, Ctrl+Shift = create shortcut). Organizing inside a panel never pops the "ask every time" menu; drops from outside still do, with the menu items naming that subfolder.
- When drag-out is "move" and no modifier is held, dropping onto **the desktop or a file area in Explorer** is a true move: the panel hands the files to the system with "move" as the preferred drop effect, and the target carries it out itself (just like dragging between Explorer windows — the original is moved straight away and never goes to the Recycle Bin). Only a target that ignores the preferred effect and insists on copying gets the move completed by the panel, which sends the leftover original to the Recycle Bin. Dropping onto an ordinary program window (e.g. an editor) does not delete the original.
- When drag-out is "create shortcut", dropping onto the desktop creates a shortcut; hold Ctrl / Shift before dragging to temporarily switch to copy / move.
- Modifiers always take priority over panel settings: Ctrl while dragging = copy, Shift = move, Ctrl+Shift = create shortcut.
- Dragging a URL from a browser into a panel creates a `.url` web shortcut in the folder.
- While a drag passes over a panel, the panel shows a drop hint such as "Move to "xx"".
- When dragging out a multi-selection, all selected items are dragged together.

### Shell Context Menu

After enabling "Add to context menu" in Settings (or the tray menu):

| Right-click target | Menu contents |
|---|---|
| File / desktop icon | DeskDrawer ▸ → one entry per drawer, "Move to "xx"" (follows that drawer's drag-in mode) / Show all panels / Hide all panels / DeskDrawer settings |
| Folder | DeskDrawer ▸ → one entry per drawer, "Move to "xx"" / Put this folder on the desktop / Show all panels / Hide all panels / DeskDrawer settings |
| Blank area in an Explorer folder | DeskDrawer ▸ → Put this folder on the desktop / New folder… / New to-do… / Show all panels / Hide all panels / DeskDrawer settings |
| Blank area on the desktop | DeskDrawer ▸ → New folder… / New to-do… / Show all panels / Hide all panels / DeskDrawer settings |

- The entries depend on what was right-clicked: "stow into a drawer" for a selected file or folder, "create / put on the desktop" for blank areas.
- A to-do view panel **never appears** in the shell context menu's "Move to "xx"" target list.
- Everything is written under the current user's registry (HKCU), **no administrator rights needed**; toggling takes effect immediately.
- Multi-select several files and click "Move to "xx"" to merge them into a single batch move.
- On Windows 10 the entry appears directly in the context menu; on Windows 11's new menu you must click "Show more options" (or press Shift+F10) to see it — a system limitation.

### Display Modes: Overlay vs. Click-through

In both modes panels stay **above the desktop icons and below normal windows**: they never cover the apps you're using, never appear in the taskbar or Alt + Tab, and never steal focus at launch. Panels remain visible even after Win + D "show desktop".

- **Floating overlay**: the panel is solid; desktop icons underneath are covered and can't be clicked.
- **Click-through**: the panel stays visible, but when the cursor is over the panel's **blank area**, clicks fall straight through to the desktop underneath (desktop icons under the blank area remain clickable). Icons, title bar, scrollbar, and resize handles respond normally.
  When you drag files over a panel, click-through pauses automatically so files don't accidentally land on the desktop; **holding Ctrl disables click-through everywhere on the panel** — so even in click-through mode you can start a band-select from a blank area by holding Ctrl.

New panels use the default mode from Settings; existing panels can be adjusted individually via their own context menu.

### Themes

Settings offers **Follow system / Light / Dark**. When following the system, the Settings window and all dialogs switch the moment Windows toggles its light/dark mode; the panels themselves are always dark translucent (they don't follow the theme).

| Dark | Light |
|---|---|
| <img src="docs/img/settings-dark.png" width="420" alt="Dark settings window"> | <img src="docs/img/settings-light.png" width="420" alt="Light settings window"> |

## Settings

Right-click the tray icon → Settings, or launch the app again:

- **Auto-start with Windows**: writes to `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`; no administrator rights needed. If the app moves, the path is fixed up automatically on the next launch.
- **Theme**: follow system / light / dark.
- **Add to context menu**: see "Shell Context Menu" above.
- **Drag-in mode / drag-out mode**: global defaults (each drawer can override them in its own context menu).
- **Defaults for new folders**: default folder, display mode, icon size — only affects folders created afterwards.
- **Show hidden and system files**: applies to all panels immediately.
- **Align with other panels while dragging or resizing**: magnetic snapping toggle, on by default; hold Alt to bypass temporarily.
- **Folders on the desktop**: create, new to-do, edit (rename / change folder), locate (briefly highlights the panel border), remove from desktop.

The tray menu also has "Show / hide all panels" and an "Add to context menu" quick toggle — handy for temporarily clearing the desktop or giving demos.

## Data & Configuration

| Location | Notes |
|---|---|
| `%APPDATA%\DeskDrawer\config.json` | Panel layout, settings |
| `%APPDATA%\DeskDrawer\log.txt` | Run log; check here when troubleshooting |
| `Documents\Desktop Drawers\<name>\` | Default storage location for new folders (changeable) |
| `<drawer folder>\待办.md` | The to-do panel's list (a Markdown task list, one `- [ ]` / `- [x]` per line); created only when the first item is added, editable directly in any editor |
| `<drawer folder>\<item text>\` | An item's workspace folder (created with the to-do item; synced on rename / delete / undo) |
| `HKCU\Software\Classes\…\shell\DeskDrawer` | Context-menu keys (synced with the toggle; deleted on uninstall) |

- **Config file location**: always `%APPDATA%\DeskDrawer\config.json`. On launch, a missing file is created with defaults and announced via a tray balloon; an existing file is simply read.
- **Upgrading from the old DesktopFolders**: on first run the old `%APPDATA%\DesktopFolders\config.json` is copied over automatically; no manual steps needed.
- Command-line arguments:
  - `--data-dir <dir>`: use a specific data directory.
  - `--autostart on|off`: only enable / disable autostart, then exit.
  - `--add-to <folderId> <path>`: stow a file into the given drawer (used by the context menu).
  - `--add-folder <path>`: put a folder on the desktop.
  - `--open <folderId>`: open a drawer's folder.
  - `--new-folder` / `--settings` / `--toggle-panels` / `--menu on|off`: the actions behind context-menu and tray entries.
  - `--new-todo`: create a to-do panel (used by the context menu).
  - `--exit`: ask the running instance to save settings and exit (used before uninstalling).
  - `--uninstall-cleanup`: delete the context-menu keys and autostart entries pointing at this exe (used by the uninstaller).
- Only one instance per data directory; launching again brings up the existing instance's Settings window. **Instances with different data directories never coexist either**: a newly launched instance automatically closes running older ones — instances that understand the shutdown switch exit gracefully after saving, older versions are simply terminated; the last one launched wins.
- If a folder is deleted, its panel shows "folder not found" and offers one-click recreation or rebinding; if a folder is renamed, the panel follows automatically.
- If the config file is corrupted, it is first backed up as `config.json.bad-<timestamp>` and then rebuilt, also announced via a tray balloon.

## Build & Package from Source

> ⚠️ **Windows only**. WPF projects cannot be built on macOS / Linux (see "Platform Support" above).

Requirements: Windows 10 / 11 + the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). The project has **no third-party NuGet dependencies** — clone and build.

```powershell
git clone https://github.com/Ransqi/DeskDrawer.git
cd DeskDrawer

dotnet build -c Debug                 # Debug build; output in bin\Debug\net10.0-windows\

.\build.ps1                           # Publish to .\publish\ (framework-dependent, small)
.\build.ps1 -SelfContained            # Self-contained single file, no runtime needed
.\build.ps1 -Installer                # Self-contained publish + portable & installer packages in dist\
```

Publish outputs:

| Command | Output | Target machine needs |
|---|---|---|
| `.\build.ps1` | `publish\` directory (~1 MB) | [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) installed |
| `.\build.ps1 -SelfContained` | Single-file `publish\DeskDrawer.exe` | Nothing (runtime bundled) |
| `.\build.ps1 -Installer` | `dist\DeskDrawer-<version>-win-x64.exe` (portable) + `dist\DeskDrawer-Setup-<version>-win-x64.exe` (installer) | Nothing |

- `-Installer` writes the self-contained publish to `publish\self-contained\` (avoiding the `publish\` root, which may be locked by an older running version), names outputs after the version number inside the exe, and compiles the installer with NSIS.
- Building the installer requires NSIS: by default it looks for `%LOCALAPPDATA%\DesktopFolders-build\nsis-3.10\nsis-3.10\makensis.exe`, and downloads it automatically when missing (SourceForge; if unreachable it falls back to the official NSIS-Tool binary package on NuGet). You can also point at an existing makensis.exe with `-NsisPath <path>`.
- Installer silent install / uninstall: `DeskDrawer-Setup-<version>-win-x64.exe /S /D=<dir>` and `Uninstall.exe /S` (`/D=` must be the last argument and unquoted).
- ⚠️ Publishing without arguments outputs to the `publish\` root; if an older version is still running there (files locked), the publish fails — quit the running old version first.

To make a zip yourself:

```powershell
Compress-Archive -Path publish\self-contained\DeskDrawer.exe -DestinationPath DeskDrawer-win-x64.zip
```

## Automated Verification

`tools\verify.ps1` launches a test instance with its own data directory (your real settings are untouched) and checks, item by item: desktop layering, click-through, folder sync, double-click launch, rename, **in-place rename by clicking a filename**, delete, collapse, context menu, drag-resize, **magnetic snapping, band-select, drag modes, shell context-menu integration, icon placement, list view, to-do view, to-do workspaces, the view-cycle button, per-target context menu, theme switching**, the Settings window, single instance (including the new instance closing older ones), and the autostart entry; it writes screenshots to `tools\out\`.

The pure geometry behind magnetic snapping has its own check, `tools\snapcheck.cs` (`dotnet run --file tools\snapcheck.cs`, run by `tools\test.sh` right after the build): without opening any window it verifies snap positions, guide coordinates, and tie-breaking rules. The `snap` test in `verify.ps1` covers the settings toggle, drag / resize snapping, guide-window properties, and the temporary Alt bypass.

Windows-native filename wrapping is checked by `tools\labelcheck.cs` (`dotnet run --file tools\labelcheck.cs`, also run by `tools\test.sh`): it uses the total line count from GDI `DrawText` as the baseline to verify break positions, two-line truncation, and the ellipsis. The `labelrename` test in `verify.ps1` uses real mouse and keyboard input to cover clicking a filename to rename in place (first click only selects, Enter commits and keeps the extension, Esc cancels, focus loss commits, double-clicking a selected filename still opens it).

List view is checked by the `listview` test in `verify.ps1`: switching via the menu "View ▸ List" and saving, single-column row ordering (folders first), the modification-time column (a fixed timestamp is checked to show in local time), in-place rename, double-click launch, dragging onto a subfolder row, persistence across restart, and returning to the icon grid. When the desktop has no free spot and panels are covered by other windows, the real mouse steps are skipped and the test falls back to presetting the view in the config to verify list-view startup rendering, ordering, modification times, selection, and config read-back.

The view-cycle button is checked by the `viewbutton` test in `verify.ps1`: the button sits left of `⋯` and is vertically aligned with it, three clicks cycle icon → list → to-do → icon with each step written to the config, every view renders correctly (single-column list rows / to-do check boxes and the add box / the icon grid), and in list view the sort buttons sit left of the cycle button (shifted left to make room). Real mouse clicks at the panel's current position are preferred; when the button is covered by another window the test falls back to a UIA Invoke (the log notes that the real-mouse path was not covered for that step).

The to-do list's parsing, serialization, and read/write sync rules are pure logic and get their own check, `tools\todocheck.cs` (`dotnet run --file tools\todocheck.cs`, run by `tools\test.sh` right after the build): without opening any window it verifies list parsing, serialization, and the read/write sync rules.

The to-do view is checked by the `todo` test in `verify.ps1`: startup rendering and row order preset via the config, the "completed/total" progress in the title bar, checking items off writes back to the file, syncing external edits, persistence across restart, `待办.md` appearing as a file after switching back to icon view, adding / in-place editing / delete with undo / drag-to-reorder / clear completed / view switching (real mouse and keyboard), and the `--new-todo` entry point. Workspace folders syncing with add / rename (moved, contents kept) / delete (Recycle Bin) / undo (re-created) is covered in the same test; clicking a workspace button opens an Explorer window (closed right after). When the desktop has no free spot or the panel is covered, the real mouse steps are skipped automatically.

```powershell
dotnet build -c Debug                 # build first
powershell -NoProfile -ExecutionPolicy Bypass -File tools\verify.ps1                       # all tests
powershell -NoProfile -ExecutionPolicy Bypass -File tools\verify.ps1 -Tests zorder,hit     # selected tests
```

`tools\verify-package.ps1` verifies the dist outputs: portable launch/exit, installer silent install/uninstall (all inside temp directories and temp data directories).

The mouse- and keyboard-related tests inject **real input**: before every click the script confirms the cursor really landed on the target and that the target is the test panel, and before sending keys it confirms the target window is foreground; otherwise it skips — never blind-clicking. Tests move the test panels to free areas of the desktop to avoid interfering with the windows you're using. A `SKIP` caused by occlusion is normal. Please don't touch the mouse or keyboard while tests run. Any autostart entries and context-menu registry keys the tests write are restored/deleted at the end.

## Manual Acceptance Checklist (real-environment items not covered by automation)

These involve real Explorer drag & drop and the shell context menu; after installing a new build, walk through them by hand:

1. **Real drag-in**: drag a file from Explorer into a panel —
   - Default (panel drag-in mode = move): the file should move from the Explorer folder into the drawer folder;
   - Ctrl while dragging in: copy (both sides); Shift: move; Ctrl+Shift: a shortcut is created in the drawer;
   - Set the panel's drag-in mode to "ask every time", then drag in: releasing the mouse should pop up a "Move to / Copy to / Create shortcut in" menu;
   - Drag a URL from a browser into a panel: a `.url` shortcut should appear in the folder.
2. **Real drag-out**: set the panel's drag-out mode to "move", then drag an icon from the panel onto the desktop or a file area in an Explorer window — the file should disappear from the drawer folder and appear at the destination (the original is moved straight away and never goes to the Recycle Bin; when dragging a folder across drives, the system progress dialog should say "Moving" rather than "Copying"); Ctrl while dragging out leaves both sides; dropping onto an ordinary program window (e.g. Notepad) must not delete the original.
   Set drag-out mode to "create shortcut" and drop onto the desktop: a shortcut should be created.
3. **Shell context menu**: right-click a file / folder / blank desktop area / blank area in an Explorer folder, confirm the "DeskDrawer ▸" submenu appears, and try each entry (multi-select a few files and try "Move to "xx""; right-click a folder's blank area and try "Put this folder on the desktop"). On Windows 11, click "Show more options" first.
4. **Installer**: double-click to install → launch → uninstall from Control Panel → confirm the context-menu and autostart entries are removed and the drawer folders and user settings (`%APPDATA%\DeskDrawer`) are kept.
5. **Themes**: toggle Windows light/dark mode in Windows Settings; the Settings window should follow (panels stay dark translucent).
6. **Snap feel**: slow-dragging across an alignment line should feel natural (snap and break away); guide appear/disappear timing; holding Alt fully disables snapping; resizing snaps and never shrinks back on release; collapsed and click-through panels work as snap targets; dragging to a secondary monitor with a different scale; the settings toggle takes effect immediately; the Settings window still shows all four bottom buttons.

## Directory Structure

```
├── App.xaml / App.xaml.cs     WPF application entry point
├── AppHost.cs                 Startup orchestration: single instance, request queue, tray, first-run sample, panel creation
├── Models/                    Config models (Config.cs, ItemEntry.cs)
├── Services/
│   ├── DesktopLayer.cs        Desktop layering: panels are always clamped just above the desktop icons
│   ├── ConfigService.cs       Config read/write, data directory resolution (incl. legacy migration)
│   ├── FolderWatcher.cs       Real-time folder sync (debounced)
│   ├── FileOperations.cs      Copy / move / shortcut creation for drag & drop and paste
│   ├── IconService.cs         System icon cache
│   ├── IconLabelLayout.cs     Windows-desktop filename wrapping (GDI measuring, two-line ellipsis)
│   ├── AutoStartService.cs    Autostart with Windows
│   ├── ThemeService.cs        Light / dark / follow-system themes
│   ├── WindowTheme.cs         Dark window title bars (DWM)
│   ├── ContextMenuService.cs  Writing and cleaning up the shell context menu (HKCU)
│   ├── RequestQueue.cs        Command-line request queue (second instance → main instance)
│   ├── SnapEngine.cs          Pure geometry for magnetic snapping (snap positions and guides)
│   ├── TodoStore.cs           to-do list (待办.md): parsing, atomic saving, sync
│   └── NativeMethods.cs       Win32 interop
├── Views/                     Panel windows (incl. band-select Selection and snap parts), guide overlay, Settings window, dialogs
├── Themes/                    Controls.xaml control styles + Light/Dark theme colors
├── installer/DeskDrawer.nsi   NSIS install script
└── tools/                     Icon generation, automated verification scripts (verify.ps1 / verify-package.ps1 / snapcheck.cs / labelcheck.cs)
```

## Known Limitations

- System icons that aren't on the filesystem — "This PC", "Recycle Bin", etc. — can't be dragged into panels directly (they aren't files); create a desktop shortcut first if you need them.
- Renaming a drawer only changes the display name, not the folder name on disk.
- With hundreds or thousands of files in one folder, icon loading takes a moment.
- On Windows 11's new context menu you must click "Show more options" to see "DeskDrawer" — a system limitation (visible directly on Windows 10).
- The glass look of the collapsed tile is simulated (translucent tint + highlights), not a real backdrop blur: the panels are layered transparent windows, which Windows' acrylic blur does not apply to.
- Dark / light themes apply only to the Settings window, dialogs, and context menus; the drawer panels on the desktop are always dark translucent.
- The context menu is written to the current user's registry (HKCU); other users' context menus on the same system are unaffected.
- Uninstalling does **not** delete files in drawer folders or user settings (`%APPDATA%\DeskDrawer`); delete them manually if you want a full cleanup.
- A to-do panel is stored in the config as `"viewMode": "Todo"`; older versions (v1.7.1 and earlier) don't recognize this value, so installing an older version treats the config as corrupted (it is first backed up as `config.json.bad-<timestamp>` and then rebuilt). Before downgrading, switch to-do panels back to icon / list view, or back up your `config.json`.

## Implementation Notes

C# + WPF (.NET 10); the tray uses WinForms' `NotifyIcon`. No other dependencies.

The most essential piece is **desktop layering**: panels are borderless layered windows that are turned into tool windows after startup (no taskbar / Alt + Tab entry, and no hidden owner). The program finds the window hosting the desktop icons (the `Progman` or `WorkerW` that contains `SHELLDLL_DefView`) and, in `WM_WINDOWPOSCHANGING`, always clamps the panel's z-order insertion to exactly one position above it — click-activation, `SetForegroundWindow`, and Win + D cannot push panels above other windows or below the desktop; a foreground-switch hook and a 250 ms poll restore the panels if the desktop window gets raised. This idea was inspired by [Rainmeter](https://github.com/rainmeter/rainmeter).

"Click-through" is implemented by adding / removing `WS_EX_TRANSPARENT` on demand: when the cursor is over an icon, title bar, scrollbar, or resize handle the panel receives the mouse; over blank areas it is transparent to the mouse; holding Ctrl forces the panel to receive (so band-select works even in click-through mode).

**Drag & drop between panels** uses real OLE drag & drop: when dragging out, the panel hands the selected files to the system as a `FileDrop`, together with a preferred drop effect (`Preferred DropEffect`, the same format Explorer's own drag source writes) chosen from the drag-out mode and the modifier keys; if they land on another panel, that panel processes them with its own drag-in mode; if they land on Explorer / the desktop, the target performs the copy, move, or shortcut itself according to the preferred effect, and only a target that ignores the preferred effect and insists on copying gets the move completed by the panel (the original goes to the Recycle Bin). Inside a panel, pressing an icon grabs mouse capture to the list, preventing WPF ListBox's "hover-selects-while-dragging" from changing the selection along the way.

**Second instance & context menu**: only one instance per data directory; context-menu commands (`--add-to` etc.) are written by the second process into a request queue (json files under `queue\`) and it exits immediately; the main instance waits 600 ms after the signal (to merge Explorer's one batch call for a multi-selection) and then processes everything together. Instances with different data directories never coexist: every instance registers a pid-named shutdown-switch event, and a newly launched instance signals the switches of all older instances (those that receive it exit gracefully after saving), while older versions without the switch are terminated — so two instances can never fight over the desktop layering and starve each other's debounced config saves.

## Acknowledgements

- **[GLM 5.4](https://z.ai) (Zhipu Z.ai)** — this project, including this README, was built by ZCode powered by the GLM 5.4 large language model.
- [Rainmeter](https://github.com/rainmeter/rainmeter) — the reference for the desktop-layer clamping idea.

## License

This project is open source under the [MIT license](LICENSE): anyone may freely use, copy, modify, and distribute it (including commercially), with the sole requirement of keeping the original copyright and license notice. The software is provided "as is", without warranty of any kind.

**About Rainmeter**: this project only borrowed the **idea** of how [Rainmeter](https://github.com/rainmeter/rainmeter) (GPL v2) handles desktop layering — the implementation is independently written C# code using only publicly documented Win32 APIs, with none of its source copied. Under copyright law's "expression is protected, ideas are not" principle, this does not constitute a derivative work in the GPL sense, so this project is free to choose its own license.
