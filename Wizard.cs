// The setup window: install, change, repair, uninstall. What it does is in Setup.cs. Loaded only then, so the running app stays small.
using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

static partial class App
{
    class Wizard : Form
    {
        readonly bool present = File.Exists(InstalledExe);
        readonly Panel welcome = Page(), licence = Page(), options = Page(), maintain = Page(), remove = Page(), work = Page(), done = Page();
        readonly Label title = new Label { Location = new Point(64, 12), Size = new Size(424, 22), UseMnemonic = false },
            note = new Label { Location = new Point(64, 34), Size = new Size(424, 18), UseMnemonic = false };
        readonly Button back = Push("< &Back", 230), next = Push("&Next >", 318), cancel = Push("Cancel", 412);
        readonly CheckBox accept = new CheckBox { Text = "I &accept the agreement", Location = new Point(16, 194), AutoSize = true },
            desktop = new CheckBox { Text = "Create a &desktop shortcut", Location = new Point(16, 104), AutoSize = true },
            startup = new CheckBox { Text = "&Start with Windows", Location = new Point(16, 130), AutoSize = true, Checked = true },
            open = new CheckBox { Text = "&Open " + AppName + " now", Location = new Point(16, 70), AutoSize = true, Checked = true };
        readonly RadioButton refresh = Choice("&Repair", 16), change = Choice("&Change", 76), uninstall = Choice("&Uninstall", 136);
        readonly TextBox folder = new TextBox { Location = new Point(16, 38), Width = 376, Text = InstallDir, AccessibleName = "Install folder" };
        readonly Label step = Words("", 16, 24), result = Words("", 16, 40);
        Panel page;
        bool working;
        public bool Removed;

        static Panel Page() { return new Panel { Location = new Point(0, 64), Size = new Size(504, 228), Visible = false }; }
        static Button Push(string text, int x) { return new Button { Text = text, Location = new Point(x, 303), Size = new Size(80, 26) }; }
        static RadioButton Choice(string text, int y) { return new RadioButton { Text = text, Location = new Point(16, y), AutoSize = true }; }
        static Label Words(string text, int y, int height, int x = 16) { return new Label { Text = text, Location = new Point(x, y), Size = new Size(488 - x, height), UseMnemonic = false }; }

        public Wizard(bool removing)
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            base.Text = AppName + " Setup";
            Icon = Icon.ExtractAssociatedIcon(Here);
            ClientSize = new Size(504, 340);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            title.Font = new Font(Font.FontFamily, 11, FontStyle.Bold);

            var head = new Panel { Size = new Size(504, 63), BackColor = SystemColors.Window, ForeColor = SystemColors.WindowText };
            head.Controls.AddRange(new Control[] { new PictureBox { Image = new Icon(Icon, 32, 32).ToBitmap(), Location = new Point(16, 15), Size = new Size(32, 32), SizeMode = PictureBoxSizeMode.Zoom }, title, note });

            welcome.Controls.Add(Words(AppName + " shows the battery levels of your wireless devices on the taskbar, left of the clock.\n\n"
                + "It is installed for you only and needs no administrator rights. It keeps itself up to date: once a day it looks for a new version on GitHub.\n\nChoose Next to continue.", 16, 150));
            string agreement;
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("LICENSE"))) agreement = r.ReadToEnd().Replace("\r", "").Replace("\n", "\r\n");
            licence.Controls.AddRange(new Control[] { new TextBox { Text = agreement, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Location = new Point(16, 12), Size = new Size(472, 172), AccessibleName = "Licence agreement" }, accept });

            var browse = new Button { Text = "B&rowse...", Location = new Point(400, 36), Size = new Size(88, 26), Enabled = !present };
            folder.Enabled = !present; // moving an installed app: uninstall and install
            browse.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = "Install " + AppName + " in a new folder inside:" })
                    if (d.ShowDialog(this) == DialogResult.OK) folder.Text = Path.Combine(d.SelectedPath, AppName);
            };
            options.Controls.AddRange(new Control[] { Words("Folder:", 16, 18), folder, browse, desktop, startup });

            refresh.Checked = true;
            if (Compare() > 0) refresh.Text = "&Update";
            maintain.Controls.AddRange(new Control[] { refresh, Words(Compare() > 0 ? "Install version " + MyVersion + " over the one you have." : "Restore the app's files and its Start menu entry.", 38, 20, 34),
                change, Words("Turn the desktop shortcut or starting with Windows on or off.", 98, 20, 34), uninstall, Words("Remove the app and everything it saved.", 158, 20, 34) });
            remove.Controls.Add(Words("This removes " + AppName + " and everything it saved from this PC.\n\nChoose Uninstall to continue.", 16, 100));
            work.Controls.AddRange(new Control[] { step, new ProgressBar { Style = ProgressBarStyle.Marquee, Location = new Point(16, 50), Size = new Size(472, 18) } });
            done.Controls.AddRange(new Control[] { result, open });

            if (present)
            {
                desktop.Checked = File.Exists(DesktopShortcut);
                startup.Checked = StartsWithWindows();
            }
            accept.CheckedChanged += (s, e) => next.Enabled = accept.Checked;
            back.Click += (s, e) => Show(page == licence ? welcome : page == options && !present ? licence : maintain);
            next.Click += (s, e) => Next();
            cancel.Click += (s, e) => Close();
            FormClosing += (s, e) => e.Cancel = working;
            AcceptButton = next;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { next, back, cancel, head, new Label { BorderStyle = BorderStyle.Fixed3D, Location = new Point(0, 63), Size = new Size(504, 2) },
                welcome, licence, options, maintain, remove, work, done, new Label { BorderStyle = BorderStyle.Fixed3D, Location = new Point(0, 292), Size = new Size(504, 2) } });
            ResumeLayout(false);
            PerformAutoScale();
            Show(removing ? remove : present ? maintain : welcome);
        }

        void Show(Panel p)
        {
            if (page != null) page.Visible = false;
            page = p;
            p.Visible = true;
            title.Text = p == welcome ? "Install " + AppName + " " + MyVersion : p == licence ? "Licence agreement" : p == options ? "Options" : p == maintain ? AppName + " is installed" : p == remove ? "Uninstall " + AppName : p == work ? "Please wait" : title.Text;
            note.Text = p == licence ? "Please read it before you continue." : p == options ? "Choose how to set up " + AppName + "." : p == maintain ? "Choose what to do." : "";
            back.Visible = p == licence || p == options || p == remove && maintain.Tag != null;
            next.Visible = p != work;
            cancel.Visible = p != done;
            cancel.Enabled = p != work;
            next.Enabled = p != licence || accept.Checked;
            next.Text = p == options ? (present ? "&Apply" : "&Install") : p == remove ? "&Uninstall" : p == done ? "&Finish" : "&Next >";
            if (p == licence) accept.Focus(); else next.Focus();
        }

        void Next()
        {
            if (page == welcome) Show(licence);
            else if (page == licence) Show(options);
            else if (page == maintain)
            {
                maintain.Tag = this; // Back leads here
                if (change.Checked) Show(options);
                else if (uninstall.Checked) Show(remove);
                else Work(() => Repair(Tell), refresh.Text == "&Update" ? "Updated" : "Repaired", AppName + " is running.");
            }
            else if (page == options)
            {
                bool icon = desktop.Checked, start = startup.Checked;
                if (present) { Work(() => Integrate(icon, start), "Changed", "Your choices are saved."); return; }
                var dir = folder.Text.Trim();
                // % would be read as a variable by the command that uninstalls.
                if (dir.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || dir.IndexOf('%') >= 0 || !Path.IsPathRooted(dir) || Path.GetPathRoot(dir) == Path.GetFullPath(dir))
                {
                    MessageBox.Show(this, "Enter the full path of a folder, such as " + InstallDir + ".", base.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                InstallDir = Path.GetFullPath(dir).TrimEnd('\\');
                Work(() => { Install(Tell); Integrate(icon, start); }, "Installed", AppName + " " + MyVersion + " is ready to use.");
                open.Tag = this;
            }
            else if (page == remove) { Removed = true; Work(Unregister, "Uninstalled", AppName + " is no longer on this PC."); }
            else
            {
                if (open.Visible && open.Checked) Launch();
                Close();
            }
        }

        void Tell(string text) { Invoke((Action)(() => step.Text = text)); }

        void Work(Action job, string heading, string text)
        {
            working = true;
            step.Text = "Working...";
            Show(work);
            var t = new Thread(() =>
            {
                Exception error = null;
                try { job(); }
                catch (Exception e) { error = e; }
                BeginInvoke((Action)(() =>
                {
                    working = false;
                    if (error != null) Removed = false;
                    title.Text = error == null ? heading : "That didn't work";
                    result.Text = error == null ? text : error.Message;
                    open.Visible = error == null && open.Tag != null;
                    Show(done);
                }));
            });
            t.SetApartmentState(ApartmentState.STA); // for the shortcuts
            t.Start();
        }
    }
}
