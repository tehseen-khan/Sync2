using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Sync2.Core.Models;

namespace Sync2.Core.Scanning
{
    /// <summary>
    /// Enumerates a folder tree (local or UNC) into a relative-path to <see cref="FileEntry"/> map.
    /// Uses FileSystemInfo enumeration, which returns size, timestamp and attributes from the directory
    /// listing itself and avoids one extra network round trip per file.
    /// </summary>
    public sealed class FolderScanner
    {
        /// <summary>Extension of the temporary files the executor writes before renaming; never scanned.</summary>
        public const string TempFileExtension = ".sync2tmp";

        private readonly ScanOptions _options;
        private readonly GlobFilter _filter;
        private readonly List<string> _excludedFullPaths;
        private readonly HashSet<string> _topLevelFolders;

        public FolderScanner(ScanOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            _options = options;
            _filter = new GlobFilter(options.Include, options.Exclude);

            _excludedFullPaths = new List<string>();
            foreach (string path in options.ExcludedFullPaths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                    _excludedFullPaths.Add(Path.GetFullPath(path).TrimEnd('\\'));
            }

            if (options.TopLevelFolders.Count > 0)
                _topLevelFolders = new HashSet<string>(options.TopLevelFolders, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Throws when both roots are the same folder or one lies inside the other (that would sync a
        /// folder with itself and could recurse forever). Cannot detect two different paths that point to
        /// the same physical share (mapped drive vs UNC).
        /// </summary>
        public static void ValidateRoots(string leftRoot, string rightRoot)
        {
            if (string.IsNullOrWhiteSpace(leftRoot)) throw new ArgumentException("Left folder is empty.", nameof(leftRoot));
            if (string.IsNullOrWhiteSpace(rightRoot)) throw new ArgumentException("Right folder is empty.", nameof(rightRoot));

            string left = Path.GetFullPath(leftRoot).TrimEnd('\\');
            string right = Path.GetFullPath(rightRoot).TrimEnd('\\');

            bool same = string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
            bool leftInRight = left.StartsWith(right + "\\", StringComparison.OrdinalIgnoreCase);
            bool rightInLeft = right.StartsWith(left + "\\", StringComparison.OrdinalIgnoreCase);

            if (same || leftInRight || rightInLeft)
                throw new InvalidOperationException(
                    "The two folders must be different and neither may contain the other.");
        }

        /// <summary>Scans both sides in parallel (one task per side; each side is walked sequentially).</summary>
        public async Task<ScanPair> ScanBothAsync(string leftRoot, string rightRoot,
                                                  IProgress<ScanProgress> progress,
                                                  CancellationToken cancellationToken)
        {
            ValidateRoots(leftRoot, rightRoot);

            Task<ScanResult> leftTask = Task.Run(
                () => Scan(leftRoot, ScanSide.Left, progress, cancellationToken), cancellationToken);
            Task<ScanResult> rightTask = Task.Run(
                () => Scan(rightRoot, ScanSide.Right, progress, cancellationToken), cancellationToken);

            await Task.WhenAll(leftTask, rightTask).ConfigureAwait(false);
            return new ScanPair(leftTask.Result, rightTask.Result);
        }

        /// <summary>Scans one root synchronously.</summary>
        /// <exception cref="DirectoryNotFoundException">Root missing or unreachable.</exception>
        public ScanResult Scan(string rootPath, ScanSide side, IProgress<ScanProgress> progress,
                               CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
                throw new ArgumentException("Root path is empty.", nameof(rootPath));

            Dictionary<string, FileEntry> entries =
                new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
            List<string> errors = new List<string>();

            string fullRoot = ScanRoot(rootPath, string.Empty, side, progress, cancellationToken, entries, errors);
            return new ScanResult(fullRoot, entries, errors);
        }

        /// <summary>
        /// Scans several source folders into one result. Every path is prefixed with the source's
        /// <see cref="SourceFolder.Name"/> (plus an entry for that folder itself), so the result looks like a single
        /// tree with one top-level folder per source. Filters apply relative to each source, not to the prefixed path.
        /// </summary>
        /// <exception cref="DirectoryNotFoundException">Any source is missing or unreachable: the whole scan fails,
        /// so a disconnected source can never look like "everything was deleted".</exception>
        public ScanResult ScanSources(IReadOnlyList<SourceFolder> sources, ScanSide side,
                                      IProgress<ScanProgress> progress, CancellationToken cancellationToken)
        {
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (sources.Count == 0) throw new ArgumentException("At least one source folder is required.", nameof(sources));

            Dictionary<string, FileEntry> entries =
                new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
            List<string> errors = new List<string>();
            List<SourceFolder> resolved = new List<SourceFolder>();

            foreach (SourceFolder source in sources)
            {
                if (!SourceFolder.IsValidName(source.Name))
                    throw new ArgumentException("Invalid source name: \"" + source.Name + "\".", nameof(sources));

                string fullRoot = ScanRoot(source.FolderPath, source.Name, side, progress, cancellationToken, entries, errors);
                resolved.Add(new SourceFolder(fullRoot, source.Name));
            }

            return new ScanResult(RootSet.Multi(resolved), entries, errors);
        }

        private string ScanRoot(string rootPath, string namePrefix, ScanSide side, IProgress<ScanProgress> progress,
                                CancellationToken cancellationToken, Dictionary<string, FileEntry> entries,
                                List<string> errors)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
                throw new ArgumentException("A folder path is empty.", nameof(rootPath));

            DirectoryInfo rootInfo = new DirectoryInfo(rootPath);
            if (!rootInfo.Exists)
                throw new DirectoryNotFoundException("Folder not found or not reachable: " + rootPath);

            string rootPrefix = rootInfo.FullName;
            if (!rootPrefix.EndsWith("\\", StringComparison.Ordinal))
                rootPrefix += "\\";

            string keyPrefix = namePrefix.Length == 0 ? string.Empty : namePrefix + "\\";
            if (namePrefix.Length > 0)
                entries[namePrefix] = new FileEntry(namePrefix, true, 0L, rootInfo.LastWriteTimeUtc, FileAttributes.Directory);

            Stack<DirectoryInfo> pending = new Stack<DirectoryInfo>();
            pending.Push(rootInfo);

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DirectoryInfo directory = pending.Pop();

                if (progress != null)
                    progress.Report(new ScanProgress(side, entries.Count, directory.FullName));

                try
                {
                    foreach (FileSystemInfo info in directory.EnumerateFileSystemInfos())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        ProcessEntry(info, rootPrefix, keyPrefix, entries, pending);
                    }
                }
                catch (UnauthorizedAccessException ex)
                {
                    errors.Add(directory.FullName + ": " + ex.Message);
                }
                catch (IOException ex)
                {
                    errors.Add(directory.FullName + ": " + ex.Message);
                }
            }

            return rootInfo.FullName;
        }

        private void ProcessEntry(FileSystemInfo info, string rootPrefix, string keyPrefix,
                                  Dictionary<string, FileEntry> entries, Stack<DirectoryInfo> pending)
        {
            FileAttributes attributes = info.Attributes;
            bool isDirectory = (attributes & FileAttributes.Directory) != 0;
            bool isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;

            if (isReparsePoint && _options.SkipReparsePoints)
                return;

            // Path relative to the scanned folder; filters and the top-level restriction work on this,
            // the dictionary key additionally carries the source-name prefix of a multi-source scan.
            string inSource = info.FullName.Substring(rootPrefix.Length);
            string relativePath = keyPrefix + inSource;

            if (_topLevelFolders != null && inSource.IndexOf('\\') < 0
                && (!isDirectory || !_topLevelFolders.Contains(inSource)))
                return;

            if (isDirectory)
            {
                if (IsExcludedFullPath(info.FullName) || _filter.IsExcluded(inSource, true))
                    return;

                entries[relativePath] = new FileEntry(
                    relativePath, true, 0L, info.LastWriteTimeUtc, attributes);
                pending.Push((DirectoryInfo)info);
            }
            else
            {
                if (inSource.EndsWith(TempFileExtension, StringComparison.OrdinalIgnoreCase))
                    return;
                if (!_filter.IsFileIncluded(inSource))
                    return;

                FileInfo fileInfo = (FileInfo)info;
                entries[relativePath] = new FileEntry(
                    relativePath, false, fileInfo.Length, fileInfo.LastWriteTimeUtc, attributes);
            }
        }

        private bool IsExcludedFullPath(string fullPath)
        {
            foreach (string excluded in _excludedFullPaths)
            {
                if (string.Equals(fullPath, excluded, StringComparison.OrdinalIgnoreCase) ||
                    fullPath.StartsWith(excluded + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }
}
