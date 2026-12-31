![Buckoff: uninstall Windows apps and clear what they leave behind](docs/banner.svg)

Buckoff runs an app's own uninstaller, then shows you the folders, registry keys, services and other bits it left behind. You tick what goes.

> [!WARNING]
> **Early version.** Buckoff can remove files and Windows settings. Removing and restoring every kind of setting listed below, and removing a Microsoft Store app, has been tested with made-up apps, partly in Windows Sandbox. It hasn't been tested much with real apps yet, so try it on something unimportant first.

> [!CAUTION]
> **Kaspersky flags Buckoff.** During testing, Kaspersky Premium detected a development build as `PDM:Exploit.Win32.Generic.nblk`, "suspicious activity characteristic of malware". This is a generic label for how a program behaves, and we believe it's a false alarm: Buckoff had just asked for admin rights to remove a service, firewall rules and a startup entry. Buckoff isn't code signed yet, and other antivirus programs may react the same way. Kaspersky can stop Buckoff partway through a removal and may offer to restart your PC, so save your work first. The full source is here if you'd like to check it before running it.

## What it does

- **Lists your apps**, including Microsoft Store apps, with version, install date and size where Windows records it. Search by name or publisher, and sort by any column.
- **Uninstalls** using the app's own uninstaller, or Windows itself for Store apps, then checks that the app is really gone.
- **Finds leftovers** and tells you why each one is listed.
- **Removes only what you tick.** Nothing is ticked for you.
- **Restores settings** it removed, from the Backups button.

## What it looks for

| Leftover | How it's matched | How to get it back |
|---|---|---|
| Folders | The app's install record, or its exact name | Recycle Bin |
| Shortcuts | The app's exact name | Recycle Bin |
| Registry keys | The app's exact name | Backups |
| Startup entries | Runs a program in the app's folder | Backups |
| Scheduled tasks | Runs a program in the app's folder | Backups |
| Services | Runs a program in the app's folder | Backups, then restart Windows |
| Firewall rules | Applies to a program in the app's folder | Backups, then restart Windows |

To restore settings, click **Backups**, then **Restore**. The button appears once you have a backup. Restoring overwrites any of those settings that changed since. Backups are saved in `%LOCALAPPDATA%\Buckoff\Backups`, each with a note on restoring it by hand.

### Microsoft Store apps

Windows removes these itself and **permanently deletes what the app saved on your PC**, such as notes and sign-ins. Buckoff can't back that up, so it warns you first. It doesn't look for leftovers afterwards, because a matching name could belong to part of Windows. The Microsoft Store, App Installer and Windows Security aren't listed because they're hard to get back.

## How it avoids removing the wrong thing

- Anything another installed app still uses is skipped, and so are Windows' own folders.
- It scans again right before removing, and stops if the app has been reinstalled.
- Settings are only removed once their backup exists.
- Drivers are never listed, because removing the wrong one can stop Windows from starting.

It would rather miss a leftover than list something that isn't one. **Do check the list, though:** leftovers can include your saves, settings and files.

## Build and install

You need Windows and the [.NET 11 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet publish
powershell -ExecutionPolicy Bypass -File dist\setup.ps1
```

Setup asks for admin rights once, installs to Program Files and adds a Start menu shortcut. To remove Buckoff, uninstall it like any other app.

## Development

```powershell
dotnet run              # start the app
dotnet run -- --check   # run the self-checks
dotnet run -- --scan    # list what would match for every installed app; changes nothing
```

| File | Job |
|---|---|
| `InstalledApps.cs` | Reads the list of installed apps |
| `Uninstaller.cs` | Runs an app's uninstaller and waits for it |
| `Leftovers.cs` | Finds what was left behind |
| `StoreApps.cs` | Lists and removes Microsoft Store apps |
| `Remover.cs` | Backs up, removes and restores what you ticked |
| `Motion.cs` | Animations |
| `MainWindow.xaml` | The window and its styling |

## Not supported yet

- Sizes for Microsoft Store apps
- Drivers, file associations and COM entries
- Watching an install to record what it adds

## Licence

Copyright (C) 2026 realhenners. Buckoff is free software under the [GNU General Public License, version 3](LICENSE). You can use, share and change it, but if you distribute it or a modified version, you must provide the source under the same licence. It comes with no warranty.
