using System;
using System.Collections.Generic;
using System.IO;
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

            // Macros, environment variables and [VolumeLabel] paths are resolved once, so the whole session
            // (compare now, execute later) works with the same concrete folders.
            SyncProfile snapshotOfProfile = profile.ResolvePaths(DateTime.Now);

            IList<string> problems = snapshotOfProfile.Validate();
            if (problems.Count > 0)
                throw new InvalidOperationException(string.Join(Environment.NewLine, problems));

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

                ScanResult leftScan;
                ScanResult rightScan;
                if (snapshotOfProfile.IsMultiSource)
                {
                    ScanPair multiPair = await ScanMultiSourceAsync(snapshotOfProfile, scanProgress, cancellationToken)
                        .ConfigureAwait(false);
                    leftScan = multiPair.Left;
                    rightScan = multiPair.Right;
                }
                else
                {
                    ScanPair pair = await scanner.ScanBothAsync(snapshotOfProfile.LeftPath, snapshotOfProfile.RightPath,
                                                                scanProgress, cancellationToken).ConfigureAwait(false);
                    leftScan = pair.Left;
                    rightScan = pair.Right;
                }

                CallbackProgress<CompareProgress> compareProgress = new CallbackProgress<CompareProgress>(p =>
                {
                    if (status != null)
                        status.Report(string.Format("Comparing file contents: {0:N0} / {1:N0}", p.Completed, p.Total));
                });

                if (status != null)
                    status.Report("Comparing...");

                IReadOnlyList<DiffItem> diffs = await Task.Run(
                    () => new FolderComparer(compareOptions, null).Compare(leftScan, rightScan, compareProgress, cancellationToken),
                    cancellationToken).ConfigureAwait(false);

                SyncSnapshot snapshot = await Task.Run(() => _stateStore.Load(snapshotOfProfile.Id)).ConfigureAwait(false);
                MoveDetectionOptions moves = null;
                if (snapshotOfProfile.DetectMoves)
                {
                    moves = new MoveDetectionOptions();
                    moves.Enabled = true;
                    moves.ContentVerifier = (leftPath, rightPath) => SameContent(leftScan, rightScan, leftPath, rightPath, cancellationToken);
                }

                SyncPlan plan = new SyncPlanner(compareOptions).CreatePlan(diffs, snapshotOfProfile.Mode, snapshot, moves);

                List<string> scanErrors = new List<string>(leftScan.Errors);
                scanErrors.AddRange(rightScan.Errors);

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
            string leftRoot = profile.IsMultiSource ? profile.LeftSources[0].FolderPath : profile.LeftPath;
            ExecutorOptions options = new ExecutorOptions(leftRoot, profile.RightPath);
            if (profile.IsMultiSource)
                options.LeftRoots = RootSet.Multi(profile.LeftSources);
            options.CompareOptions = session.CompareOptions;
            options.DryRun = dryRun;
            options.Log = log;
            options.ParallelCopies = profile.ParallelCopies;
            options.UseRecycleBin = !profile.BackupEnabled && profile.UseRecycleBin;

            BackupManager backup = null;
            if (profile.BackupEnabled)
            {
                backup = new BackupManager(profile.BackupRoot, DateTime.Now);
                options.Backup = backup;
            }

            using (NetworkSession network = await Task.Run(() => NetworkSession.Open(profile)).ConfigureAwait(false))
            {
                if (profile.IsMultiSource && !dryRun)
                    EnsureDestinationExists(profile.RightPath);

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

        /// <summary>
        /// Multi-source scan: every source into one prefixed tree on the left, the destination (restricted to the
        /// source-named sub-folders) on the right. A destination that does not exist yet counts as empty, provided
        /// its parent exists; a missing source folder fails the whole scan.
        /// </summary>
        private static async Task<ScanPair> ScanMultiSourceAsync(SyncProfile profile, IProgress<ScanProgress> progress,
                                                                 CancellationToken cancellationToken)
        {
            FolderScanner leftScanner = new FolderScanner(profile.CreateScanOptions());
            FolderScanner rightScanner = new FolderScanner(profile.CreateRightScanOptions());

            Task<ScanResult> leftTask = Task.Run(
                () => leftScanner.ScanSources(profile.LeftSources, ScanSide.Left, progress, cancellationToken),
                cancellationToken);

            Task<ScanResult> rightTask;
            if (Directory.Exists(profile.RightPath))
            {
                rightTask = Task.Run(
                    () => rightScanner.Scan(profile.RightPath, ScanSide.Right, progress, cancellationToken),
                    cancellationToken);
            }
            else if (DestinationParentExists(profile.RightPath))
            {
                rightTask = Task.FromResult(new ScanResult(
                    profile.RightPath, new Dictionary<string, FileEntry>(), new List<string>()));
            }
            else
            {
                throw new DirectoryNotFoundException(
                    "The destination folder and its parent folder do not exist (drive not connected?): " + profile.RightPath);
            }

            await Task.WhenAll(leftTask, rightTask).ConfigureAwait(false);
            return new ScanPair(leftTask.Result, rightTask.Result);
        }

        /// <summary>Byte comparison used to confirm renames and ambiguous moves; unreadable files never match.</summary>
        private static bool SameContent(ScanResult left, ScanResult right, string leftRelative, string rightRelative,
                                        CancellationToken cancellationToken)
        {
            try
            {
                return new StreamContentComparer().AreEqual(left.Roots.Resolve(leftRelative), right.Roots.Resolve(rightRelative),
                                                            cancellationToken);
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static bool DestinationParentExists(string destination)
        {
            string parent = Path.GetDirectoryName(destination.TrimEnd('\\'));
            return !string.IsNullOrEmpty(parent) && Directory.Exists(parent);
        }

        private static void EnsureDestinationExists(string destination)
        {
            if (Directory.Exists(destination))
                return;
            if (!DestinationParentExists(destination))
                throw new DirectoryNotFoundException(
                    "The destination folder and its parent folder do not exist (drive not connected?): " + destination);
            Directory.CreateDirectory(destination);
        }

        /// <summary>Deletes the stored sync history of a profile (the next two-way run starts as a first sync).</summary>
        public void ForgetState(string profileId)
        {
            _stateStore.Delete(profileId);
        }
    }
}
