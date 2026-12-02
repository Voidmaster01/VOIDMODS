// Sounds.cs - part of ModConfigs (new in 1.1.0): the built-in "Sounds" page, where EVERY sound in the game has its own
// volume slider (Voidmaster01's request: the game's own Music / SFX sliders lump everything together).
// It can be switched off at any time on the Features page (Features.cs, no restart): every sound then plays as the game
// made it and the game's own Music / SFX sliders come back; the slider settings stay saved.
//
// WHAT IT DOES
//   - MOD CONFIGS -> Sounds lists every sound the game has, sorted into groups by KIND of sound (Music, Voices &
//     phone, Jumpscares & screams, Animatronics, Alarms & warnings, Ambience...), not by role (Voidmaster01,
//     2026-11-28: grouping by role made it hard to find things). The role a sound belongs to is a small tag after
//     its name. Every group has a "Whole group" slider, and folds open to show one slider per sound. The two
//     multiply (group 50 % x sound 80 % = 40 %), capped at 200 %.
//     Each slider goes from 0 % (silent) to 200 % (twice as loud); 100 % is how the game made it.
//   - It hides the game's own Music and SFX sliders on the Settings page and sets them to full, because the
//     per-sound sliders replace them (Master and Voice Chat stay). A toggle on the page brings them back.
//   - Saved in UserData\ModConfigs\sound-volumes.txt, one "sound name=percent" per line (only changed sounds),
//     and "group: Music=percent" for the group sliders.
//   - The page also holds the "Sound packs" part (SoundPacks.cs): replace any sound with your own WAV file.
//
// HOW IT WORKS
//   The game plays all its sounds from one list in its sound manager (GameAudioManager: 132 effects + 4 music
//   tracks, tested on 0.9.71). Every sound file (an AudioClip) is stored "decompress on load", which means its raw
//   samples sit in memory and can be read and rewritten (AudioClip.GetData / SetData). A sample is one number
//   between -1 and 1 saying where the speaker should be at that instant; multiplying every sample by 0.5 makes
//   the sound half as loud. So instead of chasing every speaker the sound might play on (doors, Foxy, the phone,
//   one-shot sounds, fades the game does itself), ModConfigs changes the sound itself, once. Wherever and however
//   the game plays it afterwards, it is already at the chosen volume.
//   The untouched samples are kept the first time a sound is changed, so going back to 100 % (or to any other
//   value) always starts from the original and never loses quality.
//   Boosting above 100 % can push samples past -1 / 1, which would crackle, so those are held at the limit.
//   Dragging a slider only remembers the new value; the sound is rewritten a moment after the slider stops, so a
//   long music track isn't rewritten 60 times a second.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;
using UnityEngine.UI;

namespace ModConfigs
{
    internal static class Sounds
    {
        public const string PageName = "Sounds";

        // ================= the list of sounds: where each one goes on the page =================
        // "sound file name|group|role|name shown on the page". The sound file name is the AudioClip's name in the game.
        // The groups are KINDS of sound (music, voices, jumpscares...), not roles: someone who wants quieter jumpscares
        // wants that for every role. The role is only a small tag after the name ("Everyone" = no tag), so you can
        // still see that "Mask up" is a Janitor sound. A sound that isn't in this list (a new one from a game update)
        // still gets a slider: it shows under "New / unknown" with its file name, so nothing is ever missing.
        private static readonly string[] Table =
        {
            // ---- Music: songs, themes and jingles ----
            "GamingTypo Menu Music 2|Music|Everyone|Menu music",
            "Watch your 6|Music|Everyone|Watch Your 6",
            "Last Breath|Music|Everyone|Last Breath",
            "Credits Theme|Music|Everyone|Credits theme",
            "GamingTypo Win Music|Music|Everyone|Win music",
            "Gaming Typo Game Over|Music|Everyone|Game over music",
            "game win|Music|Everyone|Win jingle",
            "kids cheering|Music|Everyone|Kids cheering (6 AM)",
            "heavens choir|Music|Everyone|Heaven's choir",
            "King Nasir Theme Song|Music|Everyone|King Nasir theme",
            "midnight motorist theme|Music|Everyone|Midnight Motorist music",
            // ---- Voices & phone: anyone talking, calls and the keypad's spoken numbers ----
            "ElevenLabs Hand Unit Security Office|Voices & phone|Security|Phone call (Security)",
            "ElevenLabs Hand Unit Parts And Service|Voices & phone|PartsAndService|Phone call (Parts & Service)",
            "ElevenLabs Hand Unit Backstage|Voices & phone|Backstage|Phone call (Backstage)",
            "ElevenLabs Hand Unit Janitor|Voices & phone|Janitor|Phone call (Janitor)",
            "calling|Voices & phone|Everyone|Calling (ringing)",
            "call pick up|Voices & phone|Everyone|Call picked up",
            "call failed|Voices & phone|Everyone|Call failed",
            "radio static|Voices & phone|Everyone|Call static",
            "radio beep|Voices & phone|Everyone|Call beep",
            "number 01|Voices & phone|Security|Keypad voice 1",
            "number 02|Voices & phone|Security|Keypad voice 2",
            "number 03|Voices & phone|Security|Keypad voice 3",
            "number 04|Voices & phone|Security|Keypad voice 4",
            "number 05|Voices & phone|Security|Keypad voice 5",
            "number 06|Voices & phone|Security|Keypad voice 6",
            "number 07|Voices & phone|Security|Keypad voice 7",
            "number 08|Voices & phone|Security|Keypad voice 8",
            "number 09|Voices & phone|Security|Keypad voice 9",
            "Hi|Voices & phone|Everyone|Hi",
            "Hello|Voices & phone|Everyone|Hello",
            "HaHaHa|Voices & phone|Everyone|Ha ha ha",
            "Robot Voice|Voices & phone|Everyone|Robot voice",
            "Fire In the Hole|Voices & phone|Everyone|Fire in the hole",
            "El Chip Ad|Voices & phone|Everyone|El Chip ad",
            "El Chip Ad Fadeout|Voices & phone|Everyone|El Chip ad (fade-out)",
            // ---- Jumpscares & screams: the loud, sudden ones ----
            "jumpscare scream|Jumpscares & screams|Everyone|Jumpscare scream",
            "gf jumpscare scream|Jumpscares & screams|Everyone|Golden Freddy jumpscare",
            "sister location scream|Jumpscares & screams|Everyone|Sister Location scream 1",
            "sister location scream 2|Jumpscares & screams|Everyone|Sister Location scream 2",
            "springlocked|Jumpscares & screams|Everyone|Springlocked",
            "window scare|Jumpscares & screams|Everyone|Window scare",
            // ---- Animatronics: footsteps, laughs, knocks and bangs (the sounds you listen for) ----
            "walk0|Animatronics|Everyone|Footsteps 1",
            "walk1|Animatronics|Everyone|Footsteps 2",
            "walk2|Animatronics|Everyone|Footsteps 3",
            "walk3|Animatronics|Everyone|Footsteps 4",
            "walk4|Animatronics|Everyone|Footsteps 5",
            "endo footsteps|Animatronics|Everyone|Endo footsteps",
            "stomps|Animatronics|Everyone|Stomps",
            "Foxy Run1|Animatronics|Everyone|Foxy running",
            "foxy taunt|Animatronics|Everyone|Foxy taunt",
            "thunk|Animatronics|Everyone|Foxy hits the door",
            "foxy normal thunk|Animatronics|Everyone|Foxy hits the door (normal)",
            "foxy manic thunk|Animatronics|Everyone|Foxy hits the door (manic)",
            "manic foxy|Animatronics|Everyone|Manic Foxy",
            "foxy song|Animatronics|Everyone|Foxy's song",
            "freddy laugh normal speed|Animatronics|Everyone|Freddy laugh",
            "freddy laugh 1|Animatronics|Everyone|Freddy laugh 1",
            "freddy laugh 2|Animatronics|Everyone|Freddy laugh 2",
            "freddy laugh 3|Animatronics|Everyone|Freddy laugh 3",
            "freddy approaching|Animatronics|Everyone|Freddy approaching",
            "Freddy Music Box 2|Animatronics|Everyone|Freddy's music box",
            "Freddy Music Box|Animatronics|Everyone|Freddy's Toreador march",
            "freddy nose honk|Animatronics|Everyone|Freddy nose honk",
            "wind up|Animatronics|Everyone|Wind-up",
            "ferocious banging|Animatronics|Everyone|Ferocious banging",
            "door knock|Animatronics|Everyone|Door knock",
            "moan|Animatronics|Everyone|Moan",
            "janitor enter 1|Animatronics|Janitor|Something enters 1",
            "janitor enter 2|Animatronics|Janitor|Something enters 2",
            "janitor enter 3|Animatronics|Janitor|Something enters 3",
            "janitor enter 4|Animatronics|Janitor|Something enters 4",
            "Freddles|Animatronics|Everyone|Freddles",
            "frebby|Animatronics|Everyone|Frebby",
            // ---- Alarms & warnings: something needs your attention ----
            "keypad alarm|Alarms & warnings|Security|Keypad alarm",
            "power generator warning|Alarms & warnings|PartsAndService|Generator warning",
            "generator shut down|Alarms & warnings|PartsAndService|Generator shut down",
            "warning alarm|Alarms & warnings|PartsAndService|Warning alarm",
            "power down|Alarms & warnings|Everyone|Power out",
            "GainingExposure|Alarms & warnings|Janitor|Gaining exposure",
            // ---- Cameras & monitor ----
            "camera flip|Cameras & monitor|Everyone|Monitor / laptop up and down",
            "camera boot up|Cameras & monitor|Everyone|Cameras starting",
            "camera blip|Cameras & monitor|Everyone|Camera switch",
            "static audio|Cameras & monitor|Everyone|Camera static",
            "camera disturbance|Cameras & monitor|Everyone|Camera disturbance",
            "death static|Cameras & monitor|Everyone|Static after a death",
            // ---- Doors, mask & tools: the things YOU press or use during a night ----
            "door toggle|Doors, mask & tools|Everyone|Door open / close",
            "janitor door open|Doors, mask & tools|Janitor|Janitor door open",
            "janitor door close|Doors, mask & tools|Janitor|Janitor door close",
            "mask up|Doors, mask & tools|Janitor|Mask up",
            "mask down|Doors, mask & tools|Janitor|Mask down",
            "mask open|Doors, mask & tools|Janitor|Mask open",
            "mask shut|Doors, mask & tools|Janitor|Mask shut",
            "keypad button press|Doors, mask & tools|Security|Keypad button",
            "charging|Doors, mask & tools|PartsAndService|Generator charging",
            "controlled shock|Doors, mask & tools|Backstage|Controlled shock",
            "sizzle|Doors, mask & tools|Backstage|Shock sizzle",
            "lure result|Doors, mask & tools|Janitor|Audio lure",
            "radar ping|Doors, mask & tools|Janitor|Motion detector ping",
            "sabotage system|Doors, mask & tools|PurpleGuy|Sabotage",
            "Switch|Doors, mask & tools|Everyone|Switch",
            // ---- Ambience: background noise that is always there ----
            "ambiance 1|Ambience|Everyone|Background ambience",
            "eerie ambiance 0|Ambience|Everyone|Eerie ambience 1",
            "eerie ambiance 1|Ambience|Everyone|Eerie ambience 2",
            "eerie ambiance 2|Ambience|Everyone|Eerie ambience 3",
            "eerie ambiance 3|Ambience|Everyone|Eerie ambience 4",
            "eerie ambiance 4|Ambience|Everyone|Eerie ambience 5",
            "eerie ambiance 5|Ambience|Everyone|Eerie ambience 6",
            "fan|Ambience|Security|Office fan",
            "light hum|Ambience|Everyone|Door light hum",
            "deep breaths|Ambience|Janitor|Breathing in the mask",
            "Steam Release|Ambience|Everyone|Steam release",
            "Electricity Buzz|Ambience|Everyone|Electricity buzz",
            // ---- Lobby, menus & chat: clicks, messages and pop-ups ----
            "fnaf blip|Lobby, menus & chat|Everyone|Menu blip",
            "select 1|Lobby, menus & chat|Everyone|Select 1",
            "select 2|Lobby, menus & chat|Everyone|Select 2",
            "button error|Lobby, menus & chat|Everyone|Button error",
            "achievement unlock|Lobby, menus & chat|Everyone|Achievement unlocked",
            "message received|Lobby, menus & chat|Everyone|Message received",
            "new message|Lobby, menus & chat|Everyone|New chat message",
            "ping|Lobby, menus & chat|Everyone|Ping",
            "bell chime|Lobby, menus & chat|Everyone|Bell chime",
            "Tyler1 Scream|Lobby, menus & chat|Everyone|Kicked from the game (scream)",
            "manual|Lobby, menus & chat|Everyone|Manual open",
            "page flip|Lobby, menus & chat|Everyone|Manual page flip",
            // ---- Minigames & Wordle ----
            "guess the wordle|Minigames & Wordle|Everyone|Wordle guess",
            "wordle win|Minigames & Wordle|Everyone|Wordle solved",
            "mm hit|Minigames & Wordle|Everyone|Midnight Motorist hit",
            "gravity flip|Minigames & Wordle|Everyone|Gravity flip",
            "next level|Minigames & Wordle|Everyone|Next level",
            "next teir|Minigames & Wordle|Everyone|Next tier",
            "failed sfx|Minigames & Wordle|Everyone|Failed",
            "Pizza|Minigames & Wordle|Everyone|Pizza",
            "Chip|Minigames & Wordle|Everyone|Chip",
            "Floor Drop|Minigames & Wordle|Everyone|Floor drop",
            "Guy Death|Minigames & Wordle|Everyone|Guy death",
            "Just Add Water|Minigames & Wordle|Everyone|Just add water",
        };

        // The groups in page order. Each one gets its own "whole group" slider on the page.
        internal const string UnknownGroup = "New / unknown";
        internal static readonly string[] GroupIds =
        {
            "Music", "Voices & phone", "Jumpscares & screams", "Animatronics", "Alarms & warnings",
            "Cameras & monitor", "Doors, mask & tools", "Ambience", "Lobby, menus & chat", "Minigames & Wordle", UnknownGroup
        };

        // The role tag shown after a sound's name. "Everyone" (all roles hear it) gets no tag: "" (empty text).
        internal static string RoleTitle(string id)
        {
            switch (id)
            {
                case "Security": return "Security Guard";
                case "PartsAndService": return "Parts & Service";
                case "Backstage": return "Backstage";
                case "Janitor": return "Janitor";
                case "PurpleGuy": return "Purple Guy";
                default: return "";
            }
        }

        // One sound on the page.
        internal sealed class Entry
        {
            public string Clip;     // the sound file's name (the key)
            public string Group;    // the kind of sound (one of GroupIds)
            public string Role;     // which role hears it ("Everyone", "Janitor"...), shown as a small tag
            public string Label;    // the name shown
        }

        // What ModConfigs knows about one sound file in memory.
        internal sealed class ClipState
        {
            public AudioClip Clip;
            public IntPtr Native;                  // the game object's address: changes if the game loads the sound again
            public Il2CppStructArray<float> Original; // untouched samples, kept from the first change on
            public float Applied = 1f;             // the volume the samples are at now (1 = as the game made it)
            public readonly List<Sound> Owners = new List<Sound>(); // the sound manager's entries that play this sound
            // Set while a sound pack replaces this sound (SoundPacks.cs): the pack's own sound, its untouched samples
            // (read from the WAV file), the volume they're at now, and which file it came from.
            public AudioClip PackClip;
            public Il2CppStructArray<float> PackSamples;
            public float PackApplied = -1f;        // -1 = not written yet
            public string PackFile;
        }

        // StringComparer.OrdinalIgnoreCase: "Foxy Run1" and "foxy run1" count as the same name.
        internal static readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, float> volumes = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase); // only changed ones
        // The whole-group sliders: group name -> volume (only changed groups). Saved as "group: Music=80".
        private static readonly Dictionary<string, float> groupVolumes = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private const string GroupPrefix = "group: ";
        // The groups that are folded open on the page right now (all start folded shut, so the page is short).
        private static readonly HashSet<string> openGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal static readonly Dictionary<string, ClipState> clips = new Dictionary<string, ClipState>(StringComparer.OrdinalIgnoreCase);

        // Asks for every sound to be brought to its chosen volume on the next frame (used after a pack swap).
        internal static void RequestApply() { applyAt = 0f; }
        private static string file;
        private static float nextScan;       // when to look at the sound manager again
        private static float applyAt = -1f;  // when to rewrite changed sounds (a moment after the last slider move)
        private static float saveAt = -1f;
        private static bool hideGameSliders = true;

        // ================= start-up: read the table and the saved volumes =================
        public static void Load()
        {
            foreach (string row in Table)
            {
                string[] p = row.Split('|');
                entries[p[0]] = new Entry { Clip = p[0], Group = p[1], Role = p[2], Label = p[3] };
            }
            file = Path.Combine(MelonEnvironment.UserDataDirectory, "ModConfigs", "sound-volumes.txt");
            try
            {
                if (File.Exists(file))
                    foreach (string line in File.ReadAllLines(file))
                    {
                        // "name=percent"; lines starting with # are notes. LastIndexOf: a name could contain "=".
                        int eq = line.LastIndexOf('=');
                        if (line.StartsWith("#") || eq <= 0)
                            continue;
                        string key = line.Substring(0, eq).Trim();
                        float pct;
                        if (key == "hide game music and sfx sliders")
                            hideGameSliders = line.Substring(eq + 1).Trim() != "false";
                        else if (key == "log sounds as they play")
                            SoundLog.SetEnabled(line.Substring(eq + 1).Trim() == "true");
                        else if (!float.TryParse(line.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out pct))
                            continue; // not a number: skip the line
                        else if (key.StartsWith(GroupPrefix))
                            groupVolumes[key.Substring(GroupPrefix.Length)] = Mathf.Clamp(pct, 0f, 200f) / 100f;
                        else
                            volumes[key] = Mathf.Clamp(pct, 0f, 200f) / 100f;
                    }
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[ModConfigs] Couldn't read " + file + ": " + e.Message);
            }
            applyAt = 0f; // apply saved volumes as soon as the sounds are found
        }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var lines = new List<string>();
                lines.Add("# ModConfigs sound volumes: sound name=percent (100 = as the game made it). Change them in MOD CONFIGS -> Sounds.");
                lines.Add("hide game music and sfx sliders=" + (hideGameSliders ? "true" : "false"));
                lines.Add("log sounds as they play=" + (SoundLog.Enabled ? "true" : "false"));
                foreach (KeyValuePair<string, float> kv in groupVolumes)
                    lines.Add(GroupPrefix + kv.Key + "=" + Math.Round(kv.Value * 100f).ToString(CultureInfo.InvariantCulture));
                foreach (KeyValuePair<string, float> kv in volumes)
                    lines.Add(kv.Key + "=" + Math.Round(kv.Value * 100f).ToString(CultureInfo.InvariantCulture));
                File.WriteAllLines(file, lines);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("[ModConfigs] Couldn't save " + file + ": " + e.Message);
            }
        }

        public static float Volume(string clip)
        {
            float v;
            return volumes.TryGetValue(clip, out v) ? v : 1f;
        }

        private static void SetVolume(string clip, float v)
        {
            v = Mathf.Clamp(v, 0f, 2f);
            if (Mathf.Abs(v - 1f) < 0.005f) volumes.Remove(clip); // back at 100 %: nothing to remember
            else volumes[clip] = v;
            applyAt = Time.unscaledTime + 0.4f;
            saveAt = Time.unscaledTime + 0.5f;
        }

        // The whole-group slider's value (1 = 100 %).
        public static float GroupVolume(string group)
        {
            float v;
            return group != null && groupVolumes.TryGetValue(group, out v) ? v : 1f;
        }

        private static void SetGroupVolume(string group, float v)
        {
            v = Mathf.Clamp(v, 0f, 2f);
            if (Mathf.Abs(v - 1f) < 0.005f) groupVolumes.Remove(group);
            else groupVolumes[group] = v;
            applyAt = Time.unscaledTime + 0.4f;
            saveAt = Time.unscaledTime + 0.5f;
        }

        // How loud a sound really plays: its own slider TIMES its group's slider. Example: "Jumpscare scream" at 80 %
        // in a group at 50 % plays at 40 %. It never goes above 200 % (twice the original), because louder than that
        // the sound mostly just crackles.
        public static float Effective(string clip)
        {
            if (!Features.SoundsOn) // section switched off (Features.cs): every sound as the game made it; the sliders' values stay saved
                return 1f;
            Entry e;
            float group = entries.TryGetValue(clip, out e) ? GroupVolume(e.Group) : 1f;
            return Mathf.Clamp(Volume(clip) * group, 0f, 2f);
        }

        // ================= every frame (ModConfigsMod.OnUpdate) =================
        public static void Tick()
        {
            float now = Time.unscaledTime;
            if (now >= nextScan)
            {
                nextScan = now + 2f;
                try { FindSounds(); } catch (Exception e) { MelonLogger.Warning("[ModConfigs] Sounds: " + e.Message); }
                try { GameSliders(); } catch (Exception e) { MelonLogger.Warning("[ModConfigs] Settings sliders: " + e.Message); }
            }
            SoundPacks.Tick(); // swaps in pack sounds when something changed, runs the WAV export a little each frame
            if (applyAt >= 0f && now >= applyAt)
            {
                applyAt = -1f;
                ApplyAll();
            }
            if (saveAt >= 0f && now >= saveAt)
            {
                saveAt = -1f;
                Save();
            }
        }

        // Reads the sound manager's list. A sound seen for the first time (or loaded again by the game, so a new object)
        // gets its saved volume applied.
        private static void FindSounds()
        {
            GameAudioManager gam = UnityEngine.Object.FindObjectOfType<GameAudioManager>();
            if (gam == null)
                return;
            bool changed = false;
            changed |= AddSounds(gam.sfxSounds);
            changed |= AddSounds(gam.musicSounds);
            if (changed)
                applyAt = 0f;
        }

        private static bool AddSounds(Il2CppReferenceArray<Sound> list)
        {
            if (list == null)
                return false;
            bool changed = false;
            foreach (Sound s in list)
            {
                if (s == null || s.audioClip == null)
                    continue;
                AudioClip c = s.audioClip;
                string name = c.name;
                ClipState st;
                // A pack's sound has the same name as the one it replaces, so it counts as "already known".
                bool ours = clips.TryGetValue(name, out st) && (st.Native == c.Pointer || (st.PackClip != null && st.PackClip.Pointer == c.Pointer));
                if (!ours)
                {
                    st = new ClipState { Clip = c, Native = c.Pointer };
                    clips[name] = st;
                    changed = true;
                    SoundPacks.NeedRefresh = true; // a fresh sound from the game: a pack may need to replace it again
                }
                bool owned = false;
                foreach (Sound o in st.Owners)
                    if (o.Pointer == s.Pointer) { owned = true; break; }
                if (!owned)
                {
                    st.Owners.Add(s);
                    SoundPacks.NeedRefresh = true; // a new entry may still point at the game's sound
                }
                if (!entries.ContainsKey(name))
                    entries[name] = new Entry { Clip = name, Group = UnknownGroup, Role = "Everyone", Label = name };
            }
            return changed;
        }

        // Brings every known sound to its chosen volume.
        // A sound that is still loading sets "pending", and everything is tried again half a second later.
        private static bool pending;
        private static void ApplyAll()
        {
            pending = false;
            foreach (KeyValuePair<string, ClipState> kv in clips)
            {
                try { Apply(kv.Value, Effective(kv.Key)); } // its own slider x its group's slider
                catch (Exception e) { MelonLogger.Warning("[ModConfigs] Couldn't change the volume of '" + kv.Key + "': " + e.Message); }
            }
            if (pending)
                applyAt = Time.unscaledTime + 0.5f;
        }

        // Rewrites one sound's samples at the given volume (see HOW IT WORKS at the top).
        private static void Apply(ClipState st, float volume)
        {
            // A sound pack replaces this sound: its samples came from the WAV file, so they are always at hand.
            if (st.PackClip != null)
            {
                if (Mathf.Abs(st.PackApplied - volume) >= 0.001f && WriteScaled(st.PackSamples, st.PackClip, volume))
                    st.PackApplied = volume;
                return;
            }
            if (st.Clip == null || Mathf.Abs(st.Applied - volume) < 0.001f)
                return;
            int count = st.Clip.samples * st.Clip.channels; // samples = per channel, so stereo has twice as many numbers
            if (count <= 0)
                return;
            // The game loads a sound's samples only when it first plays it; reading them before that freezes the game.
            // So: ask Unity to load it (it does that in the background) and come back once it says "Loaded".
            if (st.Clip.loadState != AudioDataLoadState.Loaded)
            {
                if (st.Clip.loadState != AudioDataLoadState.Loading)
                    st.Clip.LoadAudioData();
                pending = true;
                return;
            }
            if (st.Original == null)
            {
                st.Original = new Il2CppStructArray<float>(count);
                if (!ReadSamples(st.Clip, st.Original, count))
                {
                    st.Original = null;
                    MelonLogger.Warning("[ModConfigs] Couldn't read the sound '" + st.Clip.name + "' (" + st.Clip.loadType + "); its volume stays as the game made it.");
                    st.Applied = volume; // don't try again every half second
                    return;
                }
            }
            if (WriteScaled(st.Original, st.Clip, volume))
                MelonLogger.Msg("[ModConfigs] Sound '" + st.Clip.name + "' is now at " + Math.Round(volume * 100f) + " %.");
            st.Applied = volume;
            if (Mathf.Abs(volume - 1f) < 0.001f)
                st.Original = null; // back to the original: no need to keep a second copy in memory
        }

        // Writes "source samples x volume" into a sound. Used for the game's sounds and for sound-pack sounds.
        internal static unsafe bool WriteScaled(Il2CppStructArray<float> source, AudioClip clip, float volume)
        {
            int count = source.Length;
            var scaled = new Il2CppStructArray<float>(count);
            // The numbers of a game array sit right after a small header of 4 pointer-sized fields (type, lock,
            // bounds, length). A pointer (float*) walks them directly, which is far faster than going through the
            // array's indexer for millions of samples. "unsafe" is C#'s word for code that uses pointers.
            float* src = (float*)IntPtr.Add(source.Pointer, 4 * IntPtr.Size);
            float* dst = (float*)IntPtr.Add(scaled.Pointer, 4 * IntPtr.Size);
            for (int i = 0; i < count; i++)
            {
                float v = src[i] * volume;
                dst[i] = v > 1f ? 1f : (v < -1f ? -1f : v); // held at the limit instead of crackling
            }
            // SetData is in the game's own code (the game uses it), so the normal call is safe, unlike GetData.
            if (clip.SetData(scaled, 0))
                return true;
            MelonLogger.Warning("[ModConfigs] Couldn't change the volume of '" + clip.name + "'.");
            return false;
        }

        // ---- reading a sound's samples ----
        // Why not just clip.GetData(...)? The game itself never reads samples, so Unity's GetData was left out of the
        // game's code when it was built, and the stand-in copy that MelonLoader's Il2CppInterop rebuilds hands Unity a
        // bad memory block: the game freezes or crashes (tested on 0.9.71). So this calls Unity's own internal
        // function directly, the one GetData would have called: AudioClip::GetData_Injected(clip, block, offset).
        //   - the clip is passed as its native address (m_CachedPtr, what Unity's engine side knows it by);
        //   - the block is a small struct { where the numbers start, how many } (Unity calls it ManagedSpanWrapper),
        //     pointing straight into the game-side array, which the game's memory manager never moves.
        // IL2CPP.ResolveICall finds that internal function by name inside the game and gives it back as a C# delegate
        // (a variable that holds a function). It is not a Windows import, so antivirus tools have nothing to flag.
        [StructLayout(LayoutKind.Sequential)]
        private struct SpanBlock
        {
            public IntPtr Begin; // address of the first number
            public int Length;   // how many numbers
        }

        // The internal function's shape: (clip address, ref block, offset) -> true when it worked.
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.U1)]
        private delegate bool GetDataFn(IntPtr clip, ref SpanBlock data, int samplesOffset);
        private static GetDataFn getData;

        internal static bool ReadSamples(AudioClip clip, Il2CppStructArray<float> into, int count)
        {
            if (getData == null)
                getData = Il2CppInterop.Runtime.IL2CPP.ResolveICall<GetDataFn>("UnityEngine.AudioClip::GetData_Injected");
            IntPtr self = clip.m_CachedPtr;
            if (getData == null || self == IntPtr.Zero)
                return false;
            var block = new SpanBlock { Begin = IntPtr.Add(into.Pointer, 4 * IntPtr.Size), Length = count };
            return getData(self, ref block, 0);
        }

        // ================= the game's own Music / SFX sliders on the Settings page =================
        // The per-sound sliders replace them, so (while the toggle is on) they are hidden and set to full, so an old
        // low setting can't quietly turn everything down where no one can see it. Master and Voice Chat stay.
        private static void GameSliders()
        {
            foreach (SettingsUI s in Resources.FindObjectsOfTypeAll<SettingsUI>())
            {
                if (s == null || s.gameObject.scene.name == null)
                    continue; // a template, not the real Settings window
                Hide(s.musicVolumeSlider);
                Hide(s.sfxVolumeSlider);
            }
        }

        private static void Hide(Slider slider)
        {
            if (slider == null)
                return;
            // Hidden only while the section is on AND the hide setting is on. Switched off: the sliders come back (at full,
            // because the old value was overwritten while they were hidden), and nothing forces them to full any more.
            bool hide = hideGameSliders && Features.SoundsOn;
            if (hide && slider.value < slider.maxValue)
                slider.value = slider.maxValue; // runs the game's own SetMusicVolume / SetSFXVolume, which also saves it
            GameObject row = RowOf(slider);
            if (row.activeSelf == hide)
                row.SetActive(!hide);
        }

        // Features.Tick calls this when the Sound volumes switch changes: bring every sound to its new volume (the
        // chosen one, or 100 % when off) and look at the Settings sliders again right away.
        internal static void FeatureChanged()
        {
            applyAt = 0f;
            nextScan = 0f;
        }

        // The slider's row: its parent when that parent holds only this one slider (slider + its label), else the
        // slider itself.
        private static GameObject RowOf(Slider slider)
        {
            Transform parent = slider.transform.parent;
            if (parent != null && parent.GetComponentsInChildren<Slider>(true).Length == 1)
                return parent.gameObject;
            return slider.gameObject;
        }

        // ================= the page =================
        public static void BuildPage(ConfigPage page)
        {
            page.Header("Sounds");
            Features.Notice(page, Features.SoundsOn, "every sound plays as the game made it and the game's Music / SFX sliders are back.");
            page.Label("Every sound has its own volume: 0 % is silent, 100 % is how the game made it, 200 % is twice as loud. "
                + "Changes apply right away, also to sounds that are playing. The game's Master and Voice Chat sliders (Settings) "
                + "still work on top of these. RESET TO DEFAULTS puts every sound back to 100 %.", 18).color = UiKit.DimText;
            page.Toggle("Hide the game's Music and SFX sliders (Settings) and keep them at full", new Func<bool>(GetHide), new Action<bool>(SetHide));
            // The sound log (SoundLog.cs): every sound that starts, with the time and the role you're on.
            page.Toggle("Sound log: write every sound that plays to sound-log.txt (with the time and your role)", new Func<bool>(GetLog), new Action<bool>(SetLog));
            if (SoundLog.Enabled)
                page.Button("OPEN THE SOUND LOG FOLDER", new Action(OpenLogFolder));
            SoundPacks.BuildSection(page); // the "Sound packs" part: packs on/off and the pack tools
            if (clips.Count == 0)
                page.Label("(The sound list appears once the game's sound manager has loaded; open this page again in a moment.)", 18).color = UiKit.DimText;

            page.Space(10);
            page.Label("Each group has one slider for the whole group, and its sounds (SHOW THE SOUNDS) have their own. "
                + "They multiply: a sound at 80 % in a group at 50 % plays at 40 %.", 18).color = UiKit.DimText;
            foreach (string g in GroupIds)
            {
                // This group's sounds, in the order of the table. Before the sound manager has loaded (clips is
                // empty) every sound of the table is shown; after that only the ones the game really has.
                var inGroup = new List<Entry>();
                foreach (Entry e in entries.Values)
                    if (e.Group == g && (clips.ContainsKey(e.Clip) || clips.Count == 0))
                        inGroup.Add(e);
                if (inGroup.Count == 0)
                    continue;
                page.Space(10);
                page.Label(g, 26).color = UiKit.Purple;
                var whole = new GroupRow(g);
                // Just "Whole group": a longer name wraps onto 2 lines (the count is on the button below instead).
                page.Slider("Whole group", new Func<double>(whole.Get), new Action<double>(whole.Set), 0, 200, "0'%'", true);
                bool open = openGroups.Contains(g);
                page.Button(open ? "HIDE THE SOUNDS" : "SHOW THE SOUNDS (" + inGroup.Count + ")", new Action(whole.Fold));
                if (!open)
                    continue;
                foreach (Entry e in inGroup)
                {
                    var row = new Row(e.Clip);
                    string label = e.Label;
                    // The role tag: small grey text, e.g. "Mask up (Janitor)". Sounds every role hears get none.
                    string role = RoleTitle(e.Role);
                    if (role.Length > 0)
                        label += " <size=15><color=#9a9aa8>(" + role + ")</color></size>";
                    // A sound a pack replaces says which pack, in small purple text after its name.
                    ClipState cs;
                    if (clips.TryGetValue(e.Clip, out cs) && cs.PackFile != null)
                        label += " <size=15><color=#b98cff>(" + SoundPacks.PackNameOf(cs.PackFile) + ")</color></size>";
                    page.Slider(label, new Func<double>(row.Get), new Action<double>(row.Set), 0, 200, "0'%'", true);
                }
            }
        }

        // One slider's link to its sound (a small class instead of a lambda, see ConfigHub.cs "WHY binding CLASSES").
        private sealed class Row
        {
            private readonly string clip;
            public Row(string c) { clip = c; }
            public double Get() { return Math.Round(Volume(clip) * 100f); }
            public void Set(double v) { SetVolume(clip, (float)(v / 100.0)); }
        }

        // The same for a group: its whole-group slider, and its SHOW / HIDE THE SOUNDS button.
        private sealed class GroupRow
        {
            private readonly string group;
            public GroupRow(string g) { group = g; }
            public double Get() { return Math.Round(GroupVolume(group) * 100f); }
            public void Set(double v) { SetGroupVolume(group, (float)(v / 100.0)); }
            // Folds the group open or shut. Remove(...) is true when it WAS open, so then it's now shut; otherwise
            // it gets added (opened). Refresh rebuilds the page on the next frame at the same scroll spot.
            public void Fold()
            {
                if (!openGroups.Remove(group))
                    openGroups.Add(group);
                ConfigHub.Refresh();
            }
        }

        private static bool GetHide() { return hideGameSliders; }
        private static void SetHide(bool v)
        {
            hideGameSliders = v;
            saveAt = Time.unscaledTime + 0.1f;
            nextScan = 0f; // show / hide the game's sliders right away
        }

        private static bool GetLog() { return SoundLog.Enabled; }
        private static void SetLog(bool v)
        {
            SoundLog.SetEnabled(v);
            saveAt = Time.unscaledTime + 0.1f;
            ConfigHub.Refresh(); // shows or hides the OPEN button
        }

        // Opens UserData\ModConfigs in Explorer through Unity (a file:/// link), without starting a program ourselves.
        private static void OpenLogFolder()
        {
            SoundLog.Flush(); // so the file already holds everything up to now
            try { Application.OpenURL(new Uri(Path.GetDirectoryName(SoundLog.FilePath) + Path.DirectorySeparatorChar).AbsoluteUri); }
            catch (Exception e) { MelonLogger.Warning("[ModConfigs] Can't open the folder: " + e.Message); }
        }

        // RESET TO DEFAULTS: every sound and every group back to 100 %.
        public static void ResetAll()
        {
            volumes.Clear();
            groupVolumes.Clear();
            applyAt = 0f;
            saveAt = 0f;
        }
    }
}
