namespace Sync2.Core.Models
{
    public enum SyncActionType
    {
        /// <summary>Nothing is done for this item.</summary>
        None,

        CopyLeftToRight,
        CopyRightToLeft,
        DeleteLeft,
        DeleteRight
    }
}
