# UpRoot

*Created by Samir.* UpRoot pulls programs out by the root: it runs a program's own uninstaller, then finds and removes every file, folder and registry entry it leaves behind.

**Languages:** English (default) and Azerbaijani — switch in Settings.

**Install:** download `UpRoot-Setup-<version>.exe` from Releases. It adds UpRoot to the Start menu (and optionally the desktop). Later versions update from inside the app (Settings → Updates).

## Features
- Installed programs list (64-bit, 32-bit, per-user) with icon, size, version, date, publisher; search
- Runs the program's own uninstaller (MSI, NSIS, Inno Setup, …)
- Leftover scan: Program Files, ProgramData, AppData, Temp, registry (HKCU/HKLM incl. WOW6432Node), shortcuts, startup entries, services, scheduled tasks
- High / Medium / Low confidence for every leftover (Low is never pre-selected)
- "Scan leftovers only" for programs with a broken uninstaller

## New in 2.11 — deeper leftover scan
- Registry: every vendor key in HKCU\Software and HKLM\SOFTWARE (64 and 32-bit) is read; keys that only point into the program folder are offered, otherwise just those values (keys of related vendors pre-selected, others shown only)
- Event log sources the program registered (message file in its folder)
- Windows network trace keys of its exes (Microsoft\Tracing\<exe>_RASAPI32 / _RASMANCS)
- Common Files (64 and 32-bit), ".name" folders in the user folder, Saved Games (never pre-selected)
- The same program's AppData in the other user accounts of the PC
- Crash dumps and Windows error reports of its exes, and its installer cache (Package Cache)

## New in 2.10 — tick several, act on all
- Backups: tick several (or "select all") and delete them at once
- Traced installs: tick several and delete their records at once
- Hidden installs: tick several programs and uninstall them in one batch; "cut the root" list: allow several again at once
- Background analysis: tick several programs, then end them, turn off their autostart or remove them deeply together (programs in the list go in one batch uninstall)
- Store apps and old drivers: a "select all" box in the list header (system apps / the driver in use stay unticked)
- With nothing ticked, the buttons still work on the selected row as before

## New in 2.9 — bug fixes
- A right-click "Remove with UpRoot" that arrived while a dialog was open (confirmation, forced uninstall, leftovers list) could start a second uninstall in the middle of the first one — now it waits with a message
- A right-click request that arrived while the first program list was still loading showed "busy" — now it runs as soon as the list is ready
- "Who is using it?" now also finds the locking program for files on mapped / SUBST drives, behind junctions and under 8.3 short names (the real path Windows reports is compared too)
- Lock finder: a handle query that finished exactly at its time limit was counted as stuck and its worker thread waited forever — fixed
- A second UpRoot window (only when the first one doesn't answer) no longer fights the first one for the request pipe and fills the log; the pipe never joins one of the same name created by another program

## New in 2.8 — "Who is using it?" and the Explorer menu
- **Lock finder**: shows which programs keep a file or folder locked ("The file is open in another program") and frees it:
  - finds them three ways: Windows Restart Manager, a scan of every open file handle of every program (also folder handles, e.g. a console whose current folder it is), and programs running from that file / folder
  - per program: **End program** (or **Stop service**), **Unlock** (closes only its handles to that file — the program keeps running)
  - **Unlock all**, **Unlock and delete** (Recycle Bin), **Delete at restart**
  - safe: Windows' own processes are never touched; svchost / Explorer / dwm can only be unlocked, never ended; every handle is checked again right before it is closed; a handle whose query blocks (pipes) is skipped after 0.2 s instead of hanging
- **Explorer right-click menu "UpRoot"** (files, shortcuts, programs, folders): **Remove with UpRoot** (finds the installed program the file / shortcut / folder belongs to and starts its normal removal; asks first when you clicked something deep inside a program, e.g. a game folder inside Steam) and **Unlock (who is using it?)**. On Windows 11 it is under "Show more options" (or Shift + right-click). Settings → General → Explorer menu turns it off; uninstalling UpRoot removes it
- Leftovers that can't be deleted get a **Who is using it?** link
- One UpRoot window per session: starting it again (or the right-click menu) hands the request to the open window

## New in 2.7 — Compact settings
- Settings is one tidy card that fits on one screen: small group titles (General, Appearance, Tracking, Updates), 36 px rows with the name on the left and the control on the right; explanations moved to tooltips
- On/off switches instead of checkboxes; language is a drop-down (easy to add more languages)
- Theme: the line opens 12 small colour dots (name on hover) instead of big cards
- Tracking shows a short coloured status (● running); updates are one line with "Check now"; About is a single line with "Log folder"

## New in 2.6 — Themes
- **Settings → Appearance → Theme**: one line shows the current theme (small preview + name); click it and 12 theme cards slide open — click one and the whole app changes colour with a soft cross-fade, then the list closes by itself (also on Esc or a click elsewhere). Graphite Mint (the original look) stays the default, value for value
- Themes: Graphite Mint, Midnight Indigo, Obsidian Amber, Slate Ice, Carbon Crimson, Forest Moss, Royal Plum, Ocean Teal, Desert Sand, Steel Blue, Mono Pro, Neon Lime — all dark and easy on the eyes; text contrast is checked for every theme (unit test)
- **Use the Windows accent colour**: the accent follows Windows (and changes when you change it in Windows); dark accents are lightened so they stay readable
- **Animations on/off**: off = no opening animation, no page slide, no list effects, instant theme change
- The logo (sidebar, About, window and taskbar icon), the opening animation and the tray icon of the background monitor follow the theme. The desktop shortcut and the .exe keep the original icon (Windows reads it from the file)

## New in 2.5 — Refresh everywhere, fewer false alarms
- **Refresh** (and **F5**) on every page and window that shows a list: Programs, Store apps, Hidden installs, Cleanup (drivers), Install tracking, Backups and the Background analysis window. The background analysis also refreshes itself after "End" or "Turn off autostart", keeping the same program selected
- **Background analysis — no more false "Suspicious"**: device software that installs into the Windows folder (Razer 7.1 Surround, GIGABYTE Update Service…) was flagged only because it is "in the Windows folder and not Microsoft". Now Windows itself verifies the file's digital signature (WinVerifyTrust, offline): signed and verified → listed as a normal helper/updater with the reason shown; unsigned, or a certificate name that doesn't verify (tampered / copied) → still Suspicious
- The bottom line shows whether a signature was verified or only claimed

## New in 2.4 — Reliability fixes (deep audit)
- **Restore point is verified**: Windows normally makes at most one restore point per 24 hours and then only warns, so 2.3 could report success without creating one. UpRoot now lifts that limit for this one call (and puts the setting back), then checks that a new restore point really exists
- **Locked folders deleted at restart never follow links**: a junction or symbolic link inside a leftover folder (e.g. pointing to Documents) is removed as a link — the files it points to are never touched. If even scheduling fails, the item is reported as not removed instead of "after restart"
- **Registry is never deleted without a backup**: if the .reg export fails, the key or value is left alone and reported
- **"Cut the root" guard can't get lost**: while an uninstall pauses it, the paused entries are also kept in guard-suspended.json; if UpRoot is closed or crashes mid-way, the monitor or the next start puts them back. The monitor no longer quits while entries are paused, and the guard is back as soon as the uninstallers finish (not only after the leftovers window closes)
- **Closing UpRoot mid-way**: refused while leftovers are being deleted; asked (default No) while an uninstall is running — the guard is put back first
- **No double start**: a second uninstall could start in the moment after confirming; now blocked
- Services / scheduled tasks that disappeared meanwhile count as removed, not failed
- Firewall rules with quotes or $ in their name are removed safely
- Leftovers window: the "left" number no longer jumps back to the total while sizes are still being measured
- Backups: a hung registry import no longer crashes the restore

## New in 2.3 — Clearer confirm and live leftovers
- **One confirmation window** before every uninstall (single, batch, cut the root):
  - says in three short steps what will happen
  - "Create a restore point" is **never ticked in advance** and not remembered, so a hurried click can't start one
  - risky programs (runtimes, drivers, Windows parts) show their warning inside the window; **Cancel is the default button** and Uninstall unlocks after 3 seconds, so Enter or a double click can't remove them by mistake
  - the restore-point checkbox at the bottom of the Programs page is gone
- **Live, compact leftovers window**:
  - opens as soon as the leftover scan starts; five chips — Folders and files, Shortcuts, Registry, Firewall, Startup and tasks — light up as UpRoot looks there, with how much it found
  - leftovers appear grouped by place: icon, short path (full path, reason and confidence on hover), why it was found, size of files and folders
  - uncertain items are yellow and not ticked
  - deleting marks every row in place: ✓ removed, ⟳ after restart, ✗ not removed (reason on hover), then a one-line result and an "Open backup" button
  - batch uninstalls fill the same window program by program

## New in 2.2 — Hidden installs and "Cut the root"
- **Hidden installs** page (Remove group): finds programs that came along with another program — usually pre-ticked "offers" inside installers (Opera, McAfee, Avast…). Evidence levels:
  - **Certain** — UpRoot recorded the installation itself and the same installer added them
  - **Most likely** — a program known for being bundled was installed within 10 minutes of another company's program
  - **Check** — two programs of different companies installed within 3 minutes (not reported during mass installs such as setting up a new PC)
  - **Often bundled** — known bundleware whose origin is unknown
  Install times come from the Windows Installer log, the program folder and its uninstall entry, checked against the install date. Runtimes, drivers and Windows parts are never reported. Nothing is removed until you choose
- **Cut the root** (Hidden installs page, or right-click in Programs) — for programs that keep coming back, like Avast:
  - runs the uninstaller and removes all leftovers
  - also removes its updaters, services, scheduled tasks and startup entries — found by the program's digital signature, even in other folders (entries inside another program's folder are never touched)
  - points out other programs of the same company that may bring it back, and offers to remove them too
  - keeps it off the PC: the background monitor stops its installers (matched by name AND signature), never its uninstallers, and tells you if it gets installed some other way. Works even with automatic tracking turned off
  - "Allow again" on the list lets it be installed later
- Option to stop Windows from installing suggested Store apps by itself (Candy Crush & co.)

## New in 2.1
- Bigger app icon: the bin now fills the icon (lid lifted, folders peeking out), so it reads clearly on the desktop, taskbar and Start menu

## New in 2.0
- **Driver cleanup** now also lists drivers that **no connected device uses** ("Not in use"), e.g. the driver of a phone or gadget you no longer plug in. They are never selected automatically; tick them yourself. Core drivers (system, display, storage, input, network, sound, Bluetooth, USB, camera…) are never offered this way
- Clearer explanation of the statuses (Old version / Not in use / In use / Current) and a warning before removing the only version of a driver

## New in 1.9 — Rasura is now **UpRoot**
- New name: UpRoot
- New grouped sidebar menu: **Remove** (Programs, Store apps, Traced install), **Speed up** (Processes, Cleanup), **Safety** (Backups, Settings). The active page is marked with a mint bar
- Upgrading from Rasura or Samir Uninstaller keeps your settings, backups and traced installs; old program folders, shortcuts and background tasks are removed automatically
- Other programs with a similar name (e.g. another "Uproot") are no longer treated as UpRoot itself and can be uninstalled normally

## New in 1.8
- Build fix: files left in the repository by older versions (`SettingsWindow.xaml`, `SettingsWindow.xaml.cs`, `SamirUninstaller.csproj`) are no longer compiled — they made the build fail after the rename
- `build.ps1` now also checks that every file is in the repository root and shows a clear message if something is missing, ignores old project files left from the previous name (`SamirUninstaller.csproj`), and validates `app_version.txt`
- App icon rebuilt with the standard Windows sizes only (16, 24, 32, 48, 64, 128, 256)

## New in 1.7 — Samir Uninstaller became **Rasura**
- New name, new neon logo (an open bin overflowing with folders) and a mint dark theme
- New opening animation: the bin opens its lid, apps and folders are tossed in, then "Rasura — Created by Samir" appears (click to skip)
- New floating dock menu at the bottom of the window; the active page lifts up and shows its name
- New "Quiet luxury" sound set; sounds can now overlap smoothly
- Upgrading from Samir Uninstaller keeps your settings, backups and traced installs; the old program folder, shortcuts and background task are removed automatically

## New in 1.6
- **Background analysis** (Processes → Analyze background) — lists programs that run in the background without being part of Windows, drivers or security software: tray programs, updaters, helpers, and anything suspicious (a Windows process name outside the Windows folder, a non-Microsoft program inside the Windows folder, or an unsigned program with no publisher running from AppData / Temp / Downloads). For each: CPU, memory, how it starts with Windows, and the program it belongs to. Actions: end it, turn off its autostart (with a backup), or remove it deeply
- User content folders (Downloads, Pictures, Music, Videos, OneDrive, Public) are now protected from deletion

## New in 1.5
- **Process manager** — live CPU and memory of every process, which installed program it belongs to; end a process (core Windows processes are protected), open its location, or uninstall its program
- **Driver cleanup** — finds old driver versions in the driver store. Only packages that have a newer version and are not used by any device are offered; removal uses `pnputil /delete-driver` without `/force`
- **Windows Update cleanup** — downloaded update files, Delivery Optimization cache, and old components (DISM `/StartComponentCleanup`)
- **Automatic install tracking** — a small background monitor (tray icon, started at sign-in by a scheduled task) notices when any installer starts, pauses it for a moment to take a "before" snapshot, and records everything the installation adds. Programs installed this way can be removed 100%

## New in 1.4
- **Batch uninstall** — check several programs and remove them in one go; all leftovers are shown together
- **Deep scan** — before the uninstaller runs, the program is fingerprinted (install folder, MSI component data, COM classes / shell extensions, file types and protocols, App Paths, firewall rules, services, tasks, shortcuts). Whatever is still there afterwards is offered as a leftover
- **Traced install** — install a program through UpRoot; every file and registry key the installer adds is recorded and removed exactly later
- **Forced uninstall** — remove a program that isn't in the list (choose its folder or exe)
- **Smart warnings** — runtimes (VC++, .NET, Java, DirectX), drivers and Windows components ask before removal
- **Store apps** — remove Microsoft Store and preinstalled apps (Candy Crush, Xbox…), optionally for all users
- **Right-click menu** — uninstall, scan, open folder, show in Registry Editor, search on Google, copy name
- Items that belong to another installed program are never pre-selected

## App
- Grouped sidebar menu: Programs, Processes, Driver cleanup, Store apps, Traced install, Backups, Settings (language, sound effects, automatic tracking, updates)
- Opening animation and sound effects (can be turned off)

## Safety
- Optional System Restore point before uninstalling
- Registry keys exported to `.reg` before deletion (`C:\ProgramData\UpRoot\Backups`)
- Files go to the Recycle Bin; locked files are deleted on restart
- Protected paths/keys (Windows, System32, Microsoft, Common Files, Classes…) are never touched
- Logs: `C:\ProgramData\UpRoot\Logs`

## Repository layout
All source files are in the repository root (flat). The version is in `app_version.txt`.

## GitHub build (one-time setup)
1. Upload all files to the repository root.
2. **Add file → Create new file**, name it `.github/workflows/build.yml` and paste the contents of `WORKFLOW-build.yml.txt`.
3. Done — this workflow never needs editing again. Every push runs `build.ps1`, builds the Setup installer `UpRoot-Setup-<version>.exe` (Actions → artifact) and creates a Release `v<version>`.

## Updating
Upload the new files (including `app_version.txt` and, if changed, `build.ps1`). The new version is built and released automatically.
