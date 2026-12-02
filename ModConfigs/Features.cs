// Features.cs - part of ModConfigs (new in 1.1.0): an ON / OFF switch for each separate SECTION of ModConfigs.
//
// WHAT IT DOES
//   Every part of ModConfigs that changes how the game behaves can be switched off from inside the game, on the
//   built-in "Features" page of MOD CONFIGS (home screen), and it takes effect AT ONCE: no restart.
//     Key binds       the keyboard remapping and the extra keys (Purple Guy's screens, camera numbers)    KeyBinds.cs
//     Controller      Xbox / PlayStation / other controllers (the same switch as on the Key Binds page)   Controller.cs
//     Esc goes back   Esc / Start closes a panel or puts the monitor down before Settings opens          EscapeKey.cs
//     Sound volumes   the Sounds page's sliders, and hiding the game's Music / SFX sliders              Sounds.cs
//     Sound packs     replacing game sounds with WAV files                                              SoundPacks.cs
//     Config files    pages for other mods' own config files in the mod list                            FileConfigs.cs
//   A switched-off section keeps all its saved settings, so switching it back on brings everything back.
//   NOT switchable on purpose: the block on the game's "Hold D to clear Save Data" (Voidmaster01's decision: always
//   off, no setting), the DANGER ZONE (a button you press deliberately, nothing runs by itself), the MOD CONFIGS hub
//   and its menu row (everything else needs them), the sound log (it already has its own switch on the Sounds page)
//   and GameContext.cs (only works out which role you play; it changes nothing in the game).
//
// HOW IT WORKS (why no restart is needed)
//   The Harmony patches (the "hooks" into the game's code) stay in place all the time. Each one starts with a check
//   of its switch (Features.KeyBindsOn and so on); when the switch is off it does nothing and the game's own code
//   runs as if ModConfigs were not there. That is simpler and safer than removing and re-adding the hooks while the
//   game runs. The checks read the saved setting every time, so a change from anywhere takes effect on the next frame:
//   the switch on this page, RESET TO DEFAULTS, or another mod that sets the setting (category "Features" in
//   MelonPreferences.cfg, entries KeyBinds, EscapeKey, Sounds, SoundPacks, FileConfigs).
//   Some sections also have leftovers to clean up when they go off or on (a sound that was turned down must be turned
//   back up, packs' sounds must go back to the game's). Tick() notices the change and asks the section to do it, on
//   the next frame and not inside the click (rebuilding the UI inside a click breaks Unity, see HubPanel.Later).
//
// WHERE TO LOOK
//   Each section's own file has the checks: search for "Features." in KeyBinds.cs, Controller.cs, EscapeKey.cs,
//   Sounds.cs, SoundPacks.cs and HubPanel.cs.
//
// WHY "Switch" IS A CLASS AND NOT LAMBDAS
//   Same reason as in ConfigHub.cs: this build setup can't compile lambdas that capture variables, so each row's
//   little getter / setter is a method of a small class.

using System;
using System.Collections.Generic;
using MelonLoader;

namespace ModConfigs
{
    internal static class Features
    {
        public const string Category = "Features";
        public const string PageName = "Features";

        // One row of the page.
        private sealed class Switch
        {
            public string Id;                              // the saved name (and what other mods may set)
            public string Title;                           // shown on the page
            public string Detail;                          // a dim line under it: what it does, what off means
            public MelonPreferences_Entry<bool> Entry;     // null for the controller (it keeps its own setting)
            public bool Last;                              // the value Tick saw last time, to notice changes

            // Controller support already has its own saved setting (Pad_Enabled, shown on the Key Binds page too);
            // this row shows that same setting, so there are never two switches for one thing.
            public bool Get() { return Entry != null ? Entry.Value : Controller.FeatureGet(); }

            public void Set(bool v)
            {
                if (Entry != null)
                {
                    Entry.Value = v;
                    MelonPreferences.GetCategory(Category).SaveToFile(false); // false = no "saved" line in the log
                }
                else
                {
                    Controller.FeatureSet(v);
                }
            }
        }

        private static readonly List<Switch> switches = new List<Switch>();
        private static Switch keyBinds, escape, sounds, packs, fileConfigs;

        // The checks the sections use. Cheap: just reads a saved value (true if Load hasn't run yet).
        public static bool KeyBindsOn { get { return keyBinds == null || keyBinds.Entry.Value; } }
        public static bool EscapeOn { get { return escape == null || escape.Entry.Value; } }
        public static bool SoundsOn { get { return sounds == null || sounds.Entry.Value; } }
        public static bool PacksOn { get { return packs == null || packs.Entry.Value; } }
        public static bool FileConfigsOn { get { return fileConfigs == null || fileConfigs.Entry.Value; } }

        // Called once from ModConfigsMod.OnInitializeMelon.
        public static void Load()
        {
            MelonPreferences_Category cat = MelonPreferences.CreateCategory(Category, PageName);
            keyBinds = Add(cat, "KeyBinds", "Key binds (keyboard)",
                "Changing the game's keys per role, plus the extra keys ModConfigs adds (Purple Guy's screens, camera numbers). Off: the game's own keys, "
                + "and a controller presses the game's own keys too.");
            switches.Add(new Switch { Id = "Controller", Title = "Controller support",
                Detail = "Xbox, PlayStation or any Windows controller: cursor, clicks, scrolling and the game's keys on buttons. Same switch as on the Key Binds page." });
            escape = Add(cat, "EscapeKey", "Esc / Start goes back",
                "Esc (and the controller's Start) closes a panel or puts the monitor down before the game's Settings opens. Off: Esc opens Settings as the game does, "
                + "and it no longer closes MOD CONFIGS (use the BACK button).");
            sounds = Add(cat, "Sounds", "Sound volumes",
                "The Sounds page's volume sliders, and hiding the game's own Music and SFX sliders. Off: every sound plays as the game made it and the game's sliders come back "
                + "(at full, because they were held at full while hidden). Your slider settings are kept.");
            packs = Add(cat, "SoundPacks", "Sound packs",
                "Replacing game sounds with the WAV files of your sound packs. Off: the game's own sounds play. Your packs and which ones are ticked are kept.");
            fileConfigs = Add(cat, "FileConfigs", "Pages for config files",
                "Other mods' own config files (.ini, .cfg, .json...) as pages in the mod list. Off: they are not listed.");
            // Remember each switch's starting value, so Tick only reacts to later CHANGES.
            foreach (Switch s in switches)
                s.Last = s.Get();
        }

        private static Switch Add(MelonPreferences_Category cat, string id, string title, string detail)
        {
            // true = on by default; the last "true" hides the entry from the automatic settings page (this page shows it).
            var s = new Switch { Id = id, Title = title, Detail = detail, Entry = cat.CreateEntry(id, true, title, null, true) };
            switches.Add(s);
            return s;
        }

        // Called every frame by ModConfigsMod.OnUpdate: when a switch changed (from the page, RESET TO DEFAULTS or another
        // mod), tells that section to clean up or start up. Nothing happens while nothing changed.
        public static void Tick()
        {
            foreach (Switch s in switches)
            {
                bool now = s.Get();
                if (now == s.Last)
                    continue;
                s.Last = now;
                MelonLogger.Msg("[ModConfigs] Section \"" + s.Title + "\" switched " + (now ? "ON" : "OFF") + ".");
                try
                {
                    if (s == keyBinds) KeyBinds.FeatureChanged();
                    else if (s == sounds) Sounds.FeatureChanged();
                    else if (s == packs) SoundPacks.NeedRefresh = true; // Refresh puts the pack sounds in, or the game's back
                    else if (s == fileConfigs) { FileConfigs.Flush(); HubPanel.LaterCollect(); } // save waiting changes, collect the pages again and redraw the mod list
                }
                catch (Exception e)
                {
                    MelonLogger.Warning("[ModConfigs] Switching \"" + s.Title + "\": " + e.Message);
                }
                HubPanel.Later(false, true); // the open page shows the new state (notices on the page)
            }
        }

        // RESET TO DEFAULTS on the Features page: everything on.
        public static void ResetAll()
        {
            foreach (Switch s in switches)
                s.Set(true);
        }

        // Pages call this at their top: a purple note when their section is off, so no one wonders why nothing happens.
        public static void Notice(ConfigPage page, bool on, string what)
        {
            if (!on)
                page.Label("This section is switched OFF (MOD CONFIGS -> Features): " + what + " Your settings below are kept.", 18).color = UiKit.Purple;
        }

        // ================= the page =================
        public static void BuildPage(ConfigPage page)
        {
            page.Header("Sections on / off");
            page.Label("Switch a section off and it stops at once, no restart, and the game behaves as if ModConfigs did not have it. "
                + "Everything you set is kept, so switching it on again brings it all back. RESET TO DEFAULTS switches everything on.", 18).color = UiKit.DimText;
            foreach (Switch s in switches)
            {
                page.Space(6);
                page.Toggle(s.Title, new Func<bool>(s.Get), new Action<bool>(s.Set));
                page.Label(s.Detail, 17).color = UiKit.DimText;
            }
            page.Space(14);
            page.Label("Always on: the block on the game's \"Hold D to clear Save Data\" (a safety decision), the DANGER ZONE button, this MOD CONFIGS hub, "
                + "and the sound log (its own switch is on the Sounds page).", 17).color = UiKit.DimText;
        }
    }
}
