![Buckoff: uninstall Windows apps and clear what they leave behind](docs/banner.svg)

Buckoff runs an app's own uninstaller, then shows you the folders, registry keys, services and other bits it left behind. You tick what goes.

### [Download Buckoff for Windows](https://github.com/realhenners/Buckoff/releases/latest)

For 64-bit Windows. It's free, and nothing else needs installing first.

> [!WARNING]
> **Early version.** Buckoff can remove files and Windows settings. Removing and restoring every kind of setting listed below, and removing a Microsoft Store app, has been tested in Windows Sandbox, and GitHub repeats most of those tests with fake apps before each release. Only a few real apps have been tested from start to finish, so try it on something unimportant first.

> [!CAUTION]
> **Kaspersky flags Buckoff.** During testing, Kaspersky Premium detected a development build as `PDM:Exploit.Win32.Generic.nblk`, "suspicious activity characteristic of malware". This is a generic label for how a program behaves, and we believe it's a false alarm: Buckoff had just asked for admin rights to remove a service, firewall rules and a startup entry. It happened again with a later build, and that time Kaspersky's report showed it blocking PowerShell, which Buckoff used to remove firewall rules. From version 1.5.0, Buckoff asks the firewall directly instead. Kaspersky didn't react when we removed a firewall rule that way, but that was one test on one PC. Buckoff isn't code signed yet, and other antivirus programs may react the same way. Kaspersky can stop Buckoff partway through a removal and may offer to restart your PC, so save your work first. The full source is here if you'd like to check it before running it.

## What it does

- **Lists your apps**, including Microsoft Store apps, with version, install date and size. Sizes marked ~ are worked out by Buckoff, because Windows didn't record them. Search, sort by any column, or click the number of apps to filter the list.
- **Uninstalls** using the app's own uninstaller, or Windows itself for Store apps, then checks that the app is really gone.
- **Uninstalls several apps in a row**, quietly if they support it. Select them with Ctrl or Shift.
- **Clears broken entries**: apps still listed after their files are gone.
- **Force uninstalls** apps whose uninstaller is missing or broken, from the right-click menu. You see everything it found first.
- **Handles Steam and Epic games.** Steam removes its own. For Epic games, Buckoff opens the launcher and notices when the game is gone.
- **Finds leftovers** and tells you why each one is listed.
- **Watches an install** and remembers what appeared, so it can list what's still there when you uninstall the app.
- **Finds old leftovers** from apps you removed before you had Buckoff.
- **Shows what starts with Windows**, and turns it on or off the way Task Manager does.
- **Lists browser extensions** from Chrome, Edge, Brave, Vivaldi, Opera and Firefox, and takes you to the page that removes them.
- **Finds an app by its window.** Drag the crosshair onto the window and let go.
- **Removes only what you tick.** Nothing is ticked for you.
- **Puts back** the files and settings it removed, from Backups in the menu.

## What it looks for

| Leftover | How it's matched | How to get it back |
|---|---|---|
| Folders | The app's install record, its exact name, or a watched install | Backups, while it's still in the Recycle Bin |
| Shortcuts | The app's exact name, the game they start, or a watched install | Backups, while it's still in the Recycle Bin |
| Registry keys | The app's exact name, or a watched install | Backups |
| File associations | Open files with a program in the app's folder, and nothing else | Backups |
| COM entries | Load a program from the app's folder | Backups |
| Startup entries | Runs a program in the app's folder | Backups |
| Scheduled tasks | Runs a program in the app's folder | Backups |
| Services | Runs a program in the app's folder | Backups, then restart Windows |
| Firewall rules | Applies to a program in the app's folder | Backups, then restart Windows |

To put things back, open **Menu**, then **Backups**, open one to see everything in it, and click **Restore**. Restoring overwrites any of those settings that changed since, but never replaces a file. Files can only come back until you empty the Recycle Bin. Backups are saved in `%LOCALAPPDATA%\Buckoff\Backups`, each with a note on restoring it by hand.

### Watching an install

Choose **Menu**, then **Watch an install**, and pick a setup file. Install the app as usual with Buckoff open, then choose **Done**. Buckoff compares the PC before and after, and remembers the new folders, shortcuts and registry keys. When you uninstall the app, whatever is still there joins the leftovers list.

- Other programs can add things at the same moment, so these are marked "Appeared while the app was being installed". Check them before you tick them.
- It looks at the usual places for programs and their data, two folders deep. Loose files, and changes inside folders that were already there, aren't recorded.
- If setup restarts Windows or you close Buckoff before choosing Done, nothing is recorded.
- The record stays on your PC, in `%LOCALAPPDATA%\Buckoff\Watched.json`.

### Old leftovers

**Menu**, then **Old leftovers**, looks for shortcuts, services, file associations and other settings that start a program whose whole folder is gone. It then looks for anything else that app left. An app that left only a folder behind isn't found, because nothing proves that the folder is unused.

### Microsoft Store apps

Windows removes these itself and **permanently deletes what the app saved on your PC**, such as notes and sign-ins. Buckoff can't back that up, so it warns you first. It doesn't look for leftovers afterwards, because a matching name could belong to part of Windows. The Microsoft Store, App Installer and Windows Security aren't listed because they're hard to get back.

## How it avoids removing the wrong thing

- Anything another installed app still uses is skipped, and so are Windows' own folders.
- It scans again right before removing, and stops if the app has been reinstalled.
- Extensions are removed by the browser, not by Buckoff, so the browser's own records stay right.
- Settings are only removed once their backup exists.
- Menus and link types that every app shares, such as the right-click menu for folders, are never listed.
- Force uninstall refuses apps with a driver in their folder. It isn't offered for Windows Installer apps, which keep records of their own.
- Drivers are never listed, because removing the wrong one can stop Windows from starting.

It would rather miss a leftover than list something that isn't one. **Do check the list, though:** leftovers can include your saves, settings and files.

## Install

1. [Download **Buckoff-Setup**](https://github.com/realhenners/Buckoff/releases/latest) and open it.
2. Approve the Windows prompt and click **Install**.

It goes in Program Files, with a Start menu shortcut. To remove Buckoff, uninstall it like any other app. Your backups are kept.

To try it without installing, download the **portable** zip instead, extract it and open `Buckoff.exe`.

Windows may warn you that the publisher is unknown, because Buckoff isn't code signed yet.

### Updates

Buckoff asks whether it may look for updates, and never checks before you say yes. If you do, it asks GitHub for the newest version at most once a day. Nothing about you or your apps is sent. You can also check from the menu.

When there's a new version, click **Update**. Buckoff downloads the installer from this page's releases, Windows asks for permission, and Buckoff opens again when it's done. The portable copy links you to the download instead.

See the [changelog](CHANGELOG.md) for what's new.

## Build it yourself

You need Windows and the [.NET 11 SDK](https://dotnet.microsoft.com/download).

```powershell
powershell -ExecutionPolicy Bypass -File package.ps1
```

This puts the installer and the portable zip in `dist`.

## Development

```powershell
dotnet run              # start the app
dotnet run -- --check   # run the self-checks
dotnet run -- --scan    # list what would match for every installed app; changes nothing
dotnet run -- --old     # list old leftovers, startup apps and browser extensions; changes nothing
```

`tests\click.ps1` clicks through a real copy of Buckoff. On your own PC it only does the parts that need no admin rights, using fake apps that it removes afterwards. Close Buckoff first, and don't use the PC until it's done:

```powershell
powershell -STA -ExecutionPolicy Bypass -File tests\click.ps1 (Get-Item bin\Debug\*\Buckoff.exe).FullName
```

| File | Job |
|---|---|
| `InstalledApps.cs` | Reads the list of installed apps |
| `Uninstaller.cs` | Runs an app's uninstaller and waits for it |
| `Leftovers.cs` | Finds what was left behind |
| `Watch.cs` | Records what an install adds |
| `StoreApps.cs` | Lists and removes Microsoft Store apps |
| `Remover.cs` | Backs up, removes and restores what you ticked |
| `Startup.cs` | Lists what starts with Windows and switches it on or off |
| `Extensions.cs` | Lists browser extensions |
| `Pointer.cs` | Finds the program behind a window |
| `Sizes.cs` | Works out sizes Windows doesn't record |
| `InUse.cs` | Finds which programs have files open |
| `Settings.cs` | Remembers the window's size, sorting and update choice |
| `Updates.cs` | Finds and downloads updates |
| `Motion.cs` | Animations |
| `MainWindow.xaml` | The window and its styling |
| `TitleBar.xaml` | The window buttons, shared with the installer |
| `tests/` | Click through the real window with fake apps. GitHub runs these on every change |
| `installer/` | The installer and Buckoff's own uninstaller |
| `package.ps1` | Builds everything a release needs. Kaspersky may block it, so GitHub runs it for releases |

### Making a release

1. Set the version in `Buckoff.csproj`, then push a tag such as `v1.3.0`. GitHub builds and tests the installer, then drafts a release.
2. Download its `Buckoff-Setup` file and test it.
3. Publish the draft.

## Not supported yet

- Drivers
- Force uninstalling Windows Installer (MSI) apps
- Scheduled tasks and services in the startup list

## Licence

Copyright (C) 2026 realhenners. Buckoff is free software under the [GNU General Public License, version 3](LICENSE). You can use, share and change it, but if you distribute it or a modified version, you must provide the source under the same licence. It comes with no warranty.
