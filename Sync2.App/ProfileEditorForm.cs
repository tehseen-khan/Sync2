using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Sync2.Core.Comparison;
using Sync2.Core.Models;
using Sync2.Core.Network;
using Sync2.Core.Profiles;

namespace Sync2.App
{
    /// <summary>Dialog to create or edit a <see cref="SyncProfile"/>. Works on a copy; OK validates before closing.</summary>
    public sealed class ProfileEditorForm : Form
    {
        private readonly SyncProfile _original;

        private readonly TextBox _name = new TextBox();
        private readonly CheckBox _multiSource = new CheckBox();
        private readonly DataGridView _sources = new DataGridView();
        private Label _leftLabel;
        private Control _leftPanel;
        private Label _sourcesLabel;
        private Control _sourcesPanel;
        private Label _rightLabel;
        private TextBox _left;
        private TextBox _right;
        private TextBox _backupRoot;
        private readonly TextBox _leftUser = new TextBox();
        private readonly TextBox _leftPassword = new TextBox();
        private readonly TextBox _rightUser = new TextBox();
        private readonly TextBox _rightPassword = new TextBox();
        private readonly ComboBox _mode = new ComboBox();
        private readonly ComboBox _method = new ComboBox();
        private readonly NumericUpDown _tolerance = new NumericUpDown();
        private readonly CheckBox _ignoreHour = new CheckBox();
        private readonly CheckBox _skipLinks = new CheckBox();
        private readonly TextBox _include = new TextBox();
        private readonly TextBox _exclude = new TextBox();
        private readonly RadioButton _backupEnabled = new RadioButton();
        private readonly RadioButton _recycleBin = new RadioButton();
        private readonly RadioButton _permanentDelete = new RadioButton();
        private readonly CheckBox _detectMoves = new CheckBox();
        private readonly NumericUpDown _parallel = new NumericUpDown();
        private readonly NumericUpDown _maxVersions = new NumericUpDown();
        private readonly NumericUpDown _maxAge = new NumericUpDown();
        private readonly Button _ok = new Button();
        private readonly Button _cancel = new Button();
        private readonly TableLayoutPanel _table = new TableLayoutPanel();

        public ProfileEditorForm(SyncProfile profile)
        {
            _original = profile.Clone();
            Profile = profile.Clone();

            Text = "Sync profile";
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(720, 840);

            BuildLayout();
            LoadFromProfile(_original);
        }

        /// <summary>The edited profile (valid after the dialog returned OK).</summary>
        public SyncProfile Profile { get; private set; }

        private void BuildLayout()
        {
            _table.Dock = DockStyle.Fill;
            _table.ColumnCount = 2;
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _table.Padding = new Padding(10);
            _table.AutoScroll = true;

            _name.Dock = DockStyle.Fill;
            AddRow("Profile name", _name);

            _multiSource.Text = "Back up several source folders into one destination (left is master: Mirror or Update only)";
            _multiSource.AutoSize = true;
            _multiSource.CheckedChanged += (s, e) => UpdateSourceMode();
            AddRow(string.Empty, _multiSource);

            _leftPanel = CreatePathRow(out _left);
            _leftLabel = AddRow("Left folder", _leftPanel);
            _sourcesPanel = CreateSourcesPanel();
            _sourcesLabel = AddRow("Source folders (drag folders here)", _sourcesPanel);
            _rightLabel = AddRow("Right folder", CreatePathRow(out _right));

            Label macroHint = new Label();
            macroHint.Text = "Folder paths may contain %date%, %time%, %year%, %month%, %day%, %weekday%, environment variables " +
                             "such as %UserProfile%, and [VolumeLabel]\\folder to find a USB drive by its label.";
            macroHint.AutoSize = true;
            macroHint.MaximumSize = new Size(480, 0);
            macroHint.ForeColor = SystemColors.GrayText;
            AddRow(string.Empty, macroHint);

            _leftUser.Dock = DockStyle.Fill;
            AddRow("Left login (network share, optional)", _leftUser);
            _leftPassword.Dock = DockStyle.Fill;
            _leftPassword.UseSystemPasswordChar = true;
            AddRow("Left password (blank = keep stored)", _leftPassword);
            _rightUser.Dock = DockStyle.Fill;
            AddRow("Right login (network share, optional)", _rightUser);
            _rightPassword.Dock = DockStyle.Fill;
            _rightPassword.UseSystemPasswordChar = true;
            AddRow("Right password (blank = keep stored)", _rightPassword);

            _mode.DropDownStyle = ComboBoxStyle.DropDownList;
            _mode.Items.AddRange(new object[]
            {
                "Mirror - left is master, right is made identical (incl. deletions)",
                "Update - copy new/newer files left to right, never delete",
                "Two-way - add, update and delete in both directions (uses the last-sync history)",
                "Two-way, add/update only - copy missing and newer files both ways, never delete"
            });
            _mode.Dock = DockStyle.Fill;
            AddRow("Synchronization mode", _mode);

            _method.DropDownStyle = ComboBoxStyle.DropDownList;
            _method.Items.AddRange(new object[] { "File time and size (fast)", "File content (slow on networks)" });
            _method.Dock = DockStyle.Fill;
            AddRow("Compare by", _method);

            _tolerance.Minimum = 0;
            _tolerance.Maximum = 3600;
            AddRow("Time tolerance (seconds)", _tolerance);

            _ignoreHour.Text = "Treat a 1-hour difference as equal (daylight saving on FAT/NAS)";
            _ignoreHour.AutoSize = true;
            AddRow(string.Empty, _ignoreHour);

            _skipLinks.Text = "Skip junctions and symbolic links";
            _skipLinks.AutoSize = true;
            AddRow(string.Empty, _skipLinks);

            _detectMoves.Text = "Detect moved and renamed files/folders (replay the move instead of copy + delete)";
            _detectMoves.AutoSize = true;
            AddRow(string.Empty, _detectMoves);

            _parallel.Minimum = 1;
            _parallel.Maximum = 16;
            AddRow("Parallel file copies (1 = one at a time)", _parallel);

            ConfigureMultiline(_include);
            AddRow("Include only (e.g. *.xlsx; docs\\)", _include);
            ConfigureMultiline(_exclude);
            AddRow("Exclude (e.g. *.tmp; ~$*; obj\\)", _exclude);

            // Where replaced and deleted files go. The three radio buttons share one parent, so they exclude each other.
            _backupEnabled.Text = "Move them to the backup folder below (versions are kept)";
            _backupEnabled.AutoSize = true;
            _backupEnabled.CheckedChanged += (s, e) => UpdateBackupControls();
            _recycleBin.Text = "Move them to the Recycle Bin (fixed local drives only, not network shares)";
            _recycleBin.AutoSize = true;
            _permanentDelete.Text = "Delete them permanently (no undo)";
            _permanentDelete.AutoSize = true;

            FlowLayoutPanel deletionChoices = new FlowLayoutPanel();
            deletionChoices.FlowDirection = FlowDirection.TopDown;
            deletionChoices.WrapContents = false;
            deletionChoices.AutoSize = true;
            deletionChoices.Controls.Add(_backupEnabled);
            deletionChoices.Controls.Add(_recycleBin);
            deletionChoices.Controls.Add(_permanentDelete);
            AddRow("Replaced and deleted files", deletionChoices);

            AddRow("Backup folder", CreatePathRow(out _backupRoot));

            _maxVersions.Minimum = 0;
            _maxVersions.Maximum = 1000;
            AddRow("Keep at most N versions per file (0 = all)", _maxVersions);

            _maxAge.Minimum = 0;
            _maxAge.Maximum = 36500;
            AddRow("Delete backups older than N days (0 = never)", _maxAge);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Height = 46;
            buttons.Padding = new Padding(10, 8, 10, 8);

            _cancel.Text = "Cancel";
            _cancel.DialogResult = DialogResult.Cancel;
            _cancel.Width = 90;
            _ok.Text = "OK";
            _ok.Width = 90;
            _ok.Click += OnOkClick;
            buttons.Controls.Add(_cancel);
            buttons.Controls.Add(_ok);

            Controls.Add(_table);
            Controls.Add(buttons);
            AcceptButton = _ok;
            CancelButton = _cancel;
        }

        private static void ConfigureMultiline(TextBox box)
        {
            box.Multiline = true;
            box.ScrollBars = ScrollBars.Vertical;
            box.Height = 56;
            box.Dock = DockStyle.Fill;
        }

        private Label AddRow(string label, Control control)
        {
            int row = _table.RowCount;
            _table.RowCount = row + 1;
            _table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            Label text = new Label();
            text.Text = label;
            text.AutoSize = true;
            text.Anchor = AnchorStyles.Left;
            text.Margin = new Padding(3, 8, 3, 3);

            control.Margin = new Padding(3, 4, 3, 4);
            _table.Controls.Add(text, 0, row);
            _table.Controls.Add(control, 1, row);
            return text;
        }

        private Panel CreateSourcesPanel()
        {
            _sources.Dock = DockStyle.Fill;
            _sources.AllowUserToAddRows = false;
            _sources.AllowUserToDeleteRows = false;
            _sources.AllowUserToResizeRows = false;
            _sources.RowHeadersVisible = false;
            _sources.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _sources.MultiSelect = true;
            _sources.AllowDrop = true;
            _sources.BackgroundColor = SystemColors.Window;
            _sources.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;

            DataGridViewTextBoxColumn pathColumn = new DataGridViewTextBoxColumn();
            pathColumn.HeaderText = "Source folder";
            pathColumn.ReadOnly = true;
            pathColumn.FillWeight = 70;
            DataGridViewTextBoxColumn nameColumn = new DataGridViewTextBoxColumn();
            nameColumn.HeaderText = "Name in destination (editable)";
            nameColumn.FillWeight = 30;
            _sources.Columns.Add(pathColumn);
            _sources.Columns.Add(nameColumn);

            _sources.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = DragDropEffects.Copy;
            };
            _sources.DragDrop += (s, e) =>
            {
                string[] dropped = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (dropped == null)
                    return;
                foreach (string path in dropped)
                {
                    if (Directory.Exists(path))
                        AddSource(path);
                }
            };

            Button add = new Button();
            add.Text = "Add folder...";
            add.Width = 110;
            add.Click += (s, e) => AddSourceFromDialog();

            Button remove = new Button();
            remove.Text = "Remove selected";
            remove.Width = 130;
            remove.Click += (s, e) => RemoveSelectedSources();

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.Height = 34;
            buttons.Controls.Add(add);
            buttons.Controls.Add(remove);

            Panel panel = new Panel();
            panel.Dock = DockStyle.Fill;
            panel.Height = 190;
            panel.Controls.Add(_sources);
            panel.Controls.Add(buttons);
            return panel;
        }

        private void AddSourceFromDialog()
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Select a source folder to back up (repeat for more; folders can also be dragged in).";
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    AddSource(dialog.SelectedPath);
            }
        }

        private void AddSource(string path)
        {
            foreach (DataGridViewRow row in _sources.Rows)
            {
                if (string.Equals(Convert.ToString(row.Cells[0].Value), path, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            List<string> names = new List<string>();
            foreach (DataGridViewRow row in _sources.Rows)
                names.Add(Convert.ToString(row.Cells[1].Value));

            _sources.Rows.Add(path, SourceFolder.SuggestName(path, names));
        }

        private void RemoveSelectedSources()
        {
            List<int> indexes = new List<int>();
            foreach (DataGridViewRow row in _sources.SelectedRows)
                indexes.Add(row.Index);
            indexes.Sort();
            for (int i = indexes.Count - 1; i >= 0; i--)
                _sources.Rows.RemoveAt(indexes[i]);
        }

        /// <summary>Switches between one left folder and the list of source folders.</summary>
        private void UpdateSourceMode()
        {
            bool multi = _multiSource.Checked;
            _leftLabel.Visible = !multi;
            _leftPanel.Visible = !multi;
            _sourcesLabel.Visible = multi;
            _sourcesPanel.Visible = multi;
            _rightLabel.Text = multi ? "Destination folder" : "Right folder";

            // Only Mirror (0) and Update (1) make sense when the left side is the master of several folders.
            if (multi && _mode.SelectedIndex >= 2)
                _mode.SelectedIndex = 0;
        }

        private Control CreatePathRow(out TextBox box)
        {
            TextBox textBox = new TextBox();
            textBox.Dock = DockStyle.Fill;
            box = textBox;

            Button browse = new Button();
            browse.Text = "Browse...";
            browse.Dock = DockStyle.Right;
            browse.Width = 84;
            browse.Click += (s, e) => Browse(textBox);

            Panel panel = new Panel();
            panel.Dock = DockStyle.Fill;
            panel.Height = 26;
            panel.Controls.Add(textBox);
            panel.Controls.Add(browse);
            return panel;
        }

        private void Browse(TextBox target)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Select a folder (UNC paths such as \\\\server\\share can also be typed in).";
                if (!string.IsNullOrWhiteSpace(target.Text) && System.IO.Directory.Exists(target.Text))
                    dialog.SelectedPath = target.Text;

                if (dialog.ShowDialog(this) == DialogResult.OK)
                    target.Text = dialog.SelectedPath;
            }
        }

        private void UpdateBackupControls()
        {
            bool enabled = _backupEnabled.Checked;
            _backupRoot.Enabled = enabled;
            _backupRoot.Parent.Enabled = enabled;
            _maxVersions.Enabled = enabled;
            _maxAge.Enabled = enabled;
        }

        private void LoadFromProfile(SyncProfile p)
        {
            _name.Text = p.Name;
            _left.Text = p.LeftPath;
            _sources.Rows.Clear();
            foreach (SourceFolder source in p.LeftSources)
                _sources.Rows.Add(source.FolderPath, source.Name);
            _multiSource.Checked = p.IsMultiSource;
            _right.Text = p.RightPath;
            _leftUser.Text = p.LeftUser;
            _rightUser.Text = p.RightUser;
            _mode.SelectedIndex = (int)p.Mode;
            _method.SelectedIndex = (int)p.CompareMethod;
            _tolerance.Value = Math.Max(_tolerance.Minimum, Math.Min(_tolerance.Maximum, p.TimeToleranceSeconds));
            _ignoreHour.Checked = p.IgnoreOneHourShift;
            _skipLinks.Checked = p.SkipReparsePoints;
            _include.Text = p.IncludePatterns;
            _exclude.Text = p.ExcludePatterns;
            _backupEnabled.Checked = p.BackupEnabled;
            _recycleBin.Checked = !p.BackupEnabled && p.UseRecycleBin;
            _permanentDelete.Checked = !p.BackupEnabled && !p.UseRecycleBin;
            _detectMoves.Checked = p.DetectMoves;
            _parallel.Value = Math.Max(_parallel.Minimum, Math.Min(_parallel.Maximum, p.ParallelCopies));
            _backupRoot.Text = p.BackupRoot;
            _maxVersions.Value = Math.Max(_maxVersions.Minimum, Math.Min(_maxVersions.Maximum, p.BackupMaxVersions));
            _maxAge.Value = Math.Max(_maxAge.Minimum, Math.Min(_maxAge.Maximum, p.BackupMaxAgeDays));
            UpdateBackupControls();
            UpdateSourceMode();
        }

        private SyncProfile ReadProfile()
        {
            SyncProfile p = _original.Clone();
            p.Name = _name.Text.Trim();
            p.LeftSources = new List<SourceFolder>();
            if (_multiSource.Checked)
            {
                p.LeftPath = string.Empty;
                foreach (DataGridViewRow row in _sources.Rows)
                    p.LeftSources.Add(new SourceFolder(
                        Convert.ToString(row.Cells[0].Value), (Convert.ToString(row.Cells[1].Value) ?? string.Empty).Trim()));
            }
            else
            {
                p.LeftPath = _left.Text.Trim();
            }
            p.RightPath = _right.Text.Trim();

            // Passwords are stored encrypted (Windows DPAPI). A blank box keeps the stored one; clearing the
            // login name removes the stored password.
            p.LeftUser = _leftUser.Text.Trim();
            if (p.LeftUser.Length == 0)
                p.LeftPasswordProtected = string.Empty;
            else if (_leftPassword.Text.Length > 0)
                p.LeftPasswordProtected = CredentialProtector.Protect(_leftPassword.Text);

            p.RightUser = _rightUser.Text.Trim();
            if (p.RightUser.Length == 0)
                p.RightPasswordProtected = string.Empty;
            else if (_rightPassword.Text.Length > 0)
                p.RightPasswordProtected = CredentialProtector.Protect(_rightPassword.Text);
            p.Mode = (SyncMode)_mode.SelectedIndex;
            p.CompareMethod = (CompareMethod)_method.SelectedIndex;
            p.TimeToleranceSeconds = (int)_tolerance.Value;
            p.IgnoreOneHourShift = _ignoreHour.Checked;
            p.SkipReparsePoints = _skipLinks.Checked;
            p.IncludePatterns = _include.Text.Trim();
            p.ExcludePatterns = _exclude.Text.Trim();
            p.BackupEnabled = _backupEnabled.Checked;
            p.UseRecycleBin = _recycleBin.Checked;
            p.DetectMoves = _detectMoves.Checked;
            p.ParallelCopies = (int)_parallel.Value;
            p.BackupRoot = _backupRoot.Text.Trim();
            p.BackupMaxVersions = (int)_maxVersions.Value;
            p.BackupMaxAgeDays = (int)_maxAge.Value;
            return p;
        }

        private void OnOkClick(object sender, EventArgs e)
        {
            _sources.EndEdit();
            if (_multiSource.Checked && _sources.Rows.Count == 0)
            {
                MessageBox.Show(this, "Add at least one source folder.", "Please fix the profile",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SyncProfile candidate = ReadProfile();
            System.Collections.Generic.IList<string> problems = candidate.Validate();
            if (problems.Count > 0)
            {
                MessageBox.Show(this, string.Join(Environment.NewLine, problems), "Please fix the profile",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Profile = candidate;
            DialogResult = DialogResult.OK;
        }
    }
}
