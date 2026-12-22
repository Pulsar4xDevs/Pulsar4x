using NUnit.Framework;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests
{
    [TestFixture]
    public class SdlTextureTrackerTests
    {
        [SetUp]
        public void SetUp()
        {
            SdlTextureTracker.ResetForTests();
            SdlTextureTracker.LogEnabled = false;
        }

        [TearDown]
        public void TearDown()
        {
            SdlTextureTracker.ResetForTests();
            SdlTextureTracker.LogEnabled = true;
        }

        [Test]
        public void CreateAndDestroyCountPerTag()
        {
            SdlTextureTracker.TrackCreate(0x100, "A", 10, 10); // 400 bytes
            SdlTextureTracker.TrackCreate(0x200, "A", 10, 20); // 800 bytes
            SdlTextureTracker.TrackCreate(0x300, "B", 4, 4);   // 64 bytes

            var (count, bytes) = SdlTextureTracker.LiveTextures();
            Assert.AreEqual(3, count);
            Assert.AreEqual(1264, bytes);

            SdlTextureTracker.TrackDestroy(0x200);
            var snap = SdlTextureTracker.Snapshot();
            var a = snap.Find(s => s.Tag == "A");
            var b = snap.Find(s => s.Tag == "B");
            Assert.AreEqual(1, a.LiveCount);
            Assert.AreEqual(2, a.TotalCreated);
            Assert.AreEqual(1, a.TotalDestroyed);
            Assert.AreEqual(400, a.LiveBytes);
            Assert.AreEqual(1, b.LiveCount);
            Assert.AreEqual(0, b.TotalDestroyed);
            Assert.AreEqual(64, b.LiveBytes);
        }

        [Test]
        public void DestroyIsChargedToTheCreatingTag()
        {
            SdlTextureTracker.TrackCreate(0x10, "Creator", 8, 8);
            // Destroyed elsewhere (e.g. a finalizer or helper): the pointer remembers its tag.
            SdlTextureTracker.TrackDestroy(0x10);
            var c = SdlTextureTracker.Snapshot().Find(s => s.Tag == "Creator");
            Assert.AreEqual(0, c.LiveCount);
            Assert.AreEqual(1, c.TotalDestroyed);
            Assert.AreEqual(0, c.LiveBytes);
        }

        [Test]
        public void ZeroUnknownAndDoubleDestroyAreSafe()
        {
            SdlTextureTracker.TrackCreate(0, "Zero", 5, 5);
            Assert.AreEqual(0, SdlTextureTracker.LiveTextures().Count);
            Assert.AreEqual(0, SdlTextureTracker.Snapshot().Count);

            Assert.DoesNotThrow(() => SdlTextureTracker.TrackDestroy(0));
            Assert.DoesNotThrow(() => SdlTextureTracker.TrackDestroy(0xDEAD));

            SdlTextureTracker.TrackCreate(0x40, "D", 2, 2);
            SdlTextureTracker.TrackDestroy(0x40);
            SdlTextureTracker.TrackDestroy(0x40);
            var d = SdlTextureTracker.Snapshot().Find(s => s.Tag == "D");
            Assert.AreEqual(0, d.LiveCount);
            Assert.AreEqual(1, d.TotalDestroyed);
        }

        [Test]
        public void ReusedPointerDropsTheStaleRecord()
        {
            SdlTextureTracker.TrackCreate(0x50, "Old", 2, 2);
            SdlTextureTracker.TrackCreate(0x50, "New", 3, 3);
            var (count, bytes) = SdlTextureTracker.LiveTextures();
            Assert.AreEqual(1, count);
            Assert.AreEqual(36, bytes);
            Assert.AreEqual(0, SdlTextureTracker.Snapshot().Find(s => s.Tag == "Old").LiveCount);
        }

        [Test]
        public void UnknownSizeCountsAsZeroBytes()
        {
            // No size given and not a real SDL texture: counted, 0 bytes.
            SdlTextureTracker.TrackCreate(0x60, "NoSize");
            var s = SdlTextureTracker.Snapshot().Find(x => x.Tag == "NoSize");
            Assert.AreEqual(1, s.LiveCount);
            Assert.AreEqual(0, s.LiveBytes);
        }

        [Test]
        public void SnapshotSortsByLiveBytesThenLiveCount()
        {
            SdlTextureTracker.TrackCreate(0x1, "Small", 2, 2);    // 16
            SdlTextureTracker.TrackCreate(0x2, "Big", 100, 100);   // 40000
            SdlTextureTracker.TrackCreate(0x3, "ManyA", 0, 0);
            SdlTextureTracker.TrackCreate(0x4, "ManyB", 0, 0);
            SdlTextureTracker.TrackCreate(0x5, "ManyB", 0, 0);
            SdlTextureTracker.TrackCreate(0x6, "Few", 0, 0);
            var tags = SdlTextureTracker.Snapshot().ConvertAll(s => s.Tag);
            CollectionAssert.AreEqual(new[] { "Big", "Small", "ManyB", "Few", "ManyA" }, tags);
        }

        [Test]
        public void SurfacesAreTrackedSeparately()
        {
            SdlTextureTracker.TrackSurfaceCreate(0x70, "Text", 20, 10);
            Assert.AreEqual(0, SdlTextureTracker.LiveTextures().Count);
            Assert.AreEqual((1, 800L), SdlTextureTracker.LiveSurfaces());
            SdlTextureTracker.TrackSurfaceDestroy(0x70);
            SdlTextureTracker.TrackSurfaceDestroy(0);
            Assert.AreEqual((0, 0L), SdlTextureTracker.LiveSurfaces());
        }

        [Test]
        public void SummaryLineNamesTheTopTags()
        {
            SdlTextureTracker.TrackCreate(0x80, "BodyDetailTiles", 512, 512);
            var line = SdlTextureTracker.SummaryLine(2048L * 1024 * 1024, 100L * 1024 * 1024);
            StringAssert.Contains("RSS=2048MiB", line);
            StringAssert.Contains("GC=100MiB", line);
            StringAssert.Contains("BodyDetailTiles=1/1MiB", line);
        }
    }
}
