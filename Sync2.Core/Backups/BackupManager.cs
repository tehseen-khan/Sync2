using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Sync2.Core.Backups
{
    public enum BackupKind
    {
        /// <summary>Old version of a file that is being replaced.</summary>
        Overwritten,

        /// <summary>File removed by a sync.</summary>
        Deleted
    }

    /// <summary>Version retention for the backup folder. Both limits may be combined.</summary>
    public sealed class BackupRetention
    {
        /// <summary>Keep at most this many versions per file (>= 1).</summary>
        public int? MaxVersions { get; set; }

        /// <summary>Delete versions older than this many days (>= 1).</summary>
        public int? MaxAgeDays { get; set; }

        public bool IsActive
        {
            get { return MaxVersions.HasValue || MaxAgeDays.HasValue; }
        }
    }

    /// <summary>
    /// Moves files that are about to be overwritten or deleted into one user-defined backup root:
    /// <c>Root\Overwritten\sub\report_20261111_143005.xlsx</c> and <c>Root\Deleted\...</c>.
    /// All backups of one run share the same timestamp suffix, so a run can be found (or undone) by it.
    /// Files are moved; File.Move copies and deletes when the backup lies on another volume or share.
    /// </summary>
    public sealed class BackupManager
    {
        public const string OverwrittenFolder = "Overwritten";
        public const string DeletedFolder = "Deleted";

        private const string StampFormat = "yyyyMMdd_HHmmss";

        private static readonly Regex VersionPattern = new Regex(
            @"^(?<base>.+)_(?<stamp>\d{8}_\d{6})(?:_(?<n>\d+))?(?<ext>\.[^.]*)?$",
            RegexOptions.CultureInvariant);

        private sealed class BackupVersion
        {
            public string Path;
            public DateTime Stamp;
            public int Counter;
        }

        private readonly string _root;
        private readonly string _stamp;

        /// <param name="backupRoot">Backup folder; created on demand.</param>
        /// <param name="runTimestamp">Local time used for the suffix of every backup made by this instance.</param>
        public BackupManager(string backupRoot, DateTime runTimestamp)
        {
            if (string.IsNullOrWhiteSpace(backupRoot))
                throw new ArgumentException("Backup folder is empty.", nameof(backupRoot));

            _root = Path.GetFullPath(backupRoot);
            _stamp = runTimestamp.ToString(StampFormat, CultureInfo.InvariantCulture);
        }

        public string Root
        {
            get { return _root; }
        }

        public void EnsureRoot()
        {
            Directory.CreateDirectory(_root);
        }

        /// <summary>
        /// Moves <paramref name="sourceFullPath"/> into the backup tree, keeping <paramref name="relativePath"/>.
        /// </summary>
        /// <returns>Full path of the backup copy.</returns>
        public string BackupFile(string sourceFullPath, string relativePath, BackupKind kind)
        {
            if (sourceFullPath == null) throw new ArgumentNullException(nameof(sourceFullPath));
            if (relativePath == null) throw new ArgumentNullException(nameof(relativePath));

            string kindFolder = kind == BackupKind.Overwritten ? OverwrittenFolder : DeletedFolder;
            string relativeDirectory = Path.GetDirectoryName(relativePath) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(relativePath);
            string extension = Path.GetExtension(relativePath);

            string directory = Path.Combine(_root, kindFolder, relativeDirectory);
            Directory.CreateDirectory(directory);

            string candidate = Path.Combine(directory, name + "_" + _stamp + extension);
            int counter = 0;
            while (File.Exists(candidate))
            {
                counter++;
                candidate = Path.Combine(directory,
                    name + "_" + _stamp + "_" + counter.ToString(CultureInfo.InvariantCulture) + extension);
            }

            // A read-only flag would make the delete half of a cross-volume move fail.
            FileAttributes attributes = File.GetAttributes(sourceFullPath);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(sourceFullPath, attributes & ~FileAttributes.ReadOnly);

            File.Move(sourceFullPath, candidate);
            return candidate;
        }

        /// <summary>
        /// Deletes old backup versions according to <paramref name="retention"/> and removes folders left empty.
        /// Only files named like <c>name_yyyyMMdd_HHmmss[_n].ext</c> are considered; anything else is left alone.
        /// </summary>
        /// <param name="now">Local time used for the age limit.</param>
        /// <returns>Number of files removed.</returns>
        public int ApplyRetention(BackupRetention retention, DateTime now)
        {
            if (retention == null || !retention.IsActive)
                return 0;
            if (retention.MaxVersions.HasValue && retention.MaxVersions.Value < 1)
                throw new ArgumentOutOfRangeException(nameof(retention), "MaxVersions must be at least 1.");
            if (retention.MaxAgeDays.HasValue && retention.MaxAgeDays.Value < 1)
                throw new ArgumentOutOfRangeException(nameof(retention), "MaxAgeDays must be at least 1.");

            int removed = 0;
            foreach (string kindFolder in new[] { OverwrittenFolder, DeletedFolder })
            {
                string top = Path.Combine(_root, kindFolder);
                if (Directory.Exists(top))
                    removed += CleanTree(top, retention, now);
            }
            return removed;
        }

        private static int CleanTree(string top, BackupRetention retention, DateTime now)
        {
            Dictionary<string, List<BackupVersion>> groups =
                new Dictionary<string, List<BackupVersion>>(StringComparer.OrdinalIgnoreCase);

            foreach (string file in Directory.EnumerateFiles(top, "*", SearchOption.AllDirectories))
            {
                Match match = VersionPattern.Match(Path.GetFileName(file));
                if (!match.Success)
                    continue;

                DateTime stamp;
                if (!DateTime.TryParseExact(match.Groups["stamp"].Value, StampFormat,
                                            CultureInfo.InvariantCulture, DateTimeStyles.None, out stamp))
                    continue;

                int counter = 0;
                if (match.Groups["n"].Success)
                    int.TryParse(match.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out counter);

                string key = Path.GetDirectoryName(file) + "|" + match.Groups["base"].Value + "|" + match.Groups["ext"].Value;
                List<BackupVersion> list;
                if (!groups.TryGetValue(key, out list))
                {
                    list = new List<BackupVersion>();
                    groups[key] = list;
                }
                list.Add(new BackupVersion { Path = file, Stamp = stamp, Counter = counter });
            }

            int removed = 0;
            foreach (List<BackupVersion> versions in groups.Values)
            {
                List<BackupVersion> remaining = new List<BackupVersion>();
                foreach (BackupVersion version in versions)
                {
                    bool tooOld = retention.MaxAgeDays.HasValue
                                  && version.Stamp < now.AddDays(-retention.MaxAgeDays.Value);
                    if (tooOld && TryDelete(version.Path))
                        removed++;
                    else
                        remaining.Add(version);
                }

                if (retention.MaxVersions.HasValue && remaining.Count > retention.MaxVersions.Value)
                {
                    List<BackupVersion> newestFirst = remaining
                        .OrderByDescending(v => v.Stamp)
                        .ThenByDescending(v => v.Counter)
                        .ToList();
                    for (int i = retention.MaxVersions.Value; i < newestFirst.Count; i++)
                    {
                        if (TryDelete(newestFirst[i].Path))
                            removed++;
                    }
                }
            }

            RemoveEmptyDirectories(top, true);
            return removed;
        }

        private static bool TryDelete(string path)
        {
            try
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static void RemoveEmptyDirectories(string directory, bool isTop)
        {
            foreach (string sub in Directory.EnumerateDirectories(directory).ToList())
                RemoveEmptyDirectories(sub, false);

            if (isTop)
                return;

            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                    Directory.Delete(directory);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
