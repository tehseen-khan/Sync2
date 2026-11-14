using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Sync2.Core.Execution;

namespace Sync2.Core.Engine
{
    /// <summary>Per-profile, per-day log files under %AppData%\Sync2\logs, shared by the GUI and the command-line runner.</summary>
    public static class RunLog
    {
        public static string LogDirectory
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Sync2", "logs");
            }
        }

        /// <returns>Full path of the log file the report was appended to.</returns>
        public static string WriteReport(string profileName, ExecutionReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));

            Directory.CreateDirectory(LogDirectory);
            string safeName = new string((profileName ?? "profile").Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
            string file = Path.Combine(LogDirectory,
                DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "_" + safeName + ".log");
            report.WriteLog(file);
            return file;
        }
    }
}
