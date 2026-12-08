// Core.cs - part of FOMPU (the Mod Menu as a separate Windows app): everything that is not a window.
//
// WHAT IT DOES
//   - Registry: downloads the SAME approved mod list the in-game Mod Menu uses (registry/mods.json on GitHub) and turns it
//     into Mod objects. Broken entries are skipped, like in the game (ModMenu\ModList.cs; keep the two in step).
//   - Game: knows the game folder (Mods, Mods\Disabled, the backup folder), whether the game is running, and whether
//     MelonLoader is installed.
//   - Store: finds a listed mod's file on disk, installs / updates it, switches it on or off, and removes it.
//
// THE RULES ARE THE GAME'S RULES
//   Installing works exactly like ModMenu\Installer.cs: the download must match the list's SHA-256 fingerprint before
//   anything is touched; a zip is unpacked by ModMenu\ZipInstall.cs (compiled into this app too, so there is ONE copy of
//   the zip rules); an old copy is MOVED to UserData\ModMenu\Backups (never deleted), so everything can be undone by hand.
//   Unlike the game, this app refuses to change anything while the game is running, and never closes it.
//
// WHY .NET FRAMEWORK (not .NET 6/8)
//   This app is built for the .NET Framework 4.x that comes with Windows 10 and 11, so players install nothing extra.
//   That is why the list is read with JavaScriptSerializer instead of System.Text.Json.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// ZipInstall.cs (shared with the game's Mod Menu) lives in the namespace ModMenu and asks for ModMenu.Installer.Sha256Of.
// This small stand-in gives it that, so the very same file compiles here.
namespace ModMenu
{
    internal static class Installer
    {
        public static string Sha256Of(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
    }
}

namespace Fompu
{
    // One approved mod from the list.
    internal sealed class Mod
    {
        public string Id, Name, Author, Version, About, File, Url, Sha256, Page, News;
        public ModMenu.ZipPlan Zip;                 // only for a .zip release (see ZipInstall.cs)
        public string[] Requires = new string[0];   // ids of mods it needs
        public string[] Warnings = new string[0];   // why an antivirus program might warn about it (from the list)
        public bool DefenderBlocks;                 // Windows Defender has blocked its download (set by hand in the list)
        // The mod DLL's file name in Mods: the file itself, or the plan's name for a zip.
        public string InstallName { get { return Zip != null ? Zip.DllTo : File; } }
        // The fingerprint of the DLL as it sits in Mods (for a zip: the DLL inside, not the zip).
        public string InstalledSha256 { get { return Zip != null ? Zip.DllSha256.ToLowerInvariant() : Sha256; } }
    }

    // ---------------------------------------------------------------------------------------------------------------
    internal static class Registry
    {
        public const string ListUrl = "https://raw.githubusercontent.com/Voidmaster01/VOIDMODS/main/registry/mods.json";
        private static readonly Regex SafeFile = new Regex(@"^[A-Za-z0-9._-]+\.(dll|zip)$", RegexOptions.IgnoreCase);
        private static readonly Regex Hex64 = new Regex("^[0-9a-fA-F]{64}$");

        // Downloads a file into memory. https only. The size is capped, so a wrong link can't fill the PC.
        // TLS 1.2 is switched on by hand because older .NET Framework versions don't use it by default
        // (3072 is the number of SecurityProtocolType.Tls12, which this old framework has no name for).
        public static byte[] Fetch(string url, long maxBytes)
        {
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Only https:// download links are allowed: " + url);
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "FOMPU";
            req.Timeout = 30000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[81920];
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ms.Write(buffer, 0, n);
                    if (ms.Length > maxBytes) throw new InvalidOperationException("The download is bigger than allowed.");
                }
                return ms.ToArray();
            }
        }

        // Gets the list. On failure returns null and says why in "error".
        public static List<Mod> Download(out string error)
        {
            error = null;
            try { return Parse(Encoding.UTF8.GetString(Fetch(ListUrl, 5 * 1024 * 1024)), out error); }
            catch (WebException e) { error = "Couldn't reach GitHub: " + e.Message; }
            catch (Exception e) { error = "Couldn't get the mod list: " + e.Message; }
            return null;
        }

        // Reads the JSON. JavaScriptSerializer turns objects into Dictionary<string, object> and lists into object[].
        public static List<Mod> Parse(string json, out string error)
        {
            error = null;
            var list = new List<Mod>();
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = ser.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null || !(root.ContainsKey("mods") && root["mods"] is IEnumerable)) { error = "The mod list has no \"mods\" list in it."; return null; }
            if (root.ContainsKey("format") && root["format"] is int && (int)root["format"] > 1)
            { error = "The mod list is newer than this FOMPU. Download the newest FOMPU."; return null; }
            foreach (object o in (IEnumerable)root["mods"])
            {
                var e = o as Dictionary<string, object>;
                if (e == null) continue;
                Mod m = Read(e);
                if (Check(m) == null) list.Add(m);       // a broken entry is simply left out (the game logs it)
            }
            return list;
        }

        private static string Text(Dictionary<string, object> e, string name)
        {
            object v;
            return e != null && e.TryGetValue(name, out v) ? v as string : null;
        }

        private static Mod Read(Dictionary<string, object> e)
        {
            var m = new Mod
            {
                Id = Text(e, "id"), Name = Text(e, "name"), Author = Text(e, "author"), Version = Text(e, "version"),
                About = Text(e, "about"), File = Text(e, "file"), Url = Text(e, "url"), Page = Text(e, "page"),
                Sha256 = (Text(e, "sha256") ?? "").ToLowerInvariant(), News = Text(e, "news") ?? ""
            };
            object blocks;
            m.DefenderBlocks = e.TryGetValue("defenderBlocks", out blocks) && blocks is bool && (bool)blocks;
            if (string.IsNullOrEmpty(m.Name)) m.Name = m.Id;
            object req;
            if (e.TryGetValue("requires", out req) && req is IEnumerable && !(req is string))
            {
                var r = new List<string>();
                foreach (object x in (IEnumerable)req) if (x is string) r.Add((string)x);
                m.Requires = r.ToArray();
            }
            // "warnings": short sentences written by the list tools. The list comes from the internet, so it is limited
            // here: at most 8 lines of 200 characters each, with no control characters.
            object warn;
            if (e.TryGetValue("warnings", out warn) && warn is IEnumerable && !(warn is string))
            {
                var w = new List<string>();
                foreach (object x in (IEnumerable)warn)
                {
                    if (w.Count >= 8) break;
                    string line = Regex.Replace(x as string ?? "", @"\p{C}+", " ").Trim();   // \p{C} = invisible "control" characters
                    if (line.Length > 200) line = line.Substring(0, 200) + "...";
                    if (line.Length > 0) w.Add(line);
                }
                m.Warnings = w.ToArray();
            }
            object z;
            if (e.TryGetValue("zip", out z) && z is Dictionary<string, object>)
            {
                var zd = (Dictionary<string, object>)z;
                object dll;
                if (zd.TryGetValue("dll", out dll) && dll is Dictionary<string, object>)
                {
                    var dd = (Dictionary<string, object>)dll;
                    m.Zip = new ModMenu.ZipPlan { DllFrom = Text(dd, "from"), DllTo = Text(dd, "to"), DllSha256 = Text(dd, "sha256") };
                    object ex;
                    if (zd.TryGetValue("extras", out ex) && ex is IEnumerable)
                        foreach (object x in (IEnumerable)ex)
                        {
                            var xd = x as Dictionary<string, object>;
                            m.Zip.Extras.Add(new[] { Text(xd, "from"), Text(xd, "to") });
                        }
                }
            }
            return m;
        }

        // null = usable; otherwise what is wrong (the same checks as ModMenu\ModList.cs).
        private static string Check(Mod m)
        {
            if (string.IsNullOrEmpty(m.Id)) return "no id";
            if (string.IsNullOrEmpty(m.Version)) return "no version";
            if (m.File == null || !SafeFile.IsMatch(m.File)) return "bad file name";
            if (m.File.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string plan = ModMenu.ZipInstall.CheckPlan(m.Zip);
                if (plan != null) return plan;
            }
            else m.Zip = null;
            if (m.Url == null || !m.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return "bad download link";
            if (!Hex64.IsMatch(m.Sha256)) return "bad fingerprint";
            return null;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Where a listed mod is on this PC.
    internal enum Where { NotInstalled, On, Off }

    internal sealed class Found
    {
        public Where State;
        public string Path;        // the file, or null
        public bool SameAsList;    // its fingerprint matches the listed file exactly
    }

    internal sealed class Game
    {
        public readonly string Folder;
        public Game(string folder) { Folder = folder; }

        public string Exe { get { return Path.Combine(Folder, "FNAF Online Multiplayer.exe"); } }
        public string Mods { get { return Path.Combine(Folder, "Mods"); } }
        public string Disabled { get { return Path.Combine(Mods, "Disabled"); } }
        public string Backups { get { return Path.Combine(Folder, "UserData", "ModMenu", "Backups"); } }

        // A folder is "the game" when its exe is there.
        public static bool Looks(string folder) { return !string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, "FNAF Online Multiplayer.exe")); }

        // MelonLoader is installed when its folder and its loader file (version.dll) are there.
        public bool HasMelonLoader { get { return Directory.Exists(Path.Combine(Folder, "MelonLoader")) && File.Exists(Path.Combine(Folder, "version.dll")); } }

        // True when THIS game's exe is running. Only the exe's own path is compared, so a game in another folder doesn't
        // count. If Windows won't tell the path (another user's process), it counts as running, to be safe.
        public bool IsRunning()
        {
            foreach (Process p in Process.GetProcessesByName("FNAF Online Multiplayer"))
            {
                try { if (string.Equals(p.MainModule.FileName, Exe, StringComparison.OrdinalIgnoreCase)) return true; }
                catch { return true; }
                finally { p.Dispose(); }
            }
            return false;
        }
    }

    internal static class Store
    {
        // Finds the mod's file: Mods\X.dll = on; Mods\Disabled\X.dll or Mods\X.dll.dis = off. The name can be the install
        // name, the plain <Id>.dll, or any versioned <Id>-<digit>....dll (older copies), like ModMenu\Installer.cs.
        public static Found Find(Game g, Mod m)
        {
            string on = Named(g.Mods, m, ".dll");
            if (on != null) return Make(Where.On, on, m);
            string off = Named(g.Disabled, m, ".dll") ?? Named(g.Mods, m, ".dll.dis") ?? Named(g.Mods, m, ".dll.disabled");
            if (off != null) return Make(Where.Off, off, m);
            return new Found { State = Where.NotInstalled };
        }

        private static Found Make(Where state, string path, Mod m)
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); } catch { bytes = null; }
            return new Found { State = state, Path = path, SameAsList = bytes != null && ModMenu.Installer.Sha256Of(bytes) == m.InstalledSha256 };
        }

        private static string Named(string dir, Mod m, string ending)
        {
            if (!Directory.Exists(dir)) return null;
            string exact = Path.Combine(dir, m.InstallName.Substring(0, m.InstallName.Length - 4) + ending);
            if (File.Exists(exact)) return exact;
            string plain = Path.Combine(dir, m.Id + ending);
            if (File.Exists(plain)) return plain;
            var versioned = new Regex("^" + Regex.Escape(m.Id) + @"-\d.*" + Regex.Escape(ending) + "$", RegexOptions.IgnoreCase);
            string best = null;
            foreach (string path in Directory.GetFiles(dir))
                if (versioned.IsMatch(Path.GetFileName(path)) && (best == null || File.GetLastWriteTime(path) > File.GetLastWriteTime(best))) best = path;
            return best;
        }

        // Refuses to change anything while the game runs (its files are open, and a half-changed Mods folder is worse
        // than waiting). Throws a readable message.
        private static void NeedClosedGame(Game g)
        {
            if (g.IsRunning()) throw new InvalidOperationException("The game is running. Close it first (FOMPU never closes it for you).");
        }

        // Installs or updates one mod, exactly like ModMenu\Installer.cs. "log" gets one plain line per step.
        public static void Install(Game g, Mod m, Action<string> log)
        {
            NeedClosedGame(g);
            log("Downloading " + m.Name + " " + m.Version + "...");
            byte[] data = Registry.Fetch(m.Url, 120L * 1024 * 1024);
            string got = ModMenu.Installer.Sha256Of(data);
            if (got != m.Sha256)
                throw new InvalidOperationException("the downloaded " + m.File + " is NOT the approved file (fingerprint " + got.Substring(0, 12) + "... instead of " + m.Sha256.Substring(0, 12) + "...). Nothing was installed.");

            string extrasNote = "";
            if (m.Zip != null)
            {
                ModMenu.ZipInstall.Unpacked zipped = ModMenu.ZipInstall.Unpack(data, m.Zip);
                Directory.CreateDirectory(g.Mods);
                extrasNote = " " + ModMenu.ZipInstall.PlaceExtras(g.Mods, zipped.Extras) + ".";
                data = zipped.Dll;
            }

            Found old = Find(g, m);
            // An update replaces the copy where it is (also in Mods\Disabled, so a switched-off mod stays switched off).
            string dir = old.Path != null ? Path.GetDirectoryName(old.Path) : g.Mods;
            string dest = Path.Combine(dir, m.InstallName);
            Directory.CreateDirectory(dir);
            string temp = dest + ".download";
            File.WriteAllBytes(temp, data);
            string backup = null, backup2 = null;
            try
            {
                Directory.CreateDirectory(g.Backups);
                string baseName = Path.Combine(g.Backups, m.Id + "-before-" + m.Version + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                if (old.Path != null && File.Exists(old.Path)) { backup = baseName + ".dll"; File.Move(old.Path, backup); }
                if (File.Exists(dest)) { backup2 = baseName + "-2.dll"; File.Move(dest, backup2); }
                File.Move(temp, dest);
            }
            catch
            {
                // Put everything back, then show the error.
                if (backup2 != null && File.Exists(backup2) && !File.Exists(dest)) File.Move(backup2, dest);
                if (backup != null && File.Exists(backup) && old.Path != null && !File.Exists(old.Path)) File.Move(backup, old.Path);
                if (File.Exists(temp)) File.Delete(temp);
                throw;
            }
            log("Installed " + m.Name + " " + m.Version + "." + extrasNote + (backup != null ? " The old copy is in UserData\\ModMenu\\Backups." : ""));
        }

        // Switches a mod on (Mods\X.dll) or off (Mods\Disabled\X.dll): moving the file, like the in-game switch.
        public static void SetOn(Game g, Mod m, bool on, Action<string> log)
        {
            NeedClosedGame(g);
            Found f = Find(g, m);
            if (f.State == Where.NotInstalled) return;
            string name = Path.GetFileName(f.Path);
            if (name.EndsWith(".dis", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.LastIndexOf('.'));            // X.dll.dis -> X.dll
            string target = on ? Path.Combine(g.Mods, name) : Path.Combine(g.Disabled, name);
            if (string.Equals(f.Path, target, StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(target)) throw new InvalidOperationException("There is already a file at " + target + ".");
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Move(f.Path, target);
            log(m.Name + " switched " + (on ? "ON" : "OFF") + ".");
        }

        // "Removes" a mod by MOVING its DLL to the backup folder (never deleting). Its settings and extra files stay.
        public static void Remove(Game g, Mod m, Action<string> log)
        {
            NeedClosedGame(g);
            Found f = Find(g, m);
            if (f.State == Where.NotInstalled) return;
            Directory.CreateDirectory(g.Backups);
            string to = Path.Combine(g.Backups, m.Id + "-removed-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".dll");
            File.Move(f.Path, to);
            log(m.Name + " removed. Its file is kept in UserData\\ModMenu\\Backups (put it back into Mods to undo).");
        }
    }
}
