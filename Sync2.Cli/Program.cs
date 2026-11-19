using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Sync2.Core.Engine;
using Sync2.Core.Execution;
using Sync2.Core.Models;
using Sync2.Core.Planning;
using Sync2.Core.Profiles;
using Sync2.Core.State;

namespace Sync2.Cli
{
    internal static class Program
    {
        private const int ExitOk = 0;
        private const int ExitAttention = 1;
        private const int ExitError = 2;
        private const int ExitGuard = 3;
        private const int ExitCancelled = 4;
        private const int ExitDiskSpace = 5;
        private const int ExitBusy = 6;

        private static int Main(string[] args)
        {
            CliOptions options = CliOptions.Parse(args);
            if (options.Error != null)
            {
                Console.Error.WriteLine(options.Error);
                Console.Error.WriteLine();
                Console.Error.WriteLine(CliOptions.HelpText);
                return ExitError;
            }
            if (options.Command == CliCommand.Help)
            {
                Console.WriteLine(CliOptions.HelpText);
                return ExitOk;
            }

            try
            {
                return Dispatch(options);
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Cancelled.");
                return ExitCancelled;
            }
            catch (InsufficientDiskSpaceException ex)
            {
                Console.Error.WriteLine("Aborted, nothing was changed: " + ex.Message);
                return ExitDiskSpace;
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException
                                       || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                Console.Error.WriteLine("Error: " + ex.Message);
                return ExitError;
            }
        }

        private static int Dispatch(CliOptions options)
        {
            ProfileData data = new ProfileStore(ProfileStore.DefaultPath).Load();

            if (options.Command == CliCommand.List)
                return ListProfiles(data);

            SyncProfile profile = FindProfile(data, options.Profile);
            switch (options.Command)
            {
                case CliCommand.Schedule:
                    return Schedule(profile, options);
                case CliCommand.Unschedule:
                    return Unschedule(profile);
                default:
                    return RunWithLock(profile, options);
            }
        }

        private static int ListProfiles(ProfileData data)
        {
            if (data.Profiles.Count == 0)
            {
                Console.WriteLine("No profiles. Create one in the Sync2 app first.");
                return ExitOk;
            }

            foreach (SyncProfile p in data.Profiles)
                Console.WriteLine("{0}  [{1}]  {2} <-> {3}  ({4})", p.Name, p.Id, p.DescribeLeft(), p.RightPath, p.Mode);
            return ExitOk;
        }

        private static SyncProfile FindProfile(ProfileData data, string key)
        {
            SyncProfile byId = data.Profiles.FirstOrDefault(p => string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
            if (byId != null)
                return byId;

            SyncProfile[] byName = data.Profiles
                .Where(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (byName.Length == 1)
                return byName[0];
            if (byName.Length > 1)
                throw new InvalidOperationException("Several profiles are named \"" + key + "\"; use the profile id (see: Sync2c list).");

            throw new InvalidOperationException("No profile named or with id \"" + key + "\" (see: Sync2c list).");
        }

        private static int Schedule(SyncProfile profile, CliOptions options)
        {
            string exePath = Assembly.GetEntryAssembly().Location;
            string arguments = TaskSchedulerCommand.BuildCreateArguments(
                exePath, profile.Name, profile.Id, options.DailyAt, options.EveryMinutes, options.DryRun);

            string output;
            int code = TaskSchedulerCommand.Run(arguments, out output);
            Console.WriteLine(output);
            if (code != 0)
                return ExitError;

            Console.WriteLine("Task \"" + TaskSchedulerCommand.TaskName(profile.Name) + "\" created. It runs while you are logged on.");
            Console.WriteLine("Keep Sync2c.exe at: " + exePath);
            return ExitOk;
        }

        private static int Unschedule(SyncProfile profile)
        {
            string output;
            int code = TaskSchedulerCommand.Run(TaskSchedulerCommand.BuildDeleteArguments(profile.Name), out output);
            Console.WriteLine(output);
            return code == 0 ? ExitOk : ExitError;
        }

        /// <summary>A profile never runs twice at the same time (e.g. a slow run overlapping the next scheduled one).</summary>
        private static int RunWithLock(SyncProfile profile, CliOptions options)
        {
            Mutex mutex;
            try
            {
                mutex = new Mutex(false, "Global\\Sync2_" + profile.Id);
            }
            catch (UnauthorizedAccessException)
            {
                mutex = new Mutex(false, "Local\\Sync2_" + profile.Id);
            }

            using (mutex)
            {
                bool acquired;
                try
                {
                    acquired = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true; // a previous run was killed; the lock is ours now
                }

                if (!acquired)
                {
                    Console.Error.WriteLine("Profile \"" + profile.Name + "\" is already running.");
                    return ExitBusy;
                }

                try
                {
                    return RunProfileAsync(profile, options).GetAwaiter().GetResult();
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
        }

        private static async Task<int> RunProfileAsync(SyncProfile profile, CliOptions options)
        {
            SyncEngine engine = new SyncEngine(new StateStore(StateStore.DefaultDirectory));

            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                ConsoleCancelEventHandler onCancel = (sender, e) =>
                {
                    e.Cancel = true;
                    cts.Cancel();
                };
                Console.CancelKeyPress += onCancel;

                try
                {
                    Info(options, "Comparing \"" + profile.Name + "\" (" + profile.Mode + ")...");
                    ComparisonSession session = await engine.CompareAsync(profile, null, cts.Token);

                    foreach (string error in session.ScanErrors)
                        Console.Error.WriteLine("Warning, folder not fully read: " + error);

                    PlanSummary summary = session.Plan.GetSummary();
                    int differences = session.Diffs.Count(d => d.Type != DiffType.Equal);
                    Info(options, string.Format(
                        "{0:N0} items, {1:N0} differences. Planned: copy to right {2:N0}, copy to left {3:N0}, " +
                        "delete left {4:N0}, delete right {5:N0}, moves {6:N0}; unresolved conflicts {7:N0}.",
                        session.Diffs.Count, differences, summary.CopyToRight, summary.CopyToLeft,
                        summary.DeleteLeft, summary.DeleteRight, summary.Moves, summary.UnresolvedConflicts));

                    bool needsAttention = summary.UnresolvedConflicts > 0 || session.ScanErrors.Count > 0;
                    if (options.Command == CliCommand.Compare)
                        return needsAttention ? ExitAttention : ExitOk;

                    string violation = PlanGuard.Check(session.Plan, session.Diffs.Count, options.MaxDeletes, options.MaxDeletePercent);
                    if (violation != null)
                    {
                        Console.Error.WriteLine("ABORTED by the safety guard: " + violation);
                        Console.Error.WriteLine("Nothing was changed. Check that both folders are reachable, review the plan in the " +
                                                "Sync2 app, or raise the limit (--max-deletes / --max-delete-percent / --no-delete-guard).");
                        return ExitGuard;
                    }

                    Action<string> log = null;
                    if (!options.Quiet)
                        log = Console.WriteLine;

                    ExecutionReport report = await engine.ExecuteAsync(session, options.DryRun, null, log, cts.Token);

                    string logFile = RunLog.WriteReport(profile.Name, report);
                    Info(options, string.Format("{0}: {1} succeeded, {2} skipped, {3} failed, {4} not executed. Log: {5}",
                        options.DryRun ? "Dry run finished" : "Finished",
                        report.Succeeded, report.Skipped, report.Failed, report.NotExecuted, logFile));

                    if (report.Cancelled)
                        return ExitCancelled;
                    return report.HasProblems || needsAttention ? ExitAttention : ExitOk;
                }
                finally
                {
                    Console.CancelKeyPress -= onCancel;
                }
            }
        }

        private static void Info(CliOptions options, string message)
        {
            if (!options.Quiet)
                Console.WriteLine(message);
        }
    }
}
