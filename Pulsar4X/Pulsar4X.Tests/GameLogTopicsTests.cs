using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests
{
    /// <summary>The game log's sorting of events: topic chips, what needs the player, and labels in words.</summary>
    [TestFixture]
    public class GameLogTopicsTests
    {
        [TestCase("ResearchCompleted", GameLogWindow.Topic.Research)]
        [TestCase("TechnologyQueued", GameLogWindow.Topic.Research)]
        [TestCase("GeoSurveyCompleted", GameLogWindow.Topic.Surveys)]
        [TestCase("OrdersHalt", GameLogWindow.Topic.Ships)]
        [TestCase("SOIChanged", GameLogWindow.Topic.Ships)]
        [TestCase("SupplyShortage", GameLogWindow.Topic.Economy)]
        [TestCase("PowerShortage", GameLogWindow.Topic.Economy)]
        [TestCase("TargetHit", GameLogWindow.Topic.Combat)]
        [TestCase("ContactGained", GameLogWindow.Topic.Combat)]
        [TestCase("OfficerPromoted", GameLogWindow.Topic.People)]
        [TestCase("ColonyAdministratorAssigned", GameLogWindow.Topic.People)]
        [TestCase("EngineError", GameLogWindow.Topic.Other)]
        public void EachEventType_HasItsTopic(string type, GameLogWindow.Topic topic)
            => Assert.That(GameLogWindow.TopicOf(type), Is.EqualTo(topic));

        [Test]
        public void EveryEngineEventType_IsSortedIntoATopicOrDeliberatelyOther()
        {
            // New engine event types should land in a topic; these few are fine under Other.
            var other = new[] { "GlobalDateChange", "EngineError", "FactionAiDecision", "AlienTechDiscovered" };
            var unsorted = Enum.GetNames(typeof(Pulsar4X.Events.EventType))
                .Where(t => GameLogWindow.TopicOf(t) == GameLogWindow.Topic.Other && !other.Contains(t))
                .ToList();
            Assert.That(unsorted, Is.Empty);
        }

        [Test]
        public void Problems_NeedThePlayer_NewsDoesNot()
        {
            Assert.That(GameLogWindow.Severity("PowerShortage"), Is.Not.Null);
            Assert.That(GameLogWindow.Severity("PopulationStarved"), Is.Not.Null);
            Assert.That(GameLogWindow.Severity("ShipDestroyed"), Is.Not.Null);
            Assert.That(GameLogWindow.Severity("ArmyHomeless"), Is.Not.Null);
            Assert.That(GameLogWindow.Severity("ResearchCompleted"), Is.Null);
            Assert.That(GameLogWindow.Severity("SOIChanged"), Is.Null);
        }

        [Test]
        public void Labels_AreWords_NotTypeNames()
        {
            Assert.That(GameLogWindow.FriendlyLabel("PopulationStarved"), Is.EqualTo("Population starved"));
            Assert.That(GameLogWindow.FriendlyLabel("ResearchCompleted"), Is.EqualTo("Research completed"));
            Assert.That(GameLogWindow.FriendlyLabel("SOIChanged"), Is.EqualTo("Changed sphere of influence"));
            Assert.That(GameLogWindow.Words("MarketTradesSummary"), Is.EqualTo("Market trades summary"));
        }
    }
}
