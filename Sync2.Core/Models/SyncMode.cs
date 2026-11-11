namespace Sync2.Core.Models
{
    public enum SyncMode
    {
        /// <summary>Left is master. Right is made identical to left, including deletions.</summary>
        Mirror,

        /// <summary>Copies new and newer files left to right. Never deletes and never touches newer right files.</summary>
        Update,

        /// <summary>Propagates changes in both directions. Needs a snapshot of the last sync to detect deletions.</summary>
        TwoWay
    }
}
