using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>
/// Tracked contacts (docs/plans/sensor-rework.md, "Tracked contacts"): what a tracked contact does that its last course did not
/// say, and the range trigger, each log one alert, which pauses by default.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ContactTrackingTests : ContactTestBase
{
    Event[] Alerts(Entity ship) => Logged(ship, EventType.TrackedContactAlert).ToArray();

    /// <summary>An enemy ship detected now and tracked.</summary>
    Entity Tracked(double au = 5)
    {
        var ship = Ship(_enemy, au);
        Detect(ship, Now);
        Assert.That(ContactTracking.SetTracked(_player, ship.Id, true), Is.Null);
        return ship;
    }

    [Test]
    public void TheCommand_TracksAContact_AndTheClientIsTold()
    {
        using var server = new EngineGameServer(_game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester" }).Session;
        Assume.That(session.FactionId, Is.EqualTo(_player.Id));
        var ship = Ship(_enemy);
        Assert.That(server.SubmitCommand(session, new SetContactTrackCommand(_player.Id, ship.Id, true)).Accepted, Is.False, "never seen");

        Detect(ship, Now);
        ContactView? shown = null;
        using var _ = server.Subscribe(session, e => shown = e.EntityId == ship.Id ? e.Entity?.GetView<ContactView>() : shown);
        Assert.That(server.SubmitCommand(session, new SetContactTrackCommand(_player.Id, ship.Id, true)).Accepted, Is.True);
        Assert.That(shown!.Tracked, Is.True);
        Assert.That(Info(_player).TrackedContacts.ContainsKey(ship.Id), Is.True);

        Assert.That(server.SubmitCommand(session, new SetContactRangeAlertCommand(_player.Id, ship.Id, _earth.Id, 1e9)).Accepted, Is.True);
        Assert.That(shown.RangeAlert, Is.EqualTo(new ContactRangeAlertView(_earth.Id, "Earth", 1e9, false)));
        Assert.That(server.SubmitCommand(session, new SetContactRangeAlertCommand(_player.Id, ship.Id, _earth.Id, -5)).Accepted, Is.False);
        Assert.That(server.SubmitCommand(session, new SetContactRangeAlertCommand(_player.Id, ship.Id, _earth.Id, 0)).Accepted, Is.True);
        Assert.That(shown.RangeAlert, Is.Null);

        Lose(ship);
        Assert.That(shown.IsGhost && shown.Tracked, Is.True, "its ghost is tracked too");
        Assert.That(server.SubmitCommand(session, new SetContactTrackCommand(_player.Id, ship.Id, false)).Accepted, Is.True);
        Assert.That(shown.Tracked, Is.False);
    }

    [Test]
    public void AShipOnItsOrbit_RaisesNothing()
    {
        var ship = Tracked();
        for (int hour = 1; hour <= 48; hour++)
            Detect(ship, Now.AddHours(hour));
        Assert.That(Alerts(ship), Is.Empty);
    }

    [Test]
    public void ABurn_AlertsOnce_AndPauses()
    {
        var ship = Tracked();
        _game.TimePulse.PauseTime();
        Burn(ship, Now.AddHours(1), 500);
        Detect(ship, Now.AddHours(1));
        Assert.That(Alerts(ship).Single().Message, Does.Contain("changed course"));
        Assert.That(((FactionEventLog)Info(_player).EventLog).HaltsOn(EventType.TrackedContactAlert), Is.True);

        // The same burn, still going at the next detection.
        Burn(ship, Now.AddHours(2), 500);
        Detect(ship, Now.AddHours(2));
        Assert.That(Alerts(ship), Has.Length.EqualTo(1));

        // It coasts, then burns again.
        Detect(ship, Now.AddHours(3));
        Burn(ship, Now.AddHours(4), 500);
        Detect(ship, Now.AddHours(4));
        Assert.That(Alerts(ship), Has.Length.EqualTo(2));
    }

    [Test]
    public void AnUntrackedContact_RaisesNothing()
    {
        var ship = Ship(_enemy);
        Detect(ship, Now);
        Burn(ship, Now.AddHours(1), 500);
        Detect(ship, Now.AddHours(1));
        Assert.That(Alerts(ship), Is.Empty);
    }

    [Test]
    public void EnteringAndLeavingWarp_Alert()
    {
        var ship = Tracked();
        var orbit = new OrbitDB(Blob<OrbitDB>(ship));
        Warp(ship, Now.AddHours(1), new Vector3(3e5, 0, 0));
        Detect(ship, Now.AddHours(1));
        Assert.That(Alerts(ship).Last().Message, Does.Contain("went into warp"));

        Detect(ship, Now.AddHours(2));
        Assert.That(Alerts(ship), Has.Length.EqualTo(1), "warping on is no news");

        ship.RemoveDataBlob<WarpMovingDB>();
        ship.SetDataBlob(orbit);
        Detect(ship, Now.AddHours(3));
        Assert.That(Alerts(ship), Has.Length.EqualTo(2));
        Assert.That(Alerts(ship).Last().Message, Does.Contain("dropped out of warp"));
    }

    [Test]
    public void AShipFoundOffItsGhost_Alerts_OneOnItsTrackDoesNot()
    {
        var steady = Tracked();
        var turned = Tracked();
        Lose(steady);
        Lose(turned);
        Burn(turned, Now, 2000);
        Detect(steady, Now.AddDays(2));
        Detect(turned, Now.AddDays(2));

        Assert.That(Alerts(steady), Is.Empty);
        Assert.That(Alerts(turned).Single().Message, Does.Contain("from its predicted track"));
    }

    [TestCase(GhostEnd.Disproved)]
    [TestCase(GhostEnd.Expired)]
    public void ALostTrack_Alerts_AndTheShipIsStillTrackedWhenFound(GhostEnd end)
    {
        var ship = Tracked();
        Lose(ship);
        Contacts().DropGhost(_sol, ship.Id, end, Now.AddDays(7));
        Assert.That(Alerts(ship).Single().Message, Does.StartWith("Track lost"));
        Assert.That(Logged(ship, EventType.ContactTrackLost), Is.Empty, "one entry, not two");
        Assert.That(ContactTracking.TrackOf(_game, _player.Id, ship.Id), Is.Not.Null);
    }

    [Test]
    public void ATrackedShipDestroyedInSight_Alerts()
    {
        var ship = Tracked();
        ship.Destroy();
        _sol.RemoveTaggedEntitys();
        Assert.That(Alerts(ship).Single().Message, Does.EndWith("is gone."));
        Assert.That(Contacts().GetGhost(ship.Id), Is.Null);
    }

    [Test]
    public void TheRangeTrigger_AlertsAsTheContactComesIn_OnceUntilItLeaves()
    {
        var ship = Ship(_enemy);
        Warp(ship, Now, new Vector3(-1e6, 0, 0));
        Detect(ship, Now);
        ContactTracking.SetTracked(_player, ship.Id, true);
        var target = Ship(_player, 4.5);
        // It closes 0.5 AU at 1,000 km/s, about 21 hours; the target goes a million km along its orbit meanwhile.
        Assert.That(ContactTracking.SetRange(_player, ship.Id, target.Id, 2e9), Is.Null);
        Lose(ship);

        var arrives = Now.AddSeconds(0.5 * Au / 1e6);
        ContactTracking.CheckRanges(_sol, _player.Id, arrives.AddHours(-2));
        Assert.That(Alerts(ship), Is.Empty);
        ContactTracking.CheckRanges(_sol, _player.Id, arrives);
        ContactTracking.CheckRanges(_sol, _player.Id, arrives.AddMinutes(5));
        Assert.That(Alerts(ship).Single().Message, Does.Contain("is within"), "judged from the ghost, and once");

        ContactTracking.CheckRanges(_sol, _player.Id, arrives.AddHours(4));
        ContactTracking.CheckRanges(_sol, _player.Id, arrives);
        Assert.That(Alerts(ship), Has.Length.EqualTo(2), "it left and came back");
    }

    [Test]
    public void ARangeTriggerSetWithTheContactInside_WaitsForItToLeave()
    {
        var ship = Tracked(1);
        var home = Info(_player).Colonies.First(c => c.IsValid);
        Assert.That(ContactTracking.SetRange(_player, ship.Id, home.Id, 10 * Au), Is.Null, "a colony will do");
        ContactTracking.CheckRanges(_sol, _player.Id, Now);
        Assert.That(Alerts(ship), Is.Empty);
    }

    sealed class Officer : DefaultSensorWatch
    {
        public int Limit = int.MaxValue;
        public override int TrackLimit(Entity faction) => Limit;
        public override TimeSpan GhostLifetime(Entity faction) => TimeSpan.FromDays(1);
        public override double GhostToleranceFactor(Entity faction) => 1e6;
        public override bool Raises(Entity faction, TrackAlert alert, int contactEntityId) => alert != TrackAlert.EnteredWarp;
    }

    [Test]
    public void AnotherSensorWatch_SetsLimits_GhostAccuracyAndAlerts()
    {
        var before = _game.SensorWatch;
        try
        {
            var officer = new Officer();
            _game.SensorWatch = officer;
            var ship = Tracked();
            officer.Limit = 0;
            var other = Ship(_enemy);
            Detect(other, Now);
            Assert.That(ContactTracking.SetTracked(_player, other.Id, true), Does.Contain("0 contacts"));

            Lose(ship);
            Burn(ship, Now, 2000);
            Detect(ship, Now.AddHours(20));
            Assert.That(Logged(ship, EventType.ContactGained), Has.Count.EqualTo(1), "a wide tolerance takes it for the same track");

            int alerts = Alerts(ship).Length;
            Warp(ship, Now.AddHours(21), new Vector3(3e5, 0, 0));
            Detect(ship, Now.AddHours(21));
            Assert.That(Alerts(ship), Has.Length.EqualTo(alerts), "not reported");

            Lose(ship);
            Contacts().ExpireGhosts(_sol, Now.AddHours(46));
            Assert.That(Contacts().GetGhost(ship.Id), Is.Null, "a day, not a week");
        }
        finally
        {
            _game.SensorWatch = before;
        }
    }

    [Test]
    public void GhostsAndTracks_AreSaved()
    {
        var ship = Tracked();
        Assert.That(ContactTracking.SetRange(_player, ship.Id, _earth.Id, 1e9), Is.Null);
        var ghost = Lose(ship);
        var at = Now.AddDays(3);
        var expected = ghost.PositionAt(_sol, at);

        var loaded = Game.Load(Game.Save(_game));
        var sol = loaded.Systems.First(s => s.ID == _sol.ID);
        var again = sol.GetSensorContacts(_player.Id).GetGhost(ship.Id);
        Assert.That(again, Is.Not.Null);
        AssertNear(again!.PositionAt(sol, at), expected, 1000);
        Assert.That(again.Signature, Is.Not.Null);
        Assert.That(again.Signature!.Profile.EmittedEMSpectra, Has.Count.EqualTo(ghost.Signature!.Profile.EmittedEMSpectra.Count));
        var track = ContactTracking.TrackOf(loaded, _player.Id, ship.Id);
        Assert.That(track?.Baseline, Is.Not.Null);
        Assert.That(track!.Range!.TargetId, Is.EqualTo(_earth.Id));
    }
}
