using NUnit.Framework;
using Sync2.Core.Models;
using Sync2.Core.Planning;
using static Sync2.Core.Tests.TestData;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class RowFilterTests
    {
        private static SyncAction Action(string path, SyncActionType type, bool authorized)
        {
            FileEntry left = type == SyncActionType.DeleteRight || type == SyncActionType.CopyRightToLeft ? null : MakeFile(path, 1, T0);
            FileEntry right = type == SyncActionType.DeleteRight || type == SyncActionType.CopyRightToLeft ? MakeFile(path, 1, T0) : null;
            if (type == SyncActionType.DeleteLeft)
            {
                left = MakeFile(path, 1, T0);
                right = null;
            }
            DiffType diff = left != null ? DiffType.LeftOnly : DiffType.RightOnly;
            return new SyncAction(new DiffItem(path, left, right, diff, null), type, authorized, false, null);
        }

        [Test]
        public void DefaultFilter_MatchesEverything_IncludingItemsWithoutAction()
        {
            RowFilter filter = new RowFilter();
            Assert.That(filter.Matches(Action("a.txt", SyncActionType.CopyLeftToRight, true), "a.txt"), Is.True);
            Assert.That(filter.Matches(Action("b.txt", SyncActionType.DeleteRight, false), "b.txt"), Is.True);
            Assert.That(filter.Matches(null, "equal.txt"), Is.True);
        }

        [Test]
        public void ActionFilter_ShowsOnlySelectedActions()
        {
            RowFilter filter = new RowFilter();
            filter.ActionTypes.Clear();
            filter.ActionTypes.Add(SyncActionType.DeleteLeft);
            filter.ActionTypes.Add(SyncActionType.DeleteRight);

            Assert.That(filter.Matches(Action("a", SyncActionType.DeleteLeft, true), "a"), Is.True);
            Assert.That(filter.Matches(Action("b", SyncActionType.DeleteRight, true), "b"), Is.True);
            Assert.That(filter.Matches(Action("c", SyncActionType.CopyLeftToRight, true), "c"), Is.False);
            Assert.That(filter.Matches(null, "equal"), Is.False, "items without action count as 'no action'");
        }

        [Test]
        public void NoActionFilter_IncludesEqualItemsAndNoneActions()
        {
            RowFilter filter = new RowFilter();
            filter.ActionTypes.Clear();
            filter.ActionTypes.Add(SyncActionType.None);

            Assert.That(filter.Matches(null, "equal"), Is.True);
            Assert.That(filter.Matches(Action("a", SyncActionType.None, false), "a"), Is.True);
            Assert.That(filter.Matches(Action("b", SyncActionType.CopyLeftToRight, true), "b"), Is.False);
        }

        [Test]
        public void StateFilter_SeparatesCheckedFromUnchecked()
        {
            SyncAction on = Action("a", SyncActionType.CopyLeftToRight, true);
            SyncAction off = Action("b", SyncActionType.CopyLeftToRight, false);

            RowFilter checkedOnly = new RowFilter { ShowUnchecked = false };
            Assert.That(checkedOnly.Matches(on, "a"), Is.True);
            Assert.That(checkedOnly.Matches(off, "b"), Is.False);
            Assert.That(checkedOnly.Matches(null, "equal"), Is.False);

            RowFilter uncheckedOnly = new RowFilter { ShowChecked = false };
            Assert.That(uncheckedOnly.Matches(on, "a"), Is.False);
            Assert.That(uncheckedOnly.Matches(off, "b"), Is.True);
        }

        [Test]
        public void PathFilter_IsCaseInsensitiveSubstring()
        {
            RowFilter filter = new RowFilter { PathContains = "reports\\2026" };
            SyncAction action = Action("x", SyncActionType.CopyLeftToRight, true);

            Assert.That(filter.Matches(action, "Docs\\Reports\\2026\\q1.xlsx"), Is.True);
            Assert.That(filter.Matches(action, "Docs\\Reports\\2025\\q1.xlsx"), Is.False);
        }

        [Test]
        public void Filters_Combine_WithAnd()
        {
            RowFilter filter = new RowFilter { PathContains = "tmp", ShowChecked = true, ShowUnchecked = false };
            filter.ActionTypes.Clear();
            filter.ActionTypes.Add(SyncActionType.DeleteRight);

            Assert.That(filter.Matches(Action("a", SyncActionType.DeleteRight, true), "tmp\\a"), Is.True);
            Assert.That(filter.Matches(Action("a", SyncActionType.DeleteRight, false), "tmp\\a"), Is.False);
            Assert.That(filter.Matches(Action("a", SyncActionType.DeleteRight, true), "docs\\a"), Is.False);
            Assert.That(filter.Matches(Action("a", SyncActionType.CopyLeftToRight, true), "tmp\\a"), Is.False);
        }
    }
}
