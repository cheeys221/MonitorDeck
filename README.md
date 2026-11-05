# MonitorDeck

An independent, modern multi-monitor toolkit for Windows 10/11, written from scratch in C# / WPF (.NET 8).

## Install

Run `MonitorDeckSetup.exe`. It installs just for you (no admin prompt) into
`%LocalAppData%\Programs\MonitorDeck`, adds Start menu / desktop shortcuts, and shows up in
Windows Settings › Apps › Installed apps, where you can uninstall it.

## Features

| Area | What it does |
| --- | --- |
| Hotkeys | ~45 actions bindable to any shortcut: move window to next/previous/specific monitor, span all monitors, snap to halves/quarters/thirds, center, maximize, always-on-top, transparency, minimize others, gather windows, run a program/URL, and more |
| Window management | Edge snapping to monitors and other windows, title bar buttons (prev/next monitor, span, pin), saved window layouts |
| Monitors | Resolution / refresh rate / orientation / main display, with a 15-second "keep changes?" safety undo; saved display profiles; identify monitors |
| Wallpaper | Per-monitor image, folder slideshow or color, with its own fit mode; or one image spanned across all monitors |
| Monitor fading | Dims monitors you aren't using |
| Taskbars | A taskbar on each secondary monitor showing only that monitor's windows, with clock |
| Mouse | Edge wrapping, lock cursor to a monitor, jump to next monitor |
| Share with another PC | One mouse and keyboard for two PCs on the same network: move the pointer off the edge facing the other PC to use it there, copied text comes along, and files dragged across the edge are copied to wherever you drop them. Paired with a key; everything sent is encrypted. When one PC has a newer MonitorDeck, the other offers to copy it over and update itself |
| Triggers | Run any action when a matching window opens or gets focus |
| Tray | Quick access to layouts, display profiles, fading, wallpaper |

Settings are stored in `%AppData%\MonitorDeck\settings.json`.

## Build

Needs the .NET 8 SDK.

```powershell
# run the app while developing
dotnet run --project src\MonitorDeck

# build MonitorDeckSetup.exe (self-contained, no .NET needed on the target PC)
.\build-installer.ps1
```

## Known limits

- Windows running as administrator can only be moved if MonitorDeck also runs as administrator.
- Display profiles change resolution/position/primary; they don't turn monitors on or off.
- Title bar buttons float over the title bar, so apps with custom title bars (browsers, VS Code) may want to be excluded in settings.
