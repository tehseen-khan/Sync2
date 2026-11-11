using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Sync2.Core.Models;
using Sync2.Core.Scanning;

namespace Sync2.Core.Comparison
{
    /// <summary>Progress of the content-comparison stage (the only slow part of a comparison).</summary>
    public sealed class CompareProgress
    {
        public CompareProgress(int completed, int total)
        {
            Completed = completed;
            Total = total;
        }

        public int Completed { get; }
        public int Total { get; }
    }

    /// <summary>
    /// Classifies every relative path found on either side. Output is sorted by path
    /// (case-insensitive) and contains Equal items as well, so the UI can show or hide them.
    /// </summary>
    public sealed class FolderComparer
    {
        private readonly CompareOptions _options;
        private readonly IFileContentComparer _contentComparer;

        public FolderComparer(CompareOptions options, IFileContentComparer contentComparer)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            _options = options;
            _contentComparer = contentComparer ?? new StreamContentComparer();
        }

        public IReadOnlyList<DiffItem> Compare(ScanResult left, ScanResult right,
                                               IProgress<CompareProgress> progress = null,
                                               CancellationToken cancellationToken = default(CancellationToken))
        {
            if (left == null) throw new ArgumentNullException(nameof(left));
            if (right == null) throw new ArgumentNullException(nameof(right));

            List<string> keys = new List<string>(left.Entries.Keys);
            foreach (string key in right.Entries.Keys)
            {
                if (!left.Entries.ContainsKey(key))
                    keys.Add(key);
            }
            keys.Sort(StringComparer.OrdinalIgnoreCase);

            DiffItem[] results = new DiffItem[keys.Count];
            List<int> contentCandidates = new List<int>();

            for (int i = 0; i < keys.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                left.Entries.TryGetValue(keys[i], out FileEntry leftEntry);
                right.Entries.TryGetValue(keys[i], out FileEntry rightEntry);
                string path = leftEntry != null ? leftEntry.RelativePath : rightEntry.RelativePath;

                if (NeedsContentCheck(leftEntry, rightEntry))
                    contentCandidates.Add(i);
                else
                    results[i] = ClassifyByMetadata(path, leftEntry, rightEntry);
            }

            if (contentCandidates.Count > 0)
                CompareContents(left, right, keys, results, contentCandidates, progress, cancellationToken);

            return results;
        }

        private bool NeedsContentCheck(FileEntry left, FileEntry right)
        {
            return _options.Method == CompareMethod.Content
                   && left != null && right != null
                   && !left.IsDirectory && !right.IsDirectory
                   && left.Size == right.Size;
        }

        private void CompareContents(ScanResult left, ScanResult right, List<string> keys, DiffItem[] results,
                                     List<int> candidates, IProgress<CompareProgress> progress,
                                     CancellationToken cancellationToken)
        {
            int total = candidates.Count;
            int completed = 0;

            ParallelOptions parallelOptions = new ParallelOptions();
            parallelOptions.CancellationToken = cancellationToken;
            parallelOptions.MaxDegreeOfParallelism = Math.Max(1, _options.ContentCompareParallelism);

            Parallel.ForEach(candidates, parallelOptions, index =>
            {
                FileEntry leftEntry = left.Entries[keys[index]];
                FileEntry rightEntry = right.Entries[keys[index]];
                string path = leftEntry.RelativePath;
                DiffItem item;

                try
                {
                    string leftFull = Path.Combine(left.RootPath, leftEntry.RelativePath);
                    string rightFull = Path.Combine(right.RootPath, rightEntry.RelativePath);

                    if (_contentComparer.AreEqual(leftFull, rightFull, cancellationToken))
                        item = new DiffItem(path, leftEntry, rightEntry, DiffType.Equal, null);
                    else
                        item = ClassifyByTime(path, leftEntry, rightEntry, "content differs");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    item = new DiffItem(path, leftEntry, rightEntry, DiffType.Error, ex.Message);
                }

                results[index] = item;

                int done = Interlocked.Increment(ref completed);
                if (progress != null)
                    progress.Report(new CompareProgress(done, total));
            });
        }

        private DiffItem ClassifyByMetadata(string path, FileEntry left, FileEntry right)
        {
            if (left == null)
                return new DiffItem(path, null, right, DiffType.RightOnly, null);
            if (right == null)
                return new DiffItem(path, left, null, DiffType.LeftOnly, null);

            if (left.IsDirectory != right.IsDirectory)
            {
                string note = "Type mismatch: left is a " + (left.IsDirectory ? "folder" : "file")
                              + ", right is a " + (right.IsDirectory ? "folder" : "file");
                return new DiffItem(path, left, right, DiffType.Conflict, note);
            }

            if (left.IsDirectory)
                return new DiffItem(path, left, right, DiffType.Equal, null);

            // Both are files.
            if (left.Size != right.Size)
                return ClassifyByTime(path, left, right, "size differs");

            if (TimeComparison.AreEqual(left.LastWriteUtc, right.LastWriteUtc, _options))
                return new DiffItem(path, left, right, DiffType.Equal, null);

            return ClassifyByTime(path, left, right, "modification time differs");
        }

        /// <summary>Known to differ: decide the direction from the timestamps, or report a conflict.</summary>
        private DiffItem ClassifyByTime(string path, FileEntry left, FileEntry right, string difference)
        {
            TimeSpan delta = left.LastWriteUtc - right.LastWriteUtc;

            if (delta.Duration() <= _options.TimeTolerance)
                return new DiffItem(path, left, right, DiffType.Conflict,
                                    "Same modification time but " + difference);

            return new DiffItem(path, left, right,
                                delta > TimeSpan.Zero ? DiffType.LeftNewer : DiffType.RightNewer,
                                difference);
        }
    }
}
