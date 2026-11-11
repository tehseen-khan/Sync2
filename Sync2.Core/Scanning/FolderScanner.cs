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

            DirectoryInfo rootInfo = new DirectoryInfo(rootPath);
            if (!rootInfo.Exists)
                throw new DirectoryNotFoundException("Folder not found or not reachable: " + rootPath);

            string rootPrefix = rootInfo.FullName;
            if (!rootPrefix.EndsWith("\\", StringComparison.Ordinal))
                rootPrefix += "\\";

            Dictionary<string, FileEntry> entries =
                new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
            List<string> errors = new List<string>();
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
                        ProcessEntry(info, rootPrefix, entries, pending);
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

            return new ScanResult(rootInfo.FullName, entries, errors);
        }

        private void ProcessEntry(FileSystemInfo info, string rootPrefix,
                                  Dictionary<string, FileEntry> entries, Stack<DirectoryInfo> pending)
        {
            FileAttributes attributes = info.Attributes;
            bool isDirectory = (attributes & FileAttributes.Directory) != 0;
            bool isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;

            if (isReparsePoint && _options.SkipReparsePoints)
                return;

            string relativePath = info.FullName.Substring(rootPrefix.Length);

            if (isDirectory)
            {
                if (IsExcludedFullPath(info.FullName) || _filter.IsExcluded(relativePath, true))
                    return;

                entries[relativePath] = new FileEntry(
                    relativePath, true, 0L, info.LastWriteTimeUtc, attributes);
                pending.Push((DirectoryInfo)info);
            }
            else
            {
                if (relativePath.EndsWith(TempFileExtension, StringComparison.OrdinalIgnoreCase))
                    return;
                if (!_filter.IsFileIncluded(relativePath))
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
