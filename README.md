![Buckoff: uninstall Windows apps and clear what they leave behind](docs/banner.svg)

Buckoff runs an app's own uninstaller, then shows you the folders, registry keys, services and other bits it left behind. You tick what goes.

> [!WARNING]
> **Early version.** Buckoff can remove files and Windows settings. Removing services and firewall rules hasn't been fully tested yet. Try it on something unimportant first.

## What it does

- **Lists your apps** with size, version and install date. Search by name or publisher, and sort by any column.
- **Uninstalls** using the app's own uninstaller, then checks that the app is really gone.
- **Finds leftovers** and tells you why each one is listed.
- **Removes only what you tick.** Nothing is ticked for you.

## What it looks for

| Leftover | How it's matched | How to get it back |
|---|---|---|
| Folders | The app's install record, or its exact name | Recycle Bin |
| Shortcuts | The app's exact name | Recycle Bin |
| Registry keys | The app's exact name | Backup file |
| Startup entries | Runs a program in the app's folder | Backup file |
| Scheduled tasks | Runs a program in the app's folder | Backup file |
| Services | Runs a program in the app's folder | Backup file, then restart |
| Firewall rules | Applies to a program in the app's folder | Backup file, then restart |

Backups are saved in `%LOCALAPPDATA%\Buckoff\Backups`, each with a short note on how to restore it.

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
| `Remover.cs` | Backs up and removes what you ticked |
| `Motion.cs` | Animations |
| `MainWindow.xaml` | The window and its styling |

## Not supported yet

- Microsoft Store apps
- Drivers, file associations and COM entries
- Watching an install to record what it adds

## Licence

No licence has been chosen yet, so all rights are reserved for now.
