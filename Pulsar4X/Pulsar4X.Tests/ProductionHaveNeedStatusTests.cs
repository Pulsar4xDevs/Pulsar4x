using NUnit.Framework;
using Pulsar4X.Client;
using static Pulsar4X.Client.ColonyProductionDisplay;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// The production have/need tooltip colours each line by how well stock covers the need.
    /// No ImGui and no game.
    /// </summary>
    public class ProductionHaveNeedStatusTests
    {
        [Test]
        public void EnoughWhenHaveMeetsOrExceedsNeed()
        {
            Assert.That(ClassifyHaveNeed(12, 12), Is.EqualTo(HaveNeedStatus.Enough));
            Assert.That(ClassifyHaveNeed(40, 12), Is.EqualTo(HaveNeedStatus.Enough));
        }

        [Test]
        public void PartialWhenSomeButShort()
        {
            Assert.That(ClassifyHaveNeed(5, 12), Is.EqualTo(HaveNeedStatus.Partial));
            Assert.That(ClassifyHaveNeed(1, 1000), Is.EqualTo(HaveNeedStatus.Partial));
        }

        [Test]
        public void MissingWhenNoneOnHand()
        {
            Assert.That(ClassifyHaveNeed(0, 12), Is.EqualTo(HaveNeedStatus.Missing));
            Assert.That(ClassifyHaveNeed(-3, 12), Is.EqualTo(HaveNeedStatus.Missing), "negative stock counts as none");
        }

        [Test]
        public void ZeroOrNegativeNeedIsEnough()
        {
            Assert.That(ClassifyHaveNeed(0, 0), Is.EqualTo(HaveNeedStatus.Enough));
            Assert.That(ClassifyHaveNeed(-3, 0), Is.EqualTo(HaveNeedStatus.Enough));
            Assert.That(ClassifyHaveNeed(0, -5), Is.EqualTo(HaveNeedStatus.Enough));
        }

        [Test]
        public void HaveNeedTextIsUnchanged()
        {
            Assert.That(HaveNeedText(5, 12), Is.EqualTo("Have 5, need 12"));
            Assert.That(HaveNeedText(0, 1000), Is.EqualTo("Have 0, need 1,000"));
        }
    }
}
