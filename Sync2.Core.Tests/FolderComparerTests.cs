using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using NUnit.Framework;
using Sync2.Core.Comparison;
using Sync2.Core.Models;
using Sync2.Core.Scanning;
using static Sync2.Core.Tests.TestData;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class FolderComparerTests
    {
        private sealed class FakeContentComparer : IFileContentComparer
        {
            private readonly Func<string, string, bool> _implementation;
            public int Calls;

            public FakeContentComparer(Func<string, string, bool> implementation)
            {
                _implementation = implementation;
            }

            public bool AreEqual(string leftFullPath, string rightFullPath, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref Calls);
                return _implementation(leftFullPath, rightFullPath);
            }
        }

        private static DiffItem CompareSingle(FileEntry left, FileEntry right, CompareOptions options = null,
                                              IFileContentComparer content = null)
        {
            FolderComparer comparer = new FolderComparer(options ?? new CompareOptions(), content);
            ScanResult l = left == null ? Scan("L") : Scan("L", left);
            ScanResult r = right == null ? Scan("R") : Scan("R", right);
            IReadOnlyList<DiffItem> result = comparer.Compare(l, r);
            Assert.That(result.Count, Is.EqualTo(1));
            return result[0];
        }

        [Test]
        public void LeftOnly_And_RightOnly()
        {
            Assert.That(CompareSingle(MakeFile("a.txt", 1, T0), null).Type, Is.EqualTo(DiffType.LeftOnly));
            Assert.That(CompareSingle(null, MakeFile("a.txt", 1, T0)).Type, Is.EqualTo(DiffType.RightOnly));
        }

        [Test]
        public void SameSize_TimeWithinTolerance_IsEqual()
        {
            DiffItem item = CompareSingle(MakeFile("a.txt", 10, T0), MakeFile("a.txt", 10, T0.AddSeconds(1.5)));
            Assert.That(item.Type, Is.EqualTo(DiffType.Equal));
        }

        [Test]
        public void SameSize_TimeBeyondTolerance_NewerSideWins()
        {
            Assert.That(CompareSingle(MakeFile("a.txt", 10, T0.AddMinutes(5)), MakeFile("a.txt", 10, T0)).Type,
                        Is.EqualTo(DiffType.LeftNewer));
            Assert.That(CompareSingle(MakeFile("a.txt", 10, T0), MakeFile("a.txt", 10, T0.AddMinutes(5))).Type,
                        Is.EqualTo(DiffType.RightNewer));
        }

        [Test]
        public void DifferentSize_SameTime_IsConflict()
        {
            DiffItem item = CompareSingle(MakeFile("a.txt", 10, T0), MakeFile("a.txt", 11, T0));
            Assert.That(item.Type, Is.EqualTo(DiffType.Conflict));
        }

        [Test]
        public void DifferentSize_DifferentTime_NewerSideWins()
        {
            DiffItem item = CompareSingle(MakeFile("a.txt", 10, T0.AddMinutes(1)), MakeFile("a.txt", 11, T0));
            Assert.That(item.Type, Is.EqualTo(DiffType.LeftNewer));
        }

        [Test]
        public void OneHourShift_EqualWhenIgnored_DifferentWhenNot()
        {
            FileEntry left = MakeFile("a.txt", 10, T0.AddHours(1));
            FileEntry right = MakeFile("a.txt", 10, T0);

            Assert.That(CompareSingle(left, right).Type, Is.EqualTo(DiffType.Equal));

            CompareOptions strict = new CompareOptions { IgnoreOneHourShift = false };
            Assert.That(CompareSingle(left, right, strict).Type, Is.EqualTo(DiffType.LeftNewer));
        }

        [Test]
        public void PathsAreMatchedCaseInsensitively()
        {
            FolderComparer comparer = new FolderComparer(new CompareOptions(), null);
            IReadOnlyList<DiffItem> result = comparer.Compare(
                Scan("L", MakeFile("Docs\\A.txt", 5, T0)),
                Scan("R", MakeFile("docs\\a.TXT", 5, T0)));

            Assert.That(result.Count, Is.EqualTo(1));
            Assert.That(result[0].Type, Is.EqualTo(DiffType.Equal));
        }

        [Test]
        public void FileVersusFolder_IsConflict()
        {
            DiffItem item = CompareSingle(MakeFile("x", 3, T0), MakeDir("x"));
            Assert.That(item.Type, Is.EqualTo(DiffType.Conflict));
            Assert.That(item.HasTypeMismatch, Is.True);
        }

        [Test]
        public void Folders_OnBothSides_AreEqual()
        {
            Assert.That(CompareSingle(MakeDir("d"), MakeDir("d")).Type, Is.EqualTo(DiffType.Equal));
        }

        [Test]
        public void Output_IsSortedByPath()
        {
            FolderComparer comparer = new FolderComparer(new CompareOptions(), null);
            IReadOnlyList<DiffItem> result = comparer.Compare(
                Scan("L", MakeFile("b.txt", 1, T0), MakeFile("a.txt", 1, T0)),
                Scan("R", MakeFile("c.txt", 1, T0)));

            Assert.That(result[0].RelativePath, Is.EqualTo("a.txt"));
            Assert.That(result[1].RelativePath, Is.EqualTo("b.txt"));
            Assert.That(result[2].RelativePath, Is.EqualTo("c.txt"));
        }

        [Test]
        public void ContentMode_EqualContent_IsEqualEvenWithDifferentTimes()
        {
            FakeContentComparer fake = new FakeContentComparer((l, r) => true);
            CompareOptions options = new CompareOptions { Method = CompareMethod.Content };

            DiffItem item = CompareSingle(MakeFile("a.txt", 10, T0.AddDays(1)), MakeFile("a.txt", 10, T0), options, fake);

            Assert.That(item.Type, Is.EqualTo(DiffType.Equal));
            Assert.That(fake.Calls, Is.EqualTo(1));
        }

        [Test]
        public void ContentMode_DifferentContentSameTime_IsConflict()
        {
            FakeContentComparer fake = new FakeContentComparer((l, r) => false);
            CompareOptions options = new CompareOptions { Method = CompareMethod.Content };

            DiffItem item = CompareSingle(MakeFile("a.txt", 10, T0), MakeFile("a.txt", 10, T0), options, fake);

            Assert.That(item.Type, Is.EqualTo(DiffType.Conflict));
        }

        [Test]
        public void ContentMode_DifferentSize_SkipsContentRead()
        {
            FakeContentComparer fake = new FakeContentComparer((l, r) => true);
            CompareOptions options = new CompareOptions { Method = CompareMethod.Content };

            DiffItem item = CompareSingle(MakeFile("a.txt", 10, T0.AddMinutes(1)), MakeFile("a.txt", 11, T0), options, fake);

            Assert.That(item.Type, Is.EqualTo(DiffType.LeftNewer));
            Assert.That(fake.Calls, Is.EqualTo(0));
        }

        [Test]
        public void ContentMode_IoFailure_IsReportedAsError()
        {
            FakeContentComparer fake = new FakeContentComparer((l, r) => { throw new IOException("locked"); });
            CompareOptions options = new CompareOptions { Method = CompareMethod.Content };

            DiffItem item = CompareSingle(MakeFile("a.txt", 10, T0), MakeFile("a.txt", 10, T0), options, fake);

            Assert.That(item.Type, Is.EqualTo(DiffType.Error));
            Assert.That(item.Note, Does.Contain("locked"));
        }
    }
}
