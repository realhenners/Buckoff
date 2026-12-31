# Changelog

## 1.6.0 (31 December 2026)

- Added Watch an install: Buckoff remembers what appeared while you installed an app, and lists what's still there when you uninstall it
- Fixed the crosshair not recognising an app that was started through a shortened path like `PROGRA~1`

## 1.5.0 (31 December 2026)

- Added Startup apps: see what starts with Windows, and turn it on or off
- Added Browser extensions: see them all in one list, and jump to the page that removes them
- Added Old leftovers: finds what apps left behind when you removed them before you had Buckoff
- Added a crosshair: drag it onto a window to find and uninstall its app
- Long names in the leftovers and backups lists now always show how they end
- Removes firewall rules by asking the firewall directly, not through a hidden PowerShell window, which Kaspersky blocked

## 1.4.1 (31 December 2026)

- Fixed updating from inside Buckoff, which failed with "being used by another process"
- If an update fails, Buckoff opens again

## 1.4.0 (31 December 2026)

- Added Force uninstall, for apps whose uninstaller is missing or broken. It shows everything first and can be undone
- Restore now puts files back too, not only settings
- Finds file associations and COM entries that apps leave behind
- Waits properly for Steam, which used to look like a failed uninstall if Steam was already open
- Finds what Steam games leave behind: workshop items, shaders and shortcuts
- Lists Epic Games Store games, and opens Epic's launcher to uninstall them

## 1.3.0 (31 December 2026)

- Added a proper installer, which replaces the setup script
- Added updating from inside Buckoff. It asks before it ever checks
- Uninstall several apps in a row: select them with Ctrl or Shift, then look through their leftovers one app at a time
- Added Quietly, which skips the questions for apps that support it
- Added Clear entry for apps still listed after their files are gone
- Added filters: click the number of apps at the top
- Works out sizes Windows doesn't record, Store apps included, and marks them with ~
- Added Modify and Repair to the right-click menu, for apps that offer them
- Backups now show everything they put back before you restore, and can be deleted
- Says which program to close when leftover files are in use
- Added Copy details to error messages, with your user folder taken out
- Added a right-click menu for apps: open install folder, search the web, copy name
- Added Select all for leftovers, which asks first
- Added a menu with Backups, Export this list (CSV or text) and About
- Added a title bar in Buckoff's own style, and buttons that grow to fit their text
- Remembers the window's size and how the list was sorted
- Fixed Buckoff's own icon and publisher in the list

## 1.2.1 (31 December 2026)

First public release.

- Fixed the selected app's name turning black on black when another window had focus
- Fixed "1 apps installed"

## 1.2.0 (24 December 2026)

- Added Restore, to put back settings Buckoff removed
- Added Microsoft Store apps
- Added animations
- Licensed under GPL 3.0

## 1.0.0

- Lists installed apps, runs their uninstallers and removes what they leave behind
