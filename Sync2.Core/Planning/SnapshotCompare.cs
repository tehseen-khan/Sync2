using System;
using Sync2.Core.Comparison;
using Sync2.Core.Models;

namespace Sync2.Core.Planning
{
    internal static class SnapshotCompare
    {
        /// <summary>True when the entry differs from what the snapshot recorded for that side.</summary>
        internal static bool Changed(FileEntry entry, SnapshotEntry snap, bool leftSide, CompareOptions options)
        {
            if (entry.IsDirectory != snap.IsDirectory)
                return true;
            if (entry.IsDirectory)
                return false;

            long snapSize = leftSide ? snap.LeftSize : snap.RightSize;
            DateTime snapTime = leftSide ? snap.LeftLastWriteUtc : snap.RightLastWriteUtc;

            return entry.Size != snapSize || !TimeComparison.AreEqual(entry.LastWriteUtc, snapTime, options);
        }
    }
}
