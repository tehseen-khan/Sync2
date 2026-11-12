using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Sync2.Core.Models;
using Sync2.Core.Profiles;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class SyncProfileTests
    {
        private static SyncProfile Valid()
        {
            SyncProfile p = new SyncProfile();
            p.Name = "Docs";
            p.LeftPath = @"C:\Data\Left";
            p.RightPath = @"\\server\share\Right";
            p.BackupEnabled = true;
            p.BackupRoot = @"D:\SyncBackup";
            return p;
        }

        private static bool HasProblem(IList<string> problems, string text)
        {
            return problems.Any(m => m.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        [Test]
        public void ValidProfile_HasNoProblems()
        {
            Assert.That(Valid().Validate(), Is.Empty);
        }

        [Test]
        public void MissingFields_AreReported()
        {
            SyncProfile p = new SyncProfile();
            p.BackupEnabled = true;
            Assert.That(p.Validate().Count, Is.GreaterThanOrEqualTo(4));
        }

        [Test]
        public void NestedFolders_AreRejected()
        {
            SyncProfile p = Valid();
            p.RightPath = @"C:\Data\Left\Sub";
            Assert.That(HasProblem(p.Validate(), "must be different"), Is.True);
        }

        [Test]
        public void BackupFolder_MayLieInsideSyncedFolder_ButNotContainOrEqualIt()
        {
            SyncProfile inside = Valid();
            inside.BackupRoot = @"C:\Data\Left\_backup";
            Assert.That(inside.Validate(), Is.Empty);

            SyncProfile equal = Valid();
            equal.BackupRoot = @"C:\Data\Left";
            Assert.That(HasProblem(equal.Validate(), "backup folder"), Is.True);

            SyncProfile containing = Valid();
            containing.BackupRoot = @"C:\Data";
            Assert.That(HasProblem(containing.Validate(), "backup folder"), Is.True);
        }

        [Test]
        public void BackupEnabledWithoutFolder_IsRejected()
        {
            SyncProfile p = Valid();
            p.BackupRoot = string.Empty;
            Assert.That(HasProblem(p.Validate(), "no backup folder"), Is.True);
        }

        [Test]
        public void ScanOptions_CarryFilters_AndExcludeBackupFolder()
        {
            SyncProfile p = Valid();
            p.IncludePatterns = "*.xlsx; docs\\";
            p.ExcludePatterns = "~$*\r\n*.tmp";

            Sync2.Core.Scanning.ScanOptions options = p.CreateScanOptions();

            Assert.That(options.Include, Is.EquivalentTo(new[] { "*.xlsx", "docs\\" }));
            Assert.That(options.Exclude, Is.EquivalentTo(new[] { "~$*", "*.tmp" }));
            Assert.That(options.ExcludedFullPaths, Has.Member(@"D:\SyncBackup"));
        }

        [Test]
        public void Retention_ZeroMeansOff()
        {
            SyncProfile p = Valid();
            Assert.That(p.CreateRetention().IsActive, Is.False);

            p.BackupMaxVersions = 5;
            p.BackupMaxAgeDays = 90;
            Assert.That(p.CreateRetention().MaxVersions, Is.EqualTo(5));
            Assert.That(p.CreateRetention().MaxAgeDays, Is.EqualTo(90));
        }
    }

    [TestFixture]
    public class ProfileStoreTests
    {
        private string _dir;
        private string _file;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "Sync2Prof_" + Guid.NewGuid().ToString("N"));
            _file = Path.Combine(_dir, "profiles.json");
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        [Test]
        public void Load_MissingFile_ReturnsEmpty()
        {
            ProfileData data = new ProfileStore(_file).Load();
            Assert.That(data.Profiles, Is.Empty);
            Assert.That(data.LastProfileId, Is.Null);
        }

        [Test]
        public void SaveThenLoad_RoundTrips_AndWritesEnumsAsText()
        {
            SyncProfile p = new SyncProfile();
            p.Name = "Plant docs";
            p.LeftPath = @"C:\A";
            p.RightPath = @"\\nas\B";
            p.Mode = SyncMode.TwoWay;
            p.BackupRoot = @"D:\bk";
            p.BackupMaxVersions = 3;
            ProfileData data = new ProfileData();
            data.Profiles.Add(p);
            data.LastProfileId = p.Id;

            ProfileStore store = new ProfileStore(_file);
            store.Save(data);
            ProfileData loaded = store.Load();

            Assert.That(File.ReadAllText(_file), Does.Contain("\"TwoWay\""));
            Assert.That(loaded.LastProfileId, Is.EqualTo(p.Id));
            Assert.That(loaded.Profiles.Count, Is.EqualTo(1));
            Assert.That(loaded.Profiles[0].Id, Is.EqualTo(p.Id));
            Assert.That(loaded.Profiles[0].Mode, Is.EqualTo(SyncMode.TwoWay));
            Assert.That(loaded.Profiles[0].RightPath, Is.EqualTo(@"\\nas\B"));
            Assert.That(loaded.Profiles[0].BackupMaxVersions, Is.EqualTo(3));
        }

        [Test]
        public void Load_CorruptFile_ReturnsEmpty_AndKeepsCopy()
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(_file, "not json {");

            ProfileData data = new ProfileStore(_file).Load();

            Assert.That(data.Profiles, Is.Empty);
            Assert.That(Directory.GetFiles(_dir, "profiles.json.corrupt-*").Length, Is.EqualTo(1));
        }
    }
}
