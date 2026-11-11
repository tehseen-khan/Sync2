using System;
using System.Collections.Generic;
using Sync2.Core.Models;

namespace Sync2.Core.Scanning
{
    public enum ScanSide
    {
        Left,
        Right
    }

    public sealed class ScanProgress
    {
        public ScanProgress(ScanSide side, int itemsFound, string currentDirectory)
        {
            Side = side;
            ItemsFound = itemsFound;
            CurrentDirectory = currentDirectory;
        }

        public ScanSide Side { get; }
        public int ItemsFound { get; }
        public string CurrentDirectory { get; }
    }

    /// <summary>Everything found under one root, keyed by relative path (case-insensitive).</summary>
    public sealed class ScanResult
    {
        public ScanResult(string rootPath, IDictionary<string, FileEntry> entries, IList<string> errors)
        {
            if (rootPath == null) throw new ArgumentNullException(nameof(rootPath));
            if (entries == null) throw new ArgumentNullException(nameof(entries));

            RootPath = rootPath;

            // Avoid copying large scans when the dictionary already uses the required comparer.
            Dictionary<string, FileEntry> dict = entries as Dictionary<string, FileEntry>;
            if (dict == null || !ReferenceEquals(dict.Comparer, StringComparer.OrdinalIgnoreCase))
                dict = new Dictionary<string, FileEntry>(entries, StringComparer.OrdinalIgnoreCase);
            Entries = dict;

            Errors = new List<string>(errors ?? new List<string>()).AsReadOnly();
        }

        public string RootPath { get; }

        public IReadOnlyDictionary<string, FileEntry> Entries { get; }

        /// <summary>Folders that could not be read (access denied, network error). The scan continues past them.</summary>
        public IReadOnlyList<string> Errors { get; }
    }

    public sealed class ScanPair
    {
        public ScanPair(ScanResult left, ScanResult right)
        {
            Left = left;
            Right = right;
        }

        public ScanResult Left { get; }
        public ScanResult Right { get; }
    }
}
