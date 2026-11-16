using System;
using System.Collections.Generic;
using Sync2.Core.Models;

namespace Sync2.Core.Planning
{
    /// <summary>
    /// Column filter for the review grid: which planned action, whether the row is checked (authorized), and a
    /// path substring. The default filter matches everything. Items without an action (equal items) count as
    /// <see cref="SyncActionType.None"/> and as unchecked.
    /// </summary>
    public sealed class RowFilter
    {
        public RowFilter()
        {
            ActionTypes = new HashSet<SyncActionType>((SyncActionType[])Enum.GetValues(typeof(SyncActionType)));
            ShowChecked = true;
            ShowUnchecked = true;
            PathContains = string.Empty;
        }

        /// <summary>Action types to show; all by default.</summary>
        public ISet<SyncActionType> ActionTypes { get; }

        public bool ShowChecked { get; set; }
        public bool ShowUnchecked { get; set; }

        /// <summary>Case-insensitive text the relative path must contain; empty = no restriction.</summary>
        public string PathContains { get; set; }

        public bool Matches(SyncAction action, string relativePath)
        {
            SyncActionType type = action == null ? SyncActionType.None : action.Type;
            if (!ActionTypes.Contains(type))
                return false;

            bool isChecked = action != null && action.Authorized;
            if (isChecked ? !ShowChecked : !ShowUnchecked)
                return false;

            if (!string.IsNullOrEmpty(PathContains)
                && (relativePath ?? string.Empty).IndexOf(PathContains, StringComparison.OrdinalIgnoreCase) < 0)
                return false;

            return true;
        }
    }
}
