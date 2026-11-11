using System;

namespace Sync2.Core.Comparison
{
    public static class TimeComparison
    {
        private static readonly TimeSpan OneHour = TimeSpan.FromHours(1);

        /// <summary>
        /// True when two UTC timestamps are equal within the configured tolerance, optionally also when
        /// they differ by exactly one hour.
        /// </summary>
        public static bool AreEqual(DateTime a, DateTime b, CompareOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            TimeSpan difference = (a - b).Duration();
            if (difference <= options.TimeTolerance)
                return true;

            if (options.IgnoreOneHourShift && (difference - OneHour).Duration() <= options.TimeTolerance)
                return true;

            return false;
        }
    }
}
