using System;
using System.Diagnostics;
using System.Text;

namespace Sync2.Cli
{
    /// <summary>
    /// Builds and runs schtasks.exe commands that schedule <c>Sync2c run</c> for a profile. Tasks are created under
    /// the "Sync2" folder and run as the current user while that user is logged on. To run when logged off, open
    /// the task in Task Scheduler and choose "Run whether user is logged on or not" (this asks for the password).
    /// </summary>
    public static class TaskSchedulerCommand
    {
        public static string Sanitize(string name)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in name ?? string.Empty)
                sb.Append("\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c);
            return sb.ToString().Trim();
        }

        public static string TaskName(string profileName)
        {
            return "Sync2\\" + Sanitize(profileName);
        }

        /// <param name="exePath">Full path of Sync2c.exe.</param>
        /// <param name="profileName">Used for the task name only.</param>
        /// <param name="profileId">Passed to <c>run</c>, so renaming the profile does not break the task.</param>
        public static string BuildCreateArguments(string exePath, string profileName, string profileId,
                                                  TimeSpan? dailyAt, int everyMinutes, bool dryRun)
        {
            if (string.IsNullOrWhiteSpace(exePath)) throw new ArgumentException("Executable path is empty.", nameof(exePath));
            if (string.IsNullOrWhiteSpace(profileId)) throw new ArgumentException("Profile id is empty.", nameof(profileId));
            if (dailyAt.HasValue == (everyMinutes > 0))
                throw new ArgumentException("Specify exactly one of dailyAt or everyMinutes.");

            string command = "\\\"" + exePath + "\\\" run \\\"" + profileId + "\\\" --quiet" + (dryRun ? " --dry-run" : string.Empty);

            StringBuilder sb = new StringBuilder();
            sb.Append("/Create /F /TN \"").Append(TaskName(profileName)).Append("\" /TR \"").Append(command).Append('"');
            if (dailyAt.HasValue)
                sb.Append(" /SC DAILY /ST ").Append(dailyAt.Value.ToString(@"hh\:mm"));
            else
                sb.Append(" /SC MINUTE /MO ").Append(everyMinutes);
            return sb.ToString();
        }

        public static string BuildDeleteArguments(string profileName)
        {
            return "/Delete /F /TN \"" + TaskName(profileName) + "\"";
        }

        /// <returns>The exit code of schtasks.exe; its output is returned in <paramref name="output"/>.</returns>
        public static int Run(string arguments, out string output)
        {
            ProcessStartInfo info = new ProcessStartInfo("schtasks.exe", arguments);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;

            using (Process process = Process.Start(info))
            {
                string stdout = process.StandardOutput.ReadToEnd();
                string stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();
                output = (stdout + stderr).Trim();
                return process.ExitCode;
            }
        }
    }
}
