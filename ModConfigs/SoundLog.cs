// SoundLog.cs - part of ModConfigs: the SOUND LOG, a switch on the Sounds page (off by default).
//
// WHAT IT DOES
//   While it is on, every sound that starts playing is written to <game>\UserData\ModConfigs\sound-log.txt,
//   one line each:
//     14:03:22.418  Security Office, monitor up   walk0   [Everyone > Footsteps > Walk 0]   sound manager
//     time          your role right then           the sound's file name   its place on the Sounds page   how it started
//   Role changes and scene changes get their own "----" line, so a night reads like a story. The point: find out
//   what each sound really is and when it plays, so the names on the Sounds page can be corrected.
//
// HOW IT FINDS SOUNDS (three ways, because the game starts sounds in different ways)
//   1. The game's sound manager (GameAudioManager.PlaySfx / PlayMusic): a Harmony "postfix" (a small method that
//      Harmony runs right after the game's own method) writes the sound's name. Most sounds go through here.
//   2. One-shot sounds played straight on a speaker (AudioSource.PlayOneShot): another postfix.
//   3. Everything else: speakers (AudioSources) in the scene that are started directly. Ten times a second the log
//      looks at every speaker and notices the ones that just STARTED (they weren't playing before, or switched to
//      another sound, or jumped back to the beginning). The list of speakers is refreshed once a second, so a speaker
//      that is created, played and removed within one second can be missed this way (the sound manager's own
//      speakers are covered by way 1).
//   The Harmony patches are only put in when the log is switched on the first time, so with the log off nothing at
//   all is added to the game's sound code.
//
// HOW TO USE: MOD CONFIGS -> Sounds -> "Write every sound that plays to sound-log.txt". The setting is remembered
// (in sound-volumes.txt). Over 5 MB, the log is renamed to sound-log.old.txt and a new one starts.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ModConfigs
{
    internal static class SoundLog
    {
        private const long MaxBytes = 5L * 1024 * 1024;

        public static string FilePath
        {
            get { return Path.Combine(MelonEnvironment.UserDataDirectory, "ModConfigs", "sound-log.txt"); }
        }

        private static bool enabled;
        private static bool patched;
        private static HarmonyLib.Harmony harmony;          // ModConfigs' own Harmony, given by ModConfigsMod
        private static readonly List<string> pending = new List<string>(); // lines not written to the file yet
        private static float nextFlush, nextPoll, nextRefresh;
        private static string lastContext = "", lastScene = "";

        // One speaker the poller (way 3) watches: what it was doing at the last look.
        private sealed class Watched
        {
            public AudioSource Source;
            public bool Playing;
            public float Time;
            public IntPtr Clip;
        }
        private static readonly Dictionary<IntPtr, Watched> watched = new Dictionary<IntPtr, Watched>();
        // Speakers that ways 1 and 2 already wrote down just now, with the moment: the poller skips their start.
        private static readonly Dictionary<IntPtr, float> alreadyLogged = new Dictionary<IntPtr, float>();
        // The same by sound name: the game sometimes plays a sound on another speaker than the one it reports.
        private static readonly Dictionary<string, float> recentNames = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        public static bool Enabled { get { return enabled; } }

        // Called once by ModConfigsMod at start-up.
        public static void Init(HarmonyLib.Harmony h) { harmony = h; }

        // Turns the log on or off (the Sounds page switch; also from the saved setting at start-up).
        public static void SetEnabled(bool on)
        {
            if (on == enabled)
                return;
            enabled = on;
            if (on)
            {
                Patch();
                watched.Clear();
                lastContext = lastScene = "";
                Write("==== Sound log started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====");
                Write("time          | role / where | sound file | place on the Sounds page | how it started");
            }
            else
            {
                Write("==== Sound log stopped ====");
                Flush();
            }
        }

        // ================= the Harmony patches (put in once, the first time the log is switched on) =================

        private static void Patch()
        {
            if (patched || harmony == null)
                return;
            patched = true;
            // Each patch is put in on its own, inside try/catch: if one of the game's methods can't be patched,
            // the others still work and ModConfigs keeps running. AccessTools finds a method by its name and
            // parameter types; HarmonyMethod points at our postfix.
            TryPatch(AccessTools.Method(typeof(GameAudioManager), "PlaySfx"), "AfterPlaySfx");
            TryPatch(AccessTools.Method(typeof(GameAudioManager), "PlayMusic"), "AfterPlayMusic");
            TryPatch(AccessTools.Method(typeof(AudioSource), "PlayOneShot", new Type[] { typeof(AudioClip), typeof(float) }), "AfterOneShot");
            TryPatch(AccessTools.Method(typeof(AudioSource), "PlayOneShot", new Type[] { typeof(AudioClip) }), "AfterOneShot");
        }

        private static void TryPatch(MethodInfo target, string postfix)
        {
            try
            {
                if (target == null)
                {
                    MelonLogger.Warning("[ModConfigs] Sound log: a game method for " + postfix + " wasn't found.");
                    return;
                }
                harmony.Patch(target, null, new HarmonyMethod(typeof(SoundLog).GetMethod(postfix, BindingFlags.NonPublic | BindingFlags.Static)));
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[ModConfigs] Sound log: couldn't watch " + target.Name + ": " + e.Message);
            }
        }

        // Postfixes. Harmony fills the parameters by name: __0 = the method's first parameter, __result = what it
        // returned, __instance = the object it ran on. They do nothing while the log is off.
        // The sound manager calls its sounds by its own names ("__0"), which aren't always the sound FILE's name that
        // the Sounds page uses, so the file name is taken from the speaker it returned, and the manager's name is
        // added when the two differ.
        private static void AfterPlaySfx(string __0, AudioSource __result)
        {
            if (enabled)
                Started(ManagerName(__0, __result), __result, "sound manager" + Also(__0, __result));
        }

        private static void AfterPlayMusic(string __0, AudioSource __result)
        {
            if (enabled)
                Started(ManagerName(__0, __result), __result, "sound manager, music" + Also(__0, __result));
        }

        private static string ManagerName(string name, AudioSource source)
        {
            return source != null && source.clip != null ? ClipName(source.clip) : name;
        }

        private static string Also(string name, AudioSource source)
        {
            string file = ManagerName(name, source);
            return string.Equals(file, name, StringComparison.OrdinalIgnoreCase) ? "" : " (called \"" + name + "\" there)";
        }

        private static void AfterOneShot(AudioSource __instance, AudioClip __0)
        {
            if (enabled && __0 != null)
                Started(ClipName(__0), __instance, "one-shot on " + PathOf(__instance));
        }

        private static void Started(string name, AudioSource source, string how)
        {
            try
            {
                if (source != null)
                    alreadyLogged[source.Pointer] = Time.realtimeSinceStartup;
                if (name != null)
                    recentNames[name] = Time.realtimeSinceStartup;
                Line(name, how);
            }
            catch (Exception) { } // the log must never break the game's sound
        }

        // ================= every frame (from Sounds.Tick) =================

        public static void Tick()
        {
            if (!enabled)
                return;
            // The REAL clock (realtimeSinceStartup), not Unity's frame clock (unscaledTime): the frame clock only moves
            // once per frame, so during a slow frame (a screen loading) two moments 0.1 s apart could look 0.6 s apart.
            float now = Time.realtimeSinceStartup;
            if (now >= nextPoll)
            {
                nextPoll = now + 0.1f;
                try
                {
                    NoteContext();
                    Poll(now);
                }
                catch (Exception e)
                {
                    MelonLogger.Warning("[ModConfigs] Sound log check failed: " + e.Message);
                }
            }
            if (now >= nextFlush)
            {
                nextFlush = now + 1f;
                Flush();
            }
        }

        // Writes a "----" line when the scene or the role changes.
        private static void NoteContext()
        {
            string scene = SceneManager.GetActiveScene().name;
            if (scene != lastScene)
            {
                lastScene = scene;
                Write("---- scene: " + scene + " ----");
            }
            string context = Context();
            if (context != lastContext)
            {
                lastContext = context;
                Write("---- now: " + context + " ----");
            }
        }

        // Way 3: notice speakers that just started.
        private static void Poll(float now)
        {
            if (now >= nextRefresh)
            {
                nextRefresh = now + 1f;
                var seen = new HashSet<IntPtr>();
                // FindObjectsOfType with Il2CppType.Of<T>() is the IL2CPP way to ask Unity for all objects of a type
                // (only active ones); TryCast turns each result back into an AudioSource.
                foreach (UnityEngine.Object found in UnityEngine.Object.FindObjectsOfType(Il2CppType.Of<AudioSource>()))
                {
                    AudioSource s = found.TryCast<AudioSource>();
                    if (s == null)
                        continue;
                    seen.Add(s.Pointer);
                    if (!watched.ContainsKey(s.Pointer))
                    {
                        // A new speaker: if it's already playing, that start counts too (unless way 1/2 wrote it).
                        watched[s.Pointer] = new Watched { Source = s, Playing = false, Time = 0f, Clip = IntPtr.Zero };
                    }
                }
                // Forget speakers that are gone. (A copy of the keys, because we remove while going through them.)
                foreach (IntPtr key in new List<IntPtr>(watched.Keys))
                    if (!seen.Contains(key))
                        watched.Remove(key);
                foreach (IntPtr key in new List<IntPtr>(alreadyLogged.Keys))
                    if (now - alreadyLogged[key] > 2f)
                        alreadyLogged.Remove(key);
                foreach (string key in new List<string>(recentNames.Keys))
                    if (now - recentNames[key] > 2f)
                        recentNames.Remove(key);
            }

            foreach (Watched w in watched.Values)
            {
                AudioSource s = w.Source;
                if (s == null) // Unity's "== null" is also true for a destroyed object
                    continue;
                bool playing = s.isPlaying;
                AudioClip clip = s.clip;
                IntPtr clipPtr = clip == null ? IntPtr.Zero : clip.Pointer;
                float time = playing ? s.time : 0f;
                // A start: it plays another sound than at the last look, or it begins near the beginning after not
                // playing (a paused sound that resumes halfway is NOT a new start), or it jumped back to the start (a
                // replay; looping speakers jump back on every loop, so that doesn't count for them).
                bool started = playing && (clipPtr != w.Clip || (!w.Playing && time < 0.3f) || (!s.loop && time + 0.05f < w.Time));
                if (started && clip != null)
                {
                    float at = 0f, atName = 0f;
                    string name = ClipName(clip);
                    bool byOtherWay = (alreadyLogged.TryGetValue(s.Pointer, out at) && now - at < 1f)
                                   || (recentNames.TryGetValue(name, out atName) && now - atName < 1f);
                    if (!byOtherWay)
                        Line(name, "speaker " + PathOf(s) + (s.loop ? " (loops)" : ""));
                }
                w.Playing = playing;
                w.Time = time;
                w.Clip = clipPtr;
            }
        }

        // ================= writing =================

        private static void Line(string sound, string how)
        {
            NoteContext(); // a scene or role change is written before the sound that comes with it
            string place = "(not on the Sounds page)";
            Sounds.Entry e;
            if (sound != null && Sounds.entries.TryGetValue(sound, out e))
            {
                place = e.Group + " > " + e.Label; // where it is on the Sounds page
                string role = Sounds.RoleTitle(e.Role);
                if (role.Length > 0)
                    place += " (" + role + ")";
            }
            Write(DateTime.Now.ToString("HH:mm:ss.fff") + " | " + Context() + " | " + sound + " | " + place + " | " + how);
        }

        private static void Write(string line)
        {
            pending.Add(line);
        }

        // Appends the waiting lines to the file (once a second, so the disk isn't touched for every sound).
        public static void Flush()
        {
            if (pending.Count == 0)
                return;
            try
            {
                string file = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                if (File.Exists(file) && new FileInfo(file).Length > MaxBytes)
                {
                    string old = Path.Combine(Path.GetDirectoryName(file), "sound-log.old.txt");
                    File.Copy(file, old, true);
                    File.Delete(file);
                }
                File.AppendAllLines(file, pending);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[ModConfigs] Couldn't write the sound log: " + e.Message);
            }
            pending.Clear();
        }

        // ================= helpers =================

        // "Security Office, monitor up", "Janitor, minigame", or "not in a night" outside a match.
        private static string Context()
        {
            PlayerRoles role = GameContext.Role;
            if (role == PlayerRoles.None)
                return "not in a night";
            string name;
            switch (role)
            {
                case PlayerRoles.SecurityOffice: name = "Security Office"; break;
                case PlayerRoles.PartsAndService: name = "Parts and Service"; break;
                case PlayerRoles.PurpleGuy: name = "Purple Guy"; break;
                default: name = role.ToString(); break;
            }
            if (GameContext.InMinigame)
                return name + ", minigame";
            if (role == PlayerRoles.PurpleGuy)
                return name;
            if (role == PlayerRoles.Backstage)
                return name + ", looking at " + GameContext.State;
            return name + ", monitor " + GameContext.State;
        }

        // A sound's name as the Sounds page knows it. A sound pack's replacement counts as the sound it replaces.
        private static string ClipName(AudioClip clip)
        {
            foreach (KeyValuePair<string, Sounds.ClipState> kv in Sounds.clips)
                if (kv.Value.PackClip != null && kv.Value.PackClip.Pointer == clip.Pointer)
                    return kv.Key;
            return clip.name;
        }

        // Where a speaker sits: its object and up to two parents, e.g. "Office/Fan/Audio".
        private static string PathOf(AudioSource s)
        {
            if (s == null)
                return "?";
            Transform t = s.transform;
            string path = t.name;
            for (int i = 0; i < 2 && t.parent != null; i++)
            {
                t = t.parent;
                path = t.name + "/" + path;
            }
            return path;
        }
    }
}
