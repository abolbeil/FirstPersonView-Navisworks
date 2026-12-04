// The installer window.
//
// A THIN LAYER, ON PURPOSE. Every decision - what is in the payload, which releases it
// carries, what is installed on this machine, which files to write, what the installed build
// stamp says - is made by Setup.cs, which compiles and runs as net8.0 in installer/test and
// is exercised on every build. This file lays out controls and calls into that. It computes
// nothing of its own, so the part that cannot be tested outside Windows is the part where
// there is least to get wrong.
//
// NO BACKGROUND THREAD. The whole install is writing about 125 KB, which takes a few
// milliseconds; a worker thread would add marshalling, cancellation and a class of bug worth
// far more than the responsiveness it buys. The cursor changes to an hourglass and that is
// the entire concurrency story.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Codex.FirstPersonView.Installer
{
    internal sealed class InstallerForm : Form
    {
        private readonly CheckedListBox versionList = new CheckedListBox();
        private readonly Label machineLabel = new Label();
        private readonly Label warningLabel = new Label();
        private readonly TextBox logBox = new TextBox();
        private readonly Button installButton = new Button();
        private readonly Button removeButton = new Button();
        private readonly Button closeButton = new Button();

        private readonly Dictionary<string, byte[]> payload;
        private readonly List<Setup.Release> releases;
        private readonly List<Setup.NavisworksInstall> installs;

        public int ExitCode { get; private set; }

        public InstallerForm()
        {
            payload = Setup.ReadPayload();
            releases = Setup.ReleasesIn(payload);
            installs = Setup.FindNavisworks();

            Text = "Codex First Person View " + Setup.Version + " - Setup";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(560, 520);
            Font = SystemFonts.MessageBoxFont;
            BackColor = Color.White;

            BuildLayout();
            Populate();
        }

        private void BuildLayout()
        {
            var title = new Label
            {
                Text = "Codex First Person View",
                Font = new Font(Font.FontFamily, 15F, FontStyle.Bold),
                AutoSize = false,
                Bounds = new Rectangle(20, 18, 520, 30),
            };

            var subtitle = new Label
            {
                Text = "WASD first-person navigation and quick section planes for Navisworks."
                       + Environment.NewLine + "Version " + Setup.Version,
                AutoSize = false,
                ForeColor = Color.FromArgb(90, 90, 90),
                Bounds = new Rectangle(22, 50, 520, 34),
            };

            machineLabel.AutoSize = false;
            machineLabel.ForeColor = Color.FromArgb(90, 90, 90);
            machineLabel.Bounds = new Rectangle(22, 92, 520, 34);

            var chooseLabel = new Label
            {
                Text = "Choose which Navisworks versions to set up:",
                Font = new Font(Font, FontStyle.Bold),
                AutoSize = false,
                Bounds = new Rectangle(20, 134, 520, 20),
            };

            versionList.Bounds = new Rectangle(22, 158, 516, 92);
            versionList.CheckOnClick = true;
            versionList.BorderStyle = BorderStyle.FixedSingle;
            versionList.IntegralHeight = false;

            warningLabel.AutoSize = false;
            warningLabel.ForeColor = Color.FromArgb(150, 90, 0);
            warningLabel.Bounds = new Rectangle(22, 254, 516, 46);

            logBox.Bounds = new Rectangle(22, 304, 516, 148);
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.BackColor = Color.FromArgb(248, 248, 248);
            logBox.BorderStyle = BorderStyle.FixedSingle;
            logBox.Font = new Font("Consolas", 8.5F);
            logBox.TabStop = false;

            installButton.Text = "Install";
            installButton.Bounds = new Rectangle(302, 466, 110, 32);
            installButton.Click += OnInstall;

            removeButton.Text = "Remove";
            removeButton.Bounds = new Rectangle(22, 466, 110, 32);
            removeButton.Click += OnRemove;

            closeButton.Text = "Close";
            closeButton.Bounds = new Rectangle(422, 466, 110, 32);
            closeButton.Click += (sender, e) => Close();

            AcceptButton = installButton;
            CancelButton = closeButton;

            Controls.AddRange(new Control[]
            {
                title, subtitle, machineLabel, chooseLabel, versionList,
                warningLabel, logBox, installButton, removeButton, closeButton,
            });
        }

        private void Populate()
        {
            machineLabel.Text = "This computer: " + Setup.WindowsDescription()
                + Environment.NewLine
                + ".NET Framework " + Setup.DotNetVersionText(Setup.ReadDotNetReleaseForUi());

            if (releases.Count == 0)
            {
                warningLabel.Text = "This installer has no plugin inside it, which means it was built wrongly."
                                    + Environment.NewLine + "Ask for a new copy.";
                installButton.Enabled = false;
                return;
            }

            // Ticked when that version is on this machine, so the default needs no thought.
            // Nothing detected means everything ticked - a machine the scan cannot read is far
            // likelier to have Navisworks somewhere unusual than to have none.
            var anyDetected = releases.Any(r => installs.Any(i => i.Series == r.Series));

            foreach (var release in releases)
            {
                var here = installs.Any(i => i.Series == release.Series);
                var note = here ? "installed on this computer" : "not found on this computer";
                versionList.Items.Add("Navisworks " + release.Year.ToString(CultureInfo.InvariantCulture)
                                      + "     " + note, here || !anyDetected);
            }

            // The case that actually bites: a Navisworks on this machine that the package has
            // no build for. It installs perfectly and then never appears, which is
            // indistinguishable from a bug unless it is said out loud.
            var uncovered = installs.Where(i => !releases.Any(r => r.Series == i.Series)).ToList();
            if (uncovered.Count > 0)
            {
                warningLabel.Text =
                    "Navisworks " + string.Join(", ", uncovered.Select(u => u.Year.ToString(CultureInfo.InvariantCulture)).ToArray())
                    + " is on this computer, but this installer has no build for it."
                    + Environment.NewLine
                    + "That version will not show the plugin. Ask for an installer built on a machine that has it.";
            }

            Log("Ready. " + releases.Count.ToString(CultureInfo.InvariantCulture)
                + (releases.Count == 1 ? " version" : " versions") + " available in this installer.");
        }

        private void OnInstall(object sender, EventArgs e)
        {
            var chosen = new List<Setup.Release>();
            for (var i = 0; i < versionList.Items.Count; i++)
            {
                if (versionList.GetItemChecked(i)) { chosen.Add(releases[i]); }
            }

            if (chosen.Count == 0)
            {
                MessageBox.Show(this, "Tick at least one Navisworks version first.",
                    "Nothing chosen", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (Setup.NavisworksIsRunning())
            {
                MessageBox.Show(this,
                    "Navisworks is open, and it holds the plugin file while it runs."
                    + Environment.NewLine + Environment.NewLine
                    + "Close Navisworks completely, then press Install again.",
                    "Close Navisworks first", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                Cursor = Cursors.WaitCursor;
                installButton.Enabled = false;
                removeButton.Enabled = false;

                var result = Setup.InstallTo(payload, chosen, false, Log);

                if (result.Ok)
                {
                    ExitCode = 0;
                    Log("");
                    Log("Done. Open Navisworks, then View tab -> First Person View");
                    Log("(or press Ctrl+Shift+P). Press W A S D in the model to walk,");
                    Log("Esc to stop, P for the full list of keys.");

                    MessageBox.Show(this,
                        "Installed."
                        + Environment.NewLine + Environment.NewLine
                        + (result.Stamp ?? "Codex First Person View " + Setup.Version)
                        + Environment.NewLine + Environment.NewLine
                        + "Open Navisworks and find First Person View on the View tab.",
                        "Codex First Person View", MessageBoxButtons.OK, MessageBoxIcon.Information);

                    closeButton.Text = "Close";
                    AcceptButton = closeButton;
                }
                else
                {
                    ExitCode = 3;
                    MessageBox.Show(this, result.Message, "Could not install",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                Cursor = Cursors.Default;
                installButton.Enabled = true;
                removeButton.Enabled = true;
            }
        }

        private void OnRemove(object sender, EventArgs e)
        {
            if (Setup.NavisworksIsRunning())
            {
                MessageBox.Show(this,
                    "Close Navisworks completely, then press Remove again.",
                    "Close Navisworks first", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var confirm = MessageBox.Show(this,
                "Remove Codex First Person View from this computer?"
                + Environment.NewLine + Environment.NewLine
                + "Your settings and key bindings are kept, in case you install it again.",
                "Remove", MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes) { return; }

            try
            {
                Cursor = Cursors.WaitCursor;
                var removed = Setup.RemoveInstalled(Log);
                MessageBox.Show(this,
                    removed > 0 ? "Removed." : "It was not installed for this user.",
                    "Codex First Person View", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void Log(string text)
        {
            logBox.AppendText(text + Environment.NewLine);
        }
    }
}
