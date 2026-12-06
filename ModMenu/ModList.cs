// ModList.cs - part of ModMenu: the list of APPROVED mods that GET MODS shows.
//
// WHAT IT DOES
//   Downloads registry/mods.json from the VOIDMODS repo on GitHub and turns it into a list of ListedMod objects.
//   Voidmaster01 adds a mod with tools\add-mod.ps1 after checking it; newer versions of a listed mod may also be
//   added by the automatic check on GitHub (tools\check-updates.ps1). Each entry carries the SHA-256 "fingerprint" of the exact approved file:
//   Installer.cs refuses any download whose fingerprint is different (a changed or swapped file).
//
// THE FILE (registry/mods.json; registry/README.md explains every field)
//   { "format": 1,
//     "mods": [ { "id": "Voidcons", "name": "Voidcons", "author": "Voidmaster01", "version": "1.0.0",
//                 "about": "one line", "file": "Voidcons.dll", "url": "https://github.com/.../Voidcons.dll",
//                 "sha256": "64 hex characters", "requires": ["ModConfigs"], "page": "https://...",
//                 "autoNews": true, "news": "what is new in this version" } ] }
//   A mod released as a .zip has "file": "Thing.zip" and an extra "zip" plan: see ZipInstall.cs.
//   "id" is the mod's name in its [MelonInfo] line: that is how ModMenu finds the installed copy and its version.
//
// TESTING WITHOUT GITHUB
//   If the file <game>\UserData\ModMenu\registry-test.json exists, it is used INSTEAD of the GitHub list, and the
//   page says so in purple. Only a test list may use file:// download links (files on this PC).
//
// THREADS
//   Downloading takes time, so Download() runs on a background thread (see Browser.cs). It must not touch Unity
//   (Unity objects may only be used from the game's main thread); it only reads files and the network.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using MelonLoader;
using MelonLoader.Utils;
using VoidShared;

namespace ModMenu
{
    // One approved mod from the list.
    internal sealed class ListedMod
    {
        public string Id;        // the [MelonInfo] name, e.g. "Voidcons"
        public string Name;      // shown on the page
        public string Author;
        public string Version;   // the approved version, e.g. "1.0.0"
        public string About;     // one line about the mod
        public string File;      // the downloaded file's name: "Voidcons.dll", or "Thing.zip" for a zip release
        public string Url;       // where to download that exact file
        public string Sha256;    // fingerprint of the downloaded file, the whole zip for a zip (lower case hex)
        public ZipPlan Zip;      // only for a .zip: what to take out of it and where it goes (see ZipInstall.cs)
        // The mod DLL's file name in the Mods folder: the file itself, or the plan's "to" for a zip.
        public string InstallName { get { return Zip != null ? Zip.DllTo : File; } }
        // The fingerprint of the mod DLL as it sits in Mods (for a zip that is the DLL inside, not the zip).
        public string InstalledSha256 { get { return Zip != null ? Zip.DllSha256.ToLowerInvariant() : Sha256; } }
        public string Page;      // a web page about the mod (may be empty)
        public string News;      // what is new in the listed version (plain text, may be empty)
        public string[] Requires = new string[0]; // ids of mods it needs
    }

    // (Called "Registry" in earlier versions; renamed so it is never mistaken for the Windows registry.)
    internal static class ModList
    {
        public const string ListUrl = "https://raw.githubusercontent.com/Voidmaster01/VOIDMODS/main/registry/mods.json";

        public static string Folder { get { return Path.Combine(MelonEnvironment.UserDataDirectory, "ModMenu"); } }
        public static string TestListPath { get { return Path.Combine(Folder, "registry-test.json"); } }
        public static bool UsingTestList { get { return System.IO.File.Exists(TestListPath); } }

        // Downloads one file into memory. https:// always; file:// only for a test list.
        // The download itself is done by the game's own web code (WebFetch.cs explains why); this runs on a
        // background thread and simply waits for the answer.
        public static byte[] Fetch(string url, bool test)
        {
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return WebFetch.Get(url);
            if (test && url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                return System.IO.File.ReadAllBytes(new Uri(url).LocalPath);
            throw new InvalidOperationException("Only https:// download links are allowed: " + url);
        }

        // Background thread: gets the list (test file or GitHub) and reads it. On failure returns null and says why.
        public static List<ListedMod> Download(out string error)
        {
            error = null;
            bool test = UsingTestList;
            try
            {
                byte[] bytes = test ? System.IO.File.ReadAllBytes(TestListPath) : Fetch(ListUrl, false);
                return Parse(bytes, test, out error);
            }
            catch (WebFetchException e)
            {
                // StatusCode is GitHub's answer number (404 = the list isn't on GitHub yet; 0 = no answer at all).
                error = e.StatusCode == 404
                    ? "The mod list isn't on GitHub yet (registry/mods.json, 404)."
                    : "Couldn't reach GitHub: " + e.Message;
            }
            catch (Exception e)
            {
                error = "Couldn't get the mod list: " + e.Message;
            }
            return null;
        }

        // A file name is just letters, digits, . _ - and ends in .dll or .zip (no folders: a list entry can't write
        // anywhere except the Mods folder). A fingerprint is exactly 64 hex digits.
        // Regex: ^ = start, [A-Za-z0-9._-]+ = one or more of those characters, \.(dll|zip) = ".dll" or ".zip", $ = end.
        private static readonly Regex SafeFile = new Regex(@"^[A-Za-z0-9._-]+\.(dll|zip)$", RegexOptions.IgnoreCase);
        private static readonly Regex Hex64 = new Regex("^[0-9a-fA-F]{64}$");

        // Reads the JSON. Broken entries are skipped (and logged) so one bad entry can't hide the whole list.
        public static List<ListedMod> Parse(byte[] json, bool test, out string error)
        {
            error = null;
            var list = new List<ListedMod>();
            // JsonDocument reads the whole file into a tree we can walk. "using" frees it when the block ends.
            // AllowTrailingCommas / Skip comments: a hand-edited list with a stray comma or a // note still loads.
            var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
            using (JsonDocument doc = JsonDocument.Parse(json, options))
            {
                JsonElement root = doc.RootElement;
                JsonElement format;
                if (root.TryGetProperty("format", out format) && format.ValueKind == JsonValueKind.Number && format.GetInt32() > 1)
                {
                    error = "The mod list is newer than this Mod Menu. Update the Mod Menu (download it again from GitHub).";
                    return null;
                }
                JsonElement mods;
                if (!root.TryGetProperty("mods", out mods) || mods.ValueKind != JsonValueKind.Array)
                {
                    error = "The mod list has no \"mods\" list in it.";
                    return null;
                }
                foreach (JsonElement e in mods.EnumerateArray())
                {
                    ListedMod m = Read(e);
                    string problem = Check(m, test);
                    if (problem != null)
                    {
                        MelonLogger.Warning("[ModMenu] Skipped a mod list entry (" + (m.Id ?? "no id") + "): " + problem);
                        continue;
                    }
                    list.Add(m);
                }
            }
            return list;
        }

        private static ListedMod Read(JsonElement e)
        {
            var m = new ListedMod
            {
                Id = Text(e, "id"), Name = Text(e, "name"), Author = Text(e, "author"), Version = Text(e, "version"),
                About = Text(e, "about"), File = Text(e, "file"), Url = Text(e, "url"), Page = Text(e, "page"),
                Sha256 = (Text(e, "sha256") ?? "").ToLowerInvariant(),
                News = Plain(Text(e, "news")),
            };
            if (string.IsNullOrEmpty(m.Name))
                m.Name = m.Id;
            m.Zip = ReadZip(e);
            JsonElement req;
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("requires", out req) && req.ValueKind == JsonValueKind.Array)
            {
                var r = new List<string>();
                foreach (JsonElement x in req.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.String)
                        r.Add(x.GetString());
                m.Requires = r.ToArray();
            }
            return m;
        }

        // The "zip" install plan of an entry, or null when it has none (or it isn't readable; Check() then refuses a .zip).
        private static ZipPlan ReadZip(JsonElement e)
        {
            JsonElement z, dll, extras;
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("zip", out z) || z.ValueKind != JsonValueKind.Object) return null;
            if (!z.TryGetProperty("dll", out dll) || dll.ValueKind != JsonValueKind.Object) return null;
            var p = new ZipPlan { DllFrom = Text(dll, "from"), DllTo = Text(dll, "to"), DllSha256 = Text(dll, "sha256") };
            if (z.TryGetProperty("extras", out extras) && extras.ValueKind == JsonValueKind.Array)
                foreach (JsonElement x in extras.EnumerateArray())
                    p.Extras.Add(new[] { Text(x, "from"), Text(x, "to") });
            return p;
        }

        // News can come from someone's release notes, so it is limited here too: no control characters except line
        // breaks, and at most 1500 characters.
        private static string Plain(string s)
        {
            if (s == null) return "";
            var b = new System.Text.StringBuilder();
            foreach (char c in s)
            {
                if (b.Length >= 1500) { b.Append("..."); break; }
                if (c == '\n' || !char.IsControl(c)) b.Append(c);
            }
            return b.ToString().Trim();
        }

        // A text field, or null when it is missing or not text.
        private static string Text(JsonElement e, string name)
        {
            JsonElement v;
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.String)
                return v.GetString();
            return null;
        }

        // null = the entry is usable; otherwise what is wrong with it.
        private static string Check(ListedMod m, bool test)
        {
            if (string.IsNullOrEmpty(m.Id)) return "no id";
            if (string.IsNullOrEmpty(m.Version)) return "no version";
            if (m.File == null || !SafeFile.IsMatch(m.File)) return "the file name must be a plain name ending in .dll or .zip";
            if (m.File.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string plan = ZipInstall.CheckPlan(m.Zip);   // a zip without a good install plan is never installed
                if (plan != null) return plan;
            }
            else m.Zip = null;                               // a plain .dll has no plan
            if (m.Url == null) return "no download link";
            bool https = m.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            bool file = test && m.Url.StartsWith("file://", StringComparison.OrdinalIgnoreCase);
            if (!https && !file) return "the download link must start with https://";
            if (!Hex64.IsMatch(m.Sha256)) return "the sha256 fingerprint must be 64 hex characters";
            return null;
        }
    }
}
