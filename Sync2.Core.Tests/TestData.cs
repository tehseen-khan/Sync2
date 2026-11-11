using System;
using System.Collections.Generic;
using System.IO;
using Sync2.Core.Models;
using Sync2.Core.Scanning;

namespace Sync2.Core.Tests
{
    internal static class TestData
    {
        public static readonly DateTime T0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        public static FileEntry MakeFile(string relativePath, long size, DateTime lastWriteUtc)
        {
            return new FileEntry(relativePath, false, size, lastWriteUtc, FileAttributes.Normal);
        }

        public static FileEntry MakeDir(string relativePath)
        {
            return new FileEntry(relativePath, true, 0L, T0, FileAttributes.Directory);
        }

        public static ScanResult Scan(string root, params FileEntry[] entries)
        {
            Dictionary<string, FileEntry> dict =
                new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (FileEntry entry in entries)
                dict[entry.RelativePath] = entry;
            return new ScanResult(root, dict, new List<string>());
        }
    }
}
