<p align="center"><img src="branding/voidmod.png" width="96" alt="VOIDMODS logo"></p>

# VOIDMODS

Mods for **FNAF Online Multiplayer** by Brian_mpz, made by Voidmaster01, for [MelonLoader](https://melonwiki.xyz) 0.7.

| Mod | What it does |
|---|---|
| **ModConfigs** | Adds a **MOD CONFIGS** row to the home screen menu: one in-game place for the settings of all your mods. Other mods can add their own page, every mod's MelonPreferences settings get an automatic page, and mods that keep their settings in their own file (.ini .cfg .json .toml .yaml .xml ...) get one too. Search box and RESET TO DEFAULTS. Built-in **Key Binds** page: change the game's keys, play with an **Xbox / PlayStation / other controller**, and a **DANGER ZONE** to clear your save on purpose (typed phrase, countdown; a full wipe with no undo). Built-in **Sounds** page: the game's sounds are grouped by kind (Music, Voices & phone, Jumpscares & screams, Animatronics, Ambience...), each group has a "whole group" volume slider and every sound has its own (0-200 %), and **sound packs** replace any sound with your own WAV files, and a **sound log** writes down every sound that plays with the time and the role you are on (make a pack, export the original sounds, share a pack as a zipped folder). It also turns off the game's easy-to-trigger *Hold D to clear Save Data*. A built-in **Features** page has an **ON / OFF switch for each section** (key binds, controller, Esc, sound volumes, sound packs, config-file pages) that works at once, with no restart. |
| **Voidcons** | Your own **player icon**, shown in the backer-icon spot on the character select screen. Pick any picture in the game, move and crop it into a small round icon, and other Voidcons players see it. Icons are kept tiny (about 10 KB) and only sent once per player, to keep network traffic low. Needs ModConfigs. |
| **ModMenu** | A **MODS** button on the home screen (under WHAT'S NEW): switch mods on and off (Voidcons starts and stops at once, other mods after a restart), and **install and update approved mods** in game, with a **REFRESH THE MOD LIST** button, plus **MOD NEWS** at the end of the game's WHAT'S NEW. Needs ModConfigs 1.1.0. |

## Installing (players): pick your mods

Download from the **[Releases](../../releases)** page. **FULL** (every mod) is always the release marked
**"Latest"**; every mod also has its own release, so you can take only what you want.

| You want | Download | Needs |
|---|---|---|
| The MOD CONFIGS settings hub | `ModConfigs.dll` | nothing else |
| Your own player icon | `Voidcons.dll` | `ModConfigs.dll` |
| Install, update and switch mods in game | `ModMenu.dll` | `ModConfigs.dll` (1.1.0 or newer) |

New downloads are named after the mod, its version and the game build they were made for, for example
`ModConfigs-1.1.0-FOMP0.9.71-test2.dll`. Keep only one copy of each mod in `Mods` (MelonLoader loads every DLL there).

1. Install [MelonLoader](https://melonwiki.xyz) 0.7 into the game folder and start the game once.
2. Put the `.dll` files you picked in the game's `Mods` folder.
3. Start the game. With ModConfigs, **MOD CONFIGS** is in the home screen menu (key binds and controller: its
   **Key Binds** page; sound volumes and sound packs: its **Sounds** page). With ModMenu, the **MODS** button sits under WHAT'S NEW.

**Dependency checker.** Every VOIDMOD checks what it needs before it starts. If a mod needs another one (Voidcons and
ModMenu need ModConfigs 1.1.0 or newer), the checker switches it on, downloads it from the approved list (checked against
its fingerprint) or updates it, and tells you on the home screen to restart the game. Until everything it needs is there,
the mod stays completely off, so it can never break your game half-loaded.

**Already using ModMenu?** It installs and updates the other mods for you: **MODS -> GET MODS**.

To update, replace the `.dll` files with the ones from the newest release.

**Or the one-click way:** download an installer `.bat` and double-click it. It finds FNAF Online on your PC
(or asks you to pick the folder), checks MelonLoader is installed, backs up any mod file it replaces into
`VOIDMODS-backup\` in the game folder, and installs the mods. Close the game first.

- **`VOIDMODS-FULL.bat` (everything) is always the release marked "Latest"**, so it's the first one you see.
- **Only want or need one mod?** Look through the **[Releases](../../releases)** list for its own installer
  (`VOIDMODS-Voidcons.bat`, `VOIDMODS-ModConfigs.bat`, ...).

Voidcons notes: icons travel only when the lobby's host has Voidcons too, and only players with Voidcons see them.
Voidcons never sends, logs or stores player IDs in readable form. (The game itself already shares every player's
ID with the lobby in its own player list; Voidcons adds nothing to that.)

## Building (modders)

Needs PowerShell 7, the .NET 6 runtime, and the game with MelonLoader started once.

1. Put your game folder path in a file `game-path.txt` next to `build.ps1` (it is git-ignored).
2. `pwsh -NoProfile -File build-all.ps1` builds everything into the game's `Mods` folder.
   One mod: `pwsh -NoProfile -File build.ps1 -Mod Voidcons`.

## Adding your mod to MOD CONFIGS

```csharp
[assembly: MelonAdditionalDependencies("ModConfigs")]   // MelonLoader loads ModConfigs first

public override void OnInitializeMelon()
{
    ConfigHub.Register("MyMod", "1.0.0", BuildPage);
}

static void BuildPage(ConfigPage page)
{
    page.Header("Settings");
    page.Toggle("Fast mode", () => fast, v => fast = v);
    page.Number("Speed", () => speed, v => speed = v, 0.5, 0, 10);
    page.Slider("Volume", () => volume, v => volume = v, 0, 100, "0", true);
    page.TextBox("Nickname", () => nick, v => nick = v);
    page.Choice("Mode", new[] { "Easy", "Hard" }, () => mode, v => mode = v);
    page.ColorPicker("Tint", () => tint, v => tint = v);
    page.Button("Reset", ResetAll);
}
```

Give your page a **RESET TO DEFAULTS** button with `ConfigHub.SetReset("MyMod", ResetAll);`. Need a whole panel of your
own? `ModPanel.Open("My panel", BuildPage)` opens one in the same look (the Mod Menu uses it).

No code at all? Settings made with `MelonPreferences` show up automatically, with the fitting row: text box for text,
dropdown for an enum, color picker for a Color, slider for a value with a range. A settings file of your own
(`UserData\...` or next to your mod) gets a page too, and ModConfigs keeps its comments and layout when it saves.

## Getting your mod into the Mod Menu

Open **[Issues -> New issue -> Submit a mod](../../issues/new?template=submit-mod.yml)** with a direct link to your
release `.dll` (or a `.zip` with the `.dll`, a readme, default settings, pictures or sounds in it: [the rules](registry/README.md#zip-releases)). Voidmaster01 checks every new mod by hand (public source code makes that much faster), **tests it in the
game**, and only then **approves** it and adds it to `registry/mods.json`. The Mod Menu installs only the exact listed
file, checked by its SHA-256 fingerprint. Newer versions released in the same repository are checked automatically
every day: one that adds nothing new is listed by itself, anything else waits for Voidmaster01.
How the list works: [registry/README.md](registry/README.md).

> **Every mod in the Mod Menu's list (GET MODS) was approved by Voidmaster01; newer updates may be checked
> automatically** (the file is read, not played). The Mod Menu refuses any file that is not the exact one in the list.
> A mod you download from somewhere else is not covered by this: mods run with full access to your PC, so only install
> what you trust.

## Beta testers

Want to try the next versions early? The test builds and how to install them are in [beta/](beta/README.md)
(from the `main` branch). Bug reports are very welcome.

## Repo layout

```
ModConfigs/   the MOD CONFIGS hub (ConfigHub API, UiKit look, PngReader, menu row, panel, config files, key binds,
              controller, danger zone (full wipe), ModPanel, Sounds page + sound packs)
Voidcons/     player icons (networking, move-and-crop page, image compression, file picker)
ModMenu/      the MODS button: installed mods on/off, GET MODS browser + updater
registry/     mods.json, the approved mod list the Mod Menu reads (tools\add-mod.ps1 adds mods)
branding/     the VOIDMODS logo (.png embedded into ModConfigs, .ico for Windows)
tools/        helper scripts: make-release.ps1 (release files for GitHub), add-mod.ps1 (approve a mod), make-patch.ps1 + patch_core.ps1
              (one-click installer .bat), make-ico.ps1
build.ps1     builds one mod;  build-all.ps1 builds all of them
```

## Questions, bugs and ideas

Head to **[Discussions](../../discussions)**: ask for help, report bugs, suggest ideas, show off your Voidcons icon,
or ask about adding your own mod to MOD CONFIGS.

## License

The code is under the [MIT License](LICENSE): use it, learn from it, build on it, just keep the copyright notice.
The **VOIDMODS "V" logo** is the official icon of ModConfigs and every official VOIDMOD. It is not part of the MIT
license: it ships unchanged with those mods and may not be edited or used for other mods. Third-party mods using
ConfigHub leave `voidMod` set to `false`.

### For Brian_mpz (the game's developer)

**Brian_mpz has full access to all the files and code in these mods and may do anything he wants with them**, including
adding any of it to FNAF Online itself. Please give credit where credit is due, but that is a request, not a
restriction: nothing here limits what he can do. This permission is his alone; everyone else uses the code under the
MIT License above (keep the copyright notice). If he does add a part to the game,
that part of the mod becomes defunct and will be removed from the mod post haste, so the game's own version is the
only one. This covers the code and files only: the **VOIDMODS "V" logo is not included** and stays Voidmaster01's alone.

Not affiliated with Brian_mpz. Game files are not included and must not be added to this repo.
