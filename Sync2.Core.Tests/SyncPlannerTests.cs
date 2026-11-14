using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Sync2.Core.Comparison;
using Sync2.Core.Models;
using Sync2.Core.Planning;
using static Sync2.Core.Tests.TestData;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class SyncPlannerTests
    {
        private static SyncPlanner CreatePlanner()
        {
            return new SyncPlanner(new CompareOptions());
        }

        private static SyncAction PlanSingle(DiffItem diff, SyncMode mode, SyncSnapshot snapshot = null)
        {
            SyncPlan plan = CreatePlanner().CreatePlan(new[] { diff }, mode, snapshot);
            Assert.That(plan.Actions.Count, Is.EqualTo(1));
            return plan.Actions[0];
        }

        private static DiffItem Diff(string path, FileEntry left, FileEntry right, DiffType type, string note = null)
        {
            return new DiffItem(path, left, right, type, note);
        }

        // ---- Mirror ----------------------------------------------------------------------------

        [Test]
        public void Mirror_LeftOnly_CopiesRight_And_RightOnly_DeletesRight()
        {
            SyncAction copy = PlanSingle(Diff("a", MakeFile("a", 1, T0), null, DiffType.LeftOnly), SyncMode.Mirror);
            Assert.That(copy.Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
            Assert.That(copy.Authorized, Is.True);

            SyncAction delete = PlanSingle(Diff("b", null, MakeFile("b", 1, T0), DiffType.RightOnly), SyncMode.Mirror);
            Assert.That(delete.Type, Is.EqualTo(SyncActionType.DeleteRight));
            Assert.That(delete.Authorized, Is.True);
        }

        [Test]
        public void Mirror_RightNewer_StillOverwritesFromLeft()
        {
            SyncAction action = PlanSingle(
                Diff("a", MakeFile("a", 1, T0), MakeFile("a", 1, T0.AddHours(5)), DiffType.RightNewer), SyncMode.Mirror);
            Assert.That(action.Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
            Assert.That(action.OverwritesTarget, Is.True);
        }

        [Test]
        public void Mirror_Conflict_IsPlannedButUnauthorized()
        {
            SyncAction action = PlanSingle(
                Diff("a", MakeFile("a", 1, T0), MakeFile("a", 2, T0), DiffType.Conflict, "x"), SyncMode.Mirror);
            Assert.That(action.IsConflict, Is.True);
            Assert.That(action.Authorized, Is.False);
            Assert.That(action.Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
        }

        [Test]
        public void EqualItems_AreNotPlanned()
        {
            DiffItem equal = Diff("a", MakeFile("a", 1, T0), MakeFile("a", 1, T0), DiffType.Equal);
            SyncPlan plan = CreatePlanner().CreatePlan(new[] { equal }, SyncMode.Mirror, null);
            Assert.That(plan.Actions, Is.Empty);
        }

        [Test]
        public void ErrorItems_AreSkippedAndUnauthorized()
        {
            SyncAction action = PlanSingle(
                Diff("a", MakeFile("a", 1, T0), MakeFile("a", 1, T0), DiffType.Error, "locked"), SyncMode.TwoWay);
            Assert.That(action.Type, Is.EqualTo(SyncActionType.None));
            Assert.That(action.Authorized, Is.False);
        }

        // ---- Update ----------------------------------------------------------------------------

        [Test]
        public void Update_NeverDeletes_AndKeepsNewerRightFiles()
        {
            SyncAction rightOnly = PlanSingle(Diff("a", null, MakeFile("a", 1, T0), DiffType.RightOnly), SyncMode.Update);
            Assert.That(rightOnly.Type, Is.EqualTo(SyncActionType.None));

            SyncAction rightNewer = PlanSingle(
                Diff("b", MakeFile("b", 1, T0), MakeFile("b", 1, T0.AddHours(3)), DiffType.RightNewer), SyncMode.Update);
            Assert.That(rightNewer.Type, Is.EqualTo(SyncActionType.None));

            SyncAction leftNewer = PlanSingle(
                Diff("c", MakeFile("c", 1, T0.AddHours(3)), MakeFile("c", 1, T0), DiffType.LeftNewer), SyncMode.Update);
            Assert.That(leftNewer.Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
        }

        // ---- Two-way ---------------------------------------------------------------------------

        [Test]
        public void TwoWay_NoSnapshot_NewFilesCopyTowardMissingSide_NewerWins()
        {
            Assert.That(PlanSingle(Diff("a", MakeFile("a", 1, T0), null, DiffType.LeftOnly), SyncMode.TwoWay).Type,
                        Is.EqualTo(SyncActionType.CopyLeftToRight));
            Assert.That(PlanSingle(Diff("a", null, MakeFile("a", 1, T0), DiffType.RightOnly), SyncMode.TwoWay).Type,
                        Is.EqualTo(SyncActionType.CopyRightToLeft));
            Assert.That(PlanSingle(
                            Diff("a", MakeFile("a", 1, T0), MakeFile("a", 2, T0.AddHours(2)), DiffType.RightNewer),
                            SyncMode.TwoWay).Type,
                        Is.EqualTo(SyncActionType.CopyRightToLeft));
        }

        [Test]
        public void TwoWay_UnchangedLeftFileMissingOnRight_PropagatesDeletion()
        {
            SyncSnapshot snapshot = new SyncSnapshot();
            snapshot.Entries["a.txt"] = new SnapshotEntry(false, 10, T0, 10, T0);

            SyncAction action = PlanSingle(
                Diff("a.txt", MakeFile("a.txt", 10, T0), null, DiffType.LeftOnly), SyncMode.TwoWay, snapshot);

            Assert.That(action.Type, Is.EqualTo(SyncActionType.DeleteLeft));
            Assert.That(action.Authorized, Is.True);
        }

        [Test]
        public void TwoWay_ChangedLeftFileMissingOnRight_IsUnauthorizedConflict()
        {
            SyncSnapshot snapshot = new SyncSnapshot();
            snapshot.Entries["a.txt"] = new SnapshotEntry(false, 10, T0, 10, T0);

            SyncAction action = PlanSingle(
                Diff("a.txt", MakeFile("a.txt", 99, T0.AddDays(1)), null, DiffType.LeftOnly), SyncMode.TwoWay, snapshot);

            Assert.That(action.IsConflict, Is.True);
            Assert.That(action.Authorized, Is.False);
            Assert.That(action.Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
        }

        [Test]
        public void TwoWay_ChangeOnLeftOnly_CopiesLeftToRight()
        {
            SyncSnapshot snapshot = new SyncSnapshot();
            snapshot.Entries["a.txt"] = new SnapshotEntry(false, 10, T0, 10, T0);

            SyncAction action = PlanSingle(
                Diff("a.txt", MakeFile("a.txt", 20, T0.AddMinutes(5)), MakeFile("a.txt", 10, T0), DiffType.LeftNewer),
                SyncMode.TwoWay, snapshot);

            Assert.That(action.Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
            Assert.That(action.Authorized, Is.True);
        }

        [Test]
        public void TwoWay_ChangeOnBothSides_IsConflict()
        {
            SyncSnapshot snapshot = new SyncSnapshot();
            snapshot.Entries["a.txt"] = new SnapshotEntry(false, 10, T0, 10, T0);

            SyncAction action = PlanSingle(
                Diff("a.txt", MakeFile("a.txt", 20, T0.AddMinutes(5)), MakeFile("a.txt", 15, T0.AddMinutes(3)),
                     DiffType.LeftNewer),
                SyncMode.TwoWay, snapshot);

            Assert.That(action.IsConflict, Is.True);
            Assert.That(action.Authorized, Is.False);
            Assert.That(action.Type, Is.EqualTo(SyncActionType.None));
        }

        [Test]
        public void TwoWay_RightFileRestoredWithOlderTimestamp_StillPropagatesRightToLeft()
        {
            SyncSnapshot snapshot = new SyncSnapshot();
            snapshot.Entries["a.txt"] = new SnapshotEntry(false, 10, T0, 10, T0);

            // Left unchanged since last sync; right was replaced by an older, different file.
            SyncAction action = PlanSingle(
                Diff("a.txt", MakeFile("a.txt", 10, T0), MakeFile("a.txt", 12, T0.AddHours(-5)), DiffType.LeftNewer),
                SyncMode.TwoWay, snapshot);

            Assert.That(action.Type, Is.EqualTo(SyncActionType.CopyRightToLeft));
        }

        [Test]
        public void TwoWay_FolderDeletion_IsDowngraded_WhenItHoldsNewItems()
        {
            SyncSnapshot snapshot = new SyncSnapshot();
            snapshot.Entries["d"] = new SnapshotEntry(true, 0, T0, 0, T0);
            snapshot.Entries["d\\old.txt"] = new SnapshotEntry(false, 5, T0, 5, T0);

            List<DiffItem> diffs = new List<DiffItem>
            {
                Diff("d", MakeDir("d"), null, DiffType.LeftOnly),
                Diff("d\\old.txt", MakeFile("d\\old.txt", 5, T0), null, DiffType.LeftOnly),
                Diff("d\\new.txt", MakeFile("d\\new.txt", 7, T0), null, DiffType.LeftOnly)
            };

            SyncPlan plan = CreatePlanner().CreatePlan(diffs, SyncMode.TwoWay, snapshot);
            Dictionary<string, SyncAction> byPath = plan.Actions.ToDictionary(a => a.RelativePath);

            Assert.That(byPath["d\\old.txt"].Type, Is.EqualTo(SyncActionType.DeleteLeft));
            Assert.That(byPath["d\\new.txt"].Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
            Assert.That(byPath["d"].Type, Is.EqualTo(SyncActionType.None));
            Assert.That(byPath["d"].Authorized, Is.False);
        }

        [Test]
        public void TwoWay_FolderDeletion_Proceeds_WhenEverythingInsideIsDeleted()
        {
            SyncSnapshot snapshot = new SyncSnapshot();
            snapshot.Entries["d"] = new SnapshotEntry(true, 0, T0, 0, T0);
            snapshot.Entries["d\\old.txt"] = new SnapshotEntry(false, 5, T0, 5, T0);

            List<DiffItem> diffs = new List<DiffItem>
            {
                Diff("d", MakeDir("d"), null, DiffType.LeftOnly),
                Diff("d\\old.txt", MakeFile("d\\old.txt", 5, T0), null, DiffType.LeftOnly)
            };

            SyncPlan plan = CreatePlanner().CreatePlan(diffs, SyncMode.TwoWay, snapshot);
            Dictionary<string, SyncAction> byPath = plan.Actions.ToDictionary(a => a.RelativePath);

            Assert.That(byPath["d"].Type, Is.EqualTo(SyncActionType.DeleteLeft));
            Assert.That(byPath["d"].Authorized, Is.True);
        }

        // ---- Overrides and summary -------------------------------------------------------------

        [Test]
        public void Override_RejectsOperationsOnMissingSide()
        {
            SyncAction action = PlanSingle(Diff("a", MakeFile("a", 1, T0), null, DiffType.LeftOnly), SyncMode.Mirror);
            Assert.Throws<InvalidOperationException>(() => action.Override(SyncActionType.CopyRightToLeft));
            Assert.Throws<InvalidOperationException>(() => action.Override(SyncActionType.DeleteRight));
        }

        [Test]
        public void Override_ChangesDirection_And_Authorizes()
        {
            SyncAction action = PlanSingle(
                Diff("a", MakeFile("a", 1, T0), MakeFile("a", 2, T0), DiffType.Conflict, "x"), SyncMode.TwoWay);
            Assert.That(action.Authorized, Is.False);

            action.Override(SyncActionType.CopyRightToLeft);

            Assert.That(action.Type, Is.EqualTo(SyncActionType.CopyRightToLeft));
            Assert.That(action.Authorized, Is.True);
        }

        [Test]
        public void Summary_CountsOnlyAuthorizedActions()
        {
            List<DiffItem> diffs = new List<DiffItem>
            {
                Diff("a", MakeFile("a", 100, T0), null, DiffType.LeftOnly),
                Diff("b", MakeFile("b", 50, T0), null, DiffType.LeftOnly),
                Diff("c", null, MakeFile("c", 1, T0), DiffType.RightOnly),
                Diff("d", MakeFile("d", 1, T0), MakeFile("d", 2, T0), DiffType.Conflict, "x")
            };

            SyncPlan plan = CreatePlanner().CreatePlan(diffs, SyncMode.Mirror, null);
            plan.Actions.First(a => a.RelativePath == "b").Authorized = false;

            PlanSummary summary = plan.GetSummary();

            Assert.That(summary.CopyToRight, Is.EqualTo(1));
            Assert.That(summary.DeleteRight, Is.EqualTo(1));
            Assert.That(summary.BytesToCopy, Is.EqualTo(100));
            Assert.That(summary.UnresolvedConflicts, Is.EqualTo(1));
        }
    }
}

namespace Sync2.Core.Tests
{
    [NUnit.Framework.TestFixture]
    public class TwoWayNoDeleteTests
    {
        private static Sync2.Core.Models.SyncAction PlanSingle(
            Sync2.Core.Models.DiffItem diff, Sync2.Core.Models.SyncSnapshot snapshot)
        {
            Sync2.Core.Planning.SyncPlanner planner = new Sync2.Core.Planning.SyncPlanner(new Sync2.Core.Comparison.CompareOptions());
            return planner.CreatePlan(new[] { diff }, Sync2.Core.Models.SyncMode.TwoWayNoDelete, snapshot).Actions[0];
        }

        [NUnit.Framework.Test]
        public void MissingOnRight_IsCopiedBack_EvenWhenSnapshotSaysItExistedAndIsUnchanged()
        {
            System.DateTime t = TestData.T0;
            Sync2.Core.Models.SyncSnapshot snapshot = new Sync2.Core.Models.SyncSnapshot();
            snapshot.Entries["a.txt"] = new Sync2.Core.Models.SnapshotEntry(false, 10, t, 10, t);

            Sync2.Core.Models.SyncAction action = PlanSingle(
                new Sync2.Core.Models.DiffItem("a.txt", TestData.MakeFile("a.txt", 10, t), null, Sync2.Core.Models.DiffType.LeftOnly, null),
                snapshot);

            NUnit.Framework.Assert.That(action.Type, NUnit.Framework.Is.EqualTo(Sync2.Core.Models.SyncActionType.CopyLeftToRight));
            NUnit.Framework.Assert.That(action.Authorized, NUnit.Framework.Is.True);
            NUnit.Framework.Assert.That(action.IsConflict, NUnit.Framework.Is.False);
        }

        [NUnit.Framework.Test]
        public void MissingOnLeft_IsCopiedBack()
        {
            Sync2.Core.Models.SyncAction action = PlanSingle(
                new Sync2.Core.Models.DiffItem("b.txt", null, TestData.MakeFile("b.txt", 5, TestData.T0), Sync2.Core.Models.DiffType.RightOnly, null),
                null);

            NUnit.Framework.Assert.That(action.Type, NUnit.Framework.Is.EqualTo(Sync2.Core.Models.SyncActionType.CopyRightToLeft));
            NUnit.Framework.Assert.That(action.Authorized, NUnit.Framework.Is.True);
        }

        [NUnit.Framework.Test]
        public void ChangedOnOneSide_IsPropagated_AndBothChanged_IsConflict()
        {
            System.DateTime t = TestData.T0;
            Sync2.Core.Models.SyncSnapshot snapshot = new Sync2.Core.Models.SyncSnapshot();
            snapshot.Entries["a.txt"] = new Sync2.Core.Models.SnapshotEntry(false, 10, t, 10, t);

            Sync2.Core.Models.SyncAction oneSide = PlanSingle(
                new Sync2.Core.Models.DiffItem("a.txt", TestData.MakeFile("a.txt", 20, t.AddMinutes(5)), TestData.MakeFile("a.txt", 10, t),
                                               Sync2.Core.Models.DiffType.LeftNewer, null), snapshot);
            NUnit.Framework.Assert.That(oneSide.Type, NUnit.Framework.Is.EqualTo(Sync2.Core.Models.SyncActionType.CopyLeftToRight));

            Sync2.Core.Models.SyncAction both = PlanSingle(
                new Sync2.Core.Models.DiffItem("a.txt", TestData.MakeFile("a.txt", 20, t.AddMinutes(5)), TestData.MakeFile("a.txt", 15, t.AddMinutes(3)),
                                               Sync2.Core.Models.DiffType.LeftNewer, null), snapshot);
            NUnit.Framework.Assert.That(both.IsConflict, NUnit.Framework.Is.True);
            NUnit.Framework.Assert.That(both.Authorized, NUnit.Framework.Is.False);
        }
    }
}
