using System;
using System.IO;
using NUnit.Framework;
using Sync2.Core.Backups;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class BackupManagerTests
    {
        private static readonly DateTime Stamp = new DateTime(2026, 11, 11, 14, 30, 5);
        private string _base;
        private string _backup;

        [SetUp]
        public void SetUp()
        {
            _base = Path.Combine(Path.GetTempPath(), "Sync2Bk_" + Guid.NewGuid().ToString("N"));
            _backup = Path.Combine(_base, "backup");
            Directory.CreateDirectory(_base);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_base))
                Directory.Delete(_base, true);
        }

        private string MakeSource(string name, string content)
        {
            string path = Path.Combine(_base, name);
            File.WriteAllText(path, content);
            return path;
        }

        private void MakeBackupFile(string kindFolder, string relative)
        {
            string path = Path.Combine(_backup, kindFolder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "x");
        }

        [Test]
        public void BackupFile_MovesFile_KeepsRelativePath_AddsTimestamp()
        {
            string source = MakeSource("report.xlsx", "old");
            BackupManager manager = new BackupManager(_backup, Stamp);

            string result = manager.BackupFile(source, "sub\\report.xlsx", BackupKind.Overwritten);

            Assert.That(result, Is.EqualTo(Path.Combine(_backup, "Overwritten", "sub", "report_20261111_143005.xlsx")));
            Assert.That(File.Exists(source), Is.False);
            Assert.That(File.ReadAllText(result), Is.EqualTo("old"));
        }

        [Test]
        public void BackupFile_Deleted_GoesToDeletedFolder()
        {
            string source = MakeSource("a.txt", "gone");
            string result = new BackupManager(_backup, Stamp).BackupFile(source, "a.txt", BackupKind.Deleted);
            Assert.That(result, Is.EqualTo(Path.Combine(_backup, "Deleted", "a_20261111_143005.txt")));
        }

        [Test]
        public void BackupFile_SameNameSameRun_AddsCounter()
        {
            BackupManager manager = new BackupManager(_backup, Stamp);
            string first = manager.BackupFile(MakeSource("a.txt", "1"), "a.txt", BackupKind.Deleted);
            string second = manager.BackupFile(MakeSource("a.txt", "2"), "a.txt", BackupKind.Deleted);

            Assert.That(second, Is.Not.EqualTo(first));
            Assert.That(Path.GetFileName(second), Is.EqualTo("a_20261111_143005_1.txt"));
            Assert.That(File.ReadAllText(first), Is.EqualTo("1"));
            Assert.That(File.ReadAllText(second), Is.EqualTo("2"));
        }

        [Test]
        public void BackupFile_ReadOnlySource_StillMoves()
        {
            string source = MakeSource("ro.txt", "x");
            File.SetAttributes(source, FileAttributes.ReadOnly);
            string result = new BackupManager(_backup, Stamp).BackupFile(source, "ro.txt", BackupKind.Overwritten);
            Assert.That(File.Exists(result), Is.True);
        }

        [Test]
        public void Retention_MaxVersions_KeepsNewest()
        {
            MakeBackupFile("Overwritten", "a_20260101_100000.txt");
            MakeBackupFile("Overwritten", "a_20260102_100000.txt");
            MakeBackupFile("Overwritten", "a_20260103_100000.txt");
            BackupManager manager = new BackupManager(_backup, Stamp);

            int removed = manager.ApplyRetention(new BackupRetention { MaxVersions = 2 }, new DateTime(2026, 11, 11));

            Assert.That(removed, Is.EqualTo(1));
            Assert.That(File.Exists(Path.Combine(_backup, "Overwritten", "a_20260101_100000.txt")), Is.False);
            Assert.That(File.Exists(Path.Combine(_backup, "Overwritten", "a_20260102_100000.txt")), Is.True);
            Assert.That(File.Exists(Path.Combine(_backup, "Overwritten", "a_20260103_100000.txt")), Is.True);
        }

        [Test]
        public void Retention_MaxVersions_IsPerFile()
        {
            MakeBackupFile("Deleted", "a_20260101_100000.txt");
            MakeBackupFile("Deleted", "b_20260101_100000.txt");
            BackupManager manager = new BackupManager(_backup, Stamp);

            Assert.That(manager.ApplyRetention(new BackupRetention { MaxVersions = 1 }, new DateTime(2026, 11, 11)),
                        Is.EqualTo(0));
        }

        [Test]
        public void Retention_MaxAge_RemovesOldVersions_AndEmptyFolders()
        {
            MakeBackupFile("Deleted", "old\\x_20260101_100000.txt");
            MakeBackupFile("Deleted", "new\\y_20261110_100000.txt");
            BackupManager manager = new BackupManager(_backup, Stamp);

            int removed = manager.ApplyRetention(new BackupRetention { MaxAgeDays = 30 }, new DateTime(2026, 11, 11));

            Assert.That(removed, Is.EqualTo(1));
            Assert.That(Directory.Exists(Path.Combine(_backup, "Deleted", "old")), Is.False);
            Assert.That(File.Exists(Path.Combine(_backup, "Deleted", "new", "y_20261110_100000.txt")), Is.True);
        }

        [Test]
        public void Retention_IgnoresFilesWithoutTimestampSuffix()
        {
            MakeBackupFile("Overwritten", "notes.txt");
            BackupManager manager = new BackupManager(_backup, Stamp);

            Assert.That(manager.ApplyRetention(new BackupRetention { MaxAgeDays = 1, MaxVersions = 1 }, new DateTime(2030, 1, 1)),
                        Is.EqualTo(0));
            Assert.That(File.Exists(Path.Combine(_backup, "Overwritten", "notes.txt")), Is.True);
        }

        [Test]
        public void Retention_RejectsInvalidLimits()
        {
            BackupManager manager = new BackupManager(_backup, Stamp);
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                manager.ApplyRetention(new BackupRetention { MaxVersions = 0 }, DateTime.Now));
        }
    }
}
