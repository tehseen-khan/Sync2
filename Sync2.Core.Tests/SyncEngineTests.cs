using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Sync2.Core.Engine;
using Sync2.Core.Execution;
using Sync2.Core.Models;
using Sync2.Core.Profiles;
using Sync2.Core.State;
using static Sync2.Core.Tests.TestData;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class SyncEngineTests
    {
        private string _base;
        private string _left;
        private string _right;
        private string _backup;
        private StateStore _store;
        private SyncEngine _engine;

        [SetUp]
        public void SetUp()
        {
            _base = Path.Combine(Path.GetTempPath(), "Sync2Eng_" + Guid.NewGuid().ToString("N"));
            _left = Path.Combine(_base, "left");
            _right = Path.Combine(_base, "right");
            _backup = Path.Combine(_base, "backup");
            Directory.CreateDirectory(_left);
            Directory.CreateDirectory(_right);
            _store = new StateStore(Path.Combine(_base, "state"));
            _engine = new SyncEngine(_store);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_base))
                Directory.Delete(_base, true);
        }

        private SyncProfile Profile(SyncMode mode)
        {
            SyncProfile p = new SyncProfile();
            p.Id = "p1";
            p.Name = "Test";
            p.LeftPath = _left;
            p.RightPath = _right;
            p.Mode = mode;
            p.BackupEnabled = true;
            p.BackupRoot = _backup;
            return p;
        }

        private static void Write(string root, string relative, string content)
        {
            string path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            File.SetLastWriteTimeUtc(path, T0);
        }

        [Test]
        public async Task MirrorRun_CopiesFile_AndStoresSnapshot()
        {
            Write(_left, "a.txt", "hello");

            ComparisonSession session = await _engine.CompareAsync(Profile(SyncMode.Mirror), null, CancellationToken.None);
            Assert.That(session.Plan.Actions.Count, Is.EqualTo(1));

            ExecutionReport report = await _engine.ExecuteAsync(session, false, null, null, CancellationToken.None);

            Assert.That(report.Succeeded, Is.EqualTo(1));
            Assert.That(File.ReadAllText(Path.Combine(_right, "a.txt")), Is.EqualTo("hello"));
            SyncSnapshot snapshot = _store.Load("p1");
            Assert.That(snapshot, Is.Not.Null);
            Assert.That(snapshot.Entries.ContainsKey("a.txt"), Is.True);
        }

        [Test]
        public async Task DryRun_DoesNotChangeFiles_OrStoreSnapshot()
        {
            Write(_left, "a.txt", "hello");

            ComparisonSession session = await _engine.CompareAsync(Profile(SyncMode.Mirror), null, CancellationToken.None);
            ExecutionReport report = await _engine.ExecuteAsync(session, true, null, null, CancellationToken.None);

            Assert.That(report.DryRun, Is.True);
            Assert.That(File.Exists(Path.Combine(_right, "a.txt")), Is.False);
            Assert.That(_store.Load("p1"), Is.Null);
        }

        [Test]
        public async Task TwoWay_DeletionPropagates_AcrossSessions()
        {
            Write(_left, "a.txt", "data");
            SyncProfile profile = Profile(SyncMode.TwoWay);

            ComparisonSession first = await _engine.CompareAsync(profile, null, CancellationToken.None);
            await _engine.ExecuteAsync(first, false, null, null, CancellationToken.None);
            Assert.That(File.Exists(Path.Combine(_right, "a.txt")), Is.True);

            File.Delete(Path.Combine(_right, "a.txt"));

            ComparisonSession second = await _engine.CompareAsync(profile, null, CancellationToken.None);
            SyncAction action = second.Plan.Actions.Single();
            Assert.That(action.Type, Is.EqualTo(SyncActionType.DeleteLeft));

            await _engine.ExecuteAsync(second, false, null, null, CancellationToken.None);

            Assert.That(File.Exists(Path.Combine(_left, "a.txt")), Is.False);
            Assert.That(Directory.GetFiles(Path.Combine(_backup, "Deleted"), "a_*.txt").Length, Is.EqualTo(1));
        }

        [Test]
        public void Compare_InvalidProfile_ThrowsWithProblemList()
        {
            SyncProfile profile = Profile(SyncMode.Mirror);
            profile.LeftPath = string.Empty;

            InvalidOperationException ex = Assert.ThrowsAsync<InvalidOperationException>(
                async () => await _engine.CompareAsync(profile, null, CancellationToken.None));

            Assert.That(ex.Message, Does.Contain("left folder"));
        }

        [Test]
        public async Task BackupFolderInsideSyncedFolder_IsNotSynchronized()
        {
            Write(_left, "keep.txt", "1");
            Write(_left, "_bak\\Deleted\\old_20260101_000000.txt", "old");
            SyncProfile profile = Profile(SyncMode.Mirror);
            profile.BackupRoot = Path.Combine(_left, "_bak");

            ComparisonSession session = await _engine.CompareAsync(profile, null, CancellationToken.None);

            Assert.That(session.Plan.Actions.Select(a => a.RelativePath), Is.EquivalentTo(new[] { "keep.txt" }));
        }

        [Test]
        public async Task ForgetState_RemovesSnapshot()
        {
            Write(_left, "a.txt", "x");
            ComparisonSession session = await _engine.CompareAsync(Profile(SyncMode.Mirror), null, CancellationToken.None);
            await _engine.ExecuteAsync(session, false, null, null, CancellationToken.None);
            Assert.That(_store.Load("p1"), Is.Not.Null);

            _engine.ForgetState("p1");

            Assert.That(_store.Load("p1"), Is.Null);
        }

        [Test]
        public async Task Retention_IsAppliedAfterRun()
        {
            string old = Path.Combine(_backup, "Overwritten", "x_20200101_000000.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(old));
            File.WriteAllText(old, "ancient");
            Write(_left, "a.txt", "x");

            SyncProfile profile = Profile(SyncMode.Mirror);
            profile.BackupMaxAgeDays = 30;
            ComparisonSession session = await _engine.CompareAsync(profile, null, CancellationToken.None);
            await _engine.ExecuteAsync(session, false, null, null, CancellationToken.None);

            Assert.That(File.Exists(old), Is.False);
        }
    }
}
