using System;
using System.Collections.Generic;
using System.IO;
using Sync2.Core.Backups;
using Sync2.Core.Comparison;
using Sync2.Core.Models;
using Sync2.Core.Network;
using Sync2.Core.Scanning;

namespace Sync2.Core.Profiles
{
    /// <summary>Everything needed to run one folder pair: paths, mode, comparison, filters and backup settings.</summary>
    public sealed class SyncProfile
    {
        public SyncProfile()
        {
            Id = Guid.NewGuid().ToString("N");
            Name = string.Empty;
            LeftPath = string.Empty;
            RightPath = string.Empty;
            Mode = SyncMode.Mirror;
            CompareMethod = CompareMethod.TimeAndSize;
            TimeToleranceSeconds = 2;
            IgnoreOneHourShift = true;
            SkipReparsePoints = true;
            IncludePatterns = string.Empty;
            ExcludePatterns = string.Empty;
            BackupEnabled = true;
            BackupRoot = string.Empty;
            LeftUser = string.Empty;
            LeftPasswordProtected = string.Empty;
            RightUser = string.Empty;
            RightPasswordProtected = string.Empty;
        }

        /// <summary>Stable identifier (also the name of the profile's snapshot file).</summary>
        public string Id { get; set; }

        public string Name { get; set; }
        public string LeftPath { get; set; }
        public string RightPath { get; set; }
        public SyncMode Mode { get; set; }
        public CompareMethod CompareMethod { get; set; }
        public int TimeToleranceSeconds { get; set; }
        public bool IgnoreOneHourShift { get; set; }
        public bool SkipReparsePoints { get; set; }

        /// <summary>Glob patterns separated by ';' or new lines. Empty = all files.</summary>
        public string IncludePatterns { get; set; }

        public string ExcludePatterns { get; set; }

        public bool BackupEnabled { get; set; }
        public string BackupRoot { get; set; }

        /// <summary>Optional login for a network share on the left side (DOMAIN\user). Used for UNC paths only.</summary>
        public string LeftUser { get; set; }

        /// <summary>Password for <see cref="LeftUser"/>, DPAPI-encrypted (see <see cref="CredentialProtector"/>).</summary>
        public string LeftPasswordProtected { get; set; }

        public string RightUser { get; set; }
        public string RightPasswordProtected { get; set; }

        /// <summary>Keep at most this many backup versions per file; 0 = unlimited.</summary>
        public int BackupMaxVersions { get; set; }

        /// <summary>Delete backup versions older than this many days; 0 = never.</summary>
        public int BackupMaxAgeDays { get; set; }

        public SyncProfile Clone()
        {
            return (SyncProfile)MemberwiseClone();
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

        /// <summary>Returns user-readable problems; an empty list means the profile can be run.</summary>
        public IList<string> Validate()
        {
            List<string> errors = new List<string>();

            if (string.IsNullOrWhiteSpace(Name))
                errors.Add("The profile needs a name.");
            if (string.IsNullOrWhiteSpace(LeftPath))
                errors.Add("The left folder is empty.");
            if (string.IsNullOrWhiteSpace(RightPath))
                errors.Add("The right folder is empty.");
            if (TimeToleranceSeconds < 0 || TimeToleranceSeconds > 3600)
                errors.Add("Time tolerance must be between 0 and 3600 seconds.");
            if (BackupMaxVersions < 0 || BackupMaxAgeDays < 0)
                errors.Add("Backup retention limits cannot be negative.");

            if (!string.IsNullOrWhiteSpace(LeftPath) && !string.IsNullOrWhiteSpace(RightPath))
            {
                try
                {
                    FolderScanner.ValidateRoots(LeftPath, RightPath);
                }
                catch (InvalidOperationException ex)
                {
                    errors.Add(ex.Message);
                }
                catch (ArgumentException ex)
                {
                    errors.Add("Invalid folder path: " + ex.Message);
                }
                catch (NotSupportedException ex)
                {
                    errors.Add("Invalid folder path: " + ex.Message);
                }
            }

            ValidateLogin("left", LeftPath, LeftUser, LeftPasswordProtected, errors);
            ValidateLogin("right", RightPath, RightUser, RightPasswordProtected, errors);

            if (BackupEnabled)
            {
                if (string.IsNullOrWhiteSpace(BackupRoot))
                {
                    errors.Add("Backup is enabled but no backup folder is set.");
                }
                else
                {
                    ValidateBackupRoot(errors);
                }
            }

            return errors;
        }

        private static void ValidateLogin(string side, string path, string user, string protectedPassword,
                                          List<string> errors)
        {
            if (string.IsNullOrWhiteSpace(user))
                return;

            if (!NetworkConnection.IsUncPath(path))
                errors.Add("The " + side + " login is only used for network paths (\\\\server\\share\\...).");
            if (string.IsNullOrEmpty(protectedPassword))
                errors.Add("The " + side + " login needs a password.");
        }

        private void ValidateBackupRoot(List<string> errors)
        {
            try
            {
                string backup = Path.GetFullPath(BackupRoot).TrimEnd('\\');
                foreach (string root in new[] { LeftPath, RightPath })
                {
                    if (string.IsNullOrWhiteSpace(root))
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
