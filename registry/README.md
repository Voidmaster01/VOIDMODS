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
   pwsh -NoProfile -File tools\add-mod.ps1 -Url <direct .dll link> -About "one line" -Page <repo or release page>
   ```
   It downloads the DLL, takes its SHA-256 fingerprint, and reads its id, version, author and the mods it needs from
   the DLL itself. To update a mod that's already listed, `-Url` is enough.
4. Commit `registry/mods.json` and `registry/footprints/<id>.json`, and push. (Pull first: the automatic check
   pushes to `main` too.)

**A new release the automatic check holds needs step 3 again**, also for ModConfigs, Voidcons and ModMenu. The list
holds the fingerprint of one exact file. If you re-upload a DLL to the same release tag without a higher version, the
check holds it and the Mod Menu refuses the new file as "not the approved file" until you run step 3.

Right now the list points at the **Beta** releases (`ModConfigs-Beta`, `ModMenu-Beta`, `Voidcons-Beta`), whose file
names contain the version. Replacing a Beta release therefore breaks the old link until the list is updated: after
publishing, start **Actions → Check mod updates** by hand, and run step 3 for anything it holds.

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
| `file` | The file name in the Mods folder (a plain `.dll` name, no folders). |
| `url` | A direct `https://` download link to exactly that file. |
| `sha256` | The fingerprint of that file. A download that doesn't match is never installed. |
| `requires` | The ids of mods it needs. They're installed along with it if they're missing. |
| `page` | A web page about the mod. |
| `news` | What is new in the listed version. Shown at the end of the game's WHAT'S NEW screen, for installed mods only. Empty = "Updated to version X." |
| `autoNews` | `true` = copy `news` from the GitHub release notes whenever a new version is listed (set with `add-mod.ps1 -AutoNews`). |

### Mod news

For each mod you decide at approval time. With `-AutoNews`, the release notes are copied automatically (also by the
daily check), as plain text, cut off at "Install" and after 25 lines. Without it, a new version has no news unless you
write it: `add-mod.ps1 -Url <same link> -News:"- what changed"` (keep the colon: without it a text starting with a dash is read as an option). Nobody reads copied notes before players see them, so
turn the switch on only for mods whose notes you trust.

`format` is the file's layout version. A Mod Menu that's older than the format says so instead of guessing.

## Testing without GitHub

Put a list at `<game>\UserData\ModMenu\registry-test.json` and the Mod Menu uses it instead, with a purple TEST LIST
note. Only a test list may use `file:///` links. Delete the file to go back to the real list.
