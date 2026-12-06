# FOMPU - the Mod Menu as a separate Windows app

FOMPU ("FOMP" + "U" for menU) does what the in-game **MODS** menu does, but **outside the game**, like a launcher:
it shows the approved mod list, installs / updates / switches off / removes mods **while the game is closed** (so there
is no restart step), and has a **PLAY** button. It reads the same list (`registry/mods.json`), checks every download
against the listed SHA-256 fingerprint, and uses the same zip rules (`ModMenu\ZipInstall.cs` is compiled into both).

**Status: first slice (not released).** Done: game folder, the live list, install / update / switch on-off / remove / play,
needed mods installed first, a one-time offer to install **ModConfigs**. Not yet: a settings ("Mod configs") tab, installing
MelonLoader, an icon, a version number.

- Build: `pwsh -NoProfile -File build-fompu.ps1` (no game and no .NET SDK needed) -> `FOMPU\bin\FOMPU.exe`.
- It targets the .NET Framework 4.x built into Windows 10/11, so players install nothing extra.
- It refuses to change anything while the game runs, never closes the game, and **moves** files to
  `UserData\ModMenu\Backups` instead of deleting them.
- Files: `Core.cs` (list, game folder, install rules), `MainForm.cs` (the window).
