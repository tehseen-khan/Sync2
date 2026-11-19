using System;
using System.Collections.Generic;

namespace Sync2.Core.Models
{
    /// <summary>Totals over the authorized actions of a plan (what will happen if the user presses Synchronize).</summary>
    public sealed class PlanSummary
    {
        public int CopyToRight { get; internal set; }
        public int CopyToLeft { get; internal set; }
        public int DeleteLeft { get; internal set; }
        public int DeleteRight { get; internal set; }

        /// <summary>Total bytes that will be copied (both directions).</summary>
        public long BytesToCopy { get; internal set; }

        /// <summary>Authorized moves/renames (no data is copied).</summary>
        public int Moves { get; internal set; }

        /// <summary>Authorized copies that replace an existing file or folder on the destination.</summary>
        public int Overwrites { get; internal set; }

        /// <summary>Conflicts the user has not resolved (still unauthorized).</summary>
        public int UnresolvedConflicts { get; internal set; }
    }

    /// <summary>
    /// The reviewable list of actions. Contains every non-equal item, including ones that will not be
    /// touched (type None), so the grid can show all differences.
    /// </summary>
    public sealed class SyncPlan
    {
        public SyncPlan(SyncMode mode, IReadOnlyList<SyncAction> actions)
            : this(mode, actions, null)
        {
        }

        public SyncPlan(SyncMode mode, IReadOnlyList<SyncAction> actions, ISet<string> mergedPaths)
        {
            if (actions == null) throw new ArgumentNullException(nameof(actions));
            Mode = mode;
            Actions = actions;
            MergedPaths = mergedPaths ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Relative paths of comparison items that are covered by a move action (the old path and, for a folder move,
        /// everything inside the folder). They have no action of their own and should not be listed separately.
        /// </summary>
        public ISet<string> MergedPaths { get; }

        public SyncMode Mode { get; }

        public IReadOnlyList<SyncAction> Actions { get; }

        public PlanSummary GetSummary()
        {
            PlanSummary summary = new PlanSummary();
            foreach (SyncAction action in Actions)
            {
                if (action.IsConflict && !action.Authorized)
                    summary.UnresolvedConflicts++;

                if (!action.Authorized)
                    continue;

                switch (action.Type)
                {
                    case SyncActionType.CopyLeftToRight:
                        summary.CopyToRight++;
                        summary.BytesToCopy += action.BytesToCopy;
                        if (action.OverwritesTarget)
                            summary.Overwrites++;
                        break;
                    case SyncActionType.CopyRightToLeft:
                        summary.CopyToLeft++;
                        summary.BytesToCopy += action.BytesToCopy;
                        if (action.OverwritesTarget)
                            summary.Overwrites++;
                        break;
                    case SyncActionType.MoveOnLeft:
                    case SyncActionType.MoveOnRight:
                        summary.Moves++;
                        break;
                    case SyncActionType.DeleteLeft:
                        summary.DeleteLeft++;
                        break;
                    case SyncActionType.DeleteRight:
                        summary.DeleteRight++;
                        break;
                }
            }
            return summary;
        }
    }
}
