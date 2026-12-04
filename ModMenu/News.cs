// News.cs - part of ModMenu (new in 0.4.0): a MOD NEWS section at the END of the game's own WHAT'S NEW screen.
//
// WHAT IT DOES
//   Under the game's update log it lists every INSTALLED mod that is in the approved mod list, with that mod's news
//   for the listed version. A mod without news text shows "Updated to version X."
//   The game's own text is never changed: our lines are extra objects added below it.
//
// WHERE THE TEXT COMES FROM
//   The "news" field of registry/mods.json (see registry\README.md), downloaded at every game start. It is written by
//   Voidmaster01 (tools\add-mod.ps1 -News), or copied from the release notes for mods whose "autoNews" switch he
//   turned on. Because it can come from someone else's release notes, it is always shown as PLAIN text.
//
// HOW IT WORKS
//   WHAT'S NEW is the game's ChangeLogUI: a scrolling list ("ScrollRect") whose content stacks its children top to
//   bottom, with one big text object holding the update log. Twice a second Tick() looks whether that screen is open
//   (it can be opened from several places, so watching the screen is safer than hooking one button). If it is, and our
//   section is missing or out of date, copies of the game's text object are added at the bottom, so they use the same
//   font and size.
//
// WHAT IT NEEDS
//   FNAF Online's ChangeLogUI. If a game update changes that screen, ModMenu writes one warning and adds nothing.

using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppInterop.Runtime;
using Il2CppTMPro;
using MelonLoader;
using ModConfigs;
using UnityEngine;
using UnityEngine.UI;

namespace ModMenu
{
    internal static class News
    {
        private const string Prefix = "VoidmodsNews"; // every object we add has a name starting with this
        private static float nextLook;
        private static string shown;                   // what our section currently says (to notice changes)
        private static bool warned;

        // One piece of text in our section.
        private struct Block
        {
            public string Text;
            public bool Heading; // headings are purple
        }

        // Every frame (from ModMenuMod.OnUpdate); does its work only twice a second.
        public static void Tick()
        {
            // unscaledTime = real seconds since start (keeps counting even if the game pauses its own clock).
            if (Time.unscaledTime < nextLook)
                return;
            nextLook = Time.unscaledTime + 0.5f;
            // try/catch: if anything here fails (a game update changed the screen), the game carries on without our news.
            try { Look(); }
            catch (Exception e) { Warn("couldn't add MOD NEWS to WHAT'S NEW: " + e.Message); }
        }

        private static void Look()
        {
            ChangeLogUI ui = UnityEngine.Object.FindObjectOfType<ChangeLogUI>();
            if (ui == null || ui.canvas == null || !ui.canvas.isActiveAndEnabled)
                return; // WHAT'S NEW isn't open
            ScrollRect scroll = ui.canvas.GetComponentInChildren<ScrollRect>(true);
            RectTransform content = scroll == null ? null : scroll.content;
            if (content == null)
            {
                Warn("WHAT'S NEW has no scrolling list any more, so MOD NEWS is not shown.");
                return;
            }
            // The game's own text: the first child of the list that is a text and isn't one of ours.
            TMP_Text template = null;
            bool present = false;
            for (int i = 0; i < content.childCount; i++)
            {
                Transform child = content.GetChild(i);
                if (child.name.StartsWith(Prefix, StringComparison.Ordinal))
                    present = true;
                else if (template == null)
                    template = child.GetComponent<TMP_Text>();
            }
            if (template == null)
            {
                Warn("WHAT'S NEW has no update log text any more, so MOD NEWS is not shown.");
                return;
            }

            List<Block> blocks = Build();
            var all = new System.Text.StringBuilder();
            foreach (Block b in blocks)
                all.Append(b.Text).Append('\u0001'); // \u0001 = an invisible separator that no news text contains
            string now = all.ToString();
            if (present && now == shown)
                return; // already there and still right

            // Remove our old objects (counting down, because removing changes the numbering), then add the new ones.
            for (int i = content.childCount - 1; i >= 0; i--)
            {
                Transform child = content.GetChild(i);
                if (!child.name.StartsWith(Prefix, StringComparison.Ordinal))
                    continue;
                child.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(child.gameObject);
            }
            for (int i = 0; i < blocks.Count; i++)
                Add(template, content, Prefix + i, blocks[i]);
            LayoutRebuilder.ForceRebuildLayoutImmediate(content); // make the list measure itself again right away
            shown = now;
        }

        // The words of the section.
        private static List<Block> Build()
        {
            var blocks = new List<Block>();
            blocks.Add(new Block { Text = "\n- - - - - - - - - -\nMOD NEWS", Heading = true });
            string error;
            List<ListedMod> list = Browser.CurrentList(out error);
            if (list == null)
            {
                blocks.Add(new Block { Text = error ?? "Getting the mod list..." });
                return blocks;
            }
            int count = 0;
            foreach (ListedMod m in list)
            {
                Found f = Installer.Where(m);
                if (f.Path == null)
                    continue; // only mods the player has (Voidmaster01's choice)
                string title = m.Name + " " + m.Version;
                if (!f.On)
                    title += "  (switched off)";
                else if (f.LoadedVersion != null)
                {
                    int c = Installer.CompareVersions(m.Version, f.LoadedVersion);
                    if (c > 0) title += "  (update available: you have " + f.LoadedVersion + ")";
                    else if (c < 0) title += "  (you have the newer " + f.LoadedVersion + ")";
                }
                blocks.Add(new Block { Text = "\n" + title, Heading = true });
                blocks.Add(new Block { Text = string.IsNullOrEmpty(m.News) ? "Updated to version " + m.Version + "." : m.News });
                count++;
            }
            if (count == 0)
                blocks.Add(new Block { Text = "None of your mods are in the mod list." });
            // Two empty lines at the very end: without them the last line sat half under the bottom edge of the screen.
            blocks.Add(new Block { Text = " \n " });
            return blocks;
        }

        private static void Add(TMP_Text template, RectTransform content, string name, Block block)
        {
            // Instantiate = make a copy of an object; the copy goes at the bottom of the list.
            GameObject copy = UnityEngine.Object.Instantiate(template.gameObject, content, false);
            copy.name = name;
            TMP_Text text = copy.GetComponent<TMP_Text>();
            text.richText = false;   // plain text: "<color=...>" and friends in someone's notes are shown, not obeyed
            text.text = block.Text;
            text.color = block.Heading ? UiKit.Purple : Color.white;
            // Give the box the height its text needs (the copy still has the height of the whole update log).
            RectTransform box = copy.GetComponent<RectTransform>();
            float height = text.GetPreferredValues(block.Text, template.rectTransform.rect.width, 0f).y;
            box.sizeDelta = new Vector2(box.sizeDelta.x, height);
            copy.SetActive(true);
        }

        private static void Warn(string message)
        {
            if (warned) return; // once is enough; this runs twice a second
            warned = true;
            MelonLogger.Warning("[ModMenu] " + message);
        }
    }
}
