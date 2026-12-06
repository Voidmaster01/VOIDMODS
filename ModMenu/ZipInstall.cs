// ZipInstall.cs - part of ModMenu: unpacks a mod's .zip release SAFELY, following the plan Voidmaster01 approved.
//
// WHAT IT DOES
//   A listed mod may be a .zip instead of a plain .dll. The list entry then carries an INSTALL PLAN, written by
//   tools\add-mod.ps1 (tools\lib\ModZip.ps1) when the zip was approved:
//       "zip": { "dll":    { "from": "Thing/Thing(melon).dll", "to": "Thing.dll", "sha256": "..." },
//                "extras": [ { "from": "Thing/ConnectionAudio/connect.wav", "to": "ConnectionAudio/connect.wav" } ] }
//   "from" = the file's name inside the zip, "to" = its place under the Mods folder. This file only FOLLOWS that plan:
//   it never guesses a layout, and it re-checks every rule itself, because the list is downloaded from the internet
//   and nothing in it is trusted until checked.
//
// THE RULES (the same ones tools\lib\ModZip.ps1 uses when it makes the plan)
//   - The only thing written outside a mod's own folders is ONE .dll, with a plain name, directly in Mods.
//   - Every other file ("extra") goes in a folder under Mods (never directly in Mods, never Mods\Disabled and never a
//     folder named like MelonLoader's own: UserData, UserLibs, Plugins, MelonLoader), with plain
//     names (letters, digits, . _ - and spaces), and its type must be on the allowed list (documents, settings,
//     pictures, sounds - no programs).
//   - The game's main folder, MelonLoader, UserData and the like are never written: every destination is checked to
//     be really inside the Mods folder.
//   - At most 200 extras, 50 MB per file, 100 MB in all, counted on the REAL unpacked bytes (a zip's own size
//     numbers can lie, which is how "zip bombs" work).
//   - The DLL's fingerprint must match the plan, on top of the fingerprint of the whole zip (Installer.cs checks that).
//   - A file the player already has is KEPT (a sound they replaced, a config they edited). Only readme/text files
//     (.md .txt) are replaced by the new version's.
//
// THREADS
//   Runs on the background thread of the install job (no Unity calls here; only files and bytes).
//
// ONE COPY OF THE RULES
//   This file is compiled twice: into ModMenu (inside the game) and into FOMPU, the outside-the-game manager (FOMPU\).
//   It therefore uses only what both .NET versions have, and needs a class Installer with Sha256Of(byte[]) next to it.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace ModMenu
{
    // The install plan of a zip entry, as read from the list.
    internal sealed class ZipPlan
    {
        public string DllFrom;      // the mod DLL's name inside the zip
        public string DllTo;        // its file name in Mods, e.g. "WhosThere.dll"
        public string DllSha256;    // fingerprint of that DLL alone (lower case hex)
        public List<string[]> Extras = new List<string[]>();   // each: { from, to }
    }

    internal static class ZipInstall
    {
        public const long MaxFile = 50L * 1024 * 1024;
        public const long MaxTotal = 100L * 1024 * 1024;
        public const int MaxExtras = 200;

        // File types an extra may have: documents, settings, pictures and sounds. Never programs or archives.
        private static readonly HashSet<string> ExtraTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".md", ".txt", ".json", ".cfg", ".ini", ".toml", ".xml", ".wav", ".ogg", ".mp3", ".flac", ".png", ".jpg", ".jpeg", ".gif", ".bmp" };

        // Folders no extra file may start in: Mods\Disabled holds switched-off mods, the rest belong to MelonLoader.
        private static readonly string[] ReservedFolders = { "Disabled", "UserData", "UserLibs", "Plugins", "MelonLoader" };

        // Regex: ^ start, one allowed first character, then up to 99 of the allowed characters, $ end.
        private static readonly Regex Segment = new Regex(@"^[A-Za-z0-9_][A-Za-z0-9._ -]{0,99}$");
        // Windows' reserved device names (CON, NUL, COM1 ..., also with an extension) can't be file names.
        private static readonly Regex Reserved = new Regex(@"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\..*)?$", RegexOptions.IgnoreCase);
        private static readonly Regex DllName = new Regex(@"^[A-Za-z0-9._-]+\.dll$", RegexOptions.IgnoreCase);
        private static readonly Regex Hex64 = new Regex("^[0-9a-fA-F]{64}$");

        // One file or folder name: plain characters, doesn't end in "." or space, isn't a reserved device name.
        private static bool SafeSegment(string s)
        {
            return Segment.IsMatch(s) && !s.EndsWith(".") && !s.EndsWith(" ") && !Reserved.IsMatch(s);
        }

        // Checks a plan's destinations before anything is downloaded or written. null = fine, else what is wrong.
        public static string CheckPlan(ZipPlan p)
        {
            if (p == null || string.IsNullOrEmpty(p.DllFrom)) return "the install plan names no .dll";
            if (p.DllTo == null || !DllName.IsMatch(p.DllTo)) return "the install plan's .dll name must be a plain name ending in .dll";
            if (p.DllSha256 == null || !Hex64.IsMatch(p.DllSha256)) return "the install plan's .dll fingerprint must be 64 hex characters";
            if (p.Extras.Count > MaxExtras) return "the install plan lists more than " + MaxExtras + " extra files";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] x in p.Extras)
            {
                string from = x[0], to = x[1];
                if (string.IsNullOrEmpty(from)) return "an extra file has no name in the zip";
                if (string.IsNullOrEmpty(to) || to.Length > 200) return "an extra file has no (or a too long) destination";
                string[] parts = to.Split('/');
                if (parts.Length < 2) return "an extra file may not go directly into Mods (" + to + ")";
                foreach (string part in parts)
                    if (!SafeSegment(part)) return "an extra file's destination has a name that isn't allowed (" + to + ")";
                foreach (string reserved in ReservedFolders)
                    if (string.Equals(parts[0], reserved, StringComparison.OrdinalIgnoreCase)) return "the folder name " + reserved + " is reserved (" + to + ")";
                if (!ExtraTypes.Contains(Path.GetExtension(to))) return "this kind of file may not be installed (" + to + ")";
                if (!seen.Add(to)) return "two extra files go to the same place (" + to + ")";
            }
            return null;
        }

        // What Unpack() gives back: the DLL's bytes and each extra's destination with its bytes.
        public sealed class Unpacked
        {
            public byte[] Dll;
            public List<KeyValuePair<string, byte[]>> Extras = new List<KeyValuePair<string, byte[]>>();
        }

        // Opens the zip (from memory) and reads exactly the files the plan names. Throws a readable message if
        // anything is missing, too big or doesn't match. Nothing is written to disk here.
        public static Unpacked Unpack(byte[] zipBytes, ZipPlan plan)
        {
            string problem = CheckPlan(plan);
            if (problem != null) throw new InvalidOperationException(problem);

            using (var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read))
            {
                // Index the zip by name (with \ treated as /). Two entries with the same name apart from upper/lower
                // case are refused, so a name always points at one file.
                var byName = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry e in archive.Entries)
                {
                    string name = e.FullName.Replace('\\', '/');
                    if (name.EndsWith("/")) continue;
                    if (byName.ContainsKey(name))
                        throw new InvalidOperationException("the zip holds two files whose names differ only in upper/lower case (" + name + ")");
                    byName[name] = e;
                }

                long total = 0;
                var result = new Unpacked();
                result.Dll = ReadEntry(byName, plan.DllFrom, ref total);
                if (!string.Equals(Installer.Sha256Of(result.Dll), plan.DllSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("the .dll inside the zip is not the one that was approved. Nothing was installed.");
                foreach (string[] x in plan.Extras)
                    result.Extras.Add(new KeyValuePair<string, byte[]>(x[1], ReadEntry(byName, x[0], ref total)));
                return result;
            }
        }

        // Reads one file from the zip, counting the REAL bytes as they come out, and stopping when a limit is passed.
        private static byte[] ReadEntry(Dictionary<string, ZipArchiveEntry> byName, string from, ref long total)
        {
            ZipArchiveEntry e;
            if (!byName.TryGetValue(from.Replace('\\', '/'), out e))
                throw new InvalidOperationException("the zip doesn't hold " + from + " (the list and the zip don't match)");
            using (Stream s = e.Open())
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[81920];
                long size = 0;
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    size += n;
                    if (size > MaxFile) throw new InvalidOperationException(from + " is bigger than 50 MB");
                    if (total + size > MaxTotal) throw new InvalidOperationException("the zip unpacks to more than 100 MB");
                    ms.Write(buffer, 0, n);
                }
                total += size;
                return ms.ToArray();
            }
        }

        // Writes the extra files under the Mods folder. Returns a short summary for the log.
        // - Every destination is resolved to a full path and must lie INSIDE the Mods folder.
        // - A file is written under a temporary name (.download, which MelonLoader ignores) and renamed when complete.
        // - A file that already exists is kept, except .md/.txt, which are replaced.
        public static string PlaceExtras(string modsDir, List<KeyValuePair<string, byte[]>> extras)
        {
            string root = Path.GetFullPath(modsDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            int written = 0, kept = 0;
            foreach (KeyValuePair<string, byte[]> x in extras)
            {
                string full = Path.GetFullPath(Path.Combine(modsDir, x.Key.Replace('/', Path.DirectorySeparatorChar)));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("an extra file would land outside the Mods folder (" + x.Key + ")");
                string ext = Path.GetExtension(full);
                bool text = string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase);
                if (File.Exists(full) && !text) { kept++; continue; }       // the player's own file stays
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                string temp = full + ".download";
                File.WriteAllBytes(temp, x.Value);
                if (File.Exists(full)) File.Delete(full);                   // an existing readme is replaced (the overload File.Move(a, b, true)
                File.Move(temp, full);                                      // doesn't exist on .NET Framework, which FOMPU also compiles this for)
                written++;
            }
            return written + " extra file(s) written" + (kept > 0 ? ", " + kept + " kept as the player had them" : "");
        }
    }
}
