using NUnit.Framework;
using Sync2.Core.Scanning;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class GlobFilterTests
    {
        private static GlobFilter Exclude(params string[] patterns)
        {
            return new GlobFilter(new string[0], patterns);
        }

        [Test]
        public void NamePattern_MatchesAtAnyDepth_CaseInsensitive()
        {
            GlobFilter filter = Exclude("*.tmp");
            Assert.That(filter.IsFileIncluded("a.tmp"), Is.False);
            Assert.That(filter.IsFileIncluded("x\\y\\B.TMP"), Is.False);
            Assert.That(filter.IsFileIncluded("x\\y\\b.txt"), Is.True);
        }

        [Test]
        public void FolderPattern_ExcludesNestedFolderAndItsContent()
        {
            GlobFilter filter = Exclude("obj\\");
            Assert.That(filter.IsExcluded("src\\obj", true), Is.True);
            Assert.That(filter.IsFileIncluded("src\\obj\\a.dll"), Is.False);
            Assert.That(filter.IsFileIncluded("src\\a.dll"), Is.True);
        }

        [Test]
        public void FolderPattern_DoesNotExcludeFileWithSameName()
        {
            GlobFilter filter = Exclude("obj\\");
            Assert.That(filter.IsFileIncluded("src\\obj"), Is.True);
        }

        [Test]
        public void AnchoredFolderPattern_MatchesOnlyAtRoot()
        {
            GlobFilter filter = Exclude("\\Temp\\");
            Assert.That(filter.IsExcluded("Temp", true), Is.True);
            Assert.That(filter.IsFileIncluded("Temp\\a.txt"), Is.False);
            Assert.That(filter.IsExcluded("src\\Temp", true), Is.False);
        }

        [Test]
        public void PathPattern_MatchesWholeRelativePath()
        {
            GlobFilter filter = Exclude("src\\*.bak");
            Assert.That(filter.IsFileIncluded("src\\a.bak"), Is.False);
            Assert.That(filter.IsFileIncluded("other\\a.bak"), Is.True);
        }

        [Test]
        public void IncludeList_RestrictsFiles_ButNotFolders()
        {
            GlobFilter filter = new GlobFilter(new[] { "*.xlsx" }, new string[0]);
            Assert.That(filter.IsFileIncluded("a\\Report.XLSX"), Is.True);
            Assert.That(filter.IsFileIncluded("a\\notes.txt"), Is.False);
            Assert.That(filter.IsExcluded("a", true), Is.False);
        }

        [Test]
        public void ExcludeWinsOverInclude()
        {
            GlobFilter filter = new GlobFilter(new[] { "*.xlsx" }, new[] { "~$*" });
            Assert.That(filter.IsFileIncluded("~$Report.xlsx"), Is.False);
        }

        [Test]
        public void SplitPatterns_HandlesSemicolonsAndNewlines()
        {
            string[] parts = new System.Collections.Generic.List<string>(
                GlobFilter.SplitPatterns("*.tmp; ~$*\r\nobj\\")).ToArray();
            Assert.That(parts.Length, Is.EqualTo(3));
        }
    }
}
