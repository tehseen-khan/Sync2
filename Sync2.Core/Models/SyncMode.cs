namespace Sync2.Core.Models
{
    public enum SyncMode
    {
        /// <summary>Left is master. Right is made identical to left, including deletions.</summary>
        Mirror,

        /// <summary>Copies new and newer files left to right. Never deletes and never touches newer right files.</summary>
        Update,

        /// <summary>Propagates changes in both directions. Needs a snapshot of the last sync to detect deletions.</summary>
        TwoWay,

        /// <summary>
        /// Two-way add/update only: files and folders missing on either side are copied from the other side (also
        /// when they were deleted there since the last sync), changes flow to the side that did not change, and
        /// nothing is ever deleted. Use it to merge two diverged copies into their union.
        /// </summary>
        TwoWayNoDelete
    }
}
