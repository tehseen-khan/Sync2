using System;
using System.Collections.Generic;

namespace Sync2.Core.Models
{
    /// <summary>
    /// State of one path at the end of the last successful sync. Each side is stored separately because
    /// file systems differ in timestamp resolution.
    /// </summary>
    public sealed class SnapshotEntry
    {
        public SnapshotEntry(bool isDirectory, long leftSize, DateTime leftLastWriteUtc,
                             long rightSize, DateTime rightLastWriteUtc)
        {
            IsDirectory = isDirectory;
            LeftSize = leftSize;
            LeftLastWriteUtc = leftLastWriteUtc;
            RightSize = rightSize;
            RightLastWriteUtc = rightLastWriteUtc;
        }

        public bool IsDirectory { get; }
        public long LeftSize { get; }
        public DateTime LeftLastWriteUtc { get; }
        public long RightSize { get; }
        public DateTime RightLastWriteUtc { get; }
    }

    /// <summary>
    /// Snapshot of both sides after the last successful sync. Required by two-way mode to tell
    /// "new on left" from "deleted on right".
    /// </summary>
    public sealed class SyncSnapshot
    {
        public SyncSnapshot()
        {
            Entries = new Dictionary<string, SnapshotEntry>(StringComparer.OrdinalIgnoreCase);
            CreatedUtc = DateTime.UtcNow;
        }

        public Dictionary<string, SnapshotEntry> Entries { get; }

        public DateTime CreatedUtc { get; set; }

        public bool TryGetEntry(string relativePath, out SnapshotEntry entry)
        {
            return Entries.TryGetValue(relativePath, out entry);
        }
    }
}
