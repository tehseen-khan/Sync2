using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Sync2.Core.Engine;
using Sync2.Core.Execution;
using Sync2.Core.Models;
using Sync2.Core.Planning;
using Sync2.Core.Profiles;
using Sync2.Core.State;

namespace Sync2.App
{
    /// <summary>
    /// Main window: profile selection, Compare, review grid (check/uncheck, change direction), dry run,
    /// Synchronize, progress, cancel and log. All work runs through <see cref="SyncEngine"/>.
    /// </summary>
    public sealed class MainForm : Form
    {
        private const int ColCheck = 0;
        private const int ColPath = 1;
        private const int ColLeft = 2;
        private const int ColAction = 3;
        private const int ColRight = 4;
        private const int ColDiff = 5;
        private const int ColDetails = 6;

        private sealed class GridRow
        {
            public DiffItem Item;
            public SyncAction Action; // null for equal items
            public FolderGroup Group; // set on the root row of a whole-folder group
            public GridRow GroupRoot; // set on rows hidden inside a group
            public int CacheVersion = -1;
            public bool CacheChecked;
        }

        private sealed class FilterButton
        {
            public string Name;
            public DiffType[] Types;
            public ToolStripButton Button;
        }

        private readonly ProfileStore _profileStore = new ProfileStore(ProfileStore.DefaultPath);
        private readonly SyncEngine _engine = new SyncEngine(new StateStore(StateStore.DefaultDirectory));
        private readonly List<FilterButton> _filters = new List<FilterButton>();

        private List<SyncProfile> _profiles = new List<SyncProfile>();
        private ComparisonSession _session;
        private List<GridRow> _allRows = new List<GridRow>();
        private List<GridRow> _visibleRows = new List<GridRow>();
        private CancellationTokenSource _cts;
        private bool _busy;
        private bool _loadingProfiles;
        private int _sortColumn = ColPath;
        private bool _sortAscending = true;

        private ToolStripComboBox _cboProfile;
        private ToolStripButton _btnNew;
        private ToolStripButton _btnEdit;
        private ToolStripButton _btnDelete;
        private ToolStripButton _btnCompare;
        private ToolStripButton _btnPreview;
        private ToolStripButton _btnSync;
        private ToolStripButton _btnCancel;
        private ToolStripButton _btnCheckAll;
        private ToolStripButton _btnUncheckAll;
        private ToolStripButton _btnResetHistory;
        private ToolStripDropDownButton _ddAction;
        private ToolStripDropDownButton _ddState;
        private ToolStripMenuItem _miShowChecked;
        private ToolStripMenuItem _miShowUnchecked;
        private ToolStripTextBox _txtPathFilter;
        private ToolStripStatusLabel _rowsLabel;
        private readonly Dictionary<SyncActionType, ToolStripMenuItem> _actionFilterItems =
            new Dictionary<SyncActionType, ToolStripMenuItem>();
        private readonly System.Windows.Forms.Timer _filterTimer = new System.Windows.Forms.Timer();
        private bool _updatingFilters;
        private ToolStripButton _btnGroupFolders;
        private bool _groupingActive;
        private int _stateVersion;
        private readonly HashSet<string> _expandedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private ToolStrip _toolbar;
        private ToolStrip _filterBar;
        private Label _pathsLabel;
        private DataGridView _grid;
        private TextBox _log;
        private SplitContainer _split;
        private StatusStrip _status;
        private ToolStripStatusLabel _statusLabel;
        private ToolStripStatusLabel _summaryLabel;
        private ToolStripProgressBar _progress;
        private ContextMenuStrip _menu;

        public MainForm()
        {
            Text = "Sync2";
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1200, 720);

            BuildUi();
            Load += (s, e) =>
            {
                _split.SplitterDistance = Math.Max(150, _split.Height - 150);
                LoadProfiles();
            };
            FormClosing += OnFormClosing;
            FormClosed += (s, e) => _filterTimer.Dispose();
        }

        // ---- UI construction -----------------------------------------------------------------

        private void BuildUi()
        {
            _filterTimer.Interval = 250;
            _filterTimer.Tick += (s, e) =>
            {
                _filterTimer.Stop();
                ApplyFilter();
            };

            _split = new SplitContainer();
            _split.Dock = DockStyle.Fill;
            _split.Orientation = Orientation.Horizontal;

            _grid = CreateGrid();
            _split.Panel1.Controls.Add(_grid);

            _log = new TextBox();
            _log.Dock = DockStyle.Fill;
            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.Font = new Font("Consolas", 9F);
            _log.BackColor = SystemColors.Window;
            _split.Panel2.Controls.Add(_log);

            _pathsLabel = new Label();
            _pathsLabel.Dock = DockStyle.Top;
            _pathsLabel.Height = 22;
            _pathsLabel.AutoEllipsis = true;
            _pathsLabel.Padding = new Padding(6, 3, 0, 0);

            _filterBar = CreateFilterBar();
            _toolbar = CreateToolbar();

            _statusLabel = new ToolStripStatusLabel("Ready");
            _statusLabel.Spring = true;
            _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _rowsLabel = new ToolStripStatusLabel();
            _summaryLabel = new ToolStripStatusLabel();
            _progress = new ToolStripProgressBar();
            _progress.Width = 200;
            _progress.Maximum = 1000;
            _progress.Visible = false;
            _status = new StatusStrip();
            _status.Items.Add(_statusLabel);
            _status.Items.Add(_rowsLabel);
            _status.Items.Add(_summaryLabel);
            _status.Items.Add(_progress);

            // Fill control first, then the docked bars: the last added is laid out first (topmost).
            Controls.Add(_split);
            Controls.Add(_pathsLabel);
            Controls.Add(_filterBar);
            Controls.Add(_toolbar);
            Controls.Add(_status);
        }

        private ToolStrip CreateToolbar()
        {
            ToolStrip bar = new ToolStrip();
            bar.GripStyle = ToolStripGripStyle.Hidden;
            bar.Dock = DockStyle.Top;

            _cboProfile = new ToolStripComboBox();
            _cboProfile.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboProfile.Width = 240;
            _cboProfile.SelectedIndexChanged += OnProfileChanged;

            _btnNew = MakeButton("New", (s, e) => NewProfile());
            _btnEdit = MakeButton("Edit", (s, e) => EditProfile());
            _btnDelete = MakeButton("Delete", (s, e) => DeleteProfile());
            _btnCompare = MakeButton("Compare", async (s, e) => await RunCompareAsync());
            _btnPreview = MakeButton("Dry run", async (s, e) => await RunSyncAsync(true));
            _btnSync = MakeButton("Synchronize", async (s, e) => await RunSyncAsync(false));
            _btnSync.Font = new Font(bar.Font, FontStyle.Bold);
            _btnCancel = MakeButton("Cancel", (s, e) => CancelRun());
            _btnCheckAll = MakeButton("Check all shown", (s, e) => SetAuthorizedForVisible(true));
            _btnUncheckAll = MakeButton("Uncheck all shown", (s, e) => SetAuthorizedForVisible(false));
            _btnResetHistory = MakeButton("Reset history", (s, e) => ResetHistory());
            _btnResetHistory.ToolTipText = "Forget the stored last-sync state of this profile. The next two-way run then " +
                                           "treats it as a first sync and does not propagate deletions.";

            bar.Items.Add(new ToolStripLabel("Profile:"));
            bar.Items.Add(_cboProfile);
            bar.Items.Add(_btnNew);
            bar.Items.Add(_btnEdit);
            bar.Items.Add(_btnDelete);
            bar.Items.Add(new ToolStripSeparator());
            bar.Items.Add(_btnCompare);
            bar.Items.Add(_btnPreview);
            bar.Items.Add(_btnSync);
            bar.Items.Add(_btnCancel);
            bar.Items.Add(new ToolStripSeparator());
            bar.Items.Add(_btnCheckAll);
            bar.Items.Add(_btnUncheckAll);
            bar.Items.Add(new ToolStripSeparator());
            bar.Items.Add(_btnResetHistory);
            return bar;
        }

        private ToolStrip CreateFilterBar()
        {
            ToolStrip bar = new ToolStrip();
            bar.GripStyle = ToolStripGripStyle.Hidden;
            bar.Dock = DockStyle.Top;
            bar.Items.Add(new ToolStripLabel("Show:"));

            AddFilter(bar, "Left only", true, DiffType.LeftOnly);
            AddFilter(bar, "Right only", true, DiffType.RightOnly);
            AddFilter(bar, "Left newer", true, DiffType.LeftNewer);
            AddFilter(bar, "Right newer", true, DiffType.RightNewer);
            AddFilter(bar, "Conflicts", true, DiffType.Conflict, DiffType.Error);
            AddFilter(bar, "Equal", false, DiffType.Equal);

            bar.Items.Add(new ToolStripSeparator());
            _btnGroupFolders = new ToolStripButton("Group whole folders");
            _btnGroupFolders.DisplayStyle = ToolStripItemDisplayStyle.Text;
            _btnGroupFolders.CheckOnClick = true;
            _btnGroupFolders.Checked = true;
            _btnGroupFolders.ToolTipText = "Show a folder that exists on only one side as a single row, so the whole folder can be " +
                                           "checked or unchecked at once. Double-click such a row to expand it.";
            _btnGroupFolders.CheckedChanged += (s, e) => ApplyFilter();
            bar.Items.Add(_btnGroupFolders);
            bar.Items.Add(new ToolStripSeparator());
            bar.Items.Add(CreateActionFilterMenu());
            bar.Items.Add(CreateStateFilterMenu());
            bar.Items.Add(new ToolStripLabel("Path contains:"));

            _txtPathFilter = new ToolStripTextBox();
            _txtPathFilter.AutoSize = false;
            _txtPathFilter.Width = 170;
            _txtPathFilter.ToolTipText = "Show only rows whose path contains this text";
            _txtPathFilter.TextChanged += (s, e) =>
            {
                if (_updatingFilters)
                    return;
                _filterTimer.Stop();
                _filterTimer.Start(); // debounce while typing
            };
            bar.Items.Add(_txtPathFilter);
            bar.Items.Add(MakeButton("Clear column filters", (s, e) => ClearColumnFilters()));
            return bar;
        }

        private ToolStripDropDownButton CreateActionFilterMenu()
        {
            _ddAction = new ToolStripDropDownButton("Action: all");
            _ddAction.ToolTipText = "Show only rows with the selected planned actions";
            _ddAction.DropDown.Closing += KeepOpenOnItemClick;
            AddActionFilterItem("Copy \u2192  (left to right)", SyncActionType.CopyLeftToRight);
            AddActionFilterItem("\u2190  Copy (right to left)", SyncActionType.CopyRightToLeft);
            AddActionFilterItem("Delete on left", SyncActionType.DeleteLeft);
            AddActionFilterItem("Delete on right", SyncActionType.DeleteRight);
            AddActionFilterItem("Move / rename on right", SyncActionType.MoveOnRight);
            AddActionFilterItem("Move / rename on left", SyncActionType.MoveOnLeft);
            AddActionFilterItem("No action", SyncActionType.None);
            return _ddAction;
        }

        private void AddActionFilterItem(string text, SyncActionType type)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text);
            item.CheckOnClick = true;
            item.Checked = true;
            item.CheckedChanged += (s, e) => OnColumnFilterChanged();
            _ddAction.DropDownItems.Add(item);
            _actionFilterItems[type] = item;
        }

        private ToolStripDropDownButton CreateStateFilterMenu()
        {
            _ddState = new ToolStripDropDownButton("State: all");
            _ddState.ToolTipText = "Show checked rows (will be synchronized), unchecked rows, or both";
            _ddState.DropDown.Closing += KeepOpenOnItemClick;

            _miShowChecked = new ToolStripMenuItem("Checked (will be synchronized)");
            _miShowChecked.CheckOnClick = true;
            _miShowChecked.Checked = true;
            _miShowChecked.CheckedChanged += (s, e) => OnColumnFilterChanged();

            _miShowUnchecked = new ToolStripMenuItem("Unchecked");
            _miShowUnchecked.CheckOnClick = true;
            _miShowUnchecked.Checked = true;
            _miShowUnchecked.CheckedChanged += (s, e) => OnColumnFilterChanged();

            _ddState.DropDownItems.Add(_miShowChecked);
            _ddState.DropDownItems.Add(_miShowUnchecked);
            return _ddState;
        }

        /// <summary>Keeps a filter drop-down open while several items are ticked.</summary>
        private static void KeepOpenOnItemClick(object sender, ToolStripDropDownClosingEventArgs e)
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked)
                e.Cancel = true;
        }

        private void OnColumnFilterChanged()
        {
            if (_updatingFilters)
                return;
            UpdateColumnFilterCaptions();
            ApplyFilter();
        }

        private void ClearColumnFilters()
        {
            _updatingFilters = true;
            try
            {
                foreach (ToolStripMenuItem item in _actionFilterItems.Values)
                    item.Checked = true;
                _miShowChecked.Checked = true;
                _miShowUnchecked.Checked = true;
                _txtPathFilter.Text = string.Empty;
            }
            finally
            {
                _updatingFilters = false;
            }

            _filterTimer.Stop();
            UpdateColumnFilterCaptions();
            ApplyFilter();
        }

        private void UpdateColumnFilterCaptions()
        {
            List<string> names = new List<string>();
            foreach (KeyValuePair<SyncActionType, ToolStripMenuItem> pair in _actionFilterItems)
            {
                if (pair.Value.Checked)
                    names.Add(ShortActionName(pair.Key));
            }

            if (names.Count == _actionFilterItems.Count)
                _ddAction.Text = "Action: all";
            else if (names.Count == 0)
                _ddAction.Text = "Action: none";
            else
                _ddAction.Text = "Action: " + string.Join(", ", names);

            if (_miShowChecked.Checked && _miShowUnchecked.Checked)
                _ddState.Text = "State: all";
            else if (_miShowChecked.Checked)
                _ddState.Text = "State: checked only";
            else if (_miShowUnchecked.Checked)
                _ddState.Text = "State: unchecked only";
            else
                _ddState.Text = "State: none";
        }

        private static string ShortActionName(SyncActionType type)
        {
            switch (type)
            {
                case SyncActionType.CopyLeftToRight: return "copy \u2192";
                case SyncActionType.CopyRightToLeft: return "\u2190 copy";
                case SyncActionType.DeleteLeft: return "delete L";
                case SyncActionType.DeleteRight: return "delete R";
                case SyncActionType.MoveOnRight: return "move \u2192";
                case SyncActionType.MoveOnLeft: return "\u2190 move";
                default: return "no action";
            }
        }

        private RowFilter BuildRowFilter()
        {
            RowFilter filter = new RowFilter();
            filter.ActionTypes.Clear();
            foreach (KeyValuePair<SyncActionType, ToolStripMenuItem> pair in _actionFilterItems)
            {
                if (pair.Value.Checked)
                    filter.ActionTypes.Add(pair.Key);
            }
            filter.ShowChecked = _miShowChecked.Checked;
            filter.ShowUnchecked = _miShowUnchecked.Checked;
            filter.PathContains = _txtPathFilter.Text.Trim();
            return filter;
        }

        private void AddFilter(ToolStrip bar, string name, bool initiallyOn, params DiffType[] types)
        {
            ToolStripButton button = new ToolStripButton(name);
            button.DisplayStyle = ToolStripItemDisplayStyle.Text;
            button.CheckOnClick = true;
            button.Checked = initiallyOn;
            button.CheckedChanged += (s, e) => ApplyFilter();
            bar.Items.Add(button);

            FilterButton filter = new FilterButton();
            filter.Name = name;
            filter.Types = types;
            filter.Button = button;
            _filters.Add(filter);
        }

        private static ToolStripButton MakeButton(string text, EventHandler onClick)
        {
            ToolStripButton button = new ToolStripButton(text);
            button.DisplayStyle = ToolStripItemDisplayStyle.Text;
            button.Click += onClick;
            return button;
        }

        private DataGridView CreateGrid()
        {
            DataGridView grid = new DataGridView();
            grid.Dock = DockStyle.Fill;
            grid.VirtualMode = true;
            grid.AutoGenerateColumns = false;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = true;
            grid.BackgroundColor = SystemColors.Window;
            grid.BorderStyle = BorderStyle.None;
            grid.RowTemplate.Height = 22;
            grid.EnableHeadersVisualStyles = true;

            // Double buffering removes flicker when scrolling large lists.
            typeof(DataGridView).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(grid, true, null);

            DataGridViewCheckBoxColumn check = new DataGridViewCheckBoxColumn();
            check.HeaderText = "Sync";
            check.Width = 44;
            check.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.Columns.Add(check);

            AddTextColumn(grid, "Path", 300, 40, DataGridViewAutoSizeColumnMode.Fill, DataGridViewContentAlignment.MiddleLeft);
            AddTextColumn(grid, "Left (size, modified)", 190, 0, DataGridViewAutoSizeColumnMode.None, DataGridViewContentAlignment.MiddleLeft);
            AddTextColumn(grid, "Action", 100, 0, DataGridViewAutoSizeColumnMode.None, DataGridViewContentAlignment.MiddleCenter);
            AddTextColumn(grid, "Right (size, modified)", 190, 0, DataGridViewAutoSizeColumnMode.None, DataGridViewContentAlignment.MiddleLeft);
            AddTextColumn(grid, "Difference", 100, 0, DataGridViewAutoSizeColumnMode.None, DataGridViewContentAlignment.MiddleLeft);
            AddTextColumn(grid, "Details", 240, 30, DataGridViewAutoSizeColumnMode.Fill, DataGridViewContentAlignment.MiddleLeft);

            grid.CellValueNeeded += OnCellValueNeeded;
            grid.CellValuePushed += OnCellValuePushed;
            grid.CellFormatting += OnCellFormatting;
            grid.CellBeginEdit += (s, e) =>
            {
                if (e.ColumnIndex != ColCheck || e.RowIndex < 0 || e.RowIndex >= _visibleRows.Count || !IsCheckable(_visibleRows[e.RowIndex]))
                    e.Cancel = true;
            };
            grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_grid.IsCurrentCellDirty)
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.ColumnHeaderMouseClick += OnHeaderClick;
            grid.CellMouseDown += OnCellMouseDown;
            grid.CellDoubleClick += OnCellDoubleClick;
            grid.KeyDown += OnGridKeyDown;

            _menu = new ContextMenuStrip();
            _menu.Opening += OnMenuOpening;
            grid.ContextMenuStrip = _menu;
            return grid;
        }

        private static void AddTextColumn(DataGridView grid, string header, int width, float fillWeight,
                                          DataGridViewAutoSizeColumnMode autoSize, DataGridViewContentAlignment alignment)
        {
            DataGridViewTextBoxColumn column = new DataGridViewTextBoxColumn();
            column.HeaderText = header;
            column.ReadOnly = true;
            column.SortMode = DataGridViewColumnSortMode.Programmatic;
            column.AutoSizeMode = autoSize;
            column.MinimumWidth = 60;
            column.Width = width;
            if (autoSize == DataGridViewAutoSizeColumnMode.Fill)
                column.FillWeight = fillWeight;
            column.DefaultCellStyle.Alignment = alignment;
            grid.Columns.Add(column);
        }

        // ---- Profiles ------------------------------------------------------------------------

        private SyncProfile SelectedProfile
        {
            get
            {
                int index = _cboProfile.SelectedIndex;
                return index >= 0 && index < _profiles.Count ? _profiles[index] : null;
            }
        }

        private void LoadProfiles()
        {
            try
            {
                ProfileData data = _profileStore.Load();
                _profiles = data.Profiles;
                ReloadProfileCombo(data.LastProfileId);
            }
            catch (IOException ex)
            {
                ShowError("Profiles could not be loaded: " + ex.Message);
            }
            RefreshButtons();
        }

        private void ReloadProfileCombo(string selectId)
        {
            _loadingProfiles = true;
            try
            {
                _cboProfile.Items.Clear();
                foreach (SyncProfile profile in _profiles)
                    _cboProfile.Items.Add(profile.Name);

                int index = _profiles.FindIndex(p => p.Id == selectId);
                if (index < 0 && _profiles.Count > 0)
                    index = 0;
                _cboProfile.SelectedIndex = index;
            }
            finally
            {
                _loadingProfiles = false;
            }
            OnProfileSelected();
        }

        private void OnProfileChanged(object sender, EventArgs e)
        {
            if (_loadingProfiles)
                return;
            OnProfileSelected();
            SaveProfiles();
        }

        private void OnProfileSelected()
        {
            ClearSession();
            SyncProfile profile = SelectedProfile;
            _pathsLabel.Text = profile == null
                ? "No profile. Click New to create one."
                : string.Format("{0}: {1}    {2}: {3}    Mode: {4}    Backup: {5}",
                                profile.IsMultiSource ? "Sources" : "Left", profile.DescribeLeft(),
                                profile.IsMultiSource ? "Destination" : "Right", profile.RightPath, profile.Mode,
                                profile.BackupEnabled ? profile.BackupRoot : (profile.UseRecycleBin ? "Recycle Bin" : "OFF (deletions are permanent)"));
            RefreshButtons();
        }

        private void SaveProfiles()
        {
            try
            {
                ProfileData data = new ProfileData();
                data.Profiles = _profiles;
                SyncProfile selected = SelectedProfile;
                data.LastProfileId = selected == null ? null : selected.Id;
                _profileStore.Save(data);
            }
            catch (IOException ex)
            {
                ShowError("Profiles could not be saved: " + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                ShowError("Profiles could not be saved: " + ex.Message);
            }
        }

        private void NewProfile()
        {
            SyncProfile profile = new SyncProfile();
            profile.Name = "New profile";
            profile.ExcludePatterns = "Thumbs.db; desktop.ini; ~$*; *.tmp; $RECYCLE.BIN\\; System Volume Information\\";

            using (ProfileEditorForm dialog = new ProfileEditorForm(profile))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                _profiles.Add(dialog.Profile);
                SaveProfiles();
                ReloadProfileCombo(dialog.Profile.Id);
                SaveProfiles();
            }
        }

        private void EditProfile()
        {
            SyncProfile profile = SelectedProfile;
            if (profile == null)
                return;

            using (ProfileEditorForm dialog = new ProfileEditorForm(profile))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                int index = _profiles.IndexOf(profile);
                _profiles[index] = dialog.Profile;
                SaveProfiles();
                ReloadProfileCombo(dialog.Profile.Id);
            }
        }

        private void DeleteProfile()
        {
            SyncProfile profile = SelectedProfile;
            if (profile == null)
                return;

            DialogResult answer = MessageBox.Show(this,
                "Delete profile \"" + profile.Name + "\" and its stored sync history?\r\n\r\nNo files are touched.",
                "Delete profile", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
                return;

            _engine.ForgetState(profile.Id);
            _profiles.Remove(profile);
            ReloadProfileCombo(null);
            SaveProfiles();
        }

        private void ResetHistory()
        {
            SyncProfile profile = SelectedProfile;
            if (profile == null)
                return;

            DialogResult answer = MessageBox.Show(this,
                "Forget the stored sync history of \"" + profile.Name + "\"?\r\n\r\n" +
                "Two-way mode will then treat the next run as a first sync: files missing on one side are copied " +
                "from the other side instead of being deleted. No files are touched now.",
                "Reset history", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
                return;

            _engine.ForgetState(profile.Id);
            ClearSession();
            AppendLog("Sync history of \"" + profile.Name + "\" was reset.");
            _statusLabel.Text = "History reset. Compare again.";
        }

        // ---- Compare / Synchronize -----------------------------------------------------------

        private async Task RunCompareAsync()
        {
            SyncProfile profile = SelectedProfile;
            if (profile == null || _busy)
                return;

            _cts = new CancellationTokenSource();
            SetBusy(true, true);
            ClearSession();
            AppendLog("Comparing \"" + profile.Name + "\"...");

            try
            {
                Progress<string> status = new Progress<string>(text => _statusLabel.Text = text);
                _session = await _engine.CompareAsync(profile, status, _cts.Token);

                foreach (string error in _session.ScanErrors)
                    AppendLog("Warning, folder not fully read: " + error);

                BuildRows();
                int differences = _session.Diffs.Count(d => d.Type != DiffType.Equal);
                AppendLog(string.Format("Compared {0:N0} items: {1:N0} differences.", _session.Diffs.Count, differences));
                _statusLabel.Text = differences == 0 ? "Folders are in sync." : "Review the differences, then Synchronize.";
            }
            catch (OperationCanceledException)
            {
                AppendLog("Comparison cancelled.");
                _statusLabel.Text = "Cancelled";
            }
            catch (Exception ex)
            {
                AppendLog("Comparison failed: " + ex.Message);
                ShowError(ex.Message);
                _statusLabel.Text = "Comparison failed";
            }
            finally
            {
                SetBusy(false, true);
            }
        }

        private async Task RunSyncAsync(bool dryRun)
        {
            if (_busy || _session == null)
                return;

            PlanSummary summary = _session.Plan.GetSummary();
            int total = summary.CopyToRight + summary.CopyToLeft + summary.DeleteLeft + summary.DeleteRight;
            if (total == 0)
            {
                MessageBox.Show(this, "No actions are checked. Check the rows you want to synchronize.",
                                "Nothing to do", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!dryRun && !ConfirmSync(summary))
                return;

            SyncProfile profile = _session.Profile;
            _cts = new CancellationTokenSource();
            SetBusy(true, false);
            AppendLog((dryRun ? "Dry run" : "Synchronizing") + " \"" + profile.Name + "\"...");

            ExecutionReport report = null;
            try
            {
                Progress<ExecutionProgress> progress = new Progress<ExecutionProgress>(OnExecutionProgress);
                report = await _engine.ExecuteAsync(_session, dryRun, progress, LogFromWorker, _cts.Token);

                AppendLog(string.Format("{0}: {1} succeeded, {2} skipped, {3} failed, {4} not executed{5}.",
                                        dryRun ? "Dry run finished" : "Finished", report.Succeeded, report.Skipped,
                                        report.Failed, report.NotExecuted, report.Cancelled ? " (cancelled)" : string.Empty));
                _statusLabel.Text = report.HasProblems ? "Finished with problems, see the log." : "Finished.";
                WriteLogFile(profile, report);
            }
            catch (InsufficientDiskSpaceException ex)
            {
                AppendLog(ex.Message);
                ShowError(ex.Message + "\r\n\r\nNothing was changed.");
            }
            catch (Exception ex)
            {
                AppendLog("Synchronization failed: " + ex.Message);
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false, false);
            }

            // After a real run the folders changed: compare again so the grid shows the new state.
            if (!dryRun && report != null)
                await RunCompareAsync();
        }

        private bool ConfirmSync(PlanSummary summary)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("The following will be done:");
            text.AppendLine();
            text.AppendLine(string.Format("  Copy left \u2192 right: {0:N0}", summary.CopyToRight));
            text.AppendLine(string.Format("  Copy right \u2192 left: {0:N0}", summary.CopyToLeft));
            text.AppendLine(string.Format("  Delete on left: {0:N0}", summary.DeleteLeft));
            text.AppendLine(string.Format("  Delete on right: {0:N0}", summary.DeleteRight));
            text.AppendLine(string.Format("  Move/rename (no data copied): {0:N0}", summary.Moves));
            text.AppendLine(string.Format("  Existing files replaced: {0:N0}", summary.Overwrites));
            text.AppendLine(string.Format("  Data to copy: {0}", FormatSize(summary.BytesToCopy)));
            text.AppendLine();

            SyncProfile profile = _session.Profile;
            if (profile.BackupEnabled)
                text.AppendLine("Replaced and deleted files are moved to:\r\n" + profile.BackupRoot);
            else if (profile.UseRecycleBin)
                text.AppendLine("Replaced and deleted files are moved to the Recycle Bin.");
            else
                text.AppendLine("WARNING: no backup folder is configured. Replaced and deleted files are removed PERMANENTLY.");

            if (summary.UnresolvedConflicts > 0)
            {
                text.AppendLine();
                text.AppendLine(string.Format("{0:N0} conflict(s) are unchecked and will be left alone.", summary.UnresolvedConflicts));
            }

            text.AppendLine();
            text.Append("Continue?");

            bool risky = !profile.BackupEnabled && !profile.UseRecycleBin && (summary.DeleteLeft + summary.DeleteRight + summary.Overwrites) > 0;
            return MessageBox.Show(this, text.ToString(), "Synchronize",
                                   MessageBoxButtons.YesNo, risky ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
                                   MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private void OnExecutionProgress(ExecutionProgress p)
        {
            _progress.Style = ProgressBarStyle.Continuous;
            if (p.BytesTotal > 0)
                _progress.Value = (int)Math.Min(1000L, p.BytesDone * 1000L / p.BytesTotal);
            else if (p.ActionsTotal > 0)
                _progress.Value = (int)Math.Min(1000L, (long)p.ActionsDone * 1000L / p.ActionsTotal);

            _statusLabel.Text = string.Format("{0:N0} / {1:N0}  {2}  ({3} of {4})", p.ActionsDone, p.ActionsTotal,
                                              p.CurrentPath, FormatSize(p.BytesDone), FormatSize(p.BytesTotal));
        }

        private void CancelRun()
        {
            if (_cts != null)
            {
                _cts.Cancel();
                _statusLabel.Text = "Cancelling...";
            }
        }

        private void WriteLogFile(SyncProfile profile, ExecutionReport report)
        {
            try
            {
                AppendLog("Log written to " + RunLog.WriteReport(profile.Name, report));
            }
            catch (IOException ex)
            {
                AppendLog("Could not write log file: " + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                AppendLog("Could not write log file: " + ex.Message);
            }
        }

        // ---- Grid data -----------------------------------------------------------------------

        private void BuildRows()
        {
            Dictionary<string, SyncAction> actions = new Dictionary<string, SyncAction>(StringComparer.OrdinalIgnoreCase);
            foreach (SyncAction action in _session.Plan.Actions)
                actions[action.RelativePath] = action;

            _allRows = new List<GridRow>(_session.Diffs.Count);
            List<DiffItem> shownDiffs = new List<DiffItem>(_session.Diffs.Count);
            Dictionary<string, GridRow> rowsByPath = new Dictionary<string, GridRow>(StringComparer.OrdinalIgnoreCase);
            foreach (DiffItem diff in _session.Diffs)
            {
                // Items covered by a move action (the old path, the contents of a moved folder) have no row of their own.
                if (_session.Plan.MergedPaths.Contains(diff.RelativePath))
                    continue;

                shownDiffs.Add(diff);
                SyncAction action;
                actions.TryGetValue(diff.RelativePath, out action);
                GridRow row = new GridRow { Item = diff, Action = action };
                _allRows.Add(row);
                rowsByPath[diff.RelativePath] = row;
            }

            // Folders that exist on one side only, with uniformly planned content, become one row each.
            _expandedRoots.Clear();
            _stateVersion++;
            foreach (FolderGroup group in FolderGrouping.Build(shownDiffs, actions))
            {
                GridRow rootRow = rowsByPath[group.Root.RelativePath];
                rootRow.Group = group;
                foreach (DiffItem member in group.MemberItems)
                    rowsByPath[member.RelativePath].GroupRoot = rootRow;
            }

            UpdateFilterCounts();
            ApplyFilter();
            UpdateSummary();
        }

        private void ClearSession()
        {
            _session = null;
            _allRows = new List<GridRow>();
            _visibleRows = new List<GridRow>();
            if (_grid != null)
            {
                _grid.RowCount = 0;
                _rowsLabel.Text = string.Empty;
                UpdateFilterCounts();
                UpdateSummary();
            }
            RefreshButtons();
        }

        private void UpdateFilterCounts()
        {
            foreach (FilterButton filter in _filters)
            {
                int count = _allRows.Count(r => filter.Types.Contains(r.Item.Type));
                filter.Button.Text = _session == null ? filter.Name : filter.Name + " (" + count.ToString("N0", CultureInfo.CurrentCulture) + ")";
            }
        }

        private void ApplyFilter()
        {
            if (_grid == null)
                return;

            HashSet<DiffType> shown = new HashSet<DiffType>();
            foreach (FilterButton filter in _filters)
            {
                if (filter.Button.Checked)
                {
                    foreach (DiffType type in filter.Types)
                        shown.Add(type);
                }
            }

            RowFilter columnFilter = BuildRowFilter();

            // While a path text filter is active every row is shown individually, so nothing hides inside a group.
            bool grouping = _btnGroupFolders.Checked && string.IsNullOrEmpty(columnFilter.PathContains);
            _groupingActive = grouping;

            _visibleRows = _allRows
                .Where(r => shown.Contains(r.Item.Type)
                            && columnFilter.Matches(r.Action, r.Item.RelativePath)
                            && (!grouping || r.GroupRoot == null || _expandedRoots.Contains(r.GroupRoot.Item.RelativePath)))
                .ToList();
            _visibleRows.Sort(CompareRows);

            _grid.RowCount = 0;
            _grid.RowCount = _visibleRows.Count;
            _grid.Invalidate();
            UpdateSortGlyphs();
            _rowsLabel.Text = _session == null
                ? string.Empty
                : string.Format("Showing {0:N0} of {1:N0}", _visibleRows.Count, _allRows.Count);
        }

        private int CompareRows(GridRow a, GridRow b)
        {
            int result;
            switch (_sortColumn)
            {
                case ColLeft:
                    result = SizeOfCell(a, true).CompareTo(SizeOfCell(b, true));
                    break;
                case ColRight:
                    result = SizeOfCell(a, false).CompareTo(SizeOfCell(b, false));
                    break;
                case ColAction:
                    result = ActionOrder(a).CompareTo(ActionOrder(b));
                    break;
                case ColDiff:
                    result = a.Item.Type.CompareTo(b.Item.Type);
                    break;
                case ColDetails:
                    result = string.Compare(DetailsOf(a), DetailsOf(b), StringComparison.OrdinalIgnoreCase);
                    break;
                default:
                    result = 0;
                    break;
            }

            if (result == 0)
                result = string.Compare(a.Item.RelativePath, b.Item.RelativePath, StringComparison.OrdinalIgnoreCase);
            return _sortAscending ? result : -result;
        }

        private static long SizeOf(FileEntry entry)
        {
            return entry == null ? -1L : entry.Size;
        }

        private static int ActionOrder(GridRow row)
        {
            return row.Action == null ? 99 : (int)row.Action.Type;
        }

        private void OnHeaderClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.ColumnIndex == ColCheck)
                return;

            if (_sortColumn == e.ColumnIndex)
                _sortAscending = !_sortAscending;
            else
            {
                _sortColumn = e.ColumnIndex;
                _sortAscending = true;
            }
            ApplyFilter();
        }

        private void UpdateSortGlyphs()
        {
            foreach (DataGridViewColumn column in _grid.Columns)
                column.HeaderCell.SortGlyphDirection = SortOrder.None;
            _grid.Columns[_sortColumn].HeaderCell.SortGlyphDirection = _sortAscending ? SortOrder.Ascending : SortOrder.Descending;
        }

        private void OnCellValueNeeded(object sender, DataGridViewCellValueEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _visibleRows.Count)
                return;

            GridRow row = _visibleRows[e.RowIndex];
            switch (e.ColumnIndex)
            {
                case ColCheck:
                    e.Value = IsRowChecked(row);
                    break;
                case ColPath:
                    e.Value = PathText(row);
                    break;
                case ColLeft:
                    e.Value = DescribeCell(row, true);
                    break;
                case ColAction:
                    e.Value = ActionText(row);
                    break;
                case ColRight:
                    e.Value = DescribeCell(row, false);
                    break;
                case ColDiff:
                    e.Value = DiffText(row.Item.Type);
                    break;
                case ColDetails:
                    e.Value = DetailsOf(row);
                    break;
            }
        }

        private void OnCellValuePushed(object sender, DataGridViewCellValueEventArgs e)
        {
            if (e.ColumnIndex != ColCheck || e.RowIndex < 0 || e.RowIndex >= _visibleRows.Count)
                return;

            GridRow row = _visibleRows[e.RowIndex];
            if (!IsCheckable(row))
                return;

            SetRowAuthorized(row, e.Value is bool && (bool)e.Value);
            _grid.Invalidate();
            UpdateSummary();
        }

        private void OnCellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _visibleRows.Count)
                return;

            GridRow row = _visibleRows[e.RowIndex];
            if (row.Action == null)
                return;

            switch (row.Action.Type)
            {
                case SyncActionType.CopyLeftToRight:
                    e.CellStyle.BackColor = Color.FromArgb(232, 245, 232);
                    break;
                case SyncActionType.CopyRightToLeft:
                    e.CellStyle.BackColor = Color.FromArgb(228, 238, 252);
                    break;
                case SyncActionType.MoveOnLeft:
                case SyncActionType.MoveOnRight:
                    e.CellStyle.BackColor = Color.FromArgb(240, 234, 252);
                    break;
                case SyncActionType.DeleteLeft:
                case SyncActionType.DeleteRight:
                    e.CellStyle.BackColor = Color.FromArgb(252, 230, 230);
                    break;
                default:
                    if (row.Action.IsConflict)
                        e.CellStyle.BackColor = Color.FromArgb(255, 238, 205);
                    break;
            }

            if (!IsRowChecked(row))
                e.CellStyle.ForeColor = Color.DimGray;
        }

        // ---- Whole-folder groups -------------------------------------------------------------

        private bool IsGroupRoot(GridRow row)
        {
            return _groupingActive && row.Group != null;
        }

        private bool IsExpanded(GridRow row)
        {
            return _expandedRoots.Contains(row.Item.RelativePath);
        }

        private string PathText(GridRow row)
        {
            string marker = IsGroupRoot(row) ? (IsExpanded(row) ? "\u25BE " : "\u25B8 ") : string.Empty;
            return marker + row.Item.RelativePath + (row.Item.IsDirectory ? "\\" : string.Empty);
        }

        private string DescribeCell(GridRow row, bool left)
        {
            FileEntry entry = left ? row.Item.Left : row.Item.Right;
            if (entry == null)
            {
                // A move row: the side without an entry at the new path holds the item at its old path.
                if (row.Action != null && row.Action.IsMovePlanned)
                    return "was: " + row.Action.MoveFrom.RelativePath + (row.Action.MoveFrom.IsDirectory ? "\\" : string.Empty);
                return string.Empty;
            }
            if (IsGroupRoot(row) && entry.IsDirectory)
                return string.Format("<folder>  {0:N0} files, {1}", row.Group.FileCount, FormatSize(row.Group.TotalBytes));
            return Describe(entry);
        }

        private long SizeOfCell(GridRow row, bool left)
        {
            FileEntry entry = left ? row.Item.Left : row.Item.Right;
            if (entry == null)
                return -1L;
            return IsGroupRoot(row) && entry.IsDirectory ? row.Group.TotalBytes : entry.Size;
        }

        /// <summary>The row's own action, plus every action inside the folder when it is shown as a group.</summary>
        private IEnumerable<SyncAction> ActionsOf(GridRow row)
        {
            if (row.Action == null)
                yield break;

            yield return row.Action;
            if (IsGroupRoot(row))
            {
                foreach (SyncAction member in row.Group.MemberActions)
                    yield return member;
            }
        }

        /// <summary>A group counts as checked only when its folder and everything inside is checked.</summary>
        private bool IsRowChecked(GridRow row)
        {
            if (row.Action == null)
                return false;
            if (!IsGroupRoot(row))
                return row.Action.Authorized;

            if (row.CacheVersion != _stateVersion)
            {
                row.CacheChecked = row.Action.Authorized
                                   && row.Group.MemberActions.All(a => a.Authorized || a.Type == SyncActionType.None);
                row.CacheVersion = _stateVersion;
            }
            return row.CacheChecked;
        }

        /// <summary>Checks or unchecks the row; for a whole-folder row this cascades to everything inside.</summary>
        private void SetRowAuthorized(GridRow row, bool authorized)
        {
            foreach (SyncAction action in ActionsOf(row))
            {
                if (action.Type != SyncActionType.None)
                    action.Authorized = authorized;
            }
            _stateVersion++;
        }

        private void ToggleExpanded(GridRow row)
        {
            string key = row.Item.RelativePath;
            if (!_expandedRoots.Remove(key))
                _expandedRoots.Add(key);
            ApplyFilter();

            int index = _visibleRows.IndexOf(row);
            if (index >= 0 && index < _grid.RowCount)
            {
                _grid.FirstDisplayedScrollingRowIndex = Math.Max(0, index - 2);
                _grid.ClearSelection();
                _grid.CurrentCell = _grid[ColPath, index];
            }
        }

        private void OnCellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _visibleRows.Count || e.ColumnIndex == ColCheck)
                return;

            GridRow row = _visibleRows[e.RowIndex];
            if (IsGroupRoot(row))
                ToggleExpanded(row);
        }

        private static bool IsCheckable(GridRow row)
        {
            return row.Action != null && row.Action.Type != SyncActionType.None;
        }

        private static string Describe(FileEntry entry)
        {
            if (entry == null)
                return string.Empty;
            string stamp = entry.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
            return entry.IsDirectory ? "<folder>  " + stamp : FormatSize(entry.Size) + "   " + stamp;
        }

        private static string ActionText(GridRow row)
        {
            if (row.Action == null)
                return string.Empty;

            switch (row.Action.Type)
            {
                case SyncActionType.CopyLeftToRight:
                    return "Copy  \u2192";
                case SyncActionType.CopyRightToLeft:
                    return "\u2190  Copy";
                case SyncActionType.DeleteLeft:
                    return "Delete left";
                case SyncActionType.DeleteRight:
                    return "Delete right";
                case SyncActionType.MoveOnRight:
                    return "Move  \u2192";
                case SyncActionType.MoveOnLeft:
                    return "\u2190  Move";
                default:
                    return "\u2013";
            }
        }

        private static string DiffText(DiffType type)
        {
            switch (type)
            {
                case DiffType.Equal: return "Equal";
                case DiffType.LeftOnly: return "Only left";
                case DiffType.RightOnly: return "Only right";
                case DiffType.LeftNewer: return "Left newer";
                case DiffType.RightNewer: return "Right newer";
                case DiffType.Conflict: return "Conflict";
                default: return "Error";
            }
        }

        private string DetailsOf(GridRow row)
        {
            string text = row.Action != null && !string.IsNullOrEmpty(row.Action.Reason)
                ? row.Action.Reason
                : (row.Item.Note ?? string.Empty);

            if (!IsGroupRoot(row))
                return text;

            FolderGroup group = row.Group;
            string summary = string.Format("Whole folder: {0:N0} files, {1:N0} subfolders, {2}{3}",
                                           group.FileCount, group.FolderCount, FormatSize(group.TotalBytes),
                                           IsExpanded(row) ? " (expanded)" : " (double-click to expand)");
            return text.Length == 0 ? summary : summary + "  |  " + text;
        }

        internal static string FormatSize(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return unit == 0
                ? bytes.ToString("N0", CultureInfo.CurrentCulture) + " B"
                : value.ToString("N1", CultureInfo.CurrentCulture) + " " + units[unit];
        }

        // ---- Selection, shortcuts and context menu -------------------------------------------

        private List<GridRow> GetSelectedRows()
        {
            List<GridRow> rows = new List<GridRow>();
            foreach (DataGridViewRow selected in _grid.SelectedRows)
            {
                if (selected.Index >= 0 && selected.Index < _visibleRows.Count)
                    rows.Add(_visibleRows[selected.Index]);
            }
            return rows;
        }

        private void OnCellMouseDown(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0)
                return;

            // Keep an existing multi-selection when right-clicking inside it.
            bool alreadySelected = (_grid.Rows.GetRowState(e.RowIndex) & DataGridViewElementStates.Selected) != 0;
            if (!alreadySelected)
            {
                _grid.ClearSelection();
                _grid.CurrentCell = _grid[ColPath, e.RowIndex];
            }
        }

        private void OnGridKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Space)
                return;

            List<GridRow> rows = GetSelectedRows().Where(IsCheckable).ToList();
            if (rows.Count == 0)
                return;

            bool newValue = !IsRowChecked(rows[0]);
            foreach (GridRow row in rows)
                SetRowAuthorized(row, newValue);

            _grid.Invalidate();
            UpdateSummary();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        private void OnMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            _menu.Items.Clear();
            List<GridRow> rows = GetSelectedRows().Where(r => r.Action != null).ToList();
            if (rows.Count == 0)
            {
                e.Cancel = true;
                return;
            }

            AddOverrideItem("Copy left \u2192 right", SyncActionType.CopyLeftToRight, rows);
            AddOverrideItem("Copy right \u2192 left", SyncActionType.CopyRightToLeft, rows);
            AddOverrideItem("Delete on left", SyncActionType.DeleteLeft, rows);
            AddOverrideItem("Delete on right", SyncActionType.DeleteRight, rows);
            _menu.Items.Add(new ToolStripSeparator());
            AddOverrideItem("Do nothing", SyncActionType.None, rows);

            if (rows.Count == 1 && IsGroupRoot(rows[0]))
            {
                GridRow groupRow = rows[0];
                _menu.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem toggle = new ToolStripMenuItem(IsExpanded(groupRow) ? "Collapse folder" : "Expand folder contents");
                toggle.Click += (s, ev) => ToggleExpanded(groupRow);
                _menu.Items.Add(toggle);
            }
        }

        private void AddOverrideItem(string text, SyncActionType type, List<GridRow> rows)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text);
            item.Enabled = rows.All(r => r.Action != null && r.Action.AllowedTypes().Contains(type));
            item.Click += (s, e) =>
            {
                foreach (GridRow row in rows)
                {
                    foreach (SyncAction action in ActionsOf(row))
                        action.Override(type);
                }
                _stateVersion++;
                _grid.Invalidate();
                UpdateSummary();
            };
            _menu.Items.Add(item);
        }

        private void SetAuthorizedForVisible(bool authorized)
        {
            foreach (GridRow row in _visibleRows)
            {
                if (!IsCheckable(row))
                    continue;
                // "Check all" never silently resolves a conflict; the user decides those one by one.
                if (authorized && row.Action.IsConflict)
                    continue;
                SetRowAuthorized(row, authorized);
            }
            _grid.Invalidate();
            UpdateSummary();

            // With a "checked only"/"unchecked only" filter the visible set just changed.
            if (!(_miShowChecked.Checked && _miShowUnchecked.Checked))
                ApplyFilter();
        }

        // ---- State, status and helpers -------------------------------------------------------

        private void SetBusy(bool busy, bool marquee)
        {
            _busy = busy;
            _progress.Visible = busy;
            _progress.Style = marquee ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
            _progress.Value = 0;
            _grid.Enabled = !busy;
            RefreshButtons();
        }

        private void RefreshButtons()
        {
            if (_btnCompare == null)
                return;

            bool hasProfile = SelectedProfile != null;
            bool hasSession = _session != null;

            _cboProfile.Enabled = !_busy;
            _btnNew.Enabled = !_busy;
            _btnEdit.Enabled = hasProfile && !_busy;
            _btnDelete.Enabled = hasProfile && !_busy;
            _btnCompare.Enabled = hasProfile && !_busy;
            _btnPreview.Enabled = hasSession && !_busy;
            _btnSync.Enabled = hasSession && !_busy;
            _btnCheckAll.Enabled = hasSession && !_busy;
            _btnUncheckAll.Enabled = hasSession && !_busy;
            _btnResetHistory.Enabled = hasProfile && !_busy;
            _btnCancel.Enabled = _busy;
        }

        private void UpdateSummary()
        {
            if (_session == null)
            {
                _summaryLabel.Text = string.Empty;
                RefreshButtons();
                return;
            }

            PlanSummary s = _session.Plan.GetSummary();
            _summaryLabel.Text = string.Format(
                "\u2192 {0:N0}   \u2190 {1:N0}   delete L {2:N0}   delete R {3:N0}   moves {4:N0}   {5}   conflicts {6:N0}",
                s.CopyToRight, s.CopyToLeft, s.DeleteLeft, s.DeleteRight, s.Moves, FormatSize(s.BytesToCopy), s.UnresolvedConflicts);
            RefreshButtons();
        }

        private void AppendLog(string line)
        {
            _log.AppendText(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine);
        }

        /// <summary>Called from the executor's worker thread.</summary>
        private void LogFromWorker(string line)
        {
            if (IsDisposed || !IsHandleCreated)
                return;
            BeginInvoke(new Action(() => AppendLog(line)));
        }

        private void ShowError(string message)
        {
            MessageBox.Show(this, message, "Sync2", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_busy)
                return;

            MessageBox.Show(this, "An operation is still running. Cancel it first, then close Sync2.",
                            "Sync2", MessageBoxButtons.OK, MessageBoxIcon.Information);
            e.Cancel = true;
        }
    }
}
