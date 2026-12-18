# Samir Uninstaller

A Windows uninstaller in the spirit of Revo Uninstaller: it runs a program's own uninstaller, then finds and removes the files, folders and registry entries it leaves behind.

**Languages:** English (default) and Azerbaijani — switch in Settings.

**Install:** download `SamirUninstaller-Setup-<version>.exe` from Releases. It adds Samir Uninstaller to the Start menu (and optionally the desktop). Later versions update from inside the app (Settings → Updates).

## Features
- Installed programs list (64-bit, 32-bit, per-user) with icon, size, version, date, publisher; search
- Runs the program's own uninstaller (MSI, NSIS, Inno Setup, …)
- Leftover scan: Program Files, ProgramData, AppData, Temp, registry (HKCU/HKLM incl. WOW6432Node), shortcuts, startup entries, services, scheduled tasks
- High / Medium / Low confidence for every leftover (Low is never pre-selected)
- "Scan leftovers only" for programs with a broken uninstaller

## New in 1.4
- **Batch uninstall** — check several programs and remove them in one go; all leftovers are shown together
- **Deep scan** — before the uninstaller runs, the program is fingerprinted (install folder, MSI component data, COM classes / shell extensions, file types and protocols, App Paths, firewall rules, services, tasks, shortcuts). Whatever is still there afterwards is offered as a leftover
- **Traced install** — install a program through Samir Uninstaller; every file and registry key the installer adds is recorded and removed exactly later
- **Forced uninstall** — remove a program that isn't in the list (choose its folder or exe)
- **Smart warnings** — runtimes (VC++, .NET, Java, DirectX), drivers and Windows components ask before removal
- **Store apps** — remove Microsoft Store and preinstalled apps (Candy Crush, Xbox…), optionally for all users
- **Right-click menu** — uninstall, scan, open folder, show in Registry Editor, search on Google, copy name
- Items that belong to another installed program are never pre-selected

## App
- Sidebar menu: Programs, Store apps, Traced install, Backups (restore registry backups), Settings (language, sound effects, updates)
- Opening animation and sound effects (can be turned off)

## Safety
- Optional System Restore point before uninstalling
- Registry keys exported to `.reg` before deletion (`C:\ProgramData\SamirUninstaller\Backups`)
- Files go to the Recycle Bin; locked files are deleted on restart
- Protected paths/keys (Windows, System32, Microsoft, Common Files, Classes…) are never touched
- Logs: `C:\ProgramData\SamirUninstaller\Logs`

## Repository layout
All source files are in the repository root (flat). The version is in `app_version.txt`.

## GitHub build (one-time setup)
1. Upload all files to the repository root.
2. **Add file → Create new file**, name it `.github/workflows/build.yml` and paste the contents of `WORKFLOW-build.yml.txt`.
3. Done — this workflow never needs editing again. Every push runs `build.ps1`, builds the Setup installer `SamirUninstaller-<version>.exe` (Actions → artifact) and creates a Release `v<version>`.

## Updating
Upload the new files (including `app_version.txt` and, if changed, `build.ps1`). The new version is built and released automatically.
