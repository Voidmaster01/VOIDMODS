// VoidDeps.cs - the DEPENDENCY CHECKER that every VOIDMOD carries (compiled into each mod from this shared folder).
//
// WHY IT EXISTS (Voidmaster01's standing rule, 2026-12-02)
//   "I don't want anybody's game breaking because a dependency checker did not do its job." A mod that needs another mod
//   (Voidcons and ModMenu need ModConfigs 1.1.0 or newer) must NEVER run without it, and must make sure the other mod is
//   downloaded, installed and switched on first. Every mod calls this checker FIRST, even a mod that needs nothing.
//
// WHAT IT DOES
//   VoidDeps.Begin("MyMod", new Need("ModConfigs", "1.1.0")) looks at every needed mod and answers true ("ready") or false:
//     - needed mod loaded, version high enough            -> ready, the mod starts normally
//     - needed mod there but switched OFF                 -> switched ON again (moved back into Mods)
//     - needed mod missing, or too old                    -> downloaded from the approved list (registry/mods.json on
//                                                            GitHub), the file's SHA-256 fingerprint checked, installed
//                                                            (an old copy goes to UserData\VoidDeps\Backups)
//     - needed mod in Mods but not loaded                 -> waits a few seconds (load order), then reports it
//   While the answer is false the mod stays INERT: it must not patch the game, build UI or touch the other mod's code.
//   After a fix the new files only load when the game starts again, so the player gets a plain notice on the home screen
//   ("Restart the game") and the mod stays inert until then. If something can't be fixed (no internet, wrong
//   fingerprint, a locked file) the notice says exactly what and the mod stays inert: it never runs half-working.
//
// HOW A MOD USES IT (see Voidcons.cs and ModMenuMod.cs)
//   1. Declare the other mod as an OPTIONAL dependency, not a hard one:  [assembly: MelonOptionalDependencies("ModConfigs")]
//      A hard [MelonAdditionalDependencies] makes MelonLoader refuse to load our mod at all when the other mod is
//      missing, so this checker could never run or help. "Optional" only means "load it first if it is there".
//   2. Stop MelonLoader from patching automatically:  [assembly: HarmonyDontPatchAll]   (patches would run too early)
//   3. In OnInitializeMelon:   if (!VoidDeps.Begin("MyMod", new Need("ModConfigs", "1.1.0"))) return;   then start for real
//      in a separate method that has [MethodImpl(MethodImplOptions.NoInlining)] (so the other mod's code is only loaded
//      when it is really there) and call HarmonyInstance.PatchAll(...) there.
//   4. In OnUpdate, while not started:   if (VoidDeps.Tick()) StartForReal();   and return when not started yet.
//   This file uses only System, MelonLoader and the game's own classes, never a type of the mod it checks for.
//
// THREADS
//   Begin and Tick run on the game's main thread. The download and file work run on a background thread (so the game never
//   freezes); it only reads and writes files and talks through WebFetch (WebFetch.cs explains the hand-over).
//
// TESTING WITHOUT GITHUB
//   Like the Mod Menu: if <game>\UserData\ModMenu\registry-test.json exists, it is used instead of the GitHub list (and may
//   use file:// links).

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Il2Cpp;
using Il2CppTMPro;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;
using UnityEngine.UI;

namespace VoidShared
{
    // One mod that another mod needs: its name in [MelonInfo] and the lowest version that works ("" = any).
    internal sealed class Need
    {
        public readonly string Id;
        public readonly string MinVersion;
        public Need(string id, string minVersion) { Id = id; MinVersion = minVersion ?? ""; }
    }

    internal static class VoidDeps
    {
        // ---- what is true right now ----
        private enum State { Idle, Waiting, Working, NeedsRestart, Failed, Ready }
        private static State state = State.Idle;

        // Where each needed mod is.
        // Fixed = another VOIDMOD in this same game session just set it up (it loads after a restart).
        private enum Where { Ok, Old, Disabled, NotLoaded, Missing, Fixed }

        // Every VOIDMOD has its own copy of this class, so they can't share a variable. A named Mutex is a Windows
        // object any copy can look up by name, so it is used as a flag: "this session, <id> was installed or switched on".
        // The handles are kept in this list and never released, so the flag stays until the game closes.
        private static readonly List<Mutex> fixedFlags = new List<Mutex>();
        private static string FlagName(string id) { return "VoidmodsDepFixed_" + id; }
        private static void MarkFixed(string id)
        {
            try { fixedFlags.Add(new Mutex(false, FlagName(id))); } catch (Exception) { }
        }
        private static bool IsFixed(string id)
        {
            try
            {
                Mutex m;
                if (!Mutex.TryOpenExisting(FlagName(id), out m)) return false;
                m.Dispose();
                return true;
            }
            catch (Exception) { return false; }
        }

        // The mods MelonLoader has registered, COPIED on the main thread (Begin and Tick). Evaluate reads this copy, never
        // MelonLoader's own list, because Evaluate also runs on the background thread (Fix) and MelonLoader's list can
        // change while mods are still being registered (walking it from another thread could throw).
        private sealed class Loaded { public string Name, Version; }
        private static Loaded[] snap = new Loaded[0];
        private static void RefreshSnapshot()
        {
            var l = new List<Loaded>();
            foreach (MelonBase m in MelonBase.RegisteredMelons)
                l.Add(new Loaded { Name = m.Info.Name, Version = m.Info.Version });
            snap = l.ToArray(); // replacing the whole array in one step is safe for a reader on another thread
        }

        private static string self = "this mod";
        private static Need[] needs = new Need[0];
        private static float waitUntil;                         // while Waiting: when to stop waiting for a mod to load
        private static readonly List<string> notice = new List<string>(); // sentences for the home screen (guarded by "lock (notice)")
        private static string noticeTitle = "";
        private static GameObject banner;       // the notice on the home screen (UnityEngine.Object: "== null" is also true once destroyed)
        private static bool bannerFailed;       // building it failed once: don't keep trying
        private static float nextBannerTry;

        // The names of the places we read and write.
        private static string ModsDir { get { return MelonEnvironment.ModsDirectory; } }
        private static string DataDir { get { return Path.Combine(MelonEnvironment.UserDataDirectory, "VoidDeps"); } }
        private static string TestListPath { get { return Path.Combine(MelonEnvironment.UserDataDirectory, "ModMenu", "registry-test.json"); } }
        private const string ListUrl = "https://raw.githubusercontent.com/Voidmaster01/VOIDMODS/main/registry/mods.json";
        private const string ReleasesUrl = "https://github.com/Voidmaster01/VOIDMODS/releases";

        // ================= the entry points =================

        // Call once from OnInitializeMelon. true = every needed mod is loaded and new enough: start normally.
        // false = stay inert; the checker is fixing or reporting the problem (see the notes at the top).
        public static bool Begin(string selfName, params Need[] required)
        {
            self = selfName;
            needs = required ?? new Need[0];
            try
            {
                RefreshSnapshot();
                var problems = new List<string>();
                bool pending = false;
                foreach (Need n in needs)
                {
                    string detail;
                    Where w = Evaluate(n, out detail);
                    if (w == Where.Ok) continue;
                    problems.Add(n.Id + ": " + w + (detail.Length > 0 ? " (" + detail + ")" : ""));
                    if (w == Where.NotLoaded) pending = true;
                }
                if (problems.Count == 0)
                {
                    state = State.Ready;
                    MelonLogger.Msg("[VoidDeps] " + self + ": " + (needs.Length == 0 ? "needs no other mod." : "every needed mod is loaded and new enough."));
                    return true;
                }
                MelonLogger.Warning("[VoidDeps] " + self + " is switched off for now: " + string.Join("; ", problems));
                if (pending)
                {
                    // A needed mod sits in Mods but isn't registered YET (load order). Look again for a few seconds
                    // before deciding anything (Tick does that).
                    state = State.Waiting;
                    waitUntil = Time.realtimeSinceStartup + 15f;
                    return false;
                }
                StartFix();
                return false;
            }
            catch (Exception e)
            {
                // The checker itself must never be the reason a game breaks: if it fails, the mod stays inert.
                Fail("the dependency check itself failed (" + e.Message + ")");
                return false;
            }
        }

        // Call every frame from OnUpdate while the mod is not started. Returns true ONCE, when the mod may start now
        // (a needed mod finished loading after all). Also pumps the downloads and shows the home screen notice.
        public static bool Tick()
        {
            if (state == State.Ready || state == State.Idle)
                return false;
            try { WebFetch.Tick(); } catch (Exception) { }
            if (state == State.Waiting)
            {
                RefreshSnapshot();
                var again = new List<string>();
                bool stillPending = false;
                foreach (Need n in needs)
                {
                    string detail;
                    Where w = Evaluate(n, out detail);
                    if (w == Where.Ok) continue;
                    if (w == Where.NotLoaded) { stillPending = true; continue; }
                    again.Add(n.Id);
                }
                if (again.Count == 0 && !stillPending)
                {
                    state = State.Ready;
                    MelonLogger.Msg("[VoidDeps] " + self + ": the needed mods finished loading, starting.");
                    return true;
                }
                if (again.Count > 0 || Time.realtimeSinceStartup > waitUntil)
                    StartFix(); // something else is wrong, or the wait is over: handle it (NotLoaded is reported there)
                return false;
            }
            // The notice belongs to the home screen: when that scene is left, Unity destroys it (banner becomes "null"),
            // and it is built again the next time the home screen exists.
            if ((state == State.NeedsRestart || state == State.Failed) && !bannerFailed && banner == null)
                TryShowBanner();
            return false;
        }

        // ================= looking =================

        private static Where Evaluate(Need n, out string detail)
        {
            detail = "";
            // 1. Loaded this session? (MelonLoader's own list.)
            foreach (Loaded m in snap)
            {
                if (!string.Equals(m.Name, n.Id, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (n.MinVersion.Length == 0 || Compare(m.Version, n.MinVersion) >= 0)
                    return Where.Ok;
                detail = "loaded version " + m.Version + ", needs " + n.MinVersion + " or newer";
                return Where.Old;
            }
            // 2. Not loaded: where is its file?
            if (FindFile(ModsDir, n.Id, ".dll") != null)
            {
                if (IsFixed(n.Id))
                {
                    detail = "set up a moment ago, it loads after a restart";
                    return Where.Fixed;
                }
                detail = "its file is in the Mods folder but it is not loaded";
                return Where.NotLoaded;
            }
            string off = FindFile(Path.Combine(ModsDir, "Disabled"), n.Id, ".dll") ?? FindFile(ModsDir, n.Id, ".dll.dis") ?? FindFile(ModsDir, n.Id, ".dll.disabled");
            if (off != null)
            {
                detail = Path.GetFileName(off);
                return Where.Disabled;
            }
            return Where.Missing;
        }

        // A file of mod "id" in a folder, ending in "ending": "<id><ending>" or "<id>-<digit>....<ending>" (a versioned
        // name like ModConfigs-1.1.0-FOMP0.9.71-test2.dll). null = none. The newest wins if there are several.
        // Regex: ^id = starts with the name, -\d = a dash and a digit (so "ModConfigsExtra.dll" doesn't count), .* = anything.
        private static string FindFile(string dir, string id, string ending)
        {
            if (!Directory.Exists(dir)) return null;
            var rx = new Regex("^" + Regex.Escape(id) + @"(-\d.*)?" + Regex.Escape(ending) + "$", RegexOptions.IgnoreCase);
            string best = null;
            foreach (string path in Directory.GetFiles(dir))
                if (rx.IsMatch(Path.GetFileName(path)) && (best == null || File.GetLastWriteTime(path) > File.GetLastWriteTime(best)))
                    best = path;
            return best;
        }

        // +1 = a is newer, -1 = b is newer, 0 = same. Anything after '-' or '+' ("1.0.0-beta") is ignored.
        private static int Compare(string a, string b)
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
            return s.Contains(".") ? s : s + ".0";
        }

        // ================= fixing (background thread) =================

        private static void StartFix()
        {
            state = State.Working;
            var t = new Thread(new ThreadStart(Fix));
            t.IsBackground = true; // never keeps the game from closing
            t.Start();
        }

        // Everything that is not OK gets fixed or reported. Files are only touched after their fingerprint was checked.
        private static void Fix()
        {
            // No Unity calls in here (background thread), and no MelonLoader lists either: Evaluate reads the copy (snap)
            // that the main thread made.
            var done = new List<string>();     // what we did, for the notice
            var failed = new List<string>();   // what we could not do
            List<ListEntry> list = null;
            string listError = null;
            try
            {
                foreach (Need n in needs)
                {
                    string detail;
                    Where w = Evaluate(n, out detail);
                    if (w == Where.Ok) continue;
                    try
                    {
                        if (w == Where.Fixed)
                        {
                            done.Add(n.Id + " was set up a moment ago by another VOIDMOD");
                        }
                        else if (w == Where.Disabled)
                        {
                            SwitchOn(n);
                            done.Add(n.Id + " was switched OFF, so it was switched ON again");
                        }
                        else if (w == Where.NotLoaded)
                        {
                            failed.Add(n.Id + " is in your Mods folder but did not load. Look at MelonLoader\\Latest.log for why, or download it again from " + ReleasesUrl);
                        }
                        else // Missing or Old: download the approved file
                        {
                            if (list == null && listError == null)
                                list = LoadList(out listError);
                            if (list == null)
                            {
                                failed.Add(n.Id + " could not be downloaded: " + listError);
                                continue;
                            }
                            ListEntry e = list.Find(new Predicate<ListEntry>(new SameId(n.Id).Matches));
                            if (e == null)
                            {
                                failed.Add(n.Id + " is not in the approved mod list, so it can't be installed automatically. Get it from " + ReleasesUrl);
                                continue;
                            }
                            if (n.MinVersion.Length > 0 && Compare(e.Version, n.MinVersion) < 0)
                            {
                                failed.Add("the approved list only has " + n.Id + " " + e.Version + ", but " + self + " needs " + n.MinVersion + " or newer. Get the newer one from " + ReleasesUrl);
                                continue;
                            }
                            Install(e, w == Where.Old);
                            done.Add(n.Id + " " + e.Version + (w == Where.Old ? " was updated" : " was downloaded and installed") + " (checked against its approved fingerprint)");
                        }
                    }
                    catch (Exception ex)
                    {
                        failed.Add(n.Id + ": " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                failed.Add("the dependency check failed (" + ex.Message + ")");
            }

            lock (notice)
            {
                notice.Clear();
                if (failed.Count > 0)
                {
                    noticeTitle = self + " is switched OFF because something it needs could not be set up:";
                    foreach (string f in failed) notice.Add("- " + f);
                    foreach (string d in done) notice.Add("- (done: " + d + ")");
                    notice.Add(self + " stays off, so your game is not affected. Fix the problem above, then restart the game.");
                }
                else
                {
                    noticeTitle = self + " needs another mod, and it is now set up:";
                    foreach (string d in done) notice.Add("- " + d);
                    notice.Add("Restart the game to start " + self + ". Until then it stays switched off.");
                }
            }
            foreach (string line in notice) MelonLogger.Msg("[VoidDeps] " + line);
            state = failed.Count > 0 ? State.Failed : State.NeedsRestart;
        }

        private static void Fail(string reason)
        {
            lock (notice)
            {
                notice.Clear();
                noticeTitle = self + " is switched OFF:";
                notice.Add("- " + reason);
                notice.Add(self + " stays off, so your game is not affected. Restart the game; if this keeps happening, download the mods again from " + ReleasesUrl);
            }
            MelonLogger.Warning("[VoidDeps] " + self + ": " + reason);
            state = State.Failed;
        }

        // Switches a mod ON: moves its file back into Mods (from Disabled, or a .dis / .disabled name). Never overwrites.
        private static void SwitchOn(Need n)
        {
            using (var gate = new Mutex(false, "VoidmodsDependencyInstall")) // one mod at a time (Voidcons and ModMenu may both be here)
            {
                gate.WaitOne();
                try
                {
                    if (FindFile(ModsDir, n.Id, ".dll") != null)
                        return; // the other mod did it already
                    string off = FindFile(Path.Combine(ModsDir, "Disabled"), n.Id, ".dll") ?? FindFile(ModsDir, n.Id, ".dll.dis") ?? FindFile(ModsDir, n.Id, ".dll.disabled");
                    if (off == null)
                        throw new InvalidOperationException("its switched-off file disappeared");
                    string name = Path.GetFileName(off);
                    if (name.EndsWith(".dis", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                    else if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 9);
                    string dest = Path.Combine(ModsDir, name);
                    if (File.Exists(dest))
                        throw new InvalidOperationException(name + " already exists in Mods");
                    File.Move(off, dest);
                    MarkFixed(n.Id);
                    MelonLogger.Msg("[VoidDeps] Switched " + n.Id + " ON: " + dest);
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        // Downloads the approved file, checks its fingerprint, and puts it in Mods. An old copy goes to Backups first.
        // Nothing in Mods changes unless the fingerprint is exactly the approved one.
        private static void Install(ListEntry e, bool replaceOld)
        {
            byte[] data = Fetch(e.Url, e.Test);
            string got = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            if (got != e.Sha256)
                throw new InvalidOperationException("the downloaded " + e.File + " is NOT the approved file (fingerprint " + got.Substring(0, 12)
                    + "... instead of " + e.Sha256.Substring(0, 12) + "...), so nothing was installed");
            using (var gate = new Mutex(false, "VoidmodsDependencyInstall"))
            {
                gate.WaitOne();
                try
                {
                    // Another VOIDMOD may have installed it while we downloaded: then there is nothing left to do.
                    if (IsFixed(e.Id))
                        return;
                    string existing = FindFile(ModsDir, e.Id, ".dll");
                    if (existing != null && !replaceOld)
                        return;
                    string dest = Path.Combine(ModsDir, e.File);
                    string temp = dest + ".download";
                    File.WriteAllBytes(temp, data);
                    string backup = null;
                    try
                    {
                        if (existing != null)
                        {
                            Directory.CreateDirectory(Path.Combine(DataDir, "Backups"));
                            backup = Path.Combine(DataDir, "Backups", e.Id + "-before-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".dll");
                            File.Move(existing, backup);
                        }
                        if (File.Exists(dest))
                            File.Delete(dest); // can only be an older file with the very same name that was just backed up (or is ours)
                        File.Move(temp, dest);
                    }
                    catch
                    {
                        if (backup != null && File.Exists(backup) && existing != null && !File.Exists(existing))
                            File.Move(backup, existing); // put the old copy back
                        if (File.Exists(temp)) File.Delete(temp); // our own unfinished download
                        throw;
                    }
                    MarkFixed(e.Id);
                    MelonLogger.Msg("[VoidDeps] Installed " + e.Id + " " + e.Version + " -> " + dest + (backup != null ? " (old copy: " + backup + ")" : ""));
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        // ================= the approved list =================

        private sealed class ListEntry
        {
            public string Id, Version, File, Url, Sha256;
            public bool Test; // came from a test list (file:// links allowed)
        }

        private sealed class SameId
        {
            private readonly string id;
            public SameId(string i) { id = i; }
            public bool Matches(ListEntry e) { return string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase); }
        }

        private static readonly Regex SafeFile = new Regex(@"^[A-Za-z0-9._-]+\.dll$", RegexOptions.IgnoreCase);
        private static readonly Regex Hex64 = new Regex("^[0-9a-fA-F]{64}$");

        // The same file the Mod Menu reads (registry/mods.json), or the local test list. null + error text on failure.
        private static List<ListEntry> LoadList(out string error)
        {
            error = null;
            bool test = File.Exists(TestListPath);
            try
            {
                byte[] bytes = test ? File.ReadAllBytes(TestListPath) : Fetch(ListUrl, false);
                var list = new List<ListEntry>();
                var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
                using (JsonDocument doc = JsonDocument.Parse(bytes, options))
                {
                    JsonElement mods;
                    if (!doc.RootElement.TryGetProperty("mods", out mods) || mods.ValueKind != JsonValueKind.Array)
                    {
                        error = "the approved mod list has no \"mods\" list";
                        return null;
                    }
                    foreach (JsonElement m in mods.EnumerateArray())
                    {
                        var e = new ListEntry { Id = Text(m, "id"), Version = Text(m, "version"), File = Text(m, "file"), Url = Text(m, "url"), Sha256 = (Text(m, "sha256") ?? "").ToLowerInvariant(), Test = test };
                        if (string.IsNullOrEmpty(e.Id) || string.IsNullOrEmpty(e.Version) || e.File == null || !SafeFile.IsMatch(e.File) || e.Url == null || !Hex64.IsMatch(e.Sha256))
                            continue; // a broken entry is skipped, it can't hide the others
                        bool https = e.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                        bool file = test && e.Url.StartsWith("file://", StringComparison.OrdinalIgnoreCase);
                        if (https || file)
                            list.Add(e);
                    }
                }
                return list;
            }
            catch (WebFetchException ex)
            {
                error = ex.StatusCode == 404 ? "the approved mod list isn't on GitHub yet" : "couldn't reach GitHub (" + ex.Message + ")";
            }
            catch (Exception ex)
            {
                error = "couldn't read the approved mod list (" + ex.Message + ")";
            }
            return null;
        }

        private static string Text(JsonElement e, string name)
        {
            JsonElement v;
            return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }

        // https:// always (through the game's own web code); file:// only for a test list.
        private static byte[] Fetch(string url, bool test)
        {
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return WebFetch.Get(url);
            if (test && url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                return File.ReadAllBytes(new Uri(url).LocalPath);
            throw new InvalidOperationException("only https:// download links are allowed");
        }

        // ================= telling the player =================
        // A dark bar at the top of the home screen, in the game's own font. Built when the home screen exists and gone when
        // that scene is left. Several mods may each add a bar; they stack under each other.
        private static void TryShowBanner()
        {
            if (Time.unscaledTime < nextBannerTry)
                return;
            nextBannerTry = Time.unscaledTime + 1f;
            try
            {
                MainMenuUI menu = UnityEngine.Object.FindObjectOfType<MainMenuUI>();
                if (menu == null)
                    return; // not on the home screen yet; try again in a second
                TMP_Text anyText = menu.GetComponentInChildren<TMP_Text>(true);
                string text;
                lock (notice) { text = noticeTitle + "\n" + string.Join("\n", notice); }
                int stacked = 0;
                foreach (Canvas c in Resources.FindObjectsOfTypeAll<Canvas>())
                    if (c != null && c.gameObject.name.StartsWith("VoidModsDependencyNotice", StringComparison.Ordinal))
                        stacked++;
                var root = new GameObject("VoidModsDependencyNotice " + self);
                Canvas canvas = root.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 30000; // above everything
                var bg = new GameObject("Background");
                bg.transform.SetParent(root.transform, false);
                Image img = bg.AddComponent<Image>();
                img.color = new Color(0.09f, 0.03f, 0.14f, 0.96f);
                RectTransform r = bg.GetComponent<RectTransform>();
                r.anchorMin = new Vector2(0f, 1f); r.anchorMax = new Vector2(1f, 1f); r.pivot = new Vector2(0.5f, 1f);
                r.sizeDelta = new Vector2(0f, 220f);
                r.anchoredPosition = new Vector2(0f, -230f * stacked);
                var label = new GameObject("Text");
                label.transform.SetParent(bg.transform, false);
                TextMeshProUGUI t = label.AddComponent<TextMeshProUGUI>();
                if (anyText != null) t.font = anyText.font;
                t.text = text;
                t.fontSize = 34;
                t.color = new Color(0.78f, 0.55f, 1f, 1f);
                t.alignment = TextAlignmentOptions.TopLeft;
                RectTransform tr = label.GetComponent<RectTransform>();
                tr.anchorMin = Vector2.zero; tr.anchorMax = Vector2.one;
                tr.offsetMin = new Vector2(20f, 10f); tr.offsetMax = new Vector2(-20f, -10f);
                banner = root;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[VoidDeps] Couldn't show the notice on screen (the log has the same words): " + e.Message);
                bannerFailed = true; // don't try forever
            }
        }
    }
}
