using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Sync2.Core.Models;
using Sync2.Core.Scanning;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class FolderScannerTests
    {
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "Sync2Tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        private void Write(string relativePath, string content)
        {
            string full = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content);
        }

        private ScanResult Scan(ScanOptions options)
        {
            return new FolderScanner(options).Scan(_root, ScanSide.Left, null, CancellationToken.None);
        }

        [Test]
        public void Scan_ReturnsFilesAndFolders_WithRelativePaths()
        {
            Write("a.txt", "12345");
            Write("sub\\b.txt", "xy");
            Directory.CreateDirectory(Path.Combine(_root, "empty"));

            ScanResult result = Scan(new ScanOptions());

            Assert.That(result.Entries.Keys, Is.EquivalentTo(new[] { "a.txt", "sub", "sub\\b.txt", "empty" }));
            Assert.That(result.Entries["a.txt"].Size, Is.EqualTo(5));
            Assert.That(result.Entries["sub"].IsDirectory, Is.True);
            Assert.That(result.Entries["a.txt"].LastWriteUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
        }

        [Test]
        public void Scan_AppliesExcludePatterns()
        {
            Write("keep.txt", "1");
            Write("drop.tmp", "1");
            Write("obj\\x.dll", "1");

            ScanOptions options = new ScanOptions();
            options.Exclude.Add("*.tmp");
            options.Exclude.Add("obj\\");

            ScanResult result = Scan(options);

            Assert.That(result.Entries.Keys, Is.EquivalentTo(new[] { "keep.txt" }));
        }

        [Test]
        public void Scan_SkipsExcludedFullPath_Such_As_BackupFolder()
        {
            Write("keep.txt", "1");
            Write("_backup\\old.txt", "1");

            ScanOptions options = new ScanOptions();
            options.ExcludedFullPaths.Add(Path.Combine(_root, "_backup"));

            ScanResult result = Scan(options);

            Assert.That(result.Entries.Keys, Is.EquivalentTo(new[] { "keep.txt" }));
        }

        [Test]
        public void Scan_IgnoresSync2TempFiles()
        {
            Write("keep.txt", "1");
            Write("half.txt" + FolderScanner.TempFileExtension, "1");

            ScanResult result = Scan(new ScanOptions());

            Assert.That(result.Entries.Keys, Is.EquivalentTo(new[] { "keep.txt" }));
        }

        [Test]
        public void Scan_MissingRoot_Throws()
        {
            FolderScanner scanner = new FolderScanner(new ScanOptions());
            Assert.Throws<DirectoryNotFoundException>(() =>
                scanner.Scan(Path.Combine(_root, "nope"), ScanSide.Left, null, CancellationToken.None));
        }

        [Test]
        public void Scan_CancelledToken_Throws()
        {
            Write("a.txt", "1");
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                cts.Cancel();
                FolderScanner scanner = new FolderScanner(new ScanOptions());
                Assert.Throws<OperationCanceledException>(() =>
                    scanner.Scan(_root, ScanSide.Left, null, cts.Token));
            }
        }

        [Test]
        public async Task ScanBothAsync_ScansBothSides()
        {
            string other = _root + "_other";
            Directory.CreateDirectory(other);
            try
            {
                Write("left.txt", "1");
                File.WriteAllText(Path.Combine(other, "right.txt"), "1");

                ScanPair pair = await new FolderScanner(new ScanOptions())
                    .ScanBothAsync(_root, other, null, CancellationToken.None);

                Assert.That(pair.Left.Entries.ContainsKey("left.txt"), Is.True);
                Assert.That(pair.Right.Entries.ContainsKey("right.txt"), Is.True);
            }
            finally
            {
                Directory.Delete(other, true);
            }
        }

        [Test]
        public void ValidateRoots_RejectsSameAndNestedFolders()
        {
            Assert.Throws<InvalidOperationException>(() => FolderScanner.ValidateRoots(_root, _root + "\\"));
            Assert.Throws<InvalidOperationException>(() => FolderScanner.ValidateRoots(_root, Path.Combine(_root, "sub")));
            Assert.Throws<InvalidOperationException>(() => FolderScanner.ValidateRoots(Path.Combine(_root, "sub"), _root));
            Assert.DoesNotThrow(() => FolderScanner.ValidateRoots(_root, _root + "_other"));
        }
    }
}
