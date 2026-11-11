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

        /// <summary>Skip junctions and symbolic links (default true; following them can loop or leave the tree).</summary>
        public bool SkipReparsePoints { get; set; }
    }
}
