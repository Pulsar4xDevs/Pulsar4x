using NUnit.Framework;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;

namespace Pulsar4X.Tests
{
    /// <summary>The faction brain (AI faction goals) never takes over a human player's faction, the host's or a guest's.</summary>
    [TestFixture]
    public class MultiplayerFactionAiTests : MultiplayerTestBase
    {
        [Test]
        public void DefaultProfile_IsNull_ForEveryHumanFaction()
        {
            _game.LocalHumanFactionId = _human;
            var grey = _game.Factions[_grey];
            (grey.TryGetDataBlob<FactionInfoDB>(out var gdb32) ? gdb32 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).AutoHires = true;

            Assert.That(FactionAi.DefaultProfile(_game, grey), Is.Not.Null, "a computer-run faction gets a brain");

            _game.AdditionalHumanFactionIds.Add(_grey);
            Assert.That(FactionAi.DefaultProfile(_game, grey), Is.Null, "a second human player's faction gets none");
            Assert.That(FactionAi.DefaultProfile(_game, _game.Factions[_human]), Is.Null);
        }
    }
}
