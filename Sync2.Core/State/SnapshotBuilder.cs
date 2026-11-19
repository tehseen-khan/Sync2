using System;
using System.Collections.Generic;
using Sync2.Core.Execution;
using Sync2.Core.Models;

namespace Sync2.Core.State
{
    /// <summary>
    /// Builds the snapshot to store after a run, without rescanning, from the comparison and the execution report.
    /// <list type="bullet">
    /// <item>Items that were equal are recorded with their current state on both sides.</item>
    /// <item>Items that were copied successfully are recorded with the size/time read back from the destination.</item>
    /// <item>Items that were deleted successfully are removed.</item>
    /// <item>Anything unresolved (unauthorized, skipped, failed) keeps its previous entry, so e.g. a declined
    /// deletion is proposed again next time instead of turning into "new file on the other side".</item>
    /// <item>Paths no longer present on either side are dropped.</item>
    /// </list>
    /// </summary>
    public static class SnapshotBuilder
    {
        public static SyncSnapshot Build(SyncSnapshot previous, IEnumerable<DiffItem> diffs, ExecutionReport report)
        {
            if (diffs == null) throw new ArgumentNullException(nameof(diffs));

            SyncSnapshot result = new SyncSnapshot();

            foreach (DiffItem diff in diffs)
            {
                if (diff.Type == DiffType.Equal)
                {
                    result.Entries[diff.RelativePath] = new SnapshotEntry(
                        diff.Left.IsDirectory,
                        diff.Left.Size, diff.Left.LastWriteUtc,
                        diff.Right.Size, diff.Right.LastWriteUtc);
                    continue;
                }

                SnapshotEntry old;
                if (previous != null && previous.TryGetEntry(diff.RelativePath, out old))
                    result.Entries[diff.RelativePath] = old;
            }

            if (report == null || report.DryRun)
                return result;

            foreach (ActionResult item in report.Results)
            {
                if (item.Status != ActionStatus.Succeeded)
                    continue;

                SyncAction action = item.Action;
                switch (action.Type)
                {
                    case SyncActionType.CopyLeftToRight:
                        result.Entries[action.RelativePath] = new SnapshotEntry(
                            action.Source.IsDirectory,
                            action.Source.Size, action.Source.LastWriteUtc,
                            item.TargetSize, item.TargetLastWriteUtc);
                        break;
                    case SyncActionType.CopyRightToLeft:
                        result.Entries[action.RelativePath] = new SnapshotEntry(
                            action.Source.IsDirectory,
                            item.TargetSize, item.TargetLastWriteUtc,
                            action.Source.Size, action.Source.LastWriteUtc);
                        break;
                    case SyncActionType.MoveOnLeft:
                    case SyncActionType.MoveOnRight:
                        ApplyMove(result, action);
                        break;
                    case SyncActionType.DeleteLeft:
                    case SyncActionType.DeleteRight:
                        result.Entries.Remove(action.RelativePath);
                        break;
                }
            }

            return result;
        }

        /// <summary>A successful move: the old paths disappear from the history and the new paths appear on both sides.</summary>
        private static void ApplyMove(SyncSnapshot snapshot, SyncAction action)
        {
            RecordMove(snapshot, action.MoveFrom, action.Item, action.Type);
            foreach (MovedPair pair in action.MoveMembers)
                RecordMove(snapshot, pair.From, pair.To, action.Type);
        }

        private static void RecordMove(SyncSnapshot snapshot, DiffItem from, DiffItem to, SyncActionType type)
        {
            snapshot.Entries.Remove(from.RelativePath);

            // MoveOnRight: the new path was found on the left, the old path (now renamed) was on the right.
            FileEntry left = type == SyncActionType.MoveOnRight ? to.Left : from.Left;
            FileEntry right = type == SyncActionType.MoveOnRight ? from.Right : to.Right;

            snapshot.Entries[to.RelativePath] = new SnapshotEntry(
                left.IsDirectory, left.Size, left.LastWriteUtc, right.Size, right.LastWriteUtc);
        }
    }
}
