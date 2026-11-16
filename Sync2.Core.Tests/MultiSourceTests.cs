using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Sync2.Core.Engine;
using Sync2.Core.Execution;
using Sync2.Core.Models;
using Sync2.Core.Profiles;
using Sync2.Core.Scanning;
using Sync2.Core.State;
using static Sync2.Core.Tests.TestData;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class RootSetTests
    {
        [Test]
        public void Single_CombinesRootAndRelativePath()
        {
            RootSet roots = RootSet.Single(@"C:\Data");
            Assert.That(roots.Resolve(@"sub\a.txt"), Is.EqualTo(@"C:\Data\sub\a.txt"));
            Assert.That(roots.IsMulti, Is.False);
        }

        [Test]
        public void Multi_MapsFirstSegmentToSourceFolder()
        {
            RootSet roots = RootSet.Multi(new[]
            {
                new SourceFolder(@"C:\Work\Docs", "Docs"),
                new SourceFolder(@"D:\Pictures", "Photos")
            });

            Assert.That(roots.Resolve(@"Docs\2026\a.txt"), Is.EqualTo(@"C:\Work\Docs\2026\a.txt"));
            Assert.That(roots.Resolve(@"photos\x.jpg"), Is.EqualTo(@"D:\Pictures\x.jpg"), "names are case-insensitive");
            Assert.That(roots.Resolve("Docs"), Is.EqualTo(@"C:\Work\Docs"), "the source folder itself");
            Assert.That(roots.IsMulti, Is.True);
        }

        [Test]
        public void Multi_UnknownSource_Throws()
        {
            RootSet roots = RootSet.Multi(new[] { new SourceFolder(@"C:\A", "A") });
            Assert.Throws<InvalidOperationException>(() => roots.Resolve(@"Other\x.txt"));
        }
    }

    [TestFixture]
    public class SourceFolderTests
    {
        [Test]
        public void SuggestName_UsesLastFolderName()
        {
            Assert.That(SourceFolder.SuggestName(@"C:\Work\Docs", new string[0]), Is.EqualTo("Docs"));
            Assert.That(SourceFolder.SuggestName(@"\\nas\share\Projects\", new string[0]), Is.EqualTo("Projects"));
        }

        [Test]
        public void SuggestName_DriveRoot_AndUniqueness()
        {
            Assert.That(SourceFolder.SuggestName(@"D:\", new string[0]), Is.EqualTo("Drive_D"));
            Assert.That(SourceFolder.SuggestName(@"E:\Docs", new[] { "Docs" }), Is.EqualTo("Docs (2)"));
            Assert.That(SourceFolder.SuggestName(@"F:\docs", new[] { "Docs", "Docs (2)" }), Is.EqualTo("docs (3)"));
        }

        [TestCase("Docs", true)]
        [TestCase("My Photos (2)", true)]
        [TestCase("", false)]
        [TestCase("a\\b", false)]
        [TestCase("a:b", false)]
        [TestCase("..", false)]
        [TestCase("name.", false)]
        [TestCase("name ", false)]
        public void IsValidName(string name, bool expected)
        {
            Assert.That(SourceFolder.IsValidName(name), Is.EqualTo(expected));
        }
    }

    [TestFixture]
    public class MultiSourceProfileTests
    {
        private static SyncProfile Valid()
        {
            SyncProfile p = new SyncProfile();
            p.Name = "Backup";
            p.RightPath = @"E:\Backup";
            p.BackupEnabled = false;
            p.LeftSources.Add(new SourceFolder(@"C:\Work\Docs", "Docs"));
            p.LeftSources.Add(new SourceFolder(@"D:\Pictures", "Photos"));
            return p;
        }

        private static bool Has(IList<string> problems, string text)
        {
            return problems.Any(m => m.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        [Test]
        public void ValidProfile_HasNoProblems()
        {
            Assert.That(Valid().Validate(), Is.Empty);
        }

        [Test]
        public void DuplicateNames_AreRejected()
        {
            SyncProfile p = Valid();
            p.LeftSources[1].Name = "docs";
            Assert.That(Has(p.Validate(), "different names"), Is.True);
        }

        [Test]
        public void InvalidName_IsRejected()
        {
            SyncProfile p = Valid();
            p.LeftSources[0].Name = "a:b";
            Assert.That(Has(p.Validate(), "not a valid destination folder name"), Is.True);
        }

        [Test]
        public void OverlappingSources_AreRejected()
        {
            SyncProfile p = Valid();
            p.LeftSources.Add(new SourceFolder(@"C:\Work\Docs\Sub", "Sub"));
            Assert.That(Has(p.Validate(), "Source folders overlap"), Is.True);
        }

        [Test]
        public void SourceInsideDestination_OrReverse_IsRejected()
        {
            SyncProfile inside = Valid();
            inside.RightPath = @"C:\Work\Docs\Backup";
            Assert.That(Has(inside.Validate(), "destination overlap"), Is.True);

            SyncProfile containing = Valid();
            containing.RightPath = @"D:\";
            Assert.That(Has(containing.Validate(), "destination overlap"), Is.True);
        }

        [Test]
        public void TwoWayModes_AreRejected()
        {
            foreach (SyncMode mode in new[] { SyncMode.TwoWay, SyncMode.TwoWayNoDelete })
            {
                SyncProfile p = Valid();
                p.Mode = mode;
                Assert.That(Has(p.Validate(), "Mirror or Update"), Is.True, mode.ToString());
            }

            SyncProfile update = Valid();
            update.Mode = SyncMode.Update;
            Assert.That(update.Validate(), Is.Empty);
        }

        [Test]
        public void BackupFolder_MayNotContainSourceOrDestination()
        {
            SyncProfile p = Valid();
            p.BackupEnabled = true;
            p.BackupRoot = @"C:\Work";
            Assert.That(Has(p.Validate(), "backup folder"), Is.True);

            p.BackupRoot = @"F:\Bk";
            Assert.That(p.Validate(), Is.Empty);
        }

        [Test]
        public void Clone_CopiesSourcesDeeply()
        {
            SyncProfile original = Valid();
            SyncProfile copy = original.Clone();
            copy.LeftSources[0].Name = "Changed";
            copy.LeftSources.RemoveAt(1);

            Assert.That(original.LeftSources.Count, Is.EqualTo(2));
            Assert.That(original.LeftSources[0].Name, Is.EqualTo("Docs"));
        }

        [Test]
        public void DescribeLeft_ListsSourceNames()
        {
            Assert.That(Valid().DescribeLeft(), Is.EqualTo("2 source folders (Docs, Photos)"));

            SyncProfile classic = new SyncProfile();
            classic.LeftPath = @"C:\A";
            Assert.That(classic.DescribeLeft(), Is.EqualTo(@"C:\A"));
        }

        [Test]
        public void Sources_SurviveProfileStoreRoundTrip()
        {
            string file = Path.Combine(Path.GetTempPath(), "Sync2MS_" + Guid.NewGuid().ToString("N"), "profiles.json");
            try
            {
                ProfileData data = new ProfileData();
                data.Profiles.Add(Valid());
                ProfileStore store = new ProfileStore(file);
                store.Save(data);

                SyncProfile loaded = store.Load().Profiles.Single();
                Assert.That(loaded.IsMultiSource, Is.True);
                Assert.That(loaded.LeftSources.Select(s => s.Name), Is.EqualTo(new[] { "Docs", "Photos" }));
                Assert.That(loaded.LeftSources[1].FolderPath, Is.EqualTo(@"D:\Pictures"));
            }
            finally
            {
                string directory = Path.GetDirectoryName(file);
                if (Directory.Exists(directory))
                    Directory.Delete(directory, true);
            }
        }
    }

    [TestFixture]
    public class MultiSourceScanTests
    {
        private string _base;
        private string _srcA;
        private string _srcB;

        [SetUp]
        public void SetUp()
        {
            _base = Path.Combine(Path.GetTempPath(), "Sync2MScan_" + Guid.NewGuid().ToString("N"));
            _srcA = Path.Combine(_base, "srcA");
            _srcB = Path.Combine(_base, "srcB");
            Directory.CreateDirectory(_srcA);
            Directory.CreateDirectory(_srcB);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_base))
                Directory.Delete(_base, true);
        }

        private static void Write(string root, string relative, string content)
        {
            string path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
        }

        private List<SourceFolder> Sources()
        {
            return new List<SourceFolder> { new SourceFolder(_srcA, "Docs"), new SourceFolder(_srcB, "Photos") };
        }

        [Test]
        public void ScanSources_PrefixesPathsWithSourceName_AndAddsSourceFolderEntries()
        {
            Write(_srcA, "a.txt", "1");
            Write(_srcA, "sub\\b.txt", "22");
            Write(_srcB, "c.txt", "333");

            ScanResult result = new FolderScanner(new ScanOptions())
                .ScanSources(Sources(), ScanSide.Left, null, CancellationToken.None);

            Assert.That(result.Entries.Keys, Is.EquivalentTo(new[]
            {
                "Docs", "Docs\\a.txt", "Docs\\sub", "Docs\\sub\\b.txt", "Photos", "Photos\\c.txt"
            }));
            Assert.That(result.Entries["Docs"].IsDirectory, Is.True);
            Assert.That(result.Entries["Docs\\sub\\b.txt"].Size, Is.EqualTo(2));
            Assert.That(result.Roots.Resolve("Docs\\sub\\b.txt"), Is.EqualTo(Path.Combine(Path.GetFullPath(_srcA), "sub", "b.txt")));
            Assert.That(result.Roots.Resolve("Photos\\c.txt"), Is.EqualTo(Path.Combine(Path.GetFullPath(_srcB), "c.txt")));
        }

        [Test]
        public void ScanSources_FiltersApplyRelativeToEachSource()
        {
            Write(_srcA, "Temp\\x.txt", "1");
            Write(_srcA, "keep\\Temp\\y.txt", "1");
            Write(_srcB, "Temp\\z.txt", "1");
            Write(_srcB, "ok.txt", "1");

            ScanOptions options = new ScanOptions();
            options.Exclude.Add("\\Temp\\"); // anchored: only a top-level Temp folder of each source

            ScanResult result = new FolderScanner(options).ScanSources(Sources(), ScanSide.Left, null, CancellationToken.None);

            Assert.That(result.Entries.ContainsKey("Docs\\Temp"), Is.False);
            Assert.That(result.Entries.ContainsKey("Photos\\Temp"), Is.False);
            Assert.That(result.Entries.ContainsKey("Docs\\keep\\Temp\\y.txt"), Is.True);
            Assert.That(result.Entries.ContainsKey("Photos\\ok.txt"), Is.True);
        }

        [Test]
        public void ScanSources_MissingSource_FailsTheWholeScan()
        {
            Directory.Delete(_srcB, true);
            Assert.Throws<DirectoryNotFoundException>(() => new FolderScanner(new ScanOptions())
                .ScanSources(Sources(), ScanSide.Left, null, CancellationToken.None));
        }

        [Test]
        public void TopLevelFolders_RestrictTheDestinationScan()
        {
            string dest = Path.Combine(_base, "dest");
            Write(dest, "Docs\\a.txt", "1");
            Write(dest, "Other\\x.txt", "1");
            Write(dest, "top.txt", "1");

            ScanOptions options = new ScanOptions();
            options.TopLevelFolders.Add("docs");

            ScanResult result = new FolderScanner(options).Scan(dest, ScanSide.Right, null, CancellationToken.None);

            Assert.That(result.Entries.Keys, Is.EquivalentTo(new[] { "Docs", "Docs\\a.txt" }));
        }
    }

    [TestFixture]
    public class MultiSourceEngineTests
    {
        private string _base;
        private string _srcA;
        private string _srcB;
        private string _dest;
        private string _backup;
        private SyncEngine _engine;

        [SetUp]
        public void SetUp()
        {
            _base = Path.Combine(Path.GetTempPath(), "Sync2MEng_" + Guid.NewGuid().ToString("N"));
            _srcA = Path.Combine(_base, "srcA");
            _srcB = Path.Combine(_base, "srcB");
            _dest = Path.Combine(_base, "dest");
            _backup = Path.Combine(_base, "backup");
            Directory.CreateDirectory(_srcA);
            Directory.CreateDirectory(_srcB);
            _engine = new SyncEngine(new StateStore(Path.Combine(_base, "state")));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_base))
                Directory.Delete(_base, true);
        }

        private SyncProfile Profile(SyncMode mode = SyncMode.Mirror)
        {
            SyncProfile p = new SyncProfile();
            p.Id = "ms1";
            p.Name = "Backup set";
            p.Mode = mode;
            p.RightPath = _dest;
            p.BackupEnabled = true;
            p.BackupRoot = _backup;
            p.LeftSources.Add(new SourceFolder(_srcA, "Docs"));
            p.LeftSources.Add(new SourceFolder(_srcB, "Photos"));
            return p;
        }

        private static void Write(string root, string relative, string content)
        {
            string path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            File.SetLastWriteTimeUtc(path, T0);
        }

        private async Task<ExecutionReport> RunAsync(SyncProfile profile)
        {
            ComparisonSession session = await _engine.CompareAsync(profile, null, CancellationToken.None);
            return await _engine.ExecuteAsync(session, false, null, null, CancellationToken.None);
        }

        [Test]
        public async Task FirstBackup_CreatesDestination_AndOneSubfolderPerSource()
        {
            Write(_srcA, "a.txt", "alpha");
            Write(_srcA, "sub\\b.txt", "beta");
            Write(_srcB, "p.jpg", "pixels");
            Assert.That(Directory.Exists(_dest), Is.False);

            ExecutionReport report = await RunAsync(Profile());

            Assert.That(report.Failed, Is.EqualTo(0));
            Assert.That(File.ReadAllText(Path.Combine(_dest, "Docs", "a.txt")), Is.EqualTo("alpha"));
            Assert.That(File.ReadAllText(Path.Combine(_dest, "Docs", "sub", "b.txt")), Is.EqualTo("beta"));
            Assert.That(File.ReadAllText(Path.Combine(_dest, "Photos", "p.jpg")), Is.EqualTo("pixels"));

            ComparisonSession again = await _engine.CompareAsync(Profile(), null, CancellationToken.None);
            Assert.That(again.Plan.Actions, Is.Empty, "everything is in sync after the first backup");
        }

        [Test]
        public async Task DeletionInSource_RemovesFromBackup_AndKeepsOldCopyInBackupFolder()
        {
            Write(_srcA, "a.txt", "alpha");
            Write(_srcA, "keep.txt", "keep");
            await RunAsync(Profile());

            File.Delete(Path.Combine(_srcA, "a.txt"));
            await RunAsync(Profile());

            Assert.That(File.Exists(Path.Combine(_dest, "Docs", "a.txt")), Is.False);
            Assert.That(File.Exists(Path.Combine(_dest, "Docs", "keep.txt")), Is.True);
            Assert.That(Directory.GetFiles(Path.Combine(_backup, "Deleted", "Docs"), "a_*.txt").Length, Is.EqualTo(1));
        }

        [Test]
        public async Task ChangedFile_IsUpdated_WithOldVersionInBackup()
        {
            Write(_srcA, "a.txt", "v1");
            await RunAsync(Profile());

            Write(_srcA, "a.txt", "version two");
            File.SetLastWriteTimeUtc(Path.Combine(_srcA, "a.txt"), T0.AddHours(2));
            await RunAsync(Profile());

            Assert.That(File.ReadAllText(Path.Combine(_dest, "Docs", "a.txt")), Is.EqualTo("version two"));
            string[] old = Directory.GetFiles(Path.Combine(_backup, "Overwritten", "Docs"), "a_*.txt");
            Assert.That(old.Length, Is.EqualTo(1));
            Assert.That(File.ReadAllText(old[0]), Is.EqualTo("v1"));
        }

        [Test]
        public async Task UnrelatedContentInDestination_IsNeverTouched()
        {
            Write(_srcA, "a.txt", "alpha");
            Write(_dest, "notes.txt", "mine");
            Write(_dest, "Other\\x.txt", "mine too");

            ComparisonSession session = await _engine.CompareAsync(Profile(), null, CancellationToken.None);
            Assert.That(session.Plan.Actions.Select(a => a.RelativePath), Has.None.EqualTo("notes.txt"));
            Assert.That(session.Plan.Actions.Select(a => a.RelativePath), Has.None.StartsWith("Other"));

            await _engine.ExecuteAsync(session, false, null, null, CancellationToken.None);

            Assert.That(File.Exists(Path.Combine(_dest, "notes.txt")), Is.True);
            Assert.That(File.Exists(Path.Combine(_dest, "Other", "x.txt")), Is.True);
        }

        [Test]
        public async Task RemovingASourceFromTheList_LeavesItsBackupAlone()
        {
            Write(_srcA, "a.txt", "alpha");
            Write(_srcB, "p.jpg", "pixels");
            await RunAsync(Profile());

            SyncProfile onlyDocs = Profile();
            onlyDocs.LeftSources.RemoveAt(1);
            ComparisonSession session = await _engine.CompareAsync(onlyDocs, null, CancellationToken.None);
            await _engine.ExecuteAsync(session, false, null, null, CancellationToken.None);

            Assert.That(session.Plan.Actions, Is.Empty);
            Assert.That(File.Exists(Path.Combine(_dest, "Photos", "p.jpg")), Is.True);
        }

        [Test]
        public async Task UpdateMode_NeverDeletes()
        {
            Write(_srcA, "a.txt", "alpha");
            await RunAsync(Profile(SyncMode.Update));

            File.Delete(Path.Combine(_srcA, "a.txt"));
            await RunAsync(Profile(SyncMode.Update));

            Assert.That(File.Exists(Path.Combine(_dest, "Docs", "a.txt")), Is.True);
        }

        [Test]
        public async Task MissingSource_FailsComparison_InsteadOfDeletingItsBackup()
        {
            Write(_srcA, "a.txt", "alpha");
            Write(_srcB, "p.jpg", "pixels");
            await RunAsync(Profile());

            Directory.Delete(_srcB, true); // e.g. an unplugged drive

            Assert.ThrowsAsync<DirectoryNotFoundException>(async () =>
                await _engine.CompareAsync(Profile(), null, CancellationToken.None));
            Assert.That(File.Exists(Path.Combine(_dest, "Photos", "p.jpg")), Is.True);
        }

        [Test]
        public void MissingDestinationAndParent_FailsComparison()
        {
            SyncProfile profile = Profile();
            profile.RightPath = Path.Combine(_base, "no", "such", "dest");
            Write(_srcA, "a.txt", "alpha");

            Assert.ThrowsAsync<DirectoryNotFoundException>(async () =>
                await _engine.CompareAsync(profile, null, CancellationToken.None));
        }

        [Test]
        public void TwoWayMode_IsRejectedByValidation()
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await _engine.CompareAsync(Profile(SyncMode.TwoWay), null, CancellationToken.None));
        }

        [Test]
        public async Task ContentComparison_WorksAcrossSources()
        {
            Write(_srcA, "a.txt", "same");
            Write(_srcB, "b.txt", "other");
            SyncProfile profile = Profile();
            profile.CompareMethod = Sync2.Core.Comparison.CompareMethod.Content;
            await RunAsync(profile);

            ComparisonSession again = await _engine.CompareAsync(profile, null, CancellationToken.None);

            Assert.That(again.Plan.Actions, Is.Empty);
            Assert.That(again.Diffs.Any(d => d.Type == DiffType.Error), Is.False);
        }
    }
}
