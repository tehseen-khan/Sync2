using System;

namespace Sync2.Core.Comparison
{
    public enum CompareMethod
    {
        /// <summary>Equal when size matches and modification times agree within tolerance. Fast.</summary>
        TimeAndSize,

        /// <summary>Files of equal size are compared byte by byte (early exit on first difference). Slow on networks.</summary>
        Content
    }

    public sealed class CompareOptions
    {
        public CompareMethod Method { get; set; } = CompareMethod.TimeAndSize;

        /// <summary>Timestamps closer than this are equal (2 s covers FAT and most NAS devices).</summary>
        public TimeSpan TimeTolerance { get; set; } = TimeSpan.FromSeconds(2);

        /// <summary>Treat timestamps that differ by exactly one hour (+/- tolerance) as equal (DST handling on FAT/NAS).</summary>
        public bool IgnoreOneHourShift { get; set; } = true;

        /// <summary>Parallel file pairs during content comparison.</summary>
        public int ContentCompareParallelism { get; set; } = 2;
    }
}
