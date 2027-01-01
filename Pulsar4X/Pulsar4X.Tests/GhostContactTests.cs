using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Sensors;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>One Warp Tech start with a player, a hostile faction and a friend, for the ghost and tracking tests. Each test makes its own ships.</summary>
public abstract class ContactTestBase
{
    protected const double Au = UniversalConstants.Units.MetersPerAu;

    protected Game _game = null!;
    protected Entity _player = null!, _enemy = null!, _friend = null!, _sun = null!, _earth = null!;
    protected StarSystem _sol = null!;

    [OneTimeSetUp]
    public void CreateGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        _game = created.Game;
        _game.Settings.EnforceSingleThread = true;
        _player = created.Faction;
        _sol = created.System;
        _enemy = FactionFactory.CreateBasicFaction(_game, "Raiders", "RDR", 1000);
        _friend = FactionFactory.CreateBasicFaction(_game, "Good Neighbours", "GN", 1000);
        // Their ships need their fuel known.
        foreach (var data in new[] { Info(_enemy).Data, Info(_friend).Data })
            foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
                data.Unlock(good);
        Info(_player).Stances[_friend.Id] = FactionStance.Friendly;
        // As a client connecting does.
        _sol.SetupDefaultNeutralEntitiesForFaction(_player.Id);
        _sun = _sol.GetFirstEntityWithDataBlob<StarInfoDB>();
        _earth = Blob<ColonyInfoDB>(Info(_player).Colonies.First(c => c.IsValid)).PlanetEntity;
    }

    protected DateTime Now => _sol.StarSysDateTime;
    protected static T Blob<T>(Entity entity) where T : BaseDataBlob
        => entity.TryGetDataBlob<T>(out var blob) ? blob : throw new KeyNotFoundException(typeof(T).Name);
    protected static FactionInfoDB Info(Entity faction) => Blob<FactionInfoDB>(faction);
    protected SystemSensorContacts Contacts(Entity? faction = null) => _sol.GetSensorContacts((faction ?? _player).Id);

    /// <summary>A ship on a circular orbit round the sun, far from the player's scanners.</summary>
    protected Entity Ship(Entity owner, double au = 5) => ShipFactory.CreateShip(Info(_player).ShipDesigns.Values.First(), owner, new Vector3(au * Au, 0, 0), _sun, "Pathfinder");

    /// <summary>The faction's sensors detect the ship: a new contact, or the next detection of one it has, as a scan records it.</summary>
    protected void Detect(Entity ship, DateTime at, Entity? by = null)
    {
        var faction = by ?? _player;
        var contacts = Contacts(faction);
        if (contacts.TryGetSensorContact(ship.Id, out var contact))
        {
            contact!.SensorInfo.LastDetection = at;
            if (contact.SensorInfo.Track(ship, at))
                ContactTracking.OnDetected(_sol, contact, faction.Id, at);
            return;
        }
        contacts.AddContact(new SensorContact(faction, ship, at));
    }

    protected GhostContact Lose(Entity ship, Entity? by = null)
    {
        Contacts(by).LoseContact(_sol, ship.Id);
        return Contacts(by).GetGhost(ship.Id)!;
    }

    /// <summary>Changes the ship's velocity at <paramref name="at"/>, as a burn that ended then would have.</summary>
    protected void Burn(Entity ship, DateTime at, double deltaV)
    {
        var state = OrbitalMath.GetStateVectors3D(Blob<OrbitDB>(ship).GetElements(), at);
        var velocity = state.velocity + Vector3.Normalise(state.velocity) * deltaV;
        ship.SetDataBlob(OrbitDB.FromVector(_sun, Blob<MassVolumeDB>(ship).MassTotal, Blob<MassVolumeDB>(_sun).MassTotal, state.position, velocity, at));
    }

    protected void Warp(Entity ship, DateTime at, Vector3 velocity)
    {
        var from = OrbitalMath.GetStateVectors3D(Blob<OrbitDB>(ship).GetElements(), at).position;
        var warp = new WarpMovingDB(ship, velocity * 1e6)
        {
            HasStarted = true,
            CurrentNonNewtonionVectorMS = velocity,
            LastProcessDateTime = at,
        };
        ship.SetDataBlob(warp);
        // Setting the blob places it at the ship's last stored position.
        warp._position = (Vector2)from;
        warp.LastProcessDateTime = at;
        warp.HasStarted = true;
        warp.CurrentNonNewtonionVectorMS = velocity;
    }

    protected List<Event> Logged(Entity ship, EventType type, Entity? by = null)
        => ((FactionEventLog)Info(by ?? _player).EventLog).GetEvents().Where(e => e.EventType == type && e.EntityId == ship.Id).ToList();

    protected static void AssertNear(Vector3 actual, Vector3 expected, double within, string because = "")
        => Assert.That((actual - expected).Length(), Is.LessThanOrEqualTo(within), because);
}

/// <summary>
/// Ghost contacts (docs/plans/sensor-rework.md, "Ghost contacts"): a lost ship moves on as it was last seen to for a week, is
/// found again without a word on its predicted track, and is dropped when a sensor that should see it does not.
/// </summary>
[TestFixture]
[NonParallelizable]
public class GhostContactTests : ContactTestBase
{
    [Test]
    public void ALostShip_LeavesAGhost_ForAWeek()
    {
        var ship = Ship(_enemy);
        var t0 = Now;
        Detect(ship, t0);
        var ghost = Lose(ship);

        Assert.That(ghost, Is.Not.Null);
        Assert.That(_sol.HasSensorContact(_player.Id, ship.Id), Is.False, "a ghost is not a contact: nothing can lock it");
        Assert.That(_sol.IsEntityVisibleToFaction(ship, _player.Id), Is.False);
        Assert.That(ghost.LastDetection, Is.EqualTo(t0));

        Contacts().ExpireGhosts(_sol, t0.AddDays(7).AddSeconds(-1));
        Assert.That(Contacts().GetGhost(ship.Id), Is.Not.Null);
        Contacts().ExpireGhosts(_sol, t0.AddDays(7));
        Assert.That(Contacts().GetGhost(ship.Id), Is.Null);
        Assert.That(Logged(ship, EventType.ContactTrackLost), Is.Empty, "one that only grew old is not news");
    }

    [Test]
    public void AContactNoScannerRefreshes_IsLostAfterItsHold_AndExpires_ByTheWatch()
    {
        var ship = Ship(_enemy);
        var t0 = Now;
        Detect(ship, t0);
        Contacts().GetSensorContact(ship.Id).SensorInfo.HeldUntil = t0.AddHours(1);

        ContactWatchProcessor.Run(_sol, t0.AddMinutes(59));
        Assert.That(_sol.HasSensorContact(_player.Id, ship.Id), Is.True);
        ContactWatchProcessor.Run(_sol, t0.AddHours(1));
        Assert.That(_sol.HasSensorContact(_player.Id, ship.Id), Is.False);
        Assert.That(Contacts().GetGhost(ship.Id), Is.Not.Null);
        ContactWatchProcessor.Run(_sol, t0.AddDays(7));
        Assert.That(Contacts().GetGhost(ship.Id), Is.Null);
    }

    [Test]
    public void AnOrbitingGhost_FollowsItsOrbit()
    {
        var ship = Ship(_enemy, 1.5);
        var t0 = Now;
        Detect(ship, t0);
        var ghost = Lose(ship);

        Assert.That(ghost.Motion.Kind, Is.EqualTo(ContactMotionKind.Orbit));
        var later = t0.AddDays(5);
        var there = OrbitalMath.GetStateVectors3D(Blob<OrbitDB>(ship).GetElements(), later).position + Blob<PositionDB>(_sun).AbsolutePosition;
        AssertNear(ghost.PositionAt(_sol, later), there, 1000);
        Assert.That((there - ghost.PositionAt(_sol, t0)).Length(), Is.GreaterThan(0.05 * Au), "it has gone somewhere");
    }

    [Test]
    public void AWarpingGhost_GoesStraightOnAtItsWarpVelocity()
    {
        var ship = Ship(_enemy);
        var t0 = Now;
        var velocity = new Vector3(3e5, 4e5, 0);
        Warp(ship, t0, velocity);
        // Detected a minute after its position was last stored.
        Detect(ship, t0.AddMinutes(1));
        var ghost = Lose(ship);

        Assert.That(ghost.Motion.Kind, Is.EqualTo(ContactMotionKind.Warp));
        AssertNear(ghost.PositionAt(_sol, t0.AddHours(10)), (Vector3)Blob<WarpMovingDB>(ship)._position + velocity * 36000, 1000);
    }

    [Test]
    public void ACoastingGhost_GoesStraightOnFromItsParent()
    {
        var ship = Ship(_enemy);
        var t0 = Now;
        var velocity = new Vector3(1000, 20_000, 0);
        ship.SetDataBlob(new NewtonMoveDB(_sun, velocity));
        Detect(ship, t0);
        var ghost = Lose(ship);

        Assert.That(ghost.Motion.Kind, Is.EqualTo(ContactMotionKind.Coast));
        AssertNear(ghost.PositionAt(_sol, t0.AddHours(3)), Blob<PositionDB>(ship).AbsolutePosition + velocity * 3 * 3600, 1000);
    }

    [Test]
    public void AShipFoundOnItsPredictedTrack_IsTheSameContact_WithoutAWord()
    {
        var ship = Ship(_enemy);
        var t0 = Now;
        Detect(ship, t0);
        Contacts().GetSensorContact(ship.Id).SensorInfo.IdLevel = ContactIdLevel.Class;
        Lose(ship);
        Detect(ship, t0.AddDays(3));

        Assert.That(_sol.HasSensorContact(_player.Id, ship.Id), Is.True);
        Assert.That(Contacts().GetGhost(ship.Id), Is.Null);
        Assert.That(Logged(ship, EventType.ContactGained), Has.Count.EqualTo(1), "one entry for the contact");
        Assert.That(Logged(ship, EventType.ContactGained).Single().SightingCount, Is.EqualTo(2), "found where its ghost said: still another sighting");
        Assert.That(Logged(ship, EventType.ContactGained).Single().ContactTraits.HasFlag(ContactTraits.Known), Is.True);
        Assert.That(Contacts().GetSensorContact(ship.Id).SensorInfo.IdLevel, Is.EqualTo(ContactIdLevel.Class), "what was known of it is kept");
    }

    [Test]
    public void AShipFoundOffItsTrack_IsANewContact()
    {
        var ship = Ship(_enemy);
        var t0 = Now;
        Detect(ship, t0);
        Lose(ship);
        Burn(ship, t0, 2000);
        Detect(ship, t0.AddDays(2));

        var gained = Logged(ship, EventType.ContactGained);
        Assert.That(gained, Has.Count.EqualTo(1));
        Assert.That(gained.Single().SightingCount, Is.EqualTo(2));
        Assert.That(gained.Last().ContactTraits, Is.EqualTo(ContactTraits.Known));
        Assert.That(gained.Last().Message, Does.Contain("off its predicted track"));
    }

    [Test]
    public void AShipFoundAfterItsGhostExpired_IsANewContact()
    {
        var ship = Ship(_enemy);
        var t0 = Now;
        Detect(ship, t0);
        Lose(ship);
        // On its track still, but the week is up; the watch has not come round to drop the ghost.
        Detect(ship, t0.AddDays(8));

        Assert.That(Logged(ship, EventType.ContactGained), Has.Count.EqualTo(1));
        Assert.That(Logged(ship, EventType.ContactGained).Single().SightingCount, Is.EqualTo(2));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AScanThatShouldSeeTheShip_AndDoesNot_DropsTheGhost(bool hostile)
    {
        var owner = hostile ? _enemy : _friend;
        var home = Info(_player).Colonies.First(c => c.IsValid);
        var ship = ShipFactory.CreateShip(Info(_player).ShipDesigns.Values.First(), owner, _earth, "Pathfinder");
        // Over the colony, in plain sight.
        var up = Vector3.Normalise(Blob<PositionDB>(home).AbsolutePosition - Blob<PositionDB>(_earth).AbsolutePosition);
        ship.SetDataBlob(OrbitDB.FromPosition(_earth, up * 2e7, Blob<MassVolumeDB>(ship).MassTotal, Now));
        Blob<PositionDB>(ship).RelativePosition = up * 2e7;
        new SensorScan().TriggerProcess(home, Now);
        Assert.That(_sol.HasSensorContact(_player.Id, ship.Id), Is.True, "the home sensors see it over the colony");

        Lose(ship);
        Blob<PositionDB>(ship).RelativePosition = up * 1e14;
        new SensorScan().TriggerProcess(home, Now);

        Assert.That(_sol.HasSensorContact(_player.Id, ship.Id), Is.False);
        Assert.That(Contacts().GetGhost(ship.Id), Is.Null, "nothing is there, and they looked");
        Assert.That(Logged(ship, EventType.ContactTrackLost), Has.Count.EqualTo(hostile ? 1 : 0));
    }

    [Test]
    public void AScanThatCouldNotSeeTheShipAnyway_KeepsTheGhost()
    {
        var home = Info(_player).Colonies.First(c => c.IsValid);
        var ship = Ship(_enemy, 200);
        Detect(ship, Now);
        Lose(ship);
        new SensorScan().TriggerProcess(home, Now);
        Assert.That(Contacts().GetGhost(ship.Id), Is.Not.Null, "too far off for a miss to mean anything");
    }

    [Test]
    public void AFriendThatSharesItsPositions_IsNotLogged_OneThatDoesNotIs()
    {
        var before = Ship(_friend);
        Detect(before, Now);
        Assert.That(Logged(before, EventType.ContactGained).Single().ContactTraits, Is.EqualTo(ContactTraits.Friendly));

        FactionStanceRules.SetGrant(Info(_friend), _player.Id, FactionGrants.Positions, true);
        try
        {
            var after = Ship(_friend);
            Detect(after, Now);
            Assert.That(Logged(after, EventType.ContactGained), Is.Empty);
            Lose(after);
            Assert.That(Contacts().GetGhost(after.Id), Is.Null, "it is on the map anyway");
            Assert.That(_sol.IsEntityVisibleToFaction(after, _player.Id), Is.True);
        }
        finally
        {
            FactionStanceRules.SetGrant(Info(_friend), _player.Id, FactionGrants.Positions, false);
        }
    }

    [Test]
    public void ASensorsGrant_SharesContactsAndGhosts_ButNotALock()
    {
        var ship = Ship(_enemy);
        Detect(ship, Now, _friend);
        var projector = new GameProjector(_game);
        Assert.That(projector.ProjectShown(_sol, ship.Id, _player.Id), Is.Null);

        FactionStanceRules.SetGrant(Info(_friend), _player.Id, FactionGrants.Sensors, true);
        try
        {
            var live = projector.ProjectShown(_sol, ship.Id, _player.Id)!.GetView<ContactView>()!;
            Assert.That(live.IsGhost, Is.False);
            Assert.That(live.SharedBy, Is.EqualTo("Good Neighbours"));
            Assert.That(_sol.HasSensorContact(_player.Id, ship.Id), Is.False, "fire control asks for a contact of our own");
            Assert.That(Logged(ship, EventType.ContactGained), Is.Empty, "it is the friend's news");

            Lose(ship, _friend);
            var ghost = projector.ProjectSystem(_sol, _player.Id).Entities.Single(e => e.Id == ship.Id).GetView<ContactView>()!;
            Assert.That(ghost.IsGhost, Is.True);
            Assert.That(ghost.SharedBy, Is.EqualTo("Good Neighbours"));
        }
        finally
        {
            FactionStanceRules.SetGrant(Info(_friend), _player.Id, FactionGrants.Sensors, false);
        }
        Assert.That(projector.ProjectShown(_sol, ship.Id, _player.Id), Is.Null, "taken back");
    }

    [Test]
    public void TheClientsMap_ShowsTheGhost_WhereItIsPredicted_AndHearsNothingOfTheShip()
    {
        using var server = new EngineGameServer(_game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester" }).Session;
        Assume.That(session.FactionId, Is.EqualTo(_player.Id));
        var ship = Ship(_enemy);
        var t0 = Now;
        Detect(ship, t0);
        var sent = new List<GameEventEnvelope>();
        using var _ = server.Subscribe(session, sent.Add);
        sent.Clear();

        var ghost = Lose(ship);
        var shown = sent.Last(e => e.EntityId == ship.Id);
        Assert.That(shown.Type, Is.EqualTo(GameEventType.EntityRevealed));
        var snapshot = shown.Entity!;
        Assert.That(snapshot.GetView<ContactView>()!.IsGhost, Is.True);
        Assert.That(snapshot.Kind, Is.EqualTo(BodyKind.Ship));
        var predicted = snapshot.GetView<OrbitView>()!.RelativePositionM(t0.AddDays(2)) + Blob<PositionDB>(_sun).AbsolutePosition;
        AssertNear(predicted, ghost.PositionAt(_sol, t0.AddDays(2)), 1000, "the client works out the same place");

        sent.Clear();
        ship.Destroy();
        Assert.That(sent.Where(e => e.EntityId == ship.Id), Is.Empty, "nothing of ours saw it die");
        Assert.That(Contacts().GetGhost(ship.Id), Is.Not.Null);

        Contacts().DropGhost(_sol, ship.Id, GhostEnd.Disproved, t0);
        Assert.That(sent.Where(e => e.EntityId == ship.Id).Select(e => e.Type), Does.Contain(GameEventType.EntityHidden).And.None.EqualTo(GameEventType.EntityRevealed));
    }

    [Test]
    public void AStraightLineGhost_IsPropagatedByTheClient()
    {
        var ship = Ship(_enemy);
        var t0 = Now;
        Warp(ship, t0, new Vector3(-2e5, 1e5, 0));
        Detect(ship, t0);
        var ghost = Lose(ship);

        var snapshot = new GameProjector(_game).ProjectShown(_sol, ship.Id, _player.Id)!;
        Assert.That(snapshot.HasView<OrbitView>(), Is.False);
        var later = t0.AddHours(6);
        AssertNear(snapshot.GetView<LinearMotionView>()!.RelativePositionM(later), ghost.Motion.RelativeStateAt(later).position, 1);
    }

    [Test]
    public void TheContactPanel_SaysWhatIsLiveAndWhatIsPredicted()
    {
        var seen = new DateTime(2050, 3, 1, 8, 0, 0);
        var view = new ContactView(ContactIdLevelView.Class, "Ship, Frigate class", 0.5, 20, 4, true, 0.01, 0.1) { LastDetection = seen };
        Assert.That(SensorContactPanel.Lines(view, seen.AddMinutes(5)), Has.Some.EqualTo("Live: last detected 2050-03-01 08:00 (5m ago)."));

        var ghost = view with { IsGhost = true };
        Assert.That(SensorContactPanel.Lines(ghost, seen.AddHours(4)), Has.Some.StartsWith("Ghost:").And.Some.Contains("(4h ago)").And.Some.Contains("predicted"));
        Assert.That(SensorContactPanel.GhostTag(ghost, seen.AddHours(4)), Is.EqualTo("Ghost · 4h ago"));
        Assert.That(SensorContactPanel.GhostTag(ghost, seen.AddHours(51)), Is.EqualTo("Ghost · 2d 3h ago"));
    }

    [Test]
    public void TheGhostRing_IsTheOrbit()
    {
        var ship = Ship(_enemy, 2);
        Detect(ship, Now);
        Lose(ship);
        var ring = GhostTrackIcon.Ring(new GameProjector(_game).ProjectShown(_sol, ship.Id, _player.Id)!.GetView<OrbitView>()!);
        Assert.That(ring.Select(p => p.Length() / Au), Is.All.EqualTo(2).Within(0.01));
        AssertNear(ring[0], ring[^1], 1e6, "closed");
    }
}
