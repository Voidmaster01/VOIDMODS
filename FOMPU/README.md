# FOMPU - the Mod Menu as a separate Windows app

FOMPU ("FOMP" + "U" for menU) does what the in-game **MODS** menu does, but **outside the game**, like a launcher:
it shows the approved mod list, installs / updates / switches off / removes mods **while the game is closed** (so there
is no restart step), and has a **PLAY** button. It reads the same list (`registry/mods.json`), checks every download
against the listed SHA-256 fingerprint, and uses the same zip rules (`ModMenu\ZipInstall.cs` is compiled into both).

**Status: not released.** Done: **instances** (saved game folders like Prism's: add, rename, forget, copy into a new empty
folder; each has its own Mods; the game keeps saves outside its folder, so instances share progress), the live list, install /
update / switch on-off / remove / play, needed mods installed first, a one-time offer to install **ModConfigs**, a warning
before installing a mod made for another game build, a **"⚠ Antivirus warning?" button** (hover to see why antivirus programs may warn), and
a **dark mode** (on by default, with a switch), a **⚠ mark on mods** whose download Windows Defender blocks (hover to see why), **Discord Rich Presence** (general text only, with an on/off switch; dormant until an Application ID is set). Not yet: the
settings ("Mod configs") tab, installing MelonLoader, an icon, a version number.

### Why Windows or your antivirus may warn about FOMPU
It is not code-signed (Windows shows "Unknown publisher"), it is new and little used, and it does things malware also does:
it downloads files, moves files in a game folder and starts another program (the game). A warning doesn't prove it is harmful and
no warning wouldn't prove it is safe: compare the SHA-256 fingerprint shown when you click that button with the one on the release page,
or read the source here and build it yourself (`build-fompu.ps1`). Please don't switch your antivirus off.

- Build: `pwsh -NoProfile -File build-fompu.ps1` (no game and no .NET SDK needed) -> `FOMPU\bin\FOMPU.exe`.
- It targets the .NET Framework 4.x built into Windows 10/11, so players install nothing extra.
- It refuses to change anything while the game runs, never closes the game, and **moves** files to
  `UserData\ModMenu\Backups` instead of deleting them.
- Files: `Core.cs` (list, game folder, install rules), `MainForm.cs` (the window), `Theme.cs` (dark and light mode).
