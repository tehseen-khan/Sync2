using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Sync2.Core.Comparison;
using Sync2.Core.Models;
using Sync2.Core.Network;
using Sync2.Core.Planning;
using Sync2.Core.Profiles;
using static Sync2.Core.Tests.TestData;

namespace Sync2.Core.Tests
{
    internal static class Diffs
    {
        public static DiffItem LeftFile(string path, long size, DateTime time)
        {
            return new DiffItem(path, MakeFile(path, size, time), null, DiffType.LeftOnly, null);
        }

        public static DiffItem RightFile(string path, long size, DateTime time)
        {
            return new DiffItem(path, null, MakeFile(path, size, time), DiffType.RightOnly, null);
        }

        public static DiffItem LeftDir(string path)
        {
            return new DiffItem(path, MakeDir(path), null, DiffType.LeftOnly, null);
        }

        public static DiffItem RightDir(string path)
        {
            return new DiffItem(path, null, MakeDir(path), DiffType.RightOnly, null);
        }

        public static DiffItem EqualDir(string path)
        {
            return new DiffItem(path, MakeDir(path), MakeDir(path), DiffType.Equal, null);
        }

        public static SyncSnapshot Snapshot(params string[] filePaths)
        {
            SyncSnapshot snapshot = new SyncSnapshot();
            foreach (string path in filePaths)
                snapshot.Entries[path] = new SnapshotEntry(false, 1000, T0, 1000, T0);
            return snapshot;
        }

        public static void AddFolder(SyncSnapshot snapshot, string path)
        {
            snapshot.Entries[path] = new SnapshotEntry(true, 0, T0, 0, T0);
        }
    }

    [TestFixture]
    public class UpdateHistoryTests
    {
        private static SyncAction PlanSingle(DiffItem diff, SyncSnapshot snapshot)
        {
            return new SyncPlanner(new CompareOptions()).CreatePlan(new[] { diff }, SyncMode.Update, snapshot).Actions.Single();
        }

        [Test]
        public void FileRemovedFromBackup_IsNotCopiedAgain_WhenUnchangedOnLeft()
        {
            SyncAction action = PlanSingle(Diffs.LeftFile("a.txt", 1000, T0), Diffs.Snapshot("a.txt"));

            Assert.That(action.Type, Is.EqualTo(SyncActionType.None));
            Assert.That(action.Reason, Does.Contain("not copied again"));
        }

        [Test]
        public void FileRemovedFromBackup_ButChangedOnLeft_IsAnUnauthorizedConflict()
        {
            SyncAction action = PlanSingle(Diffs.LeftFile("a.txt", 2000, T0.AddHours(3)), Diffs.Snapshot("a.txt"));

            Assert.That(action.Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
            Assert.That(action.IsConflict, Is.True);
            Assert.That(action.Authorized, Is.False);
        }

        [Test]
        public void NewFileOnLeft_IsCopied()
        {
            SyncAction action = PlanSingle(Diffs.LeftFile("new.txt", 10, T0), Diffs.Snapshot("other.txt"));
            Assert.That(action.Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
            Assert.That(action.Authorized, Is.True);
        }

        [Test]
        public void DeletionOnLeft_IsNeverPropagated()
        {
            SyncAction action = PlanSingle(Diffs.RightFile("a.txt", 1000, T0), Diffs.Snapshot("a.txt"));
            Assert.That(action.Type, Is.EqualTo(SyncActionType.None));
            Assert.That(action.Reason, Does.Contain("never deletes"));
        }

        [Test]
        public void ChangeOnLeftOnly_IsCopied()
        {
            // Only the left changed since the last sync; the right still matches the recorded state.
            DiffItem diff = new DiffItem("a.txt", MakeFile("a.txt", 2000, T0.AddMinutes(1)),
                                         MakeFile("a.txt", 1000, T0), DiffType.LeftNewer, null);
            SyncAction action = PlanSingle(diff, Diffs.Snapshot("a.txt"));
            Assert.That(action.Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
        }

        [Test]
        public void ChangeOnRightOnly_IsKept()
        {
            DiffItem diff = new DiffItem("a.txt", MakeFile("a.txt", 1000, T0),
                                         MakeFile("a.txt", 3000, T0.AddHours(2)), DiffType.RightNewer, null);
            SyncAction action = PlanSingle(diff, Diffs.Snapshot("a.txt"));
            Assert.That(action.Type, Is.EqualTo(SyncActionType.None));
            Assert.That(action.IsConflict, Is.False);
        }

        [Test]
        public void ChangeOnBothSides_IsAConflict()
        {
            DiffItem diff = new DiffItem("a.txt", MakeFile("a.txt", 2000, T0.AddHours(1)),
                                         MakeFile("a.txt", 3000, T0.AddHours(2)), DiffType.RightNewer, null);
            SyncAction action = PlanSingle(diff, Diffs.Snapshot("a.txt"));
            Assert.That(action.IsConflict, Is.True);
            Assert.That(action.Authorized, Is.False);
        }
    }

    [TestFixture]
    public class MoveDetectionTests
    {
        private static SyncPlan Plan(SyncMode mode, DiffItem[] diffs, SyncSnapshot snapshot = null,
                                     Func<string, string, bool> verifier = null, bool enabled = true)
        {
            MoveDetectionOptions moves = new MoveDetectionOptions();
            moves.Enabled = enabled;
            moves.ContentVerifier = verifier;
            return new SyncPlanner(new CompareOptions()).CreatePlan(diffs, mode, snapshot, moves);
        }

        [Test]
        public void Mirror_FileMovedToAnotherFolder_BecomesOneMoveOnRight()
        {
            DiffItem[] diffs =
            {
                Diffs.EqualDir("a"), Diffs.LeftDir("b"),
                Diffs.LeftFile("b\\x.doc", 1000, T0), Diffs.RightFile("a\\x.doc", 1000, T0)
            };

            SyncPlan plan = Plan(SyncMode.Mirror, diffs);

            Assert.That(plan.Actions.Count, Is.EqualTo(2), "the new folder is created, the file is renamed");
            SyncAction move = plan.Actions.Single(a => a.IsMove);
            Assert.That(move.Type, Is.EqualTo(SyncActionType.MoveOnRight));
            Assert.That(move.RelativePath, Is.EqualTo("b\\x.doc"));
            Assert.That(move.MoveFrom.RelativePath, Is.EqualTo("a\\x.doc"));
            Assert.That(move.Authorized, Is.True);
            Assert.That(move.BytesToCopy, Is.EqualTo(0));
            Assert.That(plan.MergedPaths, Has.Member("a\\x.doc"));
            Assert.That(plan.GetSummary().Moves, Is.EqualTo(1));
        }

        [Test]
        public void Rename_NeedsContentConfirmation()
        {
            DiffItem[] diffs =
            {
                Diffs.EqualDir("a"), Diffs.LeftFile("a\\new.txt", 500, T0), Diffs.RightFile("a\\old.txt", 500, T0)
            };

            SyncPlan confirmed = Plan(SyncMode.Mirror, diffs, null, (l, r) => true);
            Assert.That(confirmed.Actions.Count, Is.EqualTo(1));
            Assert.That(confirmed.Actions[0].Type, Is.EqualTo(SyncActionType.MoveOnRight));

            Assert.That(Plan(SyncMode.Mirror, diffs, null, (l, r) => false).Actions.Any(a => a.IsMove), Is.False,
                        "different content: copy + delete");
            Assert.That(Plan(SyncMode.Mirror, diffs, null, null).Actions.Any(a => a.IsMove), Is.False,
                        "no way to verify: copy + delete");
        }

        [Test]
        public void AmbiguousLookAlikes_AreNotPaired()
        {
            DiffItem[] diffs =
            {
                Diffs.LeftFile("x\\r.txt", 50, T0), Diffs.LeftFile("y\\r.txt", 50, T0),
                Diffs.RightFile("p\\r.txt", 50, T0), Diffs.RightFile("q\\r.txt", 50, T0)
            };

            Assert.That(Plan(SyncMode.Mirror, diffs, null, (l, r) => true).Actions.Any(a => a.IsMove), Is.False);
        }

        [Test]
        public void EmptyFiles_AndDifferentTimes_AreNotPaired()
        {
            DiffItem[] empty = { Diffs.LeftFile("n\\e.txt", 0, T0), Diffs.RightFile("o\\e.txt", 0, T0) };
            Assert.That(Plan(SyncMode.Mirror, empty).Actions.Any(a => a.IsMove), Is.False);

            DiffItem[] otherTime = { Diffs.LeftFile("n\\f.txt", 10, T0), Diffs.RightFile("o\\f.txt", 10, T0.AddDays(1)) };
            Assert.That(Plan(SyncMode.Mirror, otherTime).Actions.Any(a => a.IsMove), Is.False);
        }

        [Test]
        public void Disabled_ChangesNothing()
        {
            DiffItem[] diffs = { Diffs.LeftFile("b\\x.doc", 1000, T0), Diffs.RightFile("a\\x.doc", 1000, T0) };
            Assert.That(Plan(SyncMode.Mirror, diffs, null, null, false).Actions.Any(a => a.IsMove), Is.False);
        }

        [Test]
        public void TwoWay_NeedsHistory_ToKnowWhichSideMoved()
        {
            DiffItem[] diffs = { Diffs.LeftFile("b\\x.doc", 1000, T0), Diffs.RightFile("a\\x.doc", 1000, T0) };

            Assert.That(Plan(SyncMode.TwoWay, diffs, null).Actions.Any(a => a.IsMove), Is.False, "first sync");

            SyncPlan plan = Plan(SyncMode.TwoWay, diffs, Diffs.Snapshot("a\\x.doc"));
            Assert.That(plan.Actions.Count, Is.EqualTo(1));
            Assert.That(plan.Actions[0].Type, Is.EqualTo(SyncActionType.MoveOnRight), "left moved it: replay on the right");
        }

        [Test]
        public void MoveOnTheRightSide_IsReplayedOnTheLeft_ExceptInUpdateMode()
        {
            DiffItem[] diffs = { Diffs.LeftFile("a\\x.doc", 1000, T0), Diffs.RightFile("b\\x.doc", 1000, T0) };
            SyncSnapshot snapshot = Diffs.Snapshot("a\\x.doc");

            SyncPlan twoWay = Plan(SyncMode.TwoWay, diffs, snapshot);
            Assert.That(twoWay.Actions.Single().Type, Is.EqualTo(SyncActionType.MoveOnLeft));
            Assert.That(twoWay.Actions.Single().RelativePath, Is.EqualTo("b\\x.doc"));
            Assert.That(twoWay.Actions.Single().MoveFrom.RelativePath, Is.EqualTo("a\\x.doc"));

            Assert.That(Plan(SyncMode.TwoWayNoDelete, diffs, snapshot).Actions.Single().Type, Is.EqualTo(SyncActionType.MoveOnLeft));
            Assert.That(Plan(SyncMode.Update, diffs, snapshot).Actions.Any(a => a.IsMove), Is.False,
                        "update mode never changes the left side");
        }

        [Test]
        public void UpdateMode_ReplaysALeftMoveOnTheRight()
        {
            DiffItem[] diffs = { Diffs.LeftFile("b\\x.doc", 1000, T0), Diffs.RightFile("a\\x.doc", 1000, T0) };
            Assert.That(Plan(SyncMode.Update, diffs, Diffs.Snapshot("a\\x.doc")).Actions.Single().Type,
                        Is.EqualTo(SyncActionType.MoveOnRight));
        }

        [Test]
        public void Mirror_WholeFolderMove_BecomesOneFolderMove()
        {
            DiffItem[] diffs =
            {
                Diffs.LeftDir("New"), Diffs.LeftFile("New\\1.txt", 10, T0), Diffs.LeftDir("New\\sub"), Diffs.LeftFile("New\\sub\\2.txt", 20, T0),
                Diffs.RightDir("Old"), Diffs.RightFile("Old\\1.txt", 10, T0), Diffs.RightDir("Old\\sub"), Diffs.RightFile("Old\\sub\\2.txt", 20, T0)
            };

            SyncPlan plan = Plan(SyncMode.Mirror, diffs);

            SyncAction move = plan.Actions.Single();
            Assert.That(move.Type, Is.EqualTo(SyncActionType.MoveOnRight));
            Assert.That(move.RelativePath, Is.EqualTo("New"));
            Assert.That(move.MoveFrom.RelativePath, Is.EqualTo("Old"));
            Assert.That(move.IsDirectory, Is.True);
            Assert.That(move.MoveMembers.Count, Is.EqualTo(3));
            Assert.That(plan.MergedPaths, Is.SupersetOf(new[]
            {
                "Old", "Old\\1.txt", "Old\\sub", "Old\\sub\\2.txt", "New\\1.txt", "New\\sub", "New\\sub\\2.txt"
            }));
            Assert.That(plan.MergedPaths, Has.No.Member("New"));
        }

        [Test]
        public void FolderWithExtraContent_FallsBackToFileMoves()
        {
            DiffItem[] diffs =
            {
                Diffs.LeftDir("New"), Diffs.LeftFile("New\\1.txt", 10, T0), Diffs.LeftDir("New\\sub"), Diffs.LeftFile("New\\sub\\2.txt", 20, T0),
                Diffs.RightDir("Old"), Diffs.RightFile("Old\\1.txt", 10, T0), Diffs.RightDir("Old\\sub"), Diffs.RightFile("Old\\sub\\2.txt", 20, T0),
                Diffs.RightFile("Old\\extra.txt", 7, T0)
            };

            SyncPlan plan = Plan(SyncMode.Mirror, diffs);

            Assert.That(plan.Actions.Count(a => a.IsMove), Is.EqualTo(2));
            Assert.That(plan.Actions.Any(a => a.IsMove && a.IsDirectory), Is.False);
            Assert.That(plan.Actions.Single(a => a.RelativePath == "Old\\extra.txt").Type, Is.EqualTo(SyncActionType.DeleteRight));
        }

        [Test]
        public void TwoWay_FolderMove_UsesFolderEntriesOfTheHistory()
        {
            DiffItem[] diffs =
            {
                Diffs.LeftDir("New"), Diffs.LeftFile("New\\1.txt", 1000, T0),
                Diffs.RightDir("Old"), Diffs.RightFile("Old\\1.txt", 1000, T0)
            };
            SyncSnapshot snapshot = Diffs.Snapshot("Old\\1.txt");
            Diffs.AddFolder(snapshot, "Old");

            SyncAction move = Plan(SyncMode.TwoWay, diffs, snapshot).Actions.Single();

            Assert.That(move.Type, Is.EqualTo(SyncActionType.MoveOnRight));
            Assert.That(move.IsDirectory, Is.True);
        }

        [Test]
        public void MoveAction_RejectsOtherDirections_AndCanBeSetToDoNothing()
        {
            DiffItem[] diffs = { Diffs.LeftFile("b\\x.doc", 1000, T0), Diffs.RightFile("a\\x.doc", 1000, T0) };
            SyncAction move = Plan(SyncMode.Mirror, diffs).Actions.Single(a => a.IsMove);

            Assert.Throws<InvalidOperationException>(() => move.Override(SyncActionType.CopyLeftToRight));
            Assert.Throws<InvalidOperationException>(() => move.Override(SyncActionType.MoveOnLeft));
            Assert.That(move.AllowedTypes(), Is.EquivalentTo(new[] { SyncActionType.None, SyncActionType.MoveOnRight }));

            move.Override(SyncActionType.None);
            Assert.That(move.Authorized, Is.False);
            move.Override(SyncActionType.MoveOnRight);
            Assert.That(move.Authorized, Is.True);
        }

        [Test]
        public void OrdinaryAction_CannotBecomeAMove()
        {
            DiffItem item = Diffs.LeftFile("a.txt", 1, T0);
            SyncAction copy = new SyncAction(item, SyncActionType.CopyLeftToRight, true, false, null);
            Assert.Throws<InvalidOperationException>(() => copy.Override(SyncActionType.MoveOnRight));
            Assert.Throws<ArgumentException>(() => new SyncAction(item, SyncActionType.MoveOnRight, true, false, null));
        }
    }

    [TestFixture]
    public class PathMacrosTests
    {
        private static readonly DateTime Now = new DateTime(2026, 11, 18, 14, 30, 5); // a Wednesday

        [Test]
        public void DateAndTimeMacros_AreExpanded_CaseInsensitively()
        {
            Assert.That(PathMacros.ExpandText(@"D:\Backup\%date%", Now), Is.EqualTo(@"D:\Backup\2026-11-18"));
            Assert.That(PathMacros.ExpandText(@"D:\%DATE%\%Time%", Now), Is.EqualTo(@"D:\2026-11-18\14-30-05"));
            Assert.That(PathMacros.ExpandText(@"%year%\%month%\%day%", Now), Is.EqualTo(@"2026\11\18"));
            Assert.That(PathMacros.ExpandText("%hour%%min%%sec%", Now), Is.EqualTo("143005"));
            Assert.That(PathMacros.ExpandText("%timestamp%", Now), Is.EqualTo("2026-11-18 143005"));
            Assert.That(PathMacros.ExpandText("%weekday%", Now), Is.EqualTo("Wed"));
        }

        [Test]
        public void EnvironmentVariables_AreExpanded_UnknownOnesStay()
        {
            Environment.SetEnvironmentVariable("SYNC2_TEST_ROOT", @"X:\Tests");
            try
            {
                Assert.That(PathMacros.ExpandText(@"%SYNC2_TEST_ROOT%\data", Now), Is.EqualTo(@"X:\Tests\data"));
                Assert.That(PathMacros.ExpandText(@"C:\%SYNC2_NO_SUCH_VARIABLE%\x", Now), Is.EqualTo(@"C:\%SYNC2_NO_SUCH_VARIABLE%\x"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("SYNC2_TEST_ROOT", null);
            }
        }

        [Test]
        public void VolumeLabel_IsLookedUp_AndCombinedWithTheRest()
        {
            Func<string, string> lookup = label =>
            {
                if (label == "BACKUP-USB")
                    return @"E:\";
                throw new System.IO.DirectoryNotFoundException(label);
            };

            Assert.That(PathMacros.Resolve(@"[BACKUP-USB]\Docs\%date%", Now, lookup), Is.EqualTo(@"E:\Docs\2026-11-18"));
            Assert.That(PathMacros.Resolve("[BACKUP-USB]", Now, lookup), Is.EqualTo(@"E:\"));
            Assert.Throws<System.IO.DirectoryNotFoundException>(() => PathMacros.Resolve(@"[OTHER]\x", Now, lookup));
        }

        [Test]
        public void PlainPaths_PassThrough_AndRealMissingLabelFails()
        {
            Assert.That(PathMacros.Resolve(@"C:\Data", Now), Is.EqualTo(@"C:\Data"));
            Assert.That(PathMacros.Resolve(string.Empty, Now), Is.Empty);
            Assert.That(PathMacros.HasVolumeLabel(@"[USB]\x"), Is.True);
            Assert.That(PathMacros.HasVolumeLabel(@"C:\[x]"), Is.False);
            Assert.Throws<System.IO.DirectoryNotFoundException>(() => PathMacros.Resolve(@"[Sync2NoSuchLabel_q7x]\x", Now));
        }

        [Test]
        public void Profile_ResolvePaths_ResolvesEveryFolder()
        {
            SyncProfile p = new SyncProfile();
            p.Name = "Macros";
            p.LeftPath = @"C:\Work\%year%";
            p.RightPath = @"E:\Backup\%date%";
            p.BackupRoot = @"E:\Bk\%month%";
            p.LeftSources.Add(new SourceFolder(@"C:\A\%day%", "A"));

            SyncProfile resolved = p.ResolvePaths(Now);

            Assert.That(resolved.LeftPath, Is.EqualTo(@"C:\Work\2026"));
            Assert.That(resolved.RightPath, Is.EqualTo(@"E:\Backup\2026-11-18"));
            Assert.That(resolved.BackupRoot, Is.EqualTo(@"E:\Bk\11"));
            Assert.That(resolved.LeftSources[0].FolderPath, Is.EqualTo(@"C:\A\18"));
            Assert.That(p.LeftPath, Is.EqualTo(@"C:\Work\%year%"), "the original stays as typed");
        }

        [Test]
        public void Validation_UnderstandsMacros_AndSkipsUnknownVolumes()
        {
            SyncProfile p = new SyncProfile();
            p.Name = "Macros";
            p.BackupEnabled = false;
            p.LeftPath = @"C:\Work\%year%";
            p.RightPath = @"C:\Work\%year%\Sub";
            Assert.That(p.Validate().Any(m => m.Contains("must be different")), Is.True);

            p.LeftPath = @"[USB-STICK]\Docs";
            p.RightPath = @"C:\Backup";
            Assert.That(p.Validate(), Is.Empty, "overlap cannot be checked before the drive is known");
        }
    }

    [TestFixture]
    public class NewProfileSettingsTests
    {
        private static SyncProfile Valid()
        {
            SyncProfile p = new SyncProfile();
            p.Name = "P";
            p.LeftPath = @"C:\A";
            p.RightPath = @"D:\B";
            p.BackupEnabled = false;
            return p;
        }

        [Test]
        public void Defaults_AreSafe()
        {
            SyncProfile p = new SyncProfile();
            Assert.That(p.DetectMoves, Is.True);
            Assert.That(p.ParallelCopies, Is.EqualTo(1));
            Assert.That(p.UseRecycleBin, Is.False);
            Assert.That(p.BackupEnabled, Is.True);
        }

        [TestCase(0)]
        [TestCase(17)]
        public void ParallelCopies_MustBeBetween1And16(int value)
        {
            SyncProfile p = Valid();
            p.ParallelCopies = value;
            Assert.That(p.Validate().Any(m => m.Contains("between 1 and 16")), Is.True);
        }

        [Test]
        public void RecycleBin_IsRejectedForNetworkFolders_ButNotLocalOnes()
        {
            SyncProfile local = Valid();
            local.UseRecycleBin = true;
            Assert.That(local.Validate(), Is.Empty);

            SyncProfile network = Valid();
            network.UseRecycleBin = true;
            network.RightPath = @"\\nas\share\B";
            Assert.That(network.Validate().Any(m => m.Contains("Recycle Bin is not available")), Is.True);
        }

        [Test]
        public void Settings_SurviveCloneAndJson()
        {
            SyncProfile p = Valid();
            p.DetectMoves = false;
            p.ParallelCopies = 6;
            p.UseRecycleBin = true;

            SyncProfile copy = p.Clone();
            Assert.That(copy.DetectMoves, Is.False);
            Assert.That(copy.ParallelCopies, Is.EqualTo(6));
            Assert.That(copy.UseRecycleBin, Is.True);

            string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Sync2NP_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                ProfileData data = new ProfileData();
                data.Profiles.Add(p);
                ProfileStore store = new ProfileStore(file);
                store.Save(data);
                SyncProfile loaded = store.Load().Profiles.Single();
                Assert.That(loaded.DetectMoves, Is.False);
                Assert.That(loaded.ParallelCopies, Is.EqualTo(6));
                Assert.That(loaded.UseRecycleBin, Is.True);
            }
            finally
            {
                if (System.IO.File.Exists(file))
                    System.IO.File.Delete(file);
            }
        }
    }
}
