using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Sync2.Core.Backups;
using Sync2.Core.Comparison;
using Sync2.Core.Execution;
using Sync2.Core.Models;
using Sync2.Core.Planning;
using Sync2.Core.Profiles;
using Sync2.Core.Scanning;
using Sync2.Core.State;

namespace Sync2.Core.Engine
{
    /// <summary>The result of a comparison, ready for review: the diff, the plan (editable) and the snapshot used.</summary>
    public sealed class ComparisonSession
    {
        internal ComparisonSession(SyncProfile profile, IReadOnlyList<string> scanErrors,
                                   IReadOnlyList<DiffItem> diffs, SyncPlan plan, SyncSnapshot snapshot,
                                   CompareOptions compareOptions)
        {
            Profile = profile;
            ScanErrors = scanErrors;
            Diffs = diffs;
            Plan = plan;
            Snapshot = snapshot;
            CompareOptions = compareOptions;
            ComparedAtUtc = DateTime.UtcNow;
        }

        /// <summary>A copy of the profile as it was when the comparison ran.</summary>
        public SyncProfile Profile { get; }

        /// <summary>Folders that could not be read during the scan (their content is missing from the diff).</summary>
        public IReadOnlyList<string> ScanErrors { get; }

        /// <summary>Every path found on either side, including equal ones.</summary>
        public IReadOnlyList<DiffItem> Diffs { get; }

        /// <summary>Actions for all differences; the user edits Authorized and direction here before executing.</summary>
        public SyncPlan Plan { get; }

        /// <summary>Last-sync snapshot loaded for this profile (null when none exists).</summary>
        public SyncSnapshot Snapshot { get; }

        public CompareOptions CompareOptions { get; }
        public DateTime ComparedAtUtc { get; }
    }

    /// <summary>
    /// Runs the full pipeline for a profile: connect (network logins), scan, compare, plan, execute with backup,
    /// then store the snapshot and apply backup retention. UI-independent: used by the WinForms app and the
    /// command-line runner.
    /// </summary>
    public sealed class SyncEngine
    {
        private sealed class CallbackProgress<T> : IProgress<T>
        {
            private readonly Action<T> _callback;

            public CallbackProgress(Action<T> callback)
            {
                _callback = callback;
            }

            public void Report(T value)
            {
                _callback(value);
            }
        }

        private readonly StateStore _stateStore;

        public SyncEngine(StateStore stateStore)
        {
            if (stateStore == null) throw new ArgumentNullException(nameof(stateStore));
            _stateStore = stateStore;
        }

        /// <exception cref="InvalidOperationException">The profile is invalid (message lists the problems).</exception>
        public async Task<ComparisonSession> CompareAsync(SyncProfile profile, IProgress<string> status,
                                                          CancellationToken cancellationToken)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));

            IList<string> problems = profile.Validate();
            if (problems.Count > 0)
                throw new InvalidOperationException(string.Join(Environment.NewLine, problems));

            SyncProfile snapshotOfProfile = profile.Clone();
            CompareOptions compareOptions = snapshotOfProfile.CreateCompareOptions();
            FolderScanner scanner = new FolderScanner(snapshotOfProfile.CreateScanOptions());

            if (status != null)
                status.Report("Connecting...");

            // Connecting can block on slow servers, so it runs off the caller's thread.
            using (NetworkSession network = await Task.Run(() => NetworkSession.Open(snapshotOfProfile)).ConfigureAwait(false))
            {
                if (status != null)
                    status.Report("Scanning folders...");

                CallbackProgress<ScanProgress> scanProgress = new CallbackProgress<ScanProgress>(p =>
                {
                    if (status != null)
                        status.Report(string.Format("Scanning {0}: {1:N0} items - {2}",
                                                    p.Side == ScanSide.Left ? "left" : "right", p.ItemsFound, p.CurrentDirectory));
                });

                ScanPair pair = await scanner.ScanBothAsync(snapshotOfProfile.LeftPath, snapshotOfProfile.RightPath,
                                                            scanProgress, cancellationToken).ConfigureAwait(false);

                CallbackProgress<CompareProgress> compareProgress = new CallbackProgress<CompareProgress>(p =>
                {
                    if (status != null)
                        status.Report(string.Format("Comparing file contents: {0:N0} / {1:N0}", p.Completed, p.Total));
                });

                if (status != null)
                    status.Report("Comparing...");

                IReadOnlyList<DiffItem> diffs = await Task.Run(
                    () => new FolderComparer(compareOptions, null).Compare(pair.Left, pair.Right, compareProgress, cancellationToken),
                    cancellationToken).ConfigureAwait(false);

                SyncSnapshot snapshot = await Task.Run(() => _stateStore.Load(snapshotOfProfile.Id)).ConfigureAwait(false);
                SyncPlan plan = new SyncPlanner(compareOptions).CreatePlan(diffs, snapshotOfProfile.Mode, snapshot);

                List<string> scanErrors = new List<string>(pair.Left.Errors);
                scanErrors.AddRange(pair.Right.Errors);

                return new ComparisonSession(snapshotOfProfile, scanErrors, diffs, plan, snapshot, compareOptions);
            }
        }

        /// <summary>
        /// Executes the authorized actions of the session's plan. Unless <paramref name="dryRun"/> is set, the
        /// snapshot is saved afterwards (also after a cancelled run: it reflects exactly what was done) and
        /// backup retention is applied. The session is stale afterwards; compare again.
        /// </summary>
        public async Task<ExecutionReport> ExecuteAsync(ComparisonSession session, bool dryRun,
                                                        IProgress<ExecutionProgress> progress, Action<string> log,
                                                        CancellationToken cancellationToken)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));

            SyncProfile profile = session.Profile;
            ExecutorOptions options = new ExecutorOptions(profile.LeftPath, profile.RightPath);
            options.CompareOptions = session.CompareOptions;
            options.DryRun = dryRun;
            options.Log = log;

            BackupManager backup = null;
            if (profile.BackupEnabled)
            {
                backup = new BackupManager(profile.BackupRoot, DateTime.Now);
                options.Backup = backup;
            }

            using (NetworkSession network = await Task.Run(() => NetworkSession.Open(profile)).ConfigureAwait(false))
            {
                ExecutionReport report = await new SyncExecutor()
                    .ExecuteAsync(session.Plan, options, progress, cancellationToken).ConfigureAwait(false);

                if (!dryRun)
                {
                    await Task.Run(() =>
                    {
                        SyncSnapshot snapshot = SnapshotBuilder.Build(session.Snapshot, session.Diffs, report);
                        _stateStore.Save(profile.Id, snapshot);

                        if (backup != null)
                        {
                            BackupRetention retention = profile.CreateRetention();
                            if (retention.IsActive)
                                backup.ApplyRetention(retention, DateTime.Now);
                        }
                    }).ConfigureAwait(false);
                }

                return report;
            }
        }

        /// <summary>Deletes the stored sync history of a profile (the next two-way run starts as a first sync).</summary>
        public void ForgetState(string profileId)
        {
            _stateStore.Delete(profileId);
        }
    }
}
