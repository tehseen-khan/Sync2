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
    public class FolderGroupingTests
    {
        private static DiffItem LeftDir(string path) { return new DiffItem(path, MakeDir(path), null, DiffType.LeftOnly, null); }
        private static DiffItem LeftFile(string path, long size) { return new DiffItem(path, MakeFile(path, size, T0), null, DiffType.LeftOnly, null); }
        private static DiffItem RightDir(string path) { return new DiffItem(path, null, MakeDir(path), DiffType.RightOnly, null); }
        private static DiffItem RightFile(string path, long size) { return new DiffItem(path, null, MakeFile(path, size, T0), DiffType.RightOnly, null); }

        private static IReadOnlyList<FolderGroup> Group(SyncMode mode, DiffItem[] diffs,
                                                        Action<Dictionary<string, SyncAction>> adjustPlan = null)
        {
            SyncPlan plan = new SyncPlanner(new CompareOptions()).CreatePlan(diffs, mode, null);
            Dictionary<string, SyncAction> actions = plan.Actions.ToDictionary(a => a.RelativePath, StringComparer.OrdinalIgnoreCase);
            if (adjustPlan != null)
                adjustPlan(actions);
            return FolderGrouping.Build(diffs, actions);
        }

        [Test]
        public void OneSidedFolder_BecomesOneGroup_WithCountsAndSize()
        {
            DiffItem[] diffs =
            {
                LeftDir("Photos"), LeftFile("Photos\\a.jpg", 100), LeftFile("Photos\\b.jpg", 200),
                LeftDir("Photos\\2025"), LeftFile("Photos\\2025\\c.jpg", 300)
            };

            IReadOnlyList<FolderGroup> groups = Group(SyncMode.Mirror, diffs);

            Assert.That(groups.Count, Is.EqualTo(1), "nested folders must not form a second group");
            FolderGroup group = groups[0];
            Assert.That(group.Root.RelativePath, Is.EqualTo("Photos"));
            Assert.That(group.FileCount, Is.EqualTo(3));
            Assert.That(group.FolderCount, Is.EqualTo(1));
            Assert.That(group.TotalBytes, Is.EqualTo(600));
            Assert.That(group.MemberItems.Count, Is.EqualTo(4));
            Assert.That(group.RootAction.Type, Is.EqualTo(SyncActionType.CopyLeftToRight));
            Assert.That(group.AllActions().Count(), Is.EqualTo(5));
        }

        [Test]
        public void SiblingWithSimilarName_IsNotAMember()
        {
            // "a.txt" sorts between "a" and "a\b.txt" but is not inside folder "a".
            DiffItem[] diffs = { LeftDir("a"), LeftFile("a.txt", 5), LeftFile("a\\b.txt", 7) };

            FolderGroup group = Group(SyncMode.Mirror, diffs).Single();

            Assert.That(group.MemberItems.Select(m => m.RelativePath), Is.EqualTo(new[] { "a\\b.txt" }));
            Assert.That(group.TotalBytes, Is.EqualTo(7));
        }

        [Test]
        public void RightOnlyFolder_InMirror_IsADeleteGroup()
        {
            DiffItem[] diffs = { RightDir("Old"), RightFile("Old\\x.txt", 10), RightFile("Old\\y.txt", 20) };

            FolderGroup group = Group(SyncMode.Mirror, diffs).Single();

            Assert.That(group.RootAction.Type, Is.EqualTo(SyncActionType.DeleteRight));
            Assert.That(group.MemberActions.All(a => a.Type == SyncActionType.DeleteRight), Is.True);
        }

        [Test]
        public void DeviatingMember_PreventsGroup_ButUniformSubfolderStillGroups()
        {
            DiffItem[] diffs =
            {
                LeftDir("Docs"), LeftFile("Docs\\x.txt", 1),
                LeftDir("Docs\\Sub"), LeftFile("Docs\\Sub\\y.txt", 2)
            };

            IReadOnlyList<FolderGroup> groups = Group(SyncMode.Mirror, diffs,
                actions => actions["Docs\\x.txt"].Override(SyncActionType.None));

            Assert.That(groups.Count, Is.EqualTo(1));
            Assert.That(groups[0].Root.RelativePath, Is.EqualTo("Docs\\Sub"));
        }

        [Test]
        public void EmptyFolder_IsNotGrouped()
        {
            Assert.That(Group(SyncMode.Mirror, new[] { LeftDir("Empty") }), Is.Empty);
        }

        [Test]
        public void FolderOnBothSides_IsNotGrouped_EvenWithOneSidedContent()
        {
            DiffItem equalDir = new DiffItem("Shared", MakeDir("Shared"), MakeDir("Shared"), DiffType.Equal, null);
            DiffItem[] diffs = { equalDir, LeftFile("Shared\\new.txt", 5) };

            Assert.That(Group(SyncMode.Mirror, diffs), Is.Empty);
        }

        [Test]
        public void TwoSiblingFolders_FormTwoGroups_SortedByPath()
        {
            DiffItem[] diffs = { LeftDir("B"), LeftFile("B\\1", 1), LeftDir("A"), LeftFile("A\\1", 1) };

            IReadOnlyList<FolderGroup> groups = Group(SyncMode.Mirror, diffs);

            Assert.That(groups.Select(g => g.Root.RelativePath), Is.EqualTo(new[] { "A", "B" }));
        }

        [Test]
        public void UpdateMode_KeptRightOnlyFolder_IsGroupedAsNoAction()
        {
            DiffItem[] diffs = { RightDir("Keep"), RightFile("Keep\\x.txt", 3) };

            FolderGroup group = Group(SyncMode.Update, diffs).Single();

            Assert.That(group.RootAction.Type, Is.EqualTo(SyncActionType.None));
        }
    }
}
