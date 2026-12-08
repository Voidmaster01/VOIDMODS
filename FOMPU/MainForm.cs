// MainForm.cs - part of FOMPU: the window.
//
// WHAT IT SHOWS
//   Top:    the INSTANCE drop-down (saved game folders, see Instances.cs) with ADD / RENAME / FORGET / COPY, the
//           "Antivirus warning?" button (hover: why antivirus programs may warn about FOMPU; click: also how to
//           check your copy), the selected folder, whether its game is running (nothing can be installed or changed
//           then), and the Discord and Dark mode switches (colors: Theme.cs).
//   Tab MODS: the approved list from GitHub with what is on this PC (a mod with a warning triangle is one Windows
//           Defender has blocked: rest the mouse on its name to see why), and buttons INSTALL / UPDATE, SWITCH ON/OFF,
//           REMOVE and PLAY. Every change goes through Core.cs (the same rules as the in-game Mod Menu).
//   Bottom: a plain-words log of what happened.
//
// HOW THE WINDOW STAYS RESPONSIVE
//   Downloads take time, so they run on a second thread (Work()). A window may only be touched from its own thread, so
//   the second thread asks the window to do it with BeginInvoke (UI() below). That is the rule for every window library.
//
// HOW TO RUN IT   FOMPU.exe            (put it in the game folder, or press BROWSE once)
//                 FOMPU.exe --game "D:\Games\FNAF Online"       (a game folder to use, added as an instance)
//                 FOMPU.exe --list list.json                     (a local list instead of GitHub; for testing)
//                 FOMPU.exe --data "D:\x"                        (keep FOMPU's own settings there; for testing)

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Fompu
{
    internal sealed class MainForm : Form
    {
        private readonly string[] args;
        // Put the Discord Application ID here once it exists (a public number from discord.com/developers, not a secret),
        // or put it alone in a file "discord-id.txt" in FOMPU's data folder. Empty = no Discord status at all.
        private const string DiscordClientId = "";
        private Settings settings;
        private Presence presence;
        private bool loadingInstances;
        private Game game;
        private List<Mod> mods;                  // the list, or null while loading / after a failure
        private string listError;
        private string localList;                // --list: a local file instead of GitHub
        private bool busy;
        private bool askedConfigsHub;
        private int installedCount;              // how many listed mods are on this PC (counted when the list is drawn, not every 2 s)

        private readonly ComboBox instanceBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly Label gamePath = new Label { AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, Padding = new Padding(0, 4, 0, 0) };
        private readonly Label gameState = new Label { AutoSize = true, Padding = new Padding(8, 4, 0, 0) };
        private readonly CheckBox discordBox = new CheckBox { Text = "Show on Discord", AutoSize = true, Checked = true };
        private readonly CheckBox darkBox = new CheckBox { Text = "Dark mode", AutoSize = true, Checked = true };
        // "\u26A0" is how C# writes the warning-triangle symbol using only plain keyboard characters. The font is
        // "Segoe UI Symbol" because it has that triangle as well as normal letters.
        private readonly Button avButton = new Button { Text = "\u26A0 Antivirus warning?", AutoSize = true, Font = new Font("Segoe UI Symbol", 9.5f), Cursor = Cursors.Hand };
        private readonly ToolTip tip = new ToolTip { AutoPopDelay = 32000, InitialDelay = 150, ReshowDelay = 100, ShowAlways = true };   // ShowAlways: also while another window is in front
        private readonly Label banner = new Label { Dock = DockStyle.Top, Height = 0, ForeColor = Color.White, BackColor = Color.FromArgb(150, 60, 60), Padding = new Padding(8, 6, 8, 0) };
        private readonly ListView listView = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowItemToolTips = true };
        private readonly Label detail = new Label { Dock = DockStyle.Bottom, Height = 125, Padding = new Padding(6), UseMnemonic = false };
        private readonly Button installBtn = new Button { Text = "INSTALL", Width = 120, Height = 32 };
        private readonly Button switchBtn = new Button { Text = "SWITCH OFF", Width = 120, Height = 32 };
        private readonly Button removeBtn = new Button { Text = "REMOVE", Width = 110, Height = 32 };
        private readonly Button refreshBtn = new Button { Text = "REFRESH LIST", Width = 130, Height = 32 };
        private readonly Button playBtn = new Button { Text = "PLAY", Width = 120, Height = 32, Tag = "accent" };   // "accent": Theme.cs keeps it purple
        private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Bottom, Height = 110 };
        private readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 2000 };

        public MainForm(string[] args)
        {
            this.args = args;
            Text = "FOMPU - FNAF Online mod manager";
            Width = 960; Height = 700; MinimumSize = new Size(760, 520);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.5f);

            // ---- top: instances (two rows) ----
            var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 74, ColumnCount = 7, RowCount = 2, Padding = new Padding(6, 6, 6, 0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 5; i++) top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(new Label { Text = "Instance:", AutoSize = true, Padding = new Padding(0, 6, 6, 0) }, 0, 0);
            top.Controls.Add(instanceBox, 1, 0);
            var add = new Button { Text = "ADD...", AutoSize = true };
            var rename = new Button { Text = "RENAME", AutoSize = true };
            var forget = new Button { Text = "FORGET", AutoSize = true };
            var copy = new Button { Text = "COPY...", AutoSize = true };
            add.Click += delegate { OnAddInstance(); };
            rename.Click += delegate { OnRenameInstance(); };
            forget.Click += delegate { OnForgetInstance(); };
            copy.Click += delegate { OnCopyInstance(); };
            top.Controls.Add(add, 2, 0); top.Controls.Add(rename, 3, 0); top.Controls.Add(forget, 4, 0); top.Controls.Add(copy, 5, 0);
            top.Controls.Add(avButton, 6, 0);
            top.Controls.Add(gamePath, 1, 1);
            top.Controls.Add(gameState, 2, 1); top.SetColumnSpan(gameState, 4);
            top.Controls.Add(discordBox, 6, 1);
            top.Controls.Add(darkBox, 0, 1);
            instanceBox.SelectedIndexChanged += delegate { if (!loadingInstances) SelectInstance(instanceBox.SelectedItem as Instance); };
            discordBox.CheckedChanged += delegate { if (settings != null) { settings.DiscordOn = discordBox.Checked; settings.Save(); } UpdatePresence(); };
            darkBox.CheckedChanged += delegate { if (settings != null) { settings.DarkOn = darkBox.Checked; settings.Save(); } ApplyTheme(); };
            // The antivirus button. Resting the mouse on it shows the short WHY (a "tooltip", the little box that pops
            // up). Clicking it opens a window with the why AND how to check your copy: that is too long for a tooltip,
            // and a tooltip disappears after about 30 seconds while the window stays.
            tip.SetToolTip(avButton, AntivirusWhy() + "\r\n\r\nClick to see how to check your copy.");
            avButton.Click += delegate { Theme.Message(AntivirusText(), "Why might my antivirus warn about FOMPU?"); };

            // ---- the MODS tab ----
            listView.Columns.Add("Mod", 190);
            listView.Columns.Add("Author", 120);
            listView.Columns.Add("Listed", 80);
            listView.Columns.Add("On this PC", 330);
            listView.SelectedIndexChanged += delegate { ShowDetail(); };
            Theme.HookList(listView);
            listView.Resize += delegate { FillLastColumn(); };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(4, 6, 4, 0) };
            buttons.Controls.AddRange(new Control[] { installBtn, switchBtn, removeBtn, refreshBtn, playBtn });
            installBtn.Click += delegate { OnInstall(); };
            switchBtn.Click += delegate { OnSwitch(); };
            removeBtn.Click += delegate { OnRemove(); };
            refreshBtn.Click += delegate { LoadList(); };
            playBtn.Click += delegate { OnPlay(); };
            var modsTab = new TabPage("MODS");
            modsTab.Controls.Add(listView);
            modsTab.Controls.Add(detail);
            modsTab.Controls.Add(buttons);
            var tabs = new Tabs { Dock = DockStyle.Fill };
            tabs.TabPages.Add(modsTab);

            Controls.Add(tabs);
            Controls.Add(log);
            Controls.Add(banner);
            Controls.Add(top);

            // The clock re-checks every 2 s whether the game runs, so the buttons follow.
            clock.Tick += delegate { RefreshGameState(); };
            Shown += delegate { Start(); };
            ApplyTheme();
        }

        // Paints the whole window in the current mode, then redraws the parts that pick their own colors.
        private void ApplyTheme()
        {
            Theme.Dark = darkBox.Checked;
            Theme.Apply(this);
            gamePath.ForeColor = Theme.Muted;
            banner.BackColor = Color.FromArgb(150, 60, 60);   // the red warning strip looks the same in both modes
            banner.ForeColor = Color.White;
            if (settings != null) { RefreshGameState(); Rebuild(); }
            Invalidate(true);
        }

        // Makes the last column reach the right edge, so no unpainted strip is left beside the column titles.
        private void FillLastColumn()
        {
            if (listView.Columns.Count < 4) return;
            int used = listView.Columns[0].Width + listView.Columns[1].Width + listView.Columns[2].Width;
            listView.Columns[3].Width = Math.Max(200, listView.ClientSize.Width - used);
        }

        // ---------------------------------------------------------------- starting up
        private void Start()
        {
            string dataDir = null, gameArg = null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--list") localList = args[i + 1];
                if (args[i] == "--game") gameArg = args[i + 1];
                if (args[i] == "--data") dataDir = args[i + 1];
            }
            settings = new Settings(dataDir);
            discordBox.Checked = settings.DiscordOn;
            darkBox.Checked = settings.DarkOn;   // a change here repaints through CheckedChanged
            FillLastColumn();
            presence = new Presence("discord-ipc-");
            FormClosing += delegate { presence.Stop(); };
            // Instances: the saved ones, plus --game, plus the folder FOMPU.exe sits in (or the one above it).
            if (gameArg != null) { Instance i = settings.Add(gameArg, null); if (i != null) settings.Selected = i.Folder; }
            string here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (settings.Instances.Count == 0) settings.Add(here, null);
            if (settings.Instances.Count == 0) { DirectoryInfo up = Directory.GetParent(here); if (up != null) settings.Add(up.FullName, null); }
            FillInstances();
            if (game == null) Say("Press ADD... and pick a game folder (the one with \"FNAF Online Multiplayer.exe\").");
            clock.Start();
            RefreshGameState();
            LoadList();
        }

        // Puts the instances in the drop-down and selects the remembered one.
        private void FillInstances()
        {
            loadingInstances = true;
            instanceBox.Items.Clear();
            foreach (Instance i in settings.Instances) instanceBox.Items.Add(i);
            Instance sel = settings.Find(settings.Selected) ?? (settings.Instances.Count > 0 ? settings.Instances[0] : null);
            loadingInstances = false;
            if (sel != null) { loadingInstances = true; instanceBox.SelectedItem = sel; loadingInstances = false; }
            SelectInstance(sel);
        }

        private void SelectInstance(Instance i)
        {
            game = i == null ? null : new Game(i.Folder);
            if (i != null) { settings.Selected = i.Folder; settings.Save(); }
            gamePath.Text = i == null ? "" : i.Folder + "   (game build " + GameVersion.Of(i.Folder) + ")";
            bool ml = game == null || game.HasMelonLoader;
            if (!ml) banner.Text = "MelonLoader isn't installed in this game folder, so mods can't load yet. Install MelonLoader 0.7.3 first (FOMPU can't do that yet).";
            banner.Height = ml ? 0 : 44;
            askedConfigsHub = false;
            RefreshGameState();
            Rebuild();
            OfferConfigsHub();
        }

        private void OnAddInstance()
        {
            using (var d = new FolderBrowserDialog { Description = "Pick a game folder (the one with FNAF Online Multiplayer.exe)" })
            {
                if (d.ShowDialog() != DialogResult.OK) return;
                Instance i = settings.Add(d.SelectedPath, null);
                if (i == null) { Theme.Message("That folder has no \"FNAF Online Multiplayer.exe\" in it."); return; }
                settings.Selected = i.Folder;
                FillInstances();
            }
        }

        private void OnRenameInstance()
        {
            Instance i = instanceBox.SelectedItem as Instance;
            if (i == null) return;
            string name = Ask("Rename instance", "A name for this game folder:", i.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            i.Name = name.Trim();
            settings.Save();
            FillInstances();
        }

        // FORGET only takes the instance off FOMPU's list. The folder and everything in it stay exactly as they are.
        private void OnForgetInstance()
        {
            Instance i = instanceBox.SelectedItem as Instance;
            if (i == null) return;
            if (Theme.Message("Forget \"" + i.Name + "\"?\n\nOnly FOMPU's list changes. The game folder is not touched.", yesNo: true) != DialogResult.Yes) return;
            settings.Instances.Remove(i);
            settings.Selected = "";
            settings.Save();
            FillInstances();
        }

        // COPY makes a new instance by copying the whole selected game folder into a NEW, EMPTY folder.
        private void OnCopyInstance()
        {
            Instance src = instanceBox.SelectedItem as Instance;
            if (src == null || busy) return;
            if (new Game(src.Folder).IsRunning()) { Theme.Message("Close the game first: copying a running game would copy half-written files."); return; }
            using (var d = new FolderBrowserDialog { Description = "Make or pick a NEW, EMPTY folder for the copy of \"" + src.Name + "\"" })
            {
                if (d.ShowDialog() != DialogResult.OK) return;
                string dest = d.SelectedPath;
                long size;
                try { size = Copier.SizeOf(src.Folder); } catch (Exception e) { Theme.Message("Couldn't measure the folder: " + e.Message); return; }
                if (Theme.Message("Copy about " + (size / (1024 * 1024)) + " MB to\n" + dest + "\n\nThe copy gets its own Mods and settings files. Your saves are kept by the game outside its folder, so all instances share them.", yesNo: true) != DialogResult.Yes) return;
                Say("Copying " + src.Name + "...");
                Work("Copying", delegate
                {
                    Copier.CopyGame(src.Folder, dest, delegate (string line) { UI(delegate { Say(line); }); });
                    UI(delegate
                    {
                        Instance made = settings.Add(dest, src.Name + " copy");
                        if (made != null) { settings.Selected = made.Folder; FillInstances(); }
                    });
                });
            }
        }

        // A tiny "type a text" window (WinForms has none built in).
        private static string Ask(string title, string question, string start)
        {
            using (var f = new Form { Text = title, Width = 420, Height = 150, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false })
            {
                var box = new TextBox { Left = 12, Top = 36, Width = 380, Text = start };
                var ok = new Button { Text = "OK", Left = 236, Top = 70, Width = 75, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", Left = 317, Top = 70, Width = 75, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { new Label { Text = question, Left = 12, Top = 12, AutoSize = true }, box, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                Theme.Apply(f);
                return f.ShowDialog() == DialogResult.OK ? box.Text : null;
            }
        }

        // WHY a warning can appear: shown on hover, and also the first part of the click window. It does not claim
        // FOMPU is safe. The lines are broken by hand ("\r\n" = new line) so the hover box stays narrow.
        private static string AntivirusWhy()
        {
            return "Why Windows or your antivirus may warn about FOMPU\r\n\r\n" +
                "- It is not code-signed. Signing costs money, so Windows can't tell\r\n" +
                "  who made it (SmartScreen says \"Unknown publisher\").\r\n" +
                "- It is new and little-used, and antivirus programs are suspicious\r\n" +
                "  of such programs until many people have run them.\r\n" +
                "- It does things malware also does: it downloads files from the\r\n" +
                "  internet, moves files in a game folder, and starts another\r\n" +
                "  program (the game).\r\n\r\n" +
                "A warning doesn't prove FOMPU is harmful, and no warning wouldn't\r\n" +
                "prove it is safe. Please don't switch your antivirus off.";
        }

        // The click window: the WHY above, then how to check your own copy (with this file's SHA-256 "fingerprint",
        // a long number that changes if even one byte of the file changes).
        private static string AntivirusText()
        {
            string fingerprint = "(unavailable)";
            try
            {
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    fingerprint = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(System.Reflection.Assembly.GetExecutingAssembly().Location))).Replace("-", "").ToLowerInvariant();
            }
            catch { }
            return AntivirusWhy() + "\r\n\r\n" +
                "How to check your copy:\r\n" +
                "- This copy's SHA-256 fingerprint is:\r\n  " + fingerprint + "\r\n  Compare it with the one on FOMPU's release page on GitHub (Voidmaster01/VOIDMODS).\r\n" +
                "- The source code is public in that repository (the FOMPU folder), so you can read it or build it yourself.\r\n" +
                "- If Defender flags it, you can send the file to Microsoft as a false positive (security.microsoft.com/filesubmission).";
        }

        // Updates the Discord status. While the game itself runs, FOMPU shows nothing (the game has its own Discord
        // support, and two statuses would clash). The text is general: no folder names, no instance names.
        private void UpdatePresence()
        {
            if (presence == null) return;
            string id = DiscordClientId;
            try
            {
                string file = Path.Combine(settings.Dir, "discord-id.txt");
                if (id.Length == 0 && File.Exists(file)) id = File.ReadAllText(file).Trim();
            }
            catch { }
            if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"^\d{17,20}$")) id = "";   // an Application ID is 17-20 digits
            int installed = installedCount;
            bool gameRuns = game != null && game.IsRunning();
            presence.Set(id, discordBox.Checked && !gameRuns, "Managing FNAF Online mods", mods == null ? "Browsing the mod list" : installed + (installed == 1 ? " mod installed" : " mods installed"));
        }

        // ---------------------------------------------------------------- the list
        private void LoadList()
        {
            if (busy) return;
            Say("Getting the mod list...");
            Work("Getting the mod list", delegate
            {
                string error;
                List<Mod> l;
                if (localList != null)
                {
                    l = Registry.Parse(File.ReadAllText(localList), out error);
                }
                else l = Registry.Download(out error);
                UI(delegate { mods = l; listError = error; Rebuild(); Say(l != null ? "Got the list: " + l.Count + " approved mod(s)." : error); OfferConfigsHub(); });
            });
        }

        // The first time the list is loaded and ModConfigs is missing, offer to install it (the settings hub that works
        // in the game and, in a later FOMPU version, here too). Asked once per start.
        private void OfferConfigsHub()
        {
            if (askedConfigsHub || game == null || mods == null) return;
            Mod hub = mods.Find(m => m.Id == "ModConfigs");
            if (hub == null || Store.Find(game, hub).State != Where.NotInstalled) return;
            askedConfigsHub = true;
            if (game.IsRunning()) return;
            if (Theme.Message("FOMPU works together with ModConfigs: it is the mod that holds every mod's settings, in the game and (soon) here.\n\nInstall ModConfigs now?",
                yesNo: true) == DialogResult.Yes)
                Do("Installing ModConfigs", hub, InstallWithRequirements);
        }

        private void Rebuild()
        {
            string keep = Selected() != null ? Selected().Id : null;
            listView.Items.Clear();
            installedCount = 0;
            if (mods == null) { detail.Text = listError ?? ""; UpdateButtons(); return; }
            foreach (Mod m in mods)
            {
                Found f = game != null ? Store.Find(game, m) : new Found { State = Where.NotInstalled };
                string state = f.State == Where.NotInstalled ? "not installed"
                    : f.State == Where.Off ? "switched OFF" + (f.SameAsList ? "" : " (differs from the list)")
                    : f.SameAsList ? "installed, up to date" : "installed, differs from the list: UPDATE";
                var item = new ListViewItem(new[] { (m.DefenderBlocks ? "\u26A0 " : "") + m.Name, m.Author, m.Version, state }) { Tag = m };
                // ToolTipText = the box that pops up when the mouse rests on the row (ShowItemToolTips switches it on).
                if (m.DefenderBlocks) item.ToolTipText = "Windows Defender may block downloading " + m.Name + "." + (m.Warnings.Length > 0 ? "\r\nWhat antivirus programs can react to in it:\r\n- " + string.Join("\r\n- ", m.Warnings) : "");
                if (f.State == Where.On && !f.SameAsList) item.ForeColor = Theme.AccentText;
                if (f.State != Where.NotInstalled) installedCount++;
                listView.Items.Add(item);
                if (m.Id == keep) item.Selected = true;
            }
            UpdateButtons();
            ShowDetail();
        }

        private Mod Selected() { return listView.SelectedItems.Count == 1 ? (Mod)listView.SelectedItems[0].Tag : null; }

        private void ShowDetail()
        {
            Mod m = Selected();
            detail.Text = m == null ? "" : m.Name + " " + m.Version + " by " + m.Author + "\n" + m.About + (m.Requires.Length > 0 ? "\nNeeds: " + string.Join(", ", m.Requires) : "") + (m.Zip != null ? "\n(comes as a zip: also installs " + m.Zip.Extras.Count + " extra file(s))" : "");
            // The same reasons as on hover, so they can also be read after a click.
            if (m != null && m.DefenderBlocks) detail.Text += "\n\u26A0 Windows Defender may block this download. " + string.Join(" ", m.Warnings);
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            Mod m = Selected();
            bool can = !busy && game != null && !game.IsRunning();
            Found f = m != null && game != null ? Store.Find(game, m) : null;
            bool installed = f != null && f.State != Where.NotInstalled;
            installBtn.Text = installed && !f.SameAsList ? "UPDATE" : installed ? "REINSTALL" : "INSTALL";
            installBtn.Enabled = can && m != null;
            switchBtn.Text = f != null && f.State == Where.Off ? "SWITCH ON" : "SWITCH OFF";
            switchBtn.Enabled = can && installed;
            removeBtn.Enabled = can && installed;
            refreshBtn.Enabled = !busy;
            playBtn.Enabled = game != null && !game.IsRunning();
        }

        private void RefreshGameState()
        {
            UpdatePresence();
            if (game == null) { gameState.Text = "no game folder"; return; }
            bool running = game.IsRunning();
            gameState.Text = running ? "Game is RUNNING: close it to change mods" : "Game is closed";
            gameState.ForeColor = running ? Theme.Bad : Theme.Good;
            UpdateButtons();
        }

        // ---------------------------------------------------------------- buttons
        private void OnInstall()
        {
            Mod m = Selected();
            if (m == null || game == null) return;
            // The mod's file name says which game build it was made for. Warn before putting it in another build.
            string built = GameVersion.BuiltFor(m.File), have = GameVersion.Of(game.Folder);
            if (built.Length > 0 && have != "unknown" && !string.Equals(built, "FOMP" + have, StringComparison.OrdinalIgnoreCase)
                && Theme.Message(m.Name + " " + m.Version + " was made for game build " + built.Substring(4) + ", but this instance is build " + have + ".\n\nIt may not work. Install anyway?", yesNo: true) != DialogResult.Yes)
                return;
            Do("Installing " + m.Name, m, InstallWithRequirements);
        }

        private void OnSwitch()
        {
            Mod m = Selected();
            if (m == null) return;
            bool turnOn = Store.Find(game, m).State == Where.Off;
            Do("Switching " + m.Name, m, delegate (Mod x, Action<string> say) { Store.SetOn(game, x, turnOn, say); });
        }

        private void OnRemove()
        {
            Mod m = Selected();
            if (m == null) return;
            if (Theme.Message("Remove " + m.Name + "?\n\nIts file is moved to UserData\\ModMenu\\Backups, so it can be put back.", yesNo: true) != DialogResult.Yes) return;
            Do("Removing " + m.Name, m, delegate (Mod x, Action<string> say) { Store.Remove(game, x, say); });
        }

        private void OnPlay()
        {
            try
            {
                Process.Start(new ProcessStartInfo(game.Exe) { WorkingDirectory = game.Folder, UseShellExecute = true });
                Say("Starting the game...");
            }
            catch (Exception e) { Say("Couldn't start the game: " + e.Message); }
        }

        // First the mods this one needs (when they are missing), then the mod itself.
        private void InstallWithRequirements(Mod m, Action<string> say)
        {
            foreach (string id in m.Requires)
            {
                Mod req = mods.Find(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (req == null) throw new InvalidOperationException(m.Name + " needs " + id + ", which isn't in the mod list.");
                Found f = Store.Find(game, req);
                if (f.State == Where.NotInstalled) InstallWithRequirements(req, say);
                else if (f.State == Where.Off) Store.SetOn(game, req, true, say);
            }
            Store.Install(game, m, say);
        }

        // Runs one action on the second thread, shows its lines in the log, and refreshes the list afterwards.
        private void Do(string what, Mod m, Action<Mod, Action<string>> action)
        {
            if (busy || game == null) return;
            Say(what + "...");
            Work(what, delegate { action(m, delegate (string line) { UI(delegate { Say(line); }); }); UI(delegate { Rebuild(); }); });
        }

        private void Work(string what, Action job)
        {
            busy = true;
            UpdateButtons();
            var t = new Thread(delegate ()
            {
                try { job(); }
                catch (Exception e) { UI(delegate { Say("Stopped: " + e.GetBaseException().Message); }); }
                finally { UI(delegate { busy = false; UpdateButtons(); }); }
            });
            t.IsBackground = true;
            t.Start();
        }

        // Asks the window's own thread to run something (see the note at the top).
        private void UI(Action a) { if (IsHandleCreated) BeginInvoke(a); }

        private void Say(string line) { log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + line + "\r\n"); }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.Run(new MainForm(args));
        }
    }
}
