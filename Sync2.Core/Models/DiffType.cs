namespace Sync2.Core.Models
{
    /// <summary>Result of comparing one relative path across the two sides.</summary>
    public enum DiffType
    {
        /// <summary>Same on both sides (within time tolerance).</summary>
        Equal,

        /// <summary>Exists only on the left side.</summary>
        LeftOnly,

        /// <summary>Exists only on the right side.</summary>
        RightOnly,

        /// <summary>Exists on both sides, differs, and the left copy has the later modification time.</summary>
        LeftNewer,

        /// <summary>Exists on both sides, differs, and the right copy has the later modification time.</summary>
        RightNewer,

        /// <summary>
        /// Differs but direction cannot be derived from timestamps (same time, different size/content,
        /// or a file/folder type mismatch).
        /// </summary>
        Conflict,

        /// <summary>The comparison itself failed (locked file, access denied, network error).</summary>
        Error
    }
}
