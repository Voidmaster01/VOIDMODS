# The approved mod list (`mods.json`)

The Mod Menu's **GET MODS** downloads this file from the `main` branch on GitHub and lists every mod in it.
**Every mod in this list was approved by Voidmaster01; newer updates may be checked automatically.** A mod gets into
the list only by his approval. Later versions of a listed mod can be added by the automatic update check (below)
without him testing them. The Mod Menu tells players so on the GET MODS page.

## Adding or updating a mod

1. A modder fills in **Issues → New issue → Submit a mod**, or you release one of your own mods.
2. Check the mod (and its source code), **test it in the game**, and only then approve it.
3. Run, from the repo folder:
   ```
   pwsh -NoProfile -File tools\add-mod.ps1 -Url <direct .dll or .zip link> -About "one line" -Page <repo or release page>
   ```
   It downloads the file, takes its SHA-256 fingerprint, and reads its id, version, author and the mods it needs from
   the DLL itself (for a zip: the DLL inside it). To update a mod that's already listed, `-Url` is enough.
4. Commit `registry/mods.json` and `registry/footprints/<id>.json`, and push. (Pull first: the automatic check
   pushes to `main` too.)

**A new release the automatic check holds needs step 3 again**, also for ModConfigs, Voidcons and ModMenu. The list
holds the fingerprint of one exact file. If you re-upload a DLL to the same release tag without a higher version, the
check holds it and the Mod Menu refuses the new file as "not the approved file" until you run step 3.

Right now the list points at the **Beta** releases (`ModConfigs-Beta`, `ModMenu-Beta`, `Voidcons-Beta`), whose file
names contain the version. Replacing a Beta release therefore breaks the old link until the list is updated: after
publishing, start **Actions → Check mod updates** by hand, and run step 3 for anything it holds.

## Zip releases

A mod may be released as a **`.zip`** instead of a bare `.dll`, so it can bring a readme, default settings, pictures or
sounds. `add-mod.ps1` and the daily check read the zip as data (nothing in it is run), work out where each file goes
(`tools\lib\ModZip.ps1`), and write that plan into the entry's `zip` field. The game only follows the plan and
re-checks every rule (`ModMenu\ZipInstall.cs`). A mod author can pack the zip in any of these ways:

- the `.dll` and its files loose in the zip, or inside one wrapper folder (`MyMod-1.0/...`);
- with a leading `Mods/` folder: it means "into the Mods folder", never "into the game's main folder" (nothing is
  ever written there).

The rules:

- **Exactly one `.dll`**: the mod. It is installed as `<id>.dll` (letters, digits, `.` `_` `-` only, so "Who's There?"
  becomes `WhosThere.dll`), whatever it is called inside the zip.
- **Loose files** (`readme.md`, `changelog.txt`) go to `Mods\<id>\`. **Files in a folder keep it**
  (`ConnectionAudio\connect.wav` -> `Mods\ConnectionAudio\connect.wav`, next to the mod). Nothing but the mod DLL is
  placed directly in `Mods`, and nothing in `Mods\Disabled`.
- **Allowed types** besides the `.dll`: `.md .txt .json .cfg .ini .toml .xml .wav .ogg .mp3 .flac .png .jpg .jpeg .gif .bmp`.
  Everything else (programs, scripts, archives, `.pdb`...) is **dropped** and shown as "NOT installed" when you add the
  mod. A name with `..`, `:` or a leading `/`, a second `.dll`, or two names that differ only in case refuses the
  whole zip.
- **Limits:** 200 files, 50 MB per file, 100 MB in all (counted on the real unpacked bytes).
- **Players' own files are kept**: when an update brings a file the player already has (a sound they replaced, a
  settings file they edited) the game leaves theirs alone. Only `.md`/`.txt` files are replaced. The catch: an improved
  default sound or setting in a new version does not reach players who already have the old one.
- A new or renamed extra file in an update counts as "new" for the daily check and **holds** it, like new code would.
  A mod listed as `.dll` that now comes only as `.zip` (or the other way round) is held as well. If a release holds
  both a `.dll` and a `.zip` of the same mod, the kind that is already listed is used.
- The `zip` field: `"zip": { "dll": { "from": "name in the zip", "to": "Mod.dll", "sha256": "fingerprint of that dll" },
  "extras": [ { "from": "name in the zip", "to": "path under Mods" } ] }`. `sha256` of the entry itself is the fingerprint
  of the whole zip. A Mod Menu older than zip support skips zip entries.

## Automatic update check

`tools\check-updates.ps1` runs every day on GitHub (**Actions → Check mod updates**, also startable by hand). For each
listed mod it looks for a higher version in the same repository, downloads it onto GitHub's throw-away machine, and
**reads** it (it is never run). An update **passes** only when the scan finds nothing new compared with the approved
file: no new outside class, no new file / program / network / Windows call, native import, hook, web address or
embedded file, no new needed mod, and the same author, name and game build. **A passing update is written into this
list and pushed to `main` automatically.** Anything else, and any error, is **held**, and the run stays red until it
is dealt with. A new mod is never added this way: only new versions of mods already listed.

- `footprints\<id>.json` records what each listed file can do. `add-mod.ps1` and the check write it; commit it with `mods.json`.
- While the listed version is a pre-release (Beta, Alpha...), newer pre-releases count too; a mod listed from a normal
  release only moves to normal releases.
- A pass is not proof. A mod that was already allowed to use files or the network could use them differently without a
  new line, and nobody has tried the update in the game. GitHub also pauses daily runs after 60 days without activity.
- To take a bad update back, revert the bot's commit (or run `add-mod.ps1` with the older link) and push. The check
  would pass the same release again on its next run, so also remove or unpublish that release.

## Fields

| field | meaning |
|---|---|
| `id` | The name in the mod's `[MelonInfo]`. The Mod Menu uses it to find the installed copy and its version. |
| `name`, `author`, `about` | What the list shows. |
| `version` | The approved version. If it's newer than the installed one, the mod gets an UPDATE button. |
| `file` | The downloaded file's name (a plain `.dll` or `.zip` name, no folders). For a `.dll` it is also its name in the Mods folder. |
| `url` | A direct `https://` download link to exactly that file. |
| `sha256` | The fingerprint of that file (the whole zip for a zip). A download that doesn't match is never installed. |
| `zip` | Only for a `.zip`: what to take out of it and where it goes. See "Zip releases". |
| `requires` | The ids of mods it needs. They're installed along with it if they're missing. |
| `page` | A web page about the mod. |
| `news` | What is new in the listed version. Shown at the end of the game's WHAT'S NEW screen, for installed mods only. Empty = "Updated to version X." |
| `autoNews` | `true` = copy `news` from the GitHub release notes whenever a new version is listed (set with `add-mod.ps1 -AutoNews`). |
| `defenderBlocks` | `true` = Windows Defender tries to block this download: FOMPU marks the mod with a warning triangle. Switched on by `add-mod.ps1` when this PC's Defender blocks the download (`tools/test-defender.ps1`), or by hand (`-DefenderBlocks`, off with `-DefenderAllows`); the daily check keeps it as it is. |
| `warnings` | Why an antivirus program might warn about the file, as short sentences. Written by `add-mod.ps1` and the daily check from the file's footprint (`Get-ModWarnings` in `tools/lib/ModScan.ps1`). FOMPU shows them only for a mod with `defenderBlocks`. It says what the code can do, not that it is safe or harmful. |

### Mod news

For each mod you decide at approval time. With `-AutoNews`, the release notes are copied automatically (also by the
daily check), as plain text, cut off at "Install" and after 25 lines. Without it, a new version has no news unless you
write it: `add-mod.ps1 -Url <same link> -News:"- what changed"` (keep the colon: without it a text starting with a dash is read as an option). Nobody reads copied notes before players see them, so
turn the switch on only for mods whose notes you trust.

`format` is the file's layout version. A Mod Menu that's older than the format says so instead of guessing.

## Testing without GitHub

Put a list at `<game>\UserData\ModMenu\registry-test.json` and the Mod Menu uses it instead, with a purple TEST LIST
note. Only a test list may use `file:///` links. Delete the file to go back to the real list.
