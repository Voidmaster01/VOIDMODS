// Theme.cs - part of FOMPU: dark mode and light mode.
//
// WHAT IT DOES
//   Holds the colors of both modes, and Apply() paints a window and everything inside it with them. It also has the two
//   things Windows won't recolor for us: the tab strip (class Tabs) and the message window (Theme.Message).
//
// HOW IT WORKS
//   Windows programs made this way ("WinForms") have no built-in dark mode, so every piece (a "control": button, list,
//   text box...) gets its colors set by hand. Apply() walks through all of them: each control has a list of the
//   controls inside it, and Apply() calls itself on each one (that is called "recursion").
//
// WHAT STAYS LIGHT
//   The title bar, scroll bars, the hover box and Windows' own folder picker are drawn by Windows itself. Changing the
//   first two needs direct calls into Windows, which FOMPU avoids on purpose: antivirus programs are more suspicious
//   of programs that make such calls.

using System;
using System.Drawing;
using System.Windows.Forms;

namespace Fompu
{
    internal static class Theme
    {
        public static bool Dark = true;

        // "=>" makes a property that is worked out each time it is read, so it follows the Dark switch by itself.
        // "a ? b : c" means: if a then b, else c.
        public static Color Back => Dark ? Color.FromArgb(24, 22, 30) : SystemColors.Control;          // window background
        public static Color Panel => Dark ? Color.FromArgb(46, 41, 60) : SystemColors.ControlLight;    // buttons, headers
        public static Color Field => Dark ? Color.FromArgb(33, 30, 42) : SystemColors.Window;          // lists, text boxes
        public static Color Text => Dark ? Color.FromArgb(232, 228, 242) : SystemColors.ControlText;
        public static Color Muted => Dark ? Color.FromArgb(165, 158, 185) : Color.DimGray;
        public static Color Border => Dark ? Color.FromArgb(90, 78, 120) : SystemColors.ControlDark;
        public static Color Good => Dark ? Color.FromArgb(110, 215, 130) : Color.DarkGreen;
        public static Color Bad => Dark ? Color.FromArgb(255, 125, 125) : Color.DarkRed;
        public static readonly Color Accent = Color.FromArgb(150, 90, 230);                            // VOIDMODS purple
        public static Color AccentText => Dark ? Color.FromArgb(190, 150, 255) : Accent;               // purple that is readable as text

        // Colors one control and everything inside it.
        public static void Apply(Control c)
        {
            if (c is Button b) PaintButton(b);                  // "is Button b" = "if c is a button, call it b"
            else if (c is TextBox t) { t.BackColor = Field; t.ForeColor = Text; t.BorderStyle = Dark ? BorderStyle.FixedSingle : BorderStyle.Fixed3D; }
            else if (c is ComboBox box) { box.FlatStyle = Dark ? FlatStyle.Flat : FlatStyle.Standard; box.BackColor = Field; box.ForeColor = Text; box.DrawMode = Dark ? DrawMode.OwnerDrawFixed : DrawMode.Normal; box.DrawItem -= DrawChoice; box.DrawItem += DrawChoice; }
            else if (c is ListView list) { list.BackColor = Field; list.ForeColor = Text; list.BorderStyle = Dark ? BorderStyle.FixedSingle : BorderStyle.Fixed3D; list.Invalidate(); }
            else { c.BackColor = Back; c.ForeColor = Text; }    // windows, panels, labels, check boxes, tab pages
            foreach (Control inside in c.Controls) Apply(inside);
        }

        // A button marked with Tag = "accent" (PLAY) stays purple in both modes.
        private static void PaintButton(Button b)
        {
            b.Paint -= DrawGreyedOut;
            b.Paint += DrawGreyedOut;
            if ((b.Tag as string) == "accent") { b.FlatStyle = FlatStyle.Flat; b.BackColor = Accent; b.ForeColor = Color.White; return; }
            if (Dark)
            {
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = Border;
                b.BackColor = Panel;
                b.ForeColor = Text;
            }
            else
            {
                b.FlatStyle = FlatStyle.Standard;
                b.ForeColor = SystemColors.ControlText;
                b.BackColor = SystemColors.Control;
                b.UseVisualStyleBackColor = true;               // back to the normal Windows button look
            }
        }

        // Draws one line of the drop-down list (also the closed box), because Windows would draw it white.
        private static void DrawChoice(object sender, DrawItemEventArgs e)
        {
            var box = (ComboBox)sender;
            bool picked = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;   // "&" tests one flag among several
            using (var fill = new SolidBrush(picked ? Panel : Field)) e.Graphics.FillRectangle(fill, e.Bounds);
            if (e.Index >= 0) TextRenderer.DrawText(e.Graphics, box.Items[e.Index].ToString(), box.Font, e.Bounds, Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }

        // Windows writes a greyed-out button's text in near-black, unreadable on dark: paint over it in grey.
        private static void DrawGreyedOut(object sender, PaintEventArgs e)
        {
            var b = (Button)sender;
            if (!Dark || b.Enabled) return;
            var inside = new Rectangle(2, 2, b.Width - 4, b.Height - 4);
            using (var fill = new SolidBrush(Field)) e.Graphics.FillRectangle(fill, inside);
            TextRenderer.DrawText(e.Graphics, b.Text, b.Font, inside, Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        // Windows always draws a list's column titles light, so in dark mode we draw them ourselves ("owner draw").
        // Call once per list; the rows themselves are left to Windows.
        public static void HookList(ListView list)
        {
            list.DrawColumnHeader += delegate (object sender, DrawListViewColumnHeaderEventArgs e)
            {
                if (!Dark) { e.DrawDefault = true; return; }
                using (var fill = new SolidBrush(Panel)) e.Graphics.FillRectangle(fill, e.Bounds);   // "using" frees the brush afterwards
                var area = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 6), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, list.Font, area, Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
            list.DrawItem += delegate (object sender, DrawListViewItemEventArgs e) { e.DrawDefault = true; };
            list.DrawSubItem += delegate (object sender, DrawListViewSubItemEventArgs e) { e.DrawDefault = true; };
            list.OwnerDraw = true;
        }

        // A message window in the current colors (Windows' own MessageBox is always light). With yesNo it asks a
        // Yes / No question; otherwise it has just OK. Ctrl+C copies the text, like in a Windows message box.
        public static DialogResult Message(string text, string title = "FOMPU", bool yesNo = false)
        {
            using (Form f = MessageForm(text, title, yesNo)) return f.ShowDialog();
        }

        // Builds that window (separate from Message so it can be drawn into a test picture without showing it).
        public static Form MessageForm(string text, string title, bool yesNo)
        {
            var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterScreen, KeyPreview = true, Font = new Font("Segoe UI", 9.5f) };
            // The label grows downwards to fit the text, but never wider than 560 pixels (long lines wrap).
            var words = new Label { Text = text, AutoSize = true, MaximumSize = new Size(560, 0), Left = 16, Top = 14, UseMnemonic = false };
            f.Controls.Add(words);
            Size need = words.GetPreferredSize(new Size(560, 0));
            f.ClientSize = new Size(Math.Max(300, need.Width + 32), need.Height + 70);
            var first = new Button { Text = yesNo ? "Yes" : "OK", Width = 85, Height = 28, Top = need.Height + 30, DialogResult = yesNo ? DialogResult.Yes : DialogResult.OK };
            first.Left = f.ClientSize.Width - (yesNo ? 196 : 101);
            f.Controls.Add(first);
            f.AcceptButton = first;
            if (yesNo)
            {
                var no = new Button { Text = "No", Width = 85, Height = 28, Top = first.Top, Left = f.ClientSize.Width - 101, DialogResult = DialogResult.No };
                f.Controls.Add(no);
                f.CancelButton = no;                            // Esc = No
            }
            else f.CancelButton = first;
            f.KeyDown += delegate (object sender, KeyEventArgs e) { if (e.Control && e.KeyCode == Keys.C) { try { Clipboard.SetText(text); } catch { } } };
            Apply(f);
            return f;
        }
    }

    // A tab control that paints itself, because Windows won't recolor the strip behind the tab names.
    // ": TabControl" means "a TabControl, plus our changes". UserPaint tells Windows: don't draw it, we will.
    internal sealed class Tabs : TabControl
    {
        public Tabs() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Back);
            using (var edge = new Pen(Theme.Border))
            {
                Rectangle page = DisplayRectangle;
                page.Inflate(1, 1);                             // one pixel bigger than the page, so the line shows around it
                e.Graphics.DrawRectangle(edge, page.X, page.Y, page.Width - 1, page.Height - 1);
                for (int i = 0; i < TabCount; i++)
                {
                    Rectangle r = GetTabRect(i);
                    using (var fill = new SolidBrush(i == SelectedIndex ? Theme.Panel : Theme.Back)) e.Graphics.FillRectangle(fill, r);
                    e.Graphics.DrawRectangle(edge, r);
                    TextRenderer.DrawText(e.Graphics, TabPages[i].Text, Font, r, Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
        }
    }
}
