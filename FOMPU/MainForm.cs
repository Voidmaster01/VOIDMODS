// MainForm.cs - part of FOMPU: the window.
//
// WHAT IT SHOWS
//   Top:    the game folder (found automatically when FOMPU sits in it, remembered after BROWSE), and whether the game
//           is running (nothing can be installed or changed then).
//   Tab MODS: the approved list from GitHub with what is on this PC, and buttons INSTALL / UPDATE, SWITCH ON/OFF,
//           REMOVE and PLAY. Every change goes through Core.cs (the same rules as the in-game Mod Menu).
//   Bottom: a plain-words log of what happened.
//
// HOW THE WINDOW STAYS RESPONSIVE
//   Downloads take time, so they run on a second thread (Work()). A window may only be touched from its own thread, so
//   the second thread asks the window to do it with BeginInvoke (UI() below). That is the rule for every window library.
//
// HOW TO RUN IT   FOMPU.exe            (put it in the game folder, or press BROWSE once)
//                 FOMPU.exe --game "D:\Games\FNAF Online"       (a game folder to use, also remembered)
//                 FOMPU.exe --list list.json                     (a local list instead of GitHub; for testing)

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
        private static readonly Color Purple = Color.FromArgb(150, 90, 230);
        private readonly string[] args;
        private Game game;
        private List<Mod> mods;                  // the list, or null while loading / after a failure
        private string listError;
        private string localList;                // --list: a local file instead of GitHub
        private bool busy;
        private bool askedConfigsHub;

        private readonly TextBox gamePath = new TextBox { ReadOnly = true, Dock = DockStyle.Fill };
        private readonly Label gameState = new Label { AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
        private readonly Label banner = new Label { Dock = DockStyle.Top, Height = 0, ForeColor = Color.White, BackColor = Color.FromArgb(150, 60, 60), Padding = new Padding(8, 6, 8, 0) };
        private readonly ListView listView = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
        private readonly Label detail = new Label { Dock = DockStyle.Bottom, Height = 70, Padding = new Padding(6) };
        private readonly Button installBtn = new Button { Text = "INSTALL", Width = 120, Height = 32 };
        private readonly Button switchBtn = new Button { Text = "SWITCH OFF", Width = 120, Height = 32 };
        private readonly Button removeBtn = new Button { Text = "REMOVE", Width = 110, Height = 32 };
        private readonly Button refreshBtn = new Button { Text = "REFRESH LIST", Width = 130, Height = 32 };
        private readonly Button playBtn = new Button { Text = "PLAY", Width = 120, Height = 32, BackColor = Purple, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Bottom, Height = 110 };
        private readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 2000 };

        public MainForm(string[] args)
        {
            this.args = args;
            Text = "FOMPU - FNAF Online mod manager";
            Width = 960; Height = 700; MinimumSize = new Size(760, 520);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.5f);

            // ---- top: game folder ----
            var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 38, ColumnCount = 4, Padding = new Padding(6, 6, 6, 0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(new Label { Text = "Game folder:", AutoSize = true, Padding = new Padding(0, 6, 6, 0) }, 0, 0);
            top.Controls.Add(gamePath, 1, 0);
            var browse = new Button { Text = "BROWSE...", AutoSize = true };
            browse.Click += delegate { Browse(); };
            top.Controls.Add(browse, 2, 0);
            top.Controls.Add(gameState, 3, 0);

            // ---- the MODS tab ----
            listView.Columns.Add("Mod", 190);
            listView.Columns.Add("Author", 120);
            listView.Columns.Add("Listed", 80);
            listView.Columns.Add("On this PC", 330);
            listView.SelectedIndexChanged += delegate { ShowDetail(); };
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
            var tabs = new TabControl { Dock = DockStyle.Fill };
            tabs.TabPages.Add(modsTab);

            Controls.Add(tabs);
            Controls.Add(log);
            Controls.Add(banner);
            Controls.Add(top);

            // The clock re-checks every 2 s whether the game runs, so the buttons follow.
            clock.Tick += delegate { RefreshGameState(); };
            Shown += delegate { Start(); };
        }

        // ---------------------------------------------------------------- starting up
        private void Start()
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--list") localList = args[i + 1];
                if (args[i] == "--game") SetGame(args[i + 1]);
            }
            if (game == null) SetGame(Saved());
            if (game == null) SetGame(AppDomain.CurrentDomain.BaseDirectory);   // FOMPU.exe sitting in the game folder
            if (game == null) SetGame(Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')).FullName);
            if (game == null) Say("Press BROWSE and pick the game's folder (the one with \"FNAF Online Multiplayer.exe\").");
            clock.Start();
            RefreshGameState();
            LoadList();
        }

        private static string SettingsFile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FOMPU", "game.txt"); } }

        private static string Saved()
        {
            try { return File.Exists(SettingsFile) ? File.ReadAllText(SettingsFile).Trim() : null; } catch { return null; }
        }

        private void SetGame(string folder)
        {
            if (!Game.Looks(folder)) return;
            game = new Game(folder.TrimEnd('\\'));
            gamePath.Text = game.Folder;
            try { Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)); File.WriteAllText(SettingsFile, game.Folder); } catch { }
            if (!game.HasMelonLoader)
                banner.Text = "MelonLoader isn't installed in this game folder, so mods can't load yet. Install MelonLoader 0.7.3 first (FOMPU can't do that yet).";
            banner.Height = game.HasMelonLoader ? 0 : 34;
        }

        private void Browse()
        {
            using (var d = new FolderBrowserDialog { Description = "Pick the game's folder (the one with FNAF Online Multiplayer.exe)" })
            {
                if (d.ShowDialog() != DialogResult.OK) return;
                if (!Game.Looks(d.SelectedPath)) { MessageBox.Show("That folder has no \"FNAF Online Multiplayer.exe\" in it."); return; }
                SetGame(d.SelectedPath);
                RefreshGameState();
                Rebuild();
            }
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
            if (MessageBox.Show("FOMPU works together with ModConfigs: it is the mod that holds every mod's settings, in the game and (soon) here.\n\nInstall ModConfigs now?",
                "FOMPU", MessageBoxButtons.YesNo) == DialogResult.Yes)
                Do("Installing ModConfigs", hub, InstallWithRequirements);
        }

        private void Rebuild()
        {
            string keep = Selected() != null ? Selected().Id : null;
            listView.Items.Clear();
            if (mods == null) { detail.Text = listError ?? ""; UpdateButtons(); return; }
            foreach (Mod m in mods)
            {
                Found f = game != null ? Store.Find(game, m) : new Found { State = Where.NotInstalled };
                string state = f.State == Where.NotInstalled ? "not installed"
                    : f.State == Where.Off ? "switched OFF" + (f.SameAsList ? "" : " (differs from the list)")
                    : f.SameAsList ? "installed, up to date" : "installed, differs from the list: UPDATE";
                var item = new ListViewItem(new[] { m.Name, m.Author, m.Version, state }) { Tag = m };
                if (f.State == Where.On && !f.SameAsList) item.ForeColor = Purple;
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
            if (game == null) { gameState.Text = "no game folder"; return; }
            bool running = game.IsRunning();
            gameState.Text = running ? "Game is RUNNING: close it to change mods" : "Game is closed";
            gameState.ForeColor = running ? Color.DarkRed : Color.DarkGreen;
            UpdateButtons();
        }

        // ---------------------------------------------------------------- buttons
        private void OnInstall() { Mod m = Selected(); if (m != null) Do("Installing " + m.Name, m, InstallWithRequirements); }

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
            if (MessageBox.Show("Remove " + m.Name + "?\n\nIts file is moved to UserData\\ModMenu\\Backups, so it can be put back.", "FOMPU", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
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
