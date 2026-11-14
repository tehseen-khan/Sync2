using System.Globalization;
using Sync2.Core.Models;

namespace Sync2.Core.Planning
{
    /// <summary>
    /// Safety net for unattended runs: refuses plans that delete suspiciously much (an unplugged drive or an
    /// empty source folder would otherwise make a mirror delete everything on the other side).
    /// </summary>
    public static class PlanGuard
    {
        /// <summary>The percentage limit only applies from this many deletions on, so tiny folders are not blocked.</summary>
        public const int MinDeletionsForPercentLimit = 10;

        /// <param name="plan">The plan as it would be executed (only authorized actions count).</param>
        /// <param name="totalItems">All compared items, including equal ones.</param>
        /// <param name="maxDeletes">Absolute limit; negative = off.</param>
        /// <param name="maxDeletePercent">Limit as percent of <paramref name="totalItems"/>; negative = off.</param>
        /// <returns>null when the plan is acceptable, otherwise the reason it was refused.</returns>
        public static string Check(SyncPlan plan, int totalItems, int maxDeletes, int maxDeletePercent)
        {
            PlanSummary summary = plan.GetSummary();
            int deletes = summary.DeleteLeft + summary.DeleteRight;

            if (maxDeletes >= 0 && deletes > maxDeletes)
                return string.Format(CultureInfo.InvariantCulture,
                    "The plan deletes {0:N0} items, more than the allowed {1:N0}.", deletes, maxDeletes);

            if (maxDeletePercent >= 0 && totalItems > 0 && deletes >= MinDeletionsForPercentLimit
                && (long)deletes * 100 > (long)totalItems * maxDeletePercent)
                return string.Format(CultureInfo.InvariantCulture,
                    "The plan deletes {0:N0} of {1:N0} items ({2:N0}%), more than the allowed {3}%.",
                    deletes, totalItems, (long)deletes * 100 / totalItems, maxDeletePercent);

            return null;
        }
    }
}
