// Installer.cs - part of ModMenu: finds a listed mod on disk, and installs or updates it safely.
//
// WHAT IT DOES
//   - Where(): where a listed mod's file is now (Mods = on, Mods\Disabled or .dll.dis = off), and which version
//     MelonLoader loaded this session.
//   - Install(): downloads the approved file, checks its SHA-256 fingerprint against the list, and only if it
//     matches puts it in the Mods folder. For a .zip release the mod DLL (and any sounds/readme listed in its install
//     plan) are taken out of the zip first: ZipInstall.cs. An older copy is MOVED to <game>\UserData\ModMenu\Backups first, so an
//     update can always be undone by hand (put the backup back into Mods).
//
// WHY MOVE INSTEAD OF OVERWRITE
//   While the game runs, Windows keeps the loaded mod files open, so overwriting one fails. Moving (renaming) a
//   loaded file is allowed, which the INSTALLED MODS switches already rely on. The new file is written next to it
//   first under a temporary name (.download, which MelonLoader ignores) and only renamed to .dll when complete, so a
//   half-written mod can never be loaded. MelonLoader loads mods at start-up, so updates count after a restart.
//
// SHA-256
//   A "hash": a 64-character fingerprint computed from every byte of a file. Change one byte and the fingerprint is
//   completely different, so a matching fingerprint means "exactly the file Voidmaster01 approved".

using System;
using System.IO;
using System.Security.Cryptography;
using MelonLoader;
using MelonLoader.Utils;

namespace ModMenu
{
    // Where a listed mod is on this PC right now.
    internal sealed class Found
    {
        public string Path;           // the file, or null when it isn't installed
        public bool On;               // in Mods\ as .dll (MelonLoader loads it at start-up)
        public string LoadedVersion;  // the version MelonLoader loaded this session, or null
    }

    internal static class Installer
    {
        private static string Mods { get { return MelonEnvironment.ModsDirectory; } }
        public static string BackupsDir { get { return Path.Combine(ModList.Folder, "Backups"); } }

        // MAIN THREAD (it asks MelonLoader which mods are loaded).
        public static Found Where(ListedMod m)
        {
            var f = new Found();
            // 1. Loaded this session: MelonLoader knows the real file, even if the player renamed it.
            foreach (MelonMod mod in MelonMod.RegisteredMelons)
            {
                if (!string.Equals(mod.Info.Name, m.Id, StringComparison.OrdinalIgnoreCase))
                    continue;
                f.LoadedVersion = mod.Info.Version;
                try
                {
                    string loc = mod.MelonAssembly.Location;
                    if (File.Exists(loc))
                    {
                        f.Path = loc;
                        f.On = true;
                        return f;
                    }
                }
                catch { } // no file location: fall through to the file name checks
            }
            // 2. By file name: on (Mods\X.dll), or switched off (Mods\Disabled\X.dll, Mods\X.dll.dis/.disabled).
            //    The name can be the list's file name, the old plain "<Id>.dll", or any versioned name
            //    "<Id>-<version>-FOMP<game>.dll" (VOIDMODS' naming since 2026-11-28), so an older copy is found too.
            string on = FindNamed(Mods, m, ".dll");
            if (on != null) { f.Path = on; f.On = true; return f; }
            string off = FindNamed(Path.Combine(Mods, "Disabled"), m, ".dll") ?? FindNamed(Mods, m, ".dll.dis") ?? FindNamed(Mods, m, ".dll.disabled");
            if (off != null) f.Path = off;
            return f;
        }

        // A file of this mod in a folder, ending in "ending": first the exact list name, then <Id>.dll, then the newest
        // <Id>-<digit>....dll. null = none. Regex: ^Id = starts with the id, -\d = a dash and a digit (a version, so
        // "ModConfigsExtra.dll" or "ModConfigs-Helper.dll" don't count), .* = anything, then the ending.
        private static string FindNamed(string dir, ListedMod m, string ending)
        {
            if (!Directory.Exists(dir))
                return null;
            string exact = Path.Combine(dir, m.InstallName.Substring(0, m.InstallName.Length - 4) + ending); // InstallName ends in ".dll"
            if (File.Exists(exact)) return exact;
            string plain = Path.Combine(dir, m.Id + ending);
            if (File.Exists(plain)) return plain;
            var versioned = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(m.Id) + @"-\d.*" + System.Text.RegularExpressions.Regex.Escape(ending) + "$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            string best = null;
            foreach (string path in Directory.GetFiles(dir))
                if (versioned.IsMatch(Path.GetFileName(path)) && (best == null || File.GetLastWriteTime(path) > File.GetLastWriteTime(best)))
                    best = path;
            return best;
        }

        public static string Sha256Of(byte[] data)
        {
            // SHA256.HashData gives 32 bytes; Convert.ToHexString writes them as 64 hex characters.
            return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        }

        public static string Sha256OfFile(string path)
        {
            try { return Sha256Of(File.ReadAllBytes(path)); }
            catch { return ""; }
        }

        // BACKGROUND THREAD (no Unity here). target = the file to replace, or null to install into Mods\<file>.
        // Throws with a readable message when something is wrong; nothing in Mods is changed in that case.
        public static void Install(ListedMod m, string target, bool test)
        {
            // 1. Download and check the fingerprint BEFORE touching the Mods folder.
            byte[] data = ModList.Fetch(m.Url, test);
            string got = Sha256Of(data);
            if (got != m.Sha256)
                throw new InvalidOperationException("the downloaded " + m.File + " is NOT the approved file (fingerprint " +
                    got.Substring(0, 12) + "... instead of " + m.Sha256.Substring(0, 12) + "...). Nothing was installed.");

            // A zip: take out exactly the files of the approved install plan (ZipInstall.cs). "data" then becomes the
            // mod DLL alone, and the extra files (sounds, readme...) are put in place BEFORE the DLL is swapped, so a
            // problem with them stops the install while the old mod is still untouched.
            string extrasNote = "";
            if (m.Zip != null)
            {
                ZipInstall.Unpacked zipped = ZipInstall.Unpack(data, m.Zip);
                extrasNote = " " + ZipInstall.PlaceExtras(Mods, zipped.Extras) + ".";
                data = zipped.Dll;
            }

            // The new file always gets the list's install name (the file name for a .dll, the plan's name for a zip, e.g.
            // ModConfigs-1.1.0-FOMP0.9.71-test2.dll or WhosThere.dll), in the folder of
            // the copy it replaces. "old" is that copy, which may have another name (an older version's, or a plain
            // ModConfigs.dll), so updating never leaves two copies of one mod for MelonLoader to load.
            string old = target;
            string dest = Path.Combine(target != null ? Path.GetDirectoryName(target) : Mods, m.InstallName);
            string temp = dest + ".download";
            File.WriteAllBytes(temp, data);

            // 2. Move the old copy into Backups (name: file-version-date.dll), then rename the new file into place.
            //    If a file already sits at the new name (and isn't the old copy), it is backed up as well.
            string backup = null, backup2 = null;
            try
            {
                Directory.CreateDirectory(BackupsDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                string baseName = Path.Combine(BackupsDir, m.Id + "-before-" + m.Version + "-" + stamp);
                if (old != null && File.Exists(old))
                {
                    backup = baseName + ".dll";
                    File.Move(old, backup);
                }
                if (File.Exists(dest))
                {
                    backup2 = baseName + "-2.dll";
                    File.Move(dest, backup2);
                }
                File.Move(temp, dest);
            }
            catch
            {
                // Put everything back as it was, then let the caller show the error.
                if (backup2 != null && File.Exists(backup2) && !File.Exists(dest))
                    File.Move(backup2, dest);
                if (backup != null && File.Exists(backup) && !File.Exists(old))
                    File.Move(backup, old);
                if (File.Exists(temp))
                    File.Delete(temp); // our own unfinished download, never a player's file
                throw;
            }
            MelonLogger.Msg("[ModMenu] Installed " + m.Name + " " + m.Version + " -> " + dest +
                (backup != null ? " (old copy: " + backup + ")" : "") + "." + extrasNote + " It loads after a restart.");
        }

        // Compares two version texts like "1.10.0" and "1.9". +1 = a is newer, -1 = b is newer, 0 = same.
        // System.Version understands "1.2.3"; anything after a '-' or '+' (like "1.0.0-beta") is ignored.
        public static int CompareVersions(string a, string b)
        {
            Version va, vb;
            if (Version.TryParse(Clean(a), out va) && Version.TryParse(Clean(b), out vb))
                return va.CompareTo(vb);
            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static string Clean(string v)
        {
            if (v == null) return "";
            int cut = v.IndexOfAny(new[] { '-', '+', ' ' });
            string s = (cut >= 0 ? v.Substring(0, cut) : v).TrimStart('v', 'V');
            return s.Contains(".") ? s : s + ".0"; // Version needs at least "major.minor"
        }
    }
}
