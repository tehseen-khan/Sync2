using System.Collections.Generic;

namespace Sync2.Core.Scanning
{
    public sealed class ScanOptions
    {
        public ScanOptions()
        {
            Include = new List<string>();
            Exclude = new List<string>();
            ExcludedFullPaths = new List<string>();
            TopLevelFolders = new List<string>();
            SkipReparsePoints = true;
        }

        /// <summary>Glob patterns; when non-empty only matching files are scanned. See <see cref="GlobFilter"/>.</summary>
        public IList<string> Include { get; }

        /// <summary>Glob patterns of files/folders to leave out.</summary>
        public IList<string> Exclude { get; }

        /// <summary>
        /// Absolute folders that are never entered (e.g. the backup root when it lies inside a synced folder).
        /// </summary>
        public IList<string> ExcludedFullPaths { get; }

        /// <summary>
        /// When non-empty, only these folders directly below the root are scanned; files and other folders at the
        /// top level are ignored. Used for the destination of a multi-source backup, so unrelated content there is
        /// never compared (and never deleted).
        /// </summary>
        public IList<string> TopLevelFolders { get; }

        /// <summary>Skip junctions and symbolic links (default true; following them can loop or leave the tree).</summary>
        public bool SkipReparsePoints { get; set; }
    }
}
