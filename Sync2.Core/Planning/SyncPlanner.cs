using System;
using System.Collections.Generic;
using Sync2.Core.Comparison;
using Sync2.Core.Models;

namespace Sync2.Core.Planning
{
    /// <summary>
    /// Turns a comparison result into a reviewable <see cref="SyncPlan"/>. Nothing is executed here.
    /// Rule of thumb: anything the planner is not sure about is planned but left unauthorized.
    /// </summary>
    public sealed class SyncPlanner
    {
        private readonly CompareOptions _options;

        public SyncPlanner(CompareOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        /// <param name="diffs">Output of <see cref="FolderComparer"/>.</param>
        /// <param name="mode">Sync mode.</param>
        /// <param name="snapshot">Last successful sync state; used by two-way mode only (null = first sync).</param>
        public SyncPlan CreatePlan(IEnumerable<DiffItem> diffs, SyncMode mode, SyncSnapshot snapshot)
        {
            if (diffs == null) throw new ArgumentNullException(nameof(diffs));

            List<SyncAction> actions = new List<SyncAction>();

            foreach (DiffItem diff in diffs)
            {
                if (diff.Type == DiffType.Equal)
                    continue;

                if (diff.Type == DiffType.Error)
                {
                    actions.Add(Skip(diff, false, "Comparison failed: " + diff.Note));
                    continue;
                }

                switch (mode)
                {
                    case SyncMode.Mirror:
                        actions.Add(PlanMirror(diff));
                        break;
                    case SyncMode.Update:
                        actions.Add(PlanUpdate(diff));
                        break;
                    case SyncMode.TwoWay:
                        actions.Add(PlanTwoWay(diff, snapshot));
                        break;
                    case SyncMode.TwoWayNoDelete:
                        actions.Add(PlanTwoWayNoDelete(diff, snapshot));
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(mode));
                }
            }

            if (mode == SyncMode.TwoWay)
                ProtectNonEmptyDirectories(actions);

            return new SyncPlan(mode, actions);
        }

        private static SyncAction PlanMirror(DiffItem d)
        {
            switch (d.Type)
            {
                case DiffType.LeftOnly:
                    return Copy(d, true, true, false, "Only on left");
                case DiffType.RightOnly:
                    return Delete(d, false, true, false, "Not on left (mirror removes it)");
                case DiffType.LeftNewer:
                    return Copy(d, true, true, false, "Left is newer");
                case DiffType.RightNewer:
                    return Copy(d, true, true, false, "Right is newer but will be overwritten by left (mirror)");
                default:
                    return Copy(d, true, false, true, d.Note ?? "Conflict");
            }
        }

        private static SyncAction PlanUpdate(DiffItem d)
        {
            switch (d.Type)
            {
                case DiffType.LeftOnly:
                    return Copy(d, true, true, false, "Only on left");
                case DiffType.LeftNewer:
                    return Copy(d, true, true, false, "Left is newer");
                case DiffType.RightOnly:
                    return Skip(d, false, "Only on right (update mode never deletes)");
                case DiffType.RightNewer:
                    return Skip(d, false, "Right is newer (kept)");
                default:
                    return Skip(d, true, d.Note ?? "Conflict");
            }
        }

        /// <summary>
        /// Union merge: whatever exists on only one side is copied to the other, regardless of the snapshot.
        /// Items that exist on both sides but differ are decided exactly as in two-way mode.
        /// </summary>
        private SyncAction PlanTwoWayNoDelete(DiffItem d, SyncSnapshot snapshot)
        {
            switch (d.Type)
            {
                case DiffType.LeftOnly:
                    return Copy(d, true, true, false, "Only on left (copied to right; this mode never deletes)");
                case DiffType.RightOnly:
                    return Copy(d, false, true, false, "Only on right (copied to left; this mode never deletes)");
                default:
                    return PlanTwoWay(d, snapshot);
            }
        }

        private SyncAction PlanTwoWay(DiffItem d, SyncSnapshot snapshot)
        {
            SnapshotEntry snap = null;
            if (snapshot != null)
                snapshot.TryGetEntry(d.RelativePath, out snap);

            switch (d.Type)
            {
                case DiffType.LeftOnly:
                    if (snap == null)
                        return Copy(d, true, true, false, "New on left");
                    if (!ChangedSinceSnapshot(d.Left, snap, true))
                        return Delete(d, true, true, false, "Deleted on right since last sync");
                    return Copy(d, true, false, true, "Changed on left but deleted on right");

                case DiffType.RightOnly:
                    if (snap == null)
                        return Copy(d, false, true, false, "New on right");
                    if (!ChangedSinceSnapshot(d.Right, snap, false))
                        return Delete(d, false, true, false, "Deleted on left since last sync");
                    return Copy(d, false, false, true, "Changed on right but deleted on left");

                case DiffType.LeftNewer:
                case DiffType.RightNewer:
                    if (snap != null)
                    {
                        bool leftChanged = ChangedSinceSnapshot(d.Left, snap, true);
                        bool rightChanged = ChangedSinceSnapshot(d.Right, snap, false);

                        if (leftChanged && rightChanged)
                            return Skip(d, true, "Changed on both sides since last sync");
                        if (leftChanged)
                            return Copy(d, true, true, false, "Changed on left");
                        if (rightChanged)
                            return Copy(d, false, true, false, "Changed on right");
                        // Neither side matches a change against the snapshot: snapshot is stale, use timestamps.
                    }
                    return d.Type == DiffType.LeftNewer
                        ? Copy(d, true, true, false, "Left is newer")
                        : Copy(d, false, true, false, "Right is newer");

                default:
                    return Skip(d, true, d.Note ?? "Conflict");
            }
        }

        private bool ChangedSinceSnapshot(FileEntry entry, SnapshotEntry snap, bool leftSide)
        {
            if (entry.IsDirectory != snap.IsDirectory)
                return true;
            if (entry.IsDirectory)
                return false;

            long snapSize = leftSide ? snap.LeftSize : snap.RightSize;
            DateTime snapTime = leftSide ? snap.LeftLastWriteUtc : snap.RightLastWriteUtc;

            return entry.Size != snapSize || !TimeComparison.AreEqual(entry.LastWriteUtc, snapTime, _options);
        }

        /// <summary>
        /// A folder deleted on one side must not be deleted on the other when it still holds new or
        /// changed items there (those are being copied away or await a decision). Such folder deletions
        /// are downgraded to "no action"; the folder is recreated implicitly by the copies.
        /// Deepest folders are handled first so the protection bubbles up through parent folders.
        /// </summary>
        private static void ProtectNonEmptyDirectories(List<SyncAction> actions)
        {
            HashSet<string> keptOnLeft = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> keptOnRight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<SyncAction> directoryDeletions = new List<SyncAction>();

            foreach (SyncAction action in actions)
            {
                if (action.IsDeletion && action.IsDirectory)
                    directoryDeletions.Add(action);

                if (action.Item.Left != null && action.Type != SyncActionType.DeleteLeft)
                    AddAncestors(keptOnLeft, action.RelativePath);
                if (action.Item.Right != null && action.Type != SyncActionType.DeleteRight)
                    AddAncestors(keptOnRight, action.RelativePath);
            }

            directoryDeletions.Sort((x, y) =>
                CountSeparators(y.RelativePath).CompareTo(CountSeparators(x.RelativePath)));

            foreach (SyncAction deletion in directoryDeletions)
            {
                HashSet<string> kept = deletion.Type == SyncActionType.DeleteLeft ? keptOnLeft : keptOnRight;
                if (!kept.Contains(deletion.RelativePath))
                    continue;

                deletion.ForceSkip("Folder kept: it still contains new or changed items");
                AddAncestors(kept, deletion.RelativePath);
            }
        }

        private static void AddAncestors(HashSet<string> set, string relativePath)
        {
            int index = relativePath.IndexOf('\\');
            while (index >= 0)
            {
                set.Add(relativePath.Substring(0, index));
                index = relativePath.IndexOf('\\', index + 1);
            }
        }

        private static int CountSeparators(string path)
        {
            int count = 0;
            foreach (char c in path)
            {
                if (c == '\\')
                    count++;
            }
            return count;
        }

        private static SyncAction Copy(DiffItem d, bool leftToRight, bool authorized, bool conflict, string reason)
        {
            SyncActionType type = leftToRight ? SyncActionType.CopyLeftToRight : SyncActionType.CopyRightToLeft;
            return new SyncAction(d, type, authorized, conflict, reason);
        }

        private static SyncAction Delete(DiffItem d, bool deleteLeft, bool authorized, bool conflict, string reason)
        {
            SyncActionType type = deleteLeft ? SyncActionType.DeleteLeft : SyncActionType.DeleteRight;
            return new SyncAction(d, type, authorized, conflict, reason);
        }

        private static SyncAction Skip(DiffItem d, bool conflict, string reason)
        {
            return new SyncAction(d, SyncActionType.None, false, conflict, reason);
        }
    }
}
