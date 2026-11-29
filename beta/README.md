# VOIDMODS beta (test builds)

These are **test builds** of the next VOIDMODS versions, straight from the `modconfigs-1.1-modmenu` branch. They are
updated as work goes on, so things may be unfinished or change. For the stable versions, use the
[Releases](../../../releases) page instead.

**Built for: FNAF Online Multiplayer 0.9.71-alpha (test 2)** with MelonLoader 0.7.3 (they also load on 0.9.71 test 1).

File names say the mod, its version and the game build it was made for:
`ModConfigs-1.1.0-FOMP0.9.71-test2.dll` = ModConfigs 1.1.0 for FNAF Online 0.9.71 test 2.

## What's in here

| File | Version | What's new |
|------|---------|------------|
| `ModConfigs-1.1.0-FOMP0.9.71-test2.dll` | 1.1.0 beta | DANGER ZONE is now a full wipe with no backup, and ModConfigs no longer touches the Windows registry. **Sounds** page: sounds are grouped by kind (Music, Voices & phone, Jumpscares & screams, Animatronics, Alarms, Ambience...), each group has one "whole group" slider and folds open to a slider per sound (0-200 %), a **sound log** switch writes every sound that plays with the time and your role (`UserData\ModConfigs\sound-log.txt`), the game's Music / SFX sliders are replaced. **Sound packs**: replace any sound with your own WAV files. Per-role **key binds** for keyboard and controller, controller menu styles, keyboard layouts (QWERTZ, AZERTY...), Esc / Start goes back. Purple Guy: since 0.9.71 the game has its own A / D screen keys, and ModConfigs follows them (it only adds another key you pick, and LB / RB on a controller). |
| `ModMenu-0.2.2-FOMP0.9.71-test2.dll` | 0.2.2 beta | The **MODS** button: installed mods on / off, GET MODS browser and updater. Needs ModConfigs. Downloads through the game's own web code and doesn't start Explorer itself (fewer antivirus false alarms). 0.2.2: finds mods under their versioned file names, and an update replaces the old copy (it goes to Backups) instead of leaving two. |
| `Voidcons-1.1.0-FOMP0.9.71-test2.dll` | 1.1.0 beta | Player icons. Needs ModConfigs. 1.1.0: icons are 128 x 128 with up to 256 colors (about 10 KB instead of up to 100 KB), and each player keeps copies of icons they have seen, so an icon only crosses the network once. Old 256 px icons are shrunk automatically (the original is kept). Talks only to other 1.1.0 players. |

## How to install

1. Install MelonLoader 0.7.3 into the game folder if it isn't there yet, and start the game once.
2. Close the game. Copy the DLLs you want into the game's `Mods` folder. **Remove the old copies** of the same mods
   (for example `ModConfigs.dll`), because MelonLoader loads every DLL in `Mods`, whatever its name.
   ModMenu and Voidcons need ModConfigs too.
3. Start the game. **MOD CONFIGS** is in the home screen menu (Key Binds and Sounds are built-in pages there).

If Windows Defender or another antivirus blocks a file, please tell us which file and what it said. ModConfigs and
ModMenu use no Windows functions at all, and ModMenu downloads only through the game's own web code. Voidcons uses the Windows "open file" window and Windows' picture reader for
its icon picker, which some antivirus tools are wary of.

## Check you got the right files (SHA-256)

In PowerShell: `Get-FileHash .\ModConfigs-1.1.0-FOMP0.9.71-test2.dll`

| File | SHA-256 |
|------|---------|
| ModConfigs-1.1.0-FOMP0.9.71-test2.dll | `43AC50B02E047FB61A8FD63F37DB579FFCBCE5F9F4980CF4BE3474A1ACCF6028` |
| ModMenu-0.2.2-FOMP0.9.71-test2.dll | `6C5894C4400BABC9AB3AC92F4A9498908242AFACA98F173F6DE8D6357579028F` |
| Voidcons-1.1.0-FOMP0.9.71-test2.dll | `59C86BA1B18689AD8EFEDA00784857CE33CFD1D8EE6F8335DA0E369A156BC96F` |

## Found a bug?

Open an [issue](../../../issues) and add:
- what you did and what happened,
- your game version (bottom left of the home screen) and keyboard layout,
- the file `MelonLoader\Latest.log` from the game folder (it never contains passwords; it does show your Windows
  user name in folder paths, so blank that out if you like).
