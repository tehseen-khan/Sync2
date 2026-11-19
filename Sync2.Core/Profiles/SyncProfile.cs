using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sync2.Core.Backups;
using Sync2.Core.Comparison;
using Sync2.Core.Models;
using Sync2.Core.Network;
using Sync2.Core.Scanning;

namespace Sync2.Core.Profiles
{
    /// <summary>
    /// Everything needed to run one folder pair, or one multi-source backup: paths, mode, comparison, filters and
    /// backup settings. With <see cref="LeftSources"/> filled, the left side consists of several source folders that
    /// are mirrored into one sub-folder each below <see cref="RightPath"/> (the destination).
    /// Folder paths may contain macros, environment variables and a volume label (see <see cref="PathMacros"/>).
    /// </summary>
    public sealed class SyncProfile
    {
        public SyncProfile()
        {
            Id = Guid.NewGuid().ToString("N");
            Name = string.Empty;
            LeftPath = string.Empty;
            RightPath = string.Empty;
            LeftSources = new List<SourceFolder>();
            Mode = SyncMode.Mirror;
            CompareMethod = CompareMethod.TimeAndSize;
            TimeToleranceSeconds = 2;
            IgnoreOneHourShift = true;
            SkipReparsePoints = true;
            DetectMoves = true;
            ParallelCopies = 1;
            IncludePatterns = string.Empty;
            ExcludePatterns = string.Empty;
            BackupEnabled = true;
            UseRecycleBin = false;
            BackupRoot = string.Empty;
            LeftUser = string.Empty;
            LeftPasswordProtected = string.Empty;
            RightUser = string.Empty;
            RightPasswordProtected = string.Empty;
        }

        /// <summary>Stable identifier (also the name of the profile's snapshot file).</summary>
        public string Id { get; set; }

        public string Name { get; set; }

        /// <summary>The left folder of a classic two-folder profile (ignored when <see cref="LeftSources"/> is used).</summary>
        public string LeftPath { get; set; }

        /// <summary>The right folder, or the destination of a multi-source backup.</summary>
        public string RightPath { get; set; }

        /// <summary>
        /// Source folders of a multi-source backup (left is master). Empty = classic profile with one left folder.
        /// </summary>
        public List<SourceFolder> LeftSources { get; set; }

        public SyncMode Mode { get; set; }
        public CompareMethod CompareMethod { get; set; }
        public int TimeToleranceSeconds { get; set; }
        public bool IgnoreOneHourShift { get; set; }
        public bool SkipReparsePoints { get; set; }

        /// <summary>Detect files and folders that were moved or renamed and replay the move instead of copy + delete.</summary>
        public bool DetectMoves { get; set; }

        /// <summary>Number of files copied at the same time (1-16). More helps on network shares with high latency.</summary>
        public int ParallelCopies { get; set; }

        /// <summary>Glob patterns separated by ';' or new lines. Empty = all files.</summary>
        public string IncludePatterns { get; set; }

        public string ExcludePatterns { get; set; }

        /// <summary>Move replaced/deleted files to <see cref="BackupRoot"/> (otherwise see <see cref="UseRecycleBin"/>).</summary>
        public bool BackupEnabled { get; set; }

        /// <summary>When no backup folder is used: send replaced/deleted files to the Recycle Bin instead of deleting them.</summary>
        public bool UseRecycleBin { get; set; }

        public string BackupRoot { get; set; }

        /// <summary>Optional login for network shares on the left side (DOMAIN\user). Used for UNC paths only.</summary>
        public string LeftUser { get; set; }

        /// <summary>Password for <see cref="LeftUser"/>, DPAPI-encrypted (see <see cref="CredentialProtector"/>).</summary>
        public string LeftPasswordProtected { get; set; }

        public string RightUser { get; set; }
        public string RightPasswordProtected { get; set; }

        /// <summary>Keep at most this many backup versions per file; 0 = unlimited.</summary>
        public int BackupMaxVersions { get; set; }

        /// <summary>Delete backup versions older than this many days; 0 = never.</summary>
        public int BackupMaxAgeDays { get; set; }

        public bool IsMultiSource
        {
            get { return LeftSources != null && LeftSources.Count > 0; }
        }

        /// <summary>The configured left folder(s) as typed, whichever kind of profile this is.</summary>
        public IList<string> LeftFolderPaths()
        {
            if (IsMultiSource)
                return LeftSources.Select(s => s.FolderPath).ToList();
            return new List<string> { LeftPath };
        }

        /// <summary>Short text for lists and headers.</summary>
        public string DescribeLeft()
        {
            if (!IsMultiSource)
                return LeftPath;
            return LeftSources.Count + " source folders (" + string.Join(", ", LeftSources.Select(s => s.Name)) + ")";
        }

        public SyncProfile Clone()
        {
            SyncProfile copy = (SyncProfile)MemberwiseClone();
            copy.LeftSources = (LeftSources ?? new List<SourceFolder>()).Select(s => s.Clone()).ToList();
            return copy;
        }

        /// <summary>
        /// A copy with all folder paths resolved: date/time macros, environment variables and [VolumeLabel] prefixes.
        /// Runs resolve once per session so compare and execute use the same concrete folders.
        /// </summary>
        /// <exception cref="DirectoryNotFoundException">A volume label is not connected.</exception>
        public SyncProfile ResolvePaths(DateTime now)
        {
            SyncProfile copy = Clone();
            copy.LeftPath = PathMacros.Resolve(copy.LeftPath, now);
            copy.RightPath = PathMacros.Resolve(copy.RightPath, now);
            copy.BackupRoot = PathMacros.Resolve(copy.BackupRoot, now);
            foreach (SourceFolder source in copy.LeftSources)
                source.FolderPath = PathMacros.Resolve(source.FolderPath, now);
            return copy;
        }

        public BackupRetention CreateRetention()
        {
            BackupRetention retention = new BackupRetention();
            if (BackupMaxVersions > 0)
                retention.MaxVersions = BackupMaxVersions;
            if (BackupMaxAgeDays > 0)
                retention.MaxAgeDays = BackupMaxAgeDays;
            return retention;
        }

        public CompareOptions CreateCompareOptions()
        {
            CompareOptions options = new CompareOptions();
            options.Method = CompareMethod;
            options.TimeTolerance = TimeSpan.FromSeconds(TimeToleranceSeconds);
            options.IgnoreOneHourShift = IgnoreOneHourShift;
            return options;
        }

        /// <summary>Scan options for the left side (and for both sides of a classic profile).</summary>
        public ScanOptions CreateScanOptions()
        {
            ScanOptions options = new ScanOptions();
            foreach (string pattern in GlobFilter.SplitPatterns(IncludePatterns))
                options.Include.Add(pattern.Trim());
            foreach (string pattern in GlobFilter.SplitPatterns(ExcludePatterns))
                options.Exclude.Add(pattern.Trim());

            options.SkipReparsePoints = SkipReparsePoints;

            // The backup folder may lie inside a synchronized folder; it must never be synchronized itself.
            if (BackupEnabled && !string.IsNullOrWhiteSpace(BackupRoot))
                options.ExcludedFullPaths.Add(BackupRoot);

            return options;
        }

        /// <summary>
        /// Scan options for the right side. For a multi-source backup only the sub-folders named after the sources are
        /// scanned, so other content in the destination is neither compared nor deleted.
        /// </summary>
        public ScanOptions CreateRightScanOptions()
        {
            ScanOptions options = CreateScanOptions();
            if (IsMultiSource)
            {
                foreach (SourceFolder source in LeftSources)
                    options.TopLevelFolders.Add(source.Name);
            }
            return options;
        }

        /// <summary>Returns user-readable problems; an empty list means the profile can be run.</summary>
        public IList<string> Validate()
        {
            List<string> errors = new List<string>();

            if (string.IsNullOrWhiteSpace(Name))
                errors.Add("The profile needs a name.");
            if (TimeToleranceSeconds < 0 || TimeToleranceSeconds > 3600)
                errors.Add("Time tolerance must be between 0 and 3600 seconds.");
            if (ParallelCopies < 1 || ParallelCopies > 16)
                errors.Add("Parallel file copies must be between 1 and 16.");
            if (BackupMaxVersions < 0 || BackupMaxAgeDays < 0)
                errors.Add("Backup retention limits cannot be negative.");

            if (IsMultiSource)
                ValidateSources(errors);
            else
                ValidateFolderPair(errors);

            ValidateLogin("left", LeftFolderPaths().Select(Expand).ToList(), LeftUser, LeftPasswordProtected, errors);
            ValidateLogin("right", new List<string> { Expand(RightPath) }, RightUser, RightPasswordProtected, errors);

            if (BackupEnabled)
            {
                if (string.IsNullOrWhiteSpace(BackupRoot))
                    errors.Add("Backup is enabled but no backup folder is set.");
                else
                    ValidateBackupRoot(errors);
            }
            else if (UseRecycleBin)
            {
                foreach (string path in LeftFolderPaths().Concat(new[] { RightPath }))
                {
                    if (NetworkConnection.IsUncPath(Expand(path)))
                        errors.Add("The Recycle Bin is not available for network folders (" + path
                                   + "); choose a backup folder or permanent deletion.");
                }
            }

            return errors;
        }

        /// <summary>Macros and environment variables expanded for validation; volume labels stay as typed.</summary>
        private static string Expand(string path)
        {
            return PathMacros.ExpandText(path, DateTime.Now);
        }

        private void ValidateFolderPair(List<string> errors)
        {
            if (string.IsNullOrWhiteSpace(LeftPath))
                errors.Add("The left folder is empty.");
            if (string.IsNullOrWhiteSpace(RightPath))
                errors.Add("The right folder is empty.");

            if (!string.IsNullOrWhiteSpace(LeftPath) && !string.IsNullOrWhiteSpace(RightPath))
            {
                string problem = CheckNotNested(Expand(LeftPath), Expand(RightPath));
                if (problem != null)
                    errors.Add(problem);
            }
        }

        private void ValidateSources(List<string> errors)
        {
            if (Mode != SyncMode.Mirror && Mode != SyncMode.Update)
                errors.Add("Backing up several source folders needs Mirror or Update mode (the left side is the master).");

            if (string.IsNullOrWhiteSpace(RightPath))
                errors.Add("The destination folder is empty.");

            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SourceFolder source in LeftSources)
            {
                if (string.IsNullOrWhiteSpace(source.FolderPath))
                    errors.Add("A source folder path is empty.");
                if (!SourceFolder.IsValidName(source.Name))
                    errors.Add("\"" + source.Name + "\" is not a valid destination folder name (source: " + source.FolderPath + ").");
                else if (!names.Add(source.Name))
                    errors.Add("Two source folders use the destination name \"" + source.Name + "\"; give them different names.");
            }

            List<SourceFolder> usable = LeftSources.Where(s => !string.IsNullOrWhiteSpace(s.FolderPath)).ToList();
            for (int i = 0; i < usable.Count; i++)
            {
                for (int j = i + 1; j < usable.Count; j++)
                {
                    string problem = CheckNotNested(Expand(usable[i].FolderPath), Expand(usable[j].FolderPath));
                    if (problem != null)
                        errors.Add("Source folders overlap: " + usable[i].FolderPath + " and " + usable[j].FolderPath);
                }

                if (!string.IsNullOrWhiteSpace(RightPath) && CheckNotNested(Expand(usable[i].FolderPath), Expand(RightPath)) != null)
                    errors.Add("A source folder and the destination overlap: " + usable[i].FolderPath + " and " + RightPath);
            }
        }

        /// <summary>
        /// Returns a message when the folders are equal or one contains the other, otherwise null. Paths that still
        /// start with a [VolumeLabel] cannot be compared before the drive is known and are skipped.
        /// </summary>
        private static string CheckNotNested(string first, string second)
        {
            if (PathMacros.HasVolumeLabel(first) || PathMacros.HasVolumeLabel(second))
                return null;

            try
            {
                FolderScanner.ValidateRoots(first, second);
                return null;
            }
            catch (InvalidOperationException ex)
            {
                return ex.Message;
            }
            catch (ArgumentException ex)
            {
                return "Invalid folder path: " + ex.Message;
            }
            catch (NotSupportedException ex)
            {
                return "Invalid folder path: " + ex.Message;
            }
        }

        private static void ValidateLogin(string side, IEnumerable<string> paths, string user, string protectedPassword,
                                          List<string> errors)
        {
            if (string.IsNullOrWhiteSpace(user))
                return;

            if (!paths.Any(NetworkConnection.IsUncPath))
                errors.Add("The " + side + " login is only used for network paths (\\\\server\\share\\...).");
            if (string.IsNullOrEmpty(protectedPassword))
                errors.Add("The " + side + " login needs a password.");
        }

        private void ValidateBackupRoot(List<string> errors)
        {
            string backupText = Expand(BackupRoot);
            if (PathMacros.HasVolumeLabel(backupText))
                return;

            try
            {
                string backup = Path.GetFullPath(backupText).TrimEnd('\\');

                List<string> roots = LeftFolderPaths().Select(Expand).ToList();
                roots.Add(Expand(RightPath));

                foreach (string root in roots)
                {
                    if (string.IsNullOrWhiteSpace(root) || PathMacros.HasVolumeLabel(root))
                        continue;

                    string full = Path.GetFullPath(root).TrimEnd('\\');
                    bool same = string.Equals(full, backup, StringComparison.OrdinalIgnoreCase);
                    bool backupContainsRoot = full.StartsWith(backup + "\\", StringComparison.OrdinalIgnoreCase);
                    if (same || backupContainsRoot)
                    {
                        errors.Add("The backup folder must not be, or contain, a synchronized folder: " + root);
                        return;
                    }
                }
            }
            catch (ArgumentException ex)
            {
                errors.Add("Invalid backup folder: " + ex.Message);
            }
            catch (NotSupportedException ex)
            {
                errors.Add("Invalid backup folder: " + ex.Message);
            }
        }
    }
}
