// Instances.cs - part of FOMPU: the saved game folders ("instances") and FOMPU's own little settings file.
//
// WHAT AN INSTANCE IS
//   Like the instances of the Prism launcher: one game folder with its own Mods, settings and MelonLoader. This game has
//   no installer, so players often keep several folders side by side (the current test build, an older build, a copy
//   for trying mods). Each of those is an instance. FOMPU keeps a list, one is "selected", and everything in the window
//   works on the selected one.
//
// RULES
//   - Only folders the player picks are added. "Forget" removes an instance from FOMPU's list and never touches the
//     folder. COPY makes a new instance by copying a whole game folder into a NEW, EMPTY folder (links are skipped).
//   - NOTE: the game keeps its saves outside its folder (AppData\LocalLow\...), so all instances SHARE progress and
//     settings stored there. A copied instance gets its own Mods and UserData, not its own saves.
//
// WHERE THINGS ARE SAVED
//   <data folder>\instances.txt   one line per instance:  name|folder        (data folder = %APPDATA%\FOMPU, or --data)
//   <data folder>\settings.txt    key=value lines (selected instance, Discord on/off, dark mode on/off)
//   Nothing secret is stored: only folder names and a few switches.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Fompu
{
    internal sealed class Instance
    {
        public string Name, Folder;
        public override string ToString() { return Name; }   // what the drop-down list shows
    }

    internal sealed class Settings
    {
        public readonly string Dir;
        public readonly List<Instance> Instances = new List<Instance>();
        public string Selected = "";        // the selected instance's folder
        public bool DiscordOn = true;       // show FOMPU on the player's Discord status (only if an Application ID is set)
        public bool DarkOn = true;          // dark mode (Theme.cs); on unless the player switched it off

        public Settings(string dataDir)
        {
            Dir = dataDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FOMPU");
            try
            {
                string list = Path.Combine(Dir, "instances.txt");
                if (File.Exists(list))
                    foreach (string line in File.ReadAllLines(list))
                    {
                        int bar = line.IndexOf('|');
                        if (bar > 0 && Game.Looks(line.Substring(bar + 1))) Instances.Add(new Instance { Name = line.Substring(0, bar), Folder = line.Substring(bar + 1) });
                    }
                string set = Path.Combine(Dir, "settings.txt");
                if (File.Exists(set))
                    foreach (string line in File.ReadAllLines(set))
                    {
                        if (line.StartsWith("selected=")) Selected = line.Substring(9);
                        if (line == "discord=0") DiscordOn = false;
                        if (line == "dark=0") DarkOn = false;
                    }
            }
            catch { }   // a damaged settings file just means "start empty"
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var sb = new StringBuilder();
                foreach (Instance i in Instances) sb.AppendLine(i.Name.Replace("|", "/") + "|" + i.Folder);
                File.WriteAllText(Path.Combine(Dir, "instances.txt"), sb.ToString());
                File.WriteAllText(Path.Combine(Dir, "settings.txt"), "selected=" + Selected + "\r\ndiscord=" + (DiscordOn ? "1" : "0") + "\r\ndark=" + (DarkOn ? "1" : "0") + "\r\n");
            }
            catch { }
        }

        public Instance Find(string folder)
        {
            foreach (Instance i in Instances)
                if (string.Equals(i.Folder.TrimEnd('\\'), (folder ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return i;
            return null;
        }

        // Adds a game folder (nothing happens if it is already there). Returns the instance, or null if it isn't a game folder.
        public Instance Add(string folder, string name)
        {
            if (!Game.Looks(folder)) return null;
            Instance have = Find(folder);
            if (have != null) return have;
            var i = new Instance { Name = string.IsNullOrWhiteSpace(name) ? new DirectoryInfo(folder).Name : name.Trim(), Folder = folder.TrimEnd('\\') };
            Instances.Add(i);
            Save();
            return i;
        }
    }

    internal static class Copier
    {
        // Copies a whole game folder into a NEW or EMPTY folder. Links/junctions are skipped (they could point anywhere).
        // Throws a readable message instead of overwriting anything. "say" gets a line every so often.
        public static void CopyGame(string source, string dest, Action<string> say)
        {
            string s = Path.GetFullPath(source).TrimEnd('\\'), d = Path.GetFullPath(dest).TrimEnd('\\');
            if (d.StartsWith(s + "\\", StringComparison.OrdinalIgnoreCase) || string.Equals(s, d, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The new folder can't be the same as, or inside, the folder being copied.");
            if (Directory.Exists(d) && (Directory.GetFileSystemEntries(d).Length > 0))
                throw new InvalidOperationException("The new folder must be empty (nothing is ever overwritten).");
            int files = 0;
            Copy(s, d, say, ref files);
            say("Copied " + files + " files.");
        }

        private static void Copy(string from, string to, Action<string> say, ref int files)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from))
            {
                if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0) continue;
                File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
                if (++files % 200 == 0) say("Copied " + files + " files...");
            }
            foreach (string sub in Directory.GetDirectories(from))
            {
                if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                Copy(sub, Path.Combine(to, Path.GetFileName(sub)), say, ref files);
            }
        }

        // Size of a folder in bytes (links skipped), for the "this will copy about 600 MB" question.
        public static long SizeOf(string folder)
        {
            long total = 0;
            foreach (string f in Directory.GetFiles(folder)) if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) == 0) total += new FileInfo(f).Length;
            foreach (string d in Directory.GetDirectories(folder)) if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0) total += SizeOf(d);
            return total;
        }
    }

    internal static class GameVersion
    {
        // The game's version, read the way VOIDMODS\build.ps1 does: it is plain text inside <game>_Data\globalgamemanagers,
        // e.g. "0.9.71-alpha (test 2)". Returns a tag like "0.9.71-test2", or "unknown".
        public static string Of(string gameFolder)
        {
            try
            {
                string[] data = Directory.GetDirectories(gameFolder, "*_Data");
                if (data.Length == 0) return "unknown";
                string file = Path.Combine(data[0], "globalgamemanagers");
                if (!File.Exists(file)) return "unknown";
                // Latin1 turns every byte into one character, so the file can be searched like text.
                string text = Encoding.GetEncoding("iso-8859-1").GetString(File.ReadAllBytes(file));
                Match m = Regex.Match(text, @"(\d+\.\d+(?:\.\d+)?)-alpha(?: \(test(?: (\d+))?\))?");
                if (!m.Success) return "unknown";
                string tag = m.Groups[1].Value;
                if (m.Value.Contains("(test")) tag += "-test" + m.Groups[2].Value;
                return tag;
            }
            catch { return "unknown"; }
        }

        // The game build a listed file was made for, always written "FOMP<game>" so old and new names compare equal:
        // "FOMP0.9.71-test2" out of "Mod-1.2.0-FOMP0.9.71-test2.dll" (old style) and out of "Mod-1.2.0-0.9.71-test2.dll"
        // (new style since 2026-12-12), or "" when the name says nothing about the game build.
        // Regex: -\d+(\.\d+)+ = the mod version, "-", an optional FOMP, the game version as group 1, and (?=...) = a look-ahead:
        // the name must end in .dll or .zip right after it (checked, not consumed).
        public static string BuiltFor(string fileName)
        {
            Match m = Regex.Match(fileName ?? "", @"-\d+(?:\.\d+)+-(?:FOMP)?(\d+\.\d+(?:\.\d+)?(?:-test\d*)?)(?=\.(?:dll|zip)$)");
            return m.Success ? "FOMP" + m.Groups[1].Value : "";
        }
    }
}
