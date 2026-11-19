namespace Sync2.Core.Models
{
    public enum SyncActionType
    {
        /// <summary>Nothing is done for this item.</summary>
        None,

        CopyLeftToRight,
        CopyRightToLeft,
        DeleteLeft,
        DeleteRight,

        /// <summary>Rename/move an item on the left side so it matches the right side's layout (no data is copied).</summary>
        MoveOnLeft,

        /// <summary>Rename/move an item on the right side so it matches the left side's layout (no data is copied).</summary>
        MoveOnRight
    }
}
