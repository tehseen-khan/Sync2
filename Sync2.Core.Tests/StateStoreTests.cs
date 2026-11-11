using System;
using System.IO;
using NUnit.Framework;
using Sync2.Core.Models;
using Sync2.Core.State;
using static Sync2.Core.Tests.TestData;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class StateStoreTests
    {
        private string _dir;
        private StateStore _store;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "Sync2State_" + Guid.NewGuid().ToString("N"));
            _store = new StateStore(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        [Test]
        public void SaveThenLoad_RoundTripsEntries_WithUtcTimestamps()
        {
            DateTime time = T0.AddTicks(1234567);
            SyncSnapshot snapshot = new SyncSnapshot();
            snapshot.Entries["Docs\\A.txt"] = new SnapshotEntry(false, 10, time, 11, time.AddSeconds(2));
            snapshot.Entries["Docs"] = new SnapshotEntry(true, 0, T0, 0, T0);

            _store.Save("profile-1", snapshot);
            SyncSnapshot loaded = _store.Load("profile-1");

            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded.Entries.Count, Is.EqualTo(2));

            SnapshotEntry entry;
            Assert.That(loaded.TryGetEntry("docs\\a.TXT", out entry), Is.True, "lookup must be case-insensitive");
            Assert.That(entry.LeftSize, Is.EqualTo(10));
            Assert.That(entry.RightSize, Is.EqualTo(11));
            Assert.That(entry.LeftLastWriteUtc, Is.EqualTo(time));
            Assert.That(entry.LeftLastWriteUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(entry.RightLastWriteUtc, Is.EqualTo(time.AddSeconds(2)));
            Assert.That(loaded.Entries["Docs"].IsDirectory, Is.True);
        }

        [Test]
        public void Load_MissingFile_ReturnsNull()
        {
            Assert.That(_store.Load("nothing"), Is.Null);
        }

        [Test]
        public void Load_CorruptFile_ReturnsNull_AndQuarantinesFile()
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, "p1.state.json"), "{ this is not json");

            Assert.That(_store.Load("p1"), Is.Null);
            Assert.That(File.Exists(Path.Combine(_dir, "p1.state.json")), Is.False);
            Assert.That(Directory.GetFiles(_dir, "p1.state.json.corrupt-*").Length, Is.EqualTo(1));
        }

        [Test]
        public void Save_Twice_ReplacesContent_AndLeavesNoTempFile()
        {
            SyncSnapshot first = new SyncSnapshot();
            first.Entries["a"] = new SnapshotEntry(false, 1, T0, 1, T0);
            _store.Save("p", first);

            SyncSnapshot second = new SyncSnapshot();
            second.Entries["b"] = new SnapshotEntry(false, 2, T0, 2, T0);
            _store.Save("p", second);

            SyncSnapshot loaded = _store.Load("p");
            Assert.That(loaded.Entries.Keys, Is.EquivalentTo(new[] { "b" }));
            Assert.That(Directory.GetFiles(_dir, "*.tmp").Length, Is.EqualTo(0));
        }

        [Test]
        public void Delete_RemovesState()
        {
            _store.Save("p", new SyncSnapshot());
            _store.Delete("p");
            Assert.That(_store.Load("p"), Is.Null);
        }

        [TestCase("..\\evil")]
        [TestCase("a b")]
        [TestCase("")]
        [TestCase("x/y")]
        public void InvalidProfileId_IsRejected(string id)
        {
            Assert.Throws<ArgumentException>(() => _store.Load(id));
            Assert.Throws<ArgumentException>(() => _store.Save(id, new SyncSnapshot()));
        }
    }
}
