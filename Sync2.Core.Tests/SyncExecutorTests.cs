using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Sync2.Core.Backups;
using Sync2.Core.Comparison;
using Sync2.Core.Execution;
using Sync2.Core.Models;
using Sync2.Core.Planning;
using Sync2.Core.Scanning;
using Sync2.Core.State;
using static Sync2.Core.Tests.TestData;

namespace Sync2.Core.Tests
{
    /// <summary>End-to-end tests on real temp folders: scan, compare, plan, execute.</summary>
    [TestFixture]
    public class SyncExecutorTests
    {
        private static readonly DateTime BackupStamp = new DateTime(2026, 11, 11, 14, 30, 5);

        private string _base;
        private string _left;
        private string _right;
        private string _backup;

        private sealed class Outcome
        {
            public IReadOnlyList<DiffItem> Diffs;
            public SyncPlan Plan;
            public ExecutionReport Report;
        }

        [SetUp]
        public void SetUp()
        {
            _base = Path.Combine(Path.GetTempPath(), "Sync2Exec_" + Guid.NewGuid().ToString("N"));
            _left = Path.Combine(_base, "left");
            _right = Path.Combine(_base, "right");
            _backup = Path.Combine(_base, "backup");
            Directory.CreateDirectory(_left);
            Directory.CreateDirectory(_right);
        }

        [TearDown]
        public void TearDown()
        {
            if (!Directory.Exists(_base))
                return;
            foreach (string file in Directory.EnumerateFiles(_base, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_base, true);
        }

        private static void Write(string root, string relative, string content, DateTime lastWriteUtc)
        {
            string path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            File.SetLastWriteTimeUtc(path, lastWriteUtc);
        }

        private Outcome Run(SyncMode mode, SyncSnapshot snapshot = null, bool dryRun = false,
                            Action<SyncPlan> afterPlanning = null, bool useBackup = true,
                            CancellationToken token = default(CancellationToken),
                            bool detectMoves = false, int parallelCopies = 1, bool useRecycleBin = false)
        {
            CompareOptions compareOptions = new CompareOptions();
            FolderScanner scanner = new FolderScanner(new ScanOptions());
            ScanResult left = scanner.Scan(_left, ScanSide.Left, null, CancellationToken.None);
            ScanResult right = scanner.Scan(_right, ScanSide.Right, null, CancellationToken.None);

            IReadOnlyList<DiffItem> diffs = new FolderComparer(compareOptions, null).Compare(left, right);
            MoveDetectionOptions moveOptions = null;
            if (detectMoves)
            {
                moveOptions = new MoveDetectionOptions();
                moveOptions.Enabled = true;
                moveOptions.ContentVerifier = (l, r) =>
                    new StreamContentComparer().AreEqual(left.Roots.Resolve(l), right.Roots.Resolve(r), CancellationToken.None);
            }

            SyncPlan plan = new SyncPlanner(compareOptions).CreatePlan(diffs, mode, snapshot, moveOptions);
            if (afterPlanning != null)
                afterPlanning(plan);

            ExecutorOptions options = new ExecutorOptions(_left, _right);
            options.DryRun = dryRun;
            options.MaxRetries = 1;
            options.RetryDelay = TimeSpan.FromMilliseconds(1);
            options.ParallelCopies = parallelCopies;
            options.UseRecycleBin = useRecycleBin;
            if (useBackup)
                options.Backup = new BackupManager(_backup, BackupStamp);

            ExecutionReport report = new SyncExecutor().Execute(plan, options, null, token);
            return new Outcome { Diffs = diffs, Plan = plan, Report = report };
        }

        [Test]
        public void Mirror_CopiesNewFile_PreservesTimestamp_LeavesNoTempFile()
        {
            Write(_left, "sub\\a.txt", "hello", T0);

            Outcome outcome = Run(SyncMode.Mirror);

            string target = Path.Combine(_right, "sub", "a.txt");
            Assert.That(File.ReadAllText(target), Is.EqualTo("hello"));
            Assert.That((File.GetLastWriteTimeUtc(target) - T0).Duration(), Is.LessThan(TimeSpan.FromSeconds(2)));
            Assert.That(Directory.GetFiles(_right, "*.sync2tmp", SearchOption.AllDirectories), Is.Empty);
            Assert.That(outcome.Report.Succeeded, Is.EqualTo(2), "folder + file");
            Assert.That(outcome.Report.HasProblems, Is.False);
        }

        [Test]
        public void Mirror_OverwritesChangedFile_AndBacksUpOldVersion()
        {
            Write(_left, "a.txt", "new content", T0.AddMinutes(10));
            Write(_right, "a.txt", "old", T0);

            Run(SyncMode.Mirror);

            Assert.That(File.ReadAllText(Path.Combine(_right, "a.txt")), Is.EqualTo("new content"));
            string backed = Path.Combine(_backup, "Overwritten", "a_20261111_143005.txt");
            Assert.That(File.ReadAllText(backed), Is.EqualTo("old"));
        }

        [Test]
        public void Mirror_OverwritesReadOnlyTarget()
        {
            Write(_left, "a.txt", "new content", T0.AddMinutes(10));
            Write(_right, "a.txt", "old", T0);
            File.SetAttributes(Path.Combine(_right, "a.txt"), FileAttributes.ReadOnly);

            ExecutionReport report = Run(SyncMode.Mirror).Report;

            Assert.That(report.Failed, Is.EqualTo(0));
            Assert.That(File.ReadAllText(Path.Combine(_right, "a.txt")), Is.EqualTo("new content"));
        }

        [Test]
        public void Mirror_DeletesRightOnly_ToBackup_KeepingFolderStructure()
        {
            Write(_right, "sub\\c.txt", "keep me in backup", T0);

            Run(SyncMode.Mirror);

            Assert.That(File.Exists(Path.Combine(_right, "sub", "c.txt")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(_right, "sub")), Is.False, "empty folder is removed too");
            string backed = Path.Combine(_backup, "Deleted", "sub", "c_20261111_143005.txt");
            Assert.That(File.ReadAllText(backed), Is.EqualTo("keep me in backup"));
        }

        [Test]
        public void NoBackupConfigured_DeletesPermanently()
        {
            Write(_right, "b.txt", "x", T0);

            ExecutionReport report = Run(SyncMode.Mirror, useBackup: false).Report;

            Assert.That(File.Exists(Path.Combine(_right, "b.txt")), Is.False);
            Assert.That(Directory.Exists(_backup), Is.False);
            Assert.That(report.Results[0].BackupPath, Is.Null);
        }

        [Test]
        public void UnauthorizedActions_AreNotExecuted()
        {
            Write(_left, "a.txt", "x", T0);

            Outcome outcome = Run(SyncMode.Mirror, afterPlanning: plan =>
            {
                foreach (SyncAction action in plan.Actions)
                    action.Authorized = false;
            });

            Assert.That(File.Exists(Path.Combine(_right, "a.txt")), Is.False);
            Assert.That(outcome.Report.Results, Is.Empty);
        }

        [Test]
        public void SourceChangedAfterComparison_IsSkipped()
        {
            Write(_left, "a.txt", "short", T0);

            Outcome outcome = Run(SyncMode.Mirror, afterPlanning: plan =>
                Write(_left, "a.txt", "now much longer content", T0.AddHours(1)));

            Assert.That(outcome.Report.Skipped, Is.EqualTo(1));
            Assert.That(outcome.Report.Results[0].Message, Does.Contain("changed since comparison"));
            Assert.That(File.Exists(Path.Combine(_right, "a.txt")), Is.False);
        }

        [Test]
        public void TargetAppearedAfterComparison_IsSkipped()
        {
            Write(_left, "a.txt", "x", T0);

            Outcome outcome = Run(SyncMode.Mirror, afterPlanning: plan =>
                Write(_right, "a.txt", "someone else", T0));

            Assert.That(outcome.Report.Skipped, Is.EqualTo(1));
            Assert.That(File.ReadAllText(Path.Combine(_right, "a.txt")), Is.EqualTo("someone else"));
        }

        [Test]
        public void DryRun_ChangesNothing()
        {
            Write(_left, "a.txt", "x", T0);
            Write(_right, "b.txt", "y", T0);

            Outcome outcome = Run(SyncMode.Mirror, dryRun: true);

            Assert.That(File.Exists(Path.Combine(_right, "a.txt")), Is.False);
            Assert.That(File.Exists(Path.Combine(_right, "b.txt")), Is.True);
            Assert.That(Directory.Exists(_backup), Is.False);
            Assert.That(outcome.Report.DryRun, Is.True);
            Assert.That(outcome.Report.Succeeded, Is.EqualTo(2));
        }

        [Test]
        public void CancelledBeforeStart_DoesNothing_AndReportsCancelled()
        {
            Write(_left, "a.txt", "x", T0);

            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Outcome outcome = Run(SyncMode.Mirror, token: cts.Token);

                Assert.That(outcome.Report.Cancelled, Is.True);
                Assert.That(outcome.Report.NotExecuted, Is.EqualTo(1));
                Assert.That(File.Exists(Path.Combine(_right, "a.txt")), Is.False);
            }
        }

        [Test]
        public void FolderDeletion_IsSkipped_WhenFolderGainedFilesAfterComparison()
        {
            Directory.CreateDirectory(Path.Combine(_right, "d"));

            Outcome outcome = Run(SyncMode.Mirror, afterPlanning: plan =>
                Write(_right, "d\\late.txt", "arrived late", T0));

            Assert.That(outcome.Report.Skipped, Is.EqualTo(1));
            Assert.That(File.Exists(Path.Combine(_right, "d", "late.txt")), Is.True);
        }

        [Test]
        public void FileReplacingEmptyFolder_Works_AfterConflictIsAuthorized()
        {
            Write(_left, "x", "i am a file", T0);
            Directory.CreateDirectory(Path.Combine(_right, "x"));

            Run(SyncMode.Mirror, afterPlanning: plan =>
            {
                SyncAction conflict = plan.Actions.Single(a => a.RelativePath == "x");
                Assert.That(conflict.IsConflict, Is.True);
                conflict.Authorized = true;
            });

            Assert.That(File.Exists(Path.Combine(_right, "x")), Is.True);
        }

        [Test]
        public void TwoWay_PropagatesDeletion_ViaSnapshot()
        {
            Write(_left, "a.txt", "data", T0);

            Outcome first = Run(SyncMode.TwoWay);
            Assert.That(File.Exists(Path.Combine(_right, "a.txt")), Is.True);
            SyncSnapshot snapshot = SnapshotBuilder.Build(null, first.Diffs, first.Report);
            Assert.That(snapshot.Entries.ContainsKey("a.txt"), Is.True);

            File.Delete(Path.Combine(_right, "a.txt"));
            Outcome second = Run(SyncMode.TwoWay, snapshot);

            Assert.That(File.Exists(Path.Combine(_left, "a.txt")), Is.False, "deletion propagated to left");
            Assert.That(File.Exists(Path.Combine(_backup, "Deleted", "a_20261111_143005.txt")), Is.True);

            SyncSnapshot after = SnapshotBuilder.Build(snapshot, second.Diffs, second.Report);
            Assert.That(after.Entries.ContainsKey("a.txt"), Is.False);
        }

        [Test]
        public void TwoWay_DeclinedDeletion_KeepsPreviousSnapshotEntry()
        {
            Write(_left, "a.txt", "data", T0);
            Outcome first = Run(SyncMode.TwoWay);
            SyncSnapshot snapshot = SnapshotBuilder.Build(null, first.Diffs, first.Report);
            File.Delete(Path.Combine(_right, "a.txt"));

            Outcome second = Run(SyncMode.TwoWay, snapshot, afterPlanning: plan =>
                plan.Actions.Single().Authorized = false);

            SyncSnapshot after = SnapshotBuilder.Build(snapshot, second.Diffs, second.Report);
            Assert.That(after.Entries.ContainsKey("a.txt"), Is.True);
            Assert.That(File.Exists(Path.Combine(_left, "a.txt")), Is.True);
        }

        [Test]
        public void TwoWayNoDelete_MergesDivergedCopies_EvenWithSnapshot()
        {
            Write(_left, "a.txt", "a", T0);
            Write(_left, "b.txt", "b", T0);
            Write(_left, "c.txt", "c", T0);
            Outcome first = Run(SyncMode.TwoWay);
            SyncSnapshot snapshot = SnapshotBuilder.Build(null, first.Diffs, first.Report);

            // Diverge: each side loses a different file.
            File.Delete(Path.Combine(_left, "b.txt"));
            File.Delete(Path.Combine(_right, "c.txt"));

            Run(SyncMode.TwoWayNoDelete, snapshot);

            Assert.That(File.ReadAllText(Path.Combine(_left, "b.txt")), Is.EqualTo("b"));
            Assert.That(File.ReadAllText(Path.Combine(_right, "c.txt")), Is.EqualTo("c"));
            Assert.That(File.Exists(Path.Combine(_left, "a.txt")), Is.True);
            Assert.That(Directory.Exists(Path.Combine(_backup, "Deleted")), Is.False, "nothing may be deleted");
        }

        [Test]
        public void TwoWay_WithSnapshot_PropagatesBothDeletions_UnlikeNoDeleteMode()
        {
            Write(_left, "a.txt", "a", T0);
            Write(_left, "b.txt", "b", T0);
            Write(_left, "c.txt", "c", T0);
            Outcome first = Run(SyncMode.TwoWay);
            SyncSnapshot snapshot = SnapshotBuilder.Build(null, first.Diffs, first.Report);
            File.Delete(Path.Combine(_left, "b.txt"));
            File.Delete(Path.Combine(_right, "c.txt"));

            Run(SyncMode.TwoWay, snapshot);

            Assert.That(File.Exists(Path.Combine(_right, "b.txt")), Is.False);
            Assert.That(File.Exists(Path.Combine(_left, "c.txt")), Is.False);
        }

        [Test]
        public void TwoWay_ChangesFlowBothWays()
        {
            Write(_left, "l.txt", "from left", T0);
            Write(_right, "r.txt", "from right", T0);

            Run(SyncMode.TwoWay);

            Assert.That(File.ReadAllText(Path.Combine(_right, "l.txt")), Is.EqualTo("from left"));
            Assert.That(File.ReadAllText(Path.Combine(_left, "r.txt")), Is.EqualTo("from right"));
        }

        // ---- moves, history-based update, parallel copies, Recycle Bin ----------------------------

        [Test]
        public void Mirror_FileMove_IsReplayedAsRename_WithoutCopyingData()
        {
            Write(_left, "a\\x.doc", "document", T0);
            Write(_left, "a\\keep.txt", "keep", T0);
            Run(SyncMode.Mirror);

            Directory.CreateDirectory(Path.Combine(_left, "b"));
            File.Move(Path.Combine(_left, "a", "x.doc"), Path.Combine(_left, "b", "x.doc"));

            Outcome outcome = Run(SyncMode.Mirror, detectMoves: true);

            Assert.That(outcome.Plan.Actions.Any(a => a.IsMove), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(_right, "b", "x.doc")), Is.EqualTo("document"));
            Assert.That(File.Exists(Path.Combine(_right, "a", "x.doc")), Is.False);
            Assert.That(File.Exists(Path.Combine(_right, "a", "keep.txt")), Is.True);
            Assert.That(outcome.Report.BytesCopied, Is.EqualTo(0));
            Assert.That(outcome.Report.Failed, Is.EqualTo(0));
            Assert.That(Directory.Exists(Path.Combine(_backup, "Deleted")), Is.False, "nothing was deleted");
        }

        [Test]
        public void Mirror_FolderRename_IsOneMove_AndKeepsContents()
        {
            Write(_left, "Photos\\1.jpg", "one", T0);
            Write(_left, "Photos\\sub\\2.jpg", "two!", T0);
            Run(SyncMode.Mirror);

            Directory.Move(Path.Combine(_left, "Photos"), Path.Combine(_left, "Pictures"));

            Outcome outcome = Run(SyncMode.Mirror, detectMoves: true);

            Assert.That(outcome.Plan.Actions.Count, Is.EqualTo(1));
            Assert.That(outcome.Report.Succeeded, Is.EqualTo(1));
            Assert.That(outcome.Report.BytesCopied, Is.EqualTo(0));
            Assert.That(File.ReadAllText(Path.Combine(_right, "Pictures", "sub", "2.jpg")), Is.EqualTo("two!"));
            Assert.That(Directory.Exists(Path.Combine(_right, "Photos")), Is.False);
        }

        [Test]
        public void Mirror_RenameInPlace_NeedsAndGetsContentConfirmation()
        {
            Write(_left, "old.txt", "same content", T0);
            Run(SyncMode.Mirror);
            File.Move(Path.Combine(_left, "old.txt"), Path.Combine(_left, "renamed.txt"));

            Outcome outcome = Run(SyncMode.Mirror, detectMoves: true);

            Assert.That(outcome.Plan.Actions.Single().Type, Is.EqualTo(SyncActionType.MoveOnRight));
            Assert.That(File.ReadAllText(Path.Combine(_right, "renamed.txt")), Is.EqualTo("same content"));
            Assert.That(File.Exists(Path.Combine(_right, "old.txt")), Is.False);
        }

        [Test]
        public void MoveOfAFileThatChangedMeanwhile_IsSkipped()
        {
            Write(_left, "a\\x.doc", "document", T0);
            Run(SyncMode.Mirror);
            Directory.CreateDirectory(Path.Combine(_left, "b"));
            File.Move(Path.Combine(_left, "a", "x.doc"), Path.Combine(_left, "b", "x.doc"));

            Outcome outcome = Run(SyncMode.Mirror, detectMoves: true, afterPlanning: plan =>
                Write(_right, "a\\x.doc", "someone edited the backup copy", T0.AddHours(4)));

            Assert.That(outcome.Report.Skipped, Is.GreaterThanOrEqualTo(1));
            Assert.That(File.ReadAllText(Path.Combine(_right, "a", "x.doc")), Is.EqualTo("someone edited the backup copy"));
        }

        [Test]
        public void TwoWay_MoveOnTheRight_IsReplayedOnTheLeft_AndHistoryFollows()
        {
            Write(_left, "a\\x.doc", "document", T0);
            Outcome first = Run(SyncMode.TwoWay);
            SyncSnapshot snapshot = SnapshotBuilder.Build(null, first.Diffs, first.Report);

            Directory.CreateDirectory(Path.Combine(_right, "b"));
            File.Move(Path.Combine(_right, "a", "x.doc"), Path.Combine(_right, "b", "x.doc"));

            Outcome second = Run(SyncMode.TwoWay, snapshot, detectMoves: true);

            Assert.That(File.ReadAllText(Path.Combine(_left, "b", "x.doc")), Is.EqualTo("document"));
            Assert.That(File.Exists(Path.Combine(_left, "a", "x.doc")), Is.False);
            Assert.That(second.Report.BytesCopied, Is.EqualTo(0));

            SyncSnapshot after = SnapshotBuilder.Build(snapshot, second.Diffs, second.Report);
            Assert.That(after.Entries.ContainsKey("b\\x.doc"), Is.True);
            Assert.That(after.Entries.ContainsKey("a\\x.doc"), Is.False);

            // With the updated history the next run finds nothing to do.
            Outcome third = Run(SyncMode.TwoWay, after, detectMoves: true);
            Assert.That(third.Plan.Actions, Is.Empty);
        }

        [Test]
        public void Update_UsesHistory_FileRemovedFromBackupIsNotRestored_ButEditsAreCopied()
        {
            Write(_left, "a.txt", "v1", T0);
            Write(_left, "b.txt", "keep", T0);
            Outcome first = Run(SyncMode.Update);
            SyncSnapshot snapshot = SnapshotBuilder.Build(null, first.Diffs, first.Report);

            File.Delete(Path.Combine(_right, "a.txt"));
            Write(_left, "b.txt", "edited content", T0.AddHours(2));

            Run(SyncMode.Update, snapshot);

            Assert.That(File.Exists(Path.Combine(_right, "a.txt")), Is.False, "deleted from the backup on purpose");
            Assert.That(File.ReadAllText(Path.Combine(_right, "b.txt")), Is.EqualTo("edited content"));
        }

        [Test]
        public void Update_DeletionOnTheLeft_IsNotPropagated()
        {
            Write(_left, "a.txt", "v1", T0);
            Outcome first = Run(SyncMode.Update);
            SyncSnapshot snapshot = SnapshotBuilder.Build(null, first.Diffs, first.Report);

            File.Delete(Path.Combine(_left, "a.txt"));
            Run(SyncMode.Update, snapshot);

            Assert.That(File.Exists(Path.Combine(_right, "a.txt")), Is.True);
        }

        [Test]
        public void ParallelCopies_CopyEverything_Correctly()
        {
            for (int i = 0; i < 40; i++)
                Write(_left, "f" + i + ".txt", new string((char)('a' + i % 26), 1000 + i * 37), T0.AddMinutes(i));

            Outcome outcome = Run(SyncMode.Mirror, parallelCopies: 4);

            Assert.That(outcome.Report.Succeeded, Is.EqualTo(40));
            Assert.That(outcome.Report.Failed, Is.EqualTo(0));
            for (int i = 0; i < 40; i++)
            {
                string target = Path.Combine(_right, "f" + i + ".txt");
                Assert.That(File.ReadAllText(target), Is.EqualTo(new string((char)('a' + i % 26), 1000 + i * 37)));
            }
            Assert.That(Directory.GetFiles(_right, "*.sync2tmp"), Is.Empty);
        }

        [Test]
        public void ParallelCopies_StillBackUpReplacedFiles()
        {
            for (int i = 0; i < 12; i++)
            {
                Write(_left, "f" + i + ".txt", "new version " + i, T0.AddHours(2));
                Write(_right, "f" + i + ".txt", "old " + i, T0);
            }

            Outcome outcome = Run(SyncMode.Mirror, parallelCopies: 4);

            Assert.That(outcome.Report.Succeeded, Is.EqualTo(12));
            Assert.That(Directory.GetFiles(Path.Combine(_backup, "Overwritten"), "f*.txt").Length, Is.EqualTo(12));
        }

        [Test]
        public void RecycleBin_RemovesTheFile_InsteadOfBackingUp()
        {
            Assume.That(RecycleBin.IsAvailableFor(_right), "The test folder is not on a fixed local drive");
            Write(_right, "gone.txt", "bye", T0);

            Outcome outcome = Run(SyncMode.Mirror, useBackup: false, useRecycleBin: true);

            Assert.That(outcome.Report.Failed, Is.EqualTo(0));
            Assert.That(File.Exists(Path.Combine(_right, "gone.txt")), Is.False);
            Assert.That(Directory.Exists(_backup), Is.False);
            Assert.That(outcome.Report.Results.Single().Message, Does.Contain("Recycle Bin"));
        }

        [Test]
        public void RecycleBin_IsRefusedUpFront_ForNetworkFolders()
        {
            DiffItem item = new DiffItem("x.txt", null, MakeFile("x.txt", 1, T0), DiffType.RightOnly, null);
            SyncPlan plan = new SyncPlanner(new CompareOptions()).CreatePlan(new[] { item }, SyncMode.Mirror, null);

            ExecutorOptions options = new ExecutorOptions(_left, @"\\no-such-server\share");
            options.UseRecycleBin = true;

            Assert.Throws<InvalidOperationException>(() =>
                new SyncExecutor().Execute(plan, options, null, CancellationToken.None));
        }

        [Test]
        public void Log_ReceivesOneLinePerAction()
        {
            Write(_left, "a.txt", "x", T0);
            List<string> lines = new List<string>();

            CompareOptions compareOptions = new CompareOptions();
            FolderScanner scanner = new FolderScanner(new ScanOptions());
            IReadOnlyList<DiffItem> diffs = new FolderComparer(compareOptions, null).Compare(
                scanner.Scan(_left, ScanSide.Left, null, CancellationToken.None),
                scanner.Scan(_right, ScanSide.Right, null, CancellationToken.None));
            SyncPlan plan = new SyncPlanner(compareOptions).CreatePlan(diffs, SyncMode.Mirror, null);

            ExecutorOptions options = new ExecutorOptions(_left, _right);
            options.Log = lines.Add;
            ExecutionReport report = new SyncExecutor().Execute(plan, options, null, CancellationToken.None);

            Assert.That(lines.Count, Is.EqualTo(1));
            Assert.That(lines[0], Does.Contain("a.txt"));
            Assert.That(report.ToLogText(), Does.Contain("1 succeeded"));
        }
    }
}
