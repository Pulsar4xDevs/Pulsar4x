using System;
using System.Linq;
using NUnit.Framework;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests
{
    [TestFixture]
    public class TimePolicyTests : MultiplayerTestBase
    {
        private PlayerSession HostSession() => Join(_human).Session;

        [SetUp]
        public void MakeHumanTheHost() => _game.LocalHumanFactionId = _human;

        [Test]
        public void Default_IsTodaysBehaviour()
        {
            var p = new TimePolicy();
            Assert.That(p.GuestsMayPause, Is.True);
            Assert.That(p.MaxPauseRealMinutes, Is.Null);
            Assert.That(p.Validate(), Is.Null);
            Assert.That(_game.TimePolicy, Is.EqualTo(p));
        }

        [TestCase(0)]
        [TestCase(-5)]
        [TestCase(TimePolicy.MaxPauseLimitMinutes + 1)]
        public void BadMaxPause_IsInvalid(int minutes)
            => Assert.That((new TimePolicy { MaxPauseRealMinutes = minutes }).Validate(), Is.Not.Null);

        [Test]
        public void Host_ChangesPolicy_AppliesAtOnce_AndEveryClientIsTold()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            var next = new TimePolicy { GuestsMayPause = false };

            var r = _server.SubmitCommand(host.Session, new SetTimePolicyCommand(_human, next));

            Assert.That(r.Accepted, Is.True, r.RejectionReason);
            Assert.That(_game.TimePolicy, Is.EqualTo(next));
            Assert.That(((Pulsar4X.Engine.Api.EngineGameServer)_server).GuestsMayPause, Is.False);
            foreach (var who in new[] { host, guest })
                Assert.That(who.Events.Last(e => e.Type == GameEventType.TimePolicyChanged).Policy, Is.EqualTo(next));
        }

        [Test]
        public void Guest_CannotChangePolicy()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            var r = _server.SubmitCommand(guest.Session, new SetTimePolicyCommand(_grey, new TimePolicy { GuestsMayPause = false }));
            Assert.That(r.Accepted, Is.False);
            Assert.That(_game.TimePolicy.GuestsMayPause, Is.True);
        }

        [Test]
        public void InvalidPolicy_IsRefused_AndNothingChanges()
        {
            var host = Join(_human);
            var r = _server.SubmitCommand(host.Session, new SetTimePolicyCommand(_human, new TimePolicy { MaxPauseRealMinutes = 0 }));
            Assert.That(r.Accepted, Is.False);
            Assert.That(_game.TimePolicy, Is.EqualTo(new TimePolicy()));
        }

        [Test]
        public void NewSubscriber_GetsThePolicyInItsInitialState()
        {
            _game.TimePolicy = new TimePolicy { GuestsMayPause = false };
            var guest = Join(_grey);
            Assert.That(guest.Events.First(e => e.Type == GameEventType.TimePolicyChanged).Policy!.GuestsMayPause, Is.False);
        }

        [Test]
        public void Command_And_Event_SurviveTheWire()
        {
            var cmd = new SetTimePolicyCommand(3, new TimePolicy { MaxPauseRealMinutes = 15, GuestsMayPause = false });
            var back = WireJson.Deserialize<GameCommand>(WireJson.Serialize<GameCommand>(cmd));
            Assert.That(back, Is.EqualTo(cmd));
            var evt = new GameEventEnvelope(GameEventType.TimePolicyChanged, Policy: cmd.Policy);
            Assert.That(WireJson.Deserialize<GameEventEnvelope>(WireJson.Serialize(evt))!.Policy, Is.EqualTo(cmd.Policy));
        }
    }

    [TestFixture]
    public class TimePolicySaveTests
    {
        private static Game Reload(string json)
        {
            using var ms = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
            return Game.Load(ms);
        }

        [Test]
        public void Policy_IsSavedWithTheGame_AndAnOldSaveGetsTheDefault()
        {
            var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242).Game;
            game.TimePolicy = new TimePolicy { GuestsMayPause = false, MaxPauseRealMinutes = 20, Trigger = HaltTrigger.Majority };
            string json = Game.Save(game);
            Assert.That(json, Does.Contain("MaxPauseRealMinutes"));
            Assert.That(Reload(json).TimePolicy, Is.EqualTo(game.TimePolicy));

            // A save written before the setting existed has no such property.
            var tree = Newtonsoft.Json.Linq.JObject.Parse(json);
            Assert.That(tree.Remove("TimePolicy"), Is.True);
            Assert.That(Reload(tree.ToString(Formatting.None)).TimePolicy, Is.EqualTo(new TimePolicy()));
        }
    }
}
