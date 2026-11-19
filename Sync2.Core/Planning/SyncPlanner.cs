using System;
using System.Collections.Generic;
using System.Linq;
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
        /// <param name="snapshot">Last successful sync state; used by Update and both two-way modes (null = first sync).</param>
        public SyncPlan CreatePlan(IEnumerable<DiffItem> diffs, SyncMode mode, SyncSnapshot snapshot)
        {
            return CreatePlan(diffs, mode, snapshot, null);
        }

        /// <param name="moves">When enabled, moved and renamed files/folders become move actions instead of copy + delete.</param>
        public SyncPlan CreatePlan(IEnumerable<DiffItem> diffs, SyncMode mode, SyncSnapshot snapshot,
                                   MoveDetectionOptions moves)
        {
            if (diffs == null) throw new ArgumentNullException(nameof(diffs));

            List<DiffItem> diffList = diffs as List<DiffItem> ?? diffs.ToList();
            List<SyncAction> actions = new List<SyncAction>();

            foreach (DiffItem diff in diffList)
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
                        actions.Add(PlanUpdate(diff, snapshot));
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

            HashSet<string> merged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (moves != null && moves.Enabled)
            {
                IReadOnlyList<DetectedMove> detected = new MoveDetector(_options).Detect(diffList, mode, snapshot, moves);
                if (detected.Count > 0)
                    actions = ApplyMoves(actions, detected, merged);
            }

            if (mode == SyncMode.TwoWay)
                ProtectNonEmptyDirectories(actions);

            return new SyncPlan(mode, actions, merged);
        }

        /// <summary>
        /// Replaces the actions of moved items by one move action each. The action at the new path becomes the move;
        /// the old path (and everything inside a moved folder) has no action of its own any more.
        /// </summary>
        private static List<SyncAction> ApplyMoves(List<SyncAction> actions, IReadOnlyList<DetectedMove> moves,
                                                   HashSet<string> merged)
        {
            Dictionary<string, SyncAction> moveByPath = new Dictionary<string, SyncAction>(StringComparer.OrdinalIgnoreCase);
            foreach (DetectedMove move in moves)
            {
                string reason = "Moved from " + move.From.RelativePath
                                + (move.Members.Count > 0 ? " (" + CountFiles(move) + " files)" : string.Empty);
                moveByPath[move.To.RelativePath] = new SyncAction(move.To, move.Type, true, false, reason, move.From, move.Members);

                foreach (string path in move.ConsumedPaths)
                    merged.Add(path);
            }

            List<SyncAction> result = new List<SyncAction>(actions.Count);
            foreach (SyncAction action in actions)
            {
                SyncAction move;
                if (moveByPath.TryGetValue(action.RelativePath, out move))
                    result.Add(move);
                else if (!merged.Contains(action.RelativePath))
                    result.Add(action);
            }
            return result;
        }

        private static int CountFiles(DetectedMove move)
        {
            return move.Members.Count(m => !m.To.IsDirectory);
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

        /// <summary>
        /// Update: changes on the left (new files, edits) flow to the right; the right is never deleted from.
        /// With a last-sync snapshot the decisions are based on what changed since then, so a file you removed from the
        /// backup is not copied again and a deletion on the left is not propagated. Without a snapshot the current
        /// state decides (new and newer left files are copied).
        /// </summary>
        private SyncAction PlanUpdate(DiffItem d, SyncSnapshot snapshot)
        {
            SnapshotEntry snap = null;
            if (snapshot != null)
                snapshot.TryGetEntry(d.RelativePath, out snap);

            switch (d.Type)
            {
                case DiffType.LeftOnly:
                    if (snap == null)
                        return Copy(d, true, true, false, "Only on left");
                    if (!SnapshotCompare.Changed(d.Left, snap, true, _options))
                        return Skip(d, false, "Removed from the right since the last sync; not copied again");
                    return Copy(d, true, false, true, "Changed on left but removed from the right");

                case DiffType.RightOnly:
                    return Skip(d, false, snap == null
                        ? "Only on right (update mode never deletes)"
                        : "Removed on the left since the last sync (update mode never deletes)");

                case DiffType.LeftNewer:
                case DiffType.RightNewer:
                    if (snap != null)
                    {
                        bool leftChanged = SnapshotCompare.Changed(d.Left, snap, true, _options);
                        bool rightChanged = SnapshotCompare.Changed(d.Right, snap, false, _options);

                        if (leftChanged && rightChanged)
                            return Skip(d, true, "Changed on both sides since the last sync");
                        if (leftChanged)
                            return Copy(d, true, true, false, "Changed on left");
                        if (rightChanged)
                            return Skip(d, false, "Changed on the right only (kept)");
                        // Neither side matches a change against the snapshot: it is stale, use the timestamps.
                    }
                    return d.Type == DiffType.LeftNewer
                        ? Copy(d, true, true, false, "Left is newer")
                        : Skip(d, false, "Right is newer (kept)");

                default:
                    return Skip(d, true, d.Note ?? "Conflict");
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
                    if (!SnapshotCompare.Changed(d.Left, snap, true, _options))
                        return Delete(d, true, true, false, "Deleted on right since last sync");
                    return Copy(d, true, false, true, "Changed on left but deleted on right");

                case DiffType.RightOnly:
                    if (snap == null)
                        return Copy(d, false, true, false, "New on right");
                    if (!SnapshotCompare.Changed(d.Right, snap, false, _options))
                        return Delete(d, false, true, false, "Deleted on left since last sync");
                    return Copy(d, false, false, true, "Changed on right but deleted on left");

                case DiffType.LeftNewer:
                case DiffType.RightNewer:
                    if (snap != null)
                    {
                        bool leftChanged = SnapshotCompare.Changed(d.Left, snap, true, _options);
                        bool rightChanged = SnapshotCompare.Changed(d.Right, snap, false, _options);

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

        /// <summary>
        /// A folder deleted on one side must not be deleted on the other when it still holds new or changed items
        /// there (those are being copied away or await a decision). Such folder deletions are downgraded to
        /// "no action"; the folder is recreated implicitly by the copies.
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
