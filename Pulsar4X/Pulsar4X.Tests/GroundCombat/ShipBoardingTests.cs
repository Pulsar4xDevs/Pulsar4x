using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.GroundCombat;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Salvage;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Towing;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Troops of one ship board another in a running game: the order, the fight in the live ship, and what comes of it.</summary>
[TestFixture]
[NonParallelizable]
public class ShipBoardingTests
{
    static readonly Dictionary<string, int> _marines = new() { ["assault-section"] = 6 };

    Game _game = null!;
    Entity _faction = null!, _enemy = null!, _planet = null!;
    ShipDesign _design = null!;

    [SetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        RetiredRoster.AddTo(store);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        (_game, _faction) = (created.game, created.faction);
        _game.Settings.EnforceSingleThread = true;
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        _enemy = FactionFactory.CreateBasicFaction(_game, "Raiders", "RAI", 0);
        _design = _faction.Blob<FactionInfoDB>().ShipDesigns.Values.OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _planet = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).First(c => c.FactionOwnerID == _faction.Id).Blob<ColonyInfoDB>().PlanetEntity;
        // It flies the same ships, so it knows the same goods.
        ColonyCapture.HandOverGoods(_planet, _faction, _enemy);
        UseEngine(SimpleDamageEngine.EngineId);
    }

    void UseEngine(string engineId)
    {
        _game.Settings.DamageEngineId = engineId;
        _game.Damage.ResetEngines();
    }

    Entity Ship(Entity faction, string name)
    {
        var ship = ShipFactory.CreateShip(_design, faction, _planet, name);
        // A spare bridge and power supply off the layout, so that losing its own does not wreck it.
        foreach (var spare in _design.Components.Select(c => c.design).Where(d => ShipCrew.IsBridge(d) || Wrecks.IsPowerSupply(d)))
            ship.AddComponent(new ComponentInstance(spare));
        return ship;
    }

    void Sees(Entity faction, Entity ship) => ship.Manager.GetSensorContacts(faction.Id).AddContact(new SensorContact(faction, ship, ship.StarSysDateTime));

    (Entity Ours, Entity Theirs) Meet()
    {
        var (ours, theirs) = (Ship(_faction, "Boarder"), Ship(_enemy, "Quarry"));
        ShipBoarding.Embark(ours, _marines);
        Sees(_faction, theirs);
        return (ours, theirs);
    }

    static void Run(Game game, TimeSpan time)
    {
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + time);
        Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.ExceptionText ?? "");
    }

    void Board(Entity ours, Entity theirs)
    {
        Assert.That(BoardShipOrder.Give(_game, _faction.Id, ours, theirs.Id), Is.Null);
        Run(_game, TimeSpan.FromMinutes(_game.GroundCombat.Rules.Boarding!.TransitMinutes) + TimeSpan.FromSeconds(1));
        Assert.That(ShipBoarding.IsFoughtOver(theirs), Is.True);
    }

    static void RunToTheEnd(Game game, Entity ship)
    {
        for (int i = 0; i < 70 && ShipBoarding.IsFoughtOver(ship); i++)
            Run(game, TimeSpan.FromMinutes(1));
        Assert.That(ShipBoarding.IsFoughtOver(ship), Is.False);
    }

    static float Health(Entity ship) => ship.Blob<ComponentInstancesDB>().BySlot.Values.Sum(c => c.HealthPercent);

    [Test]
    public void TheOrder_IsRefusedWithAReason()
    {
        var (ours, theirs) = (Ship(_faction, "Empty"), Ship(_enemy, "Quarry"));
        string? Give(int target) => BoardShipOrder.Give(_game, _faction.Id, ours, target);
        Assert.That(Give(theirs.Id), Is.EqualTo("That ship is not in sight."));
        Sees(_faction, theirs);
        Assert.That(Give(theirs.Id), Is.EqualTo("The ship has no troops aboard."));
        ShipBoarding.Embark(ours, _marines);
        Assert.That(Give(Ship(_faction, "Friend").Id), Is.EqualTo("That ship is not hostile."));
        Assert.That(Give(_planet.Id), Is.EqualTo("Only a ship can board, and only another ship."));
        Assert.That(BoardShipOrder.Give(_game, _enemy.Id, ours, theirs.Id), Is.EqualTo("That is not yours to command."));
        var rules = _game.GroundCombat.Rules.Boarding!;
        double range = rules.MostRangeKm;
        rules.MostRangeKm = -1;
        Assert.That(Give(theirs.Id), Does.StartWith("That ship is out of range"));
        rules.MostRangeKm = range;
        Assert.That(Give(theirs.Id), Is.Null);
        Assert.That(Give(theirs.Id), Is.EqualTo("The ship's boarding party is on its way already."));
    }

    [Test]
    public void ThePartyGetsAcross_AndTheFightIsOnTheTargetItself()
    {
        var (ours, theirs) = Meet();
        Assert.That(BoardShipOrder.Give(_game, _faction.Id, ours, theirs.Id), Is.Null);
        Assert.That(ours.Blob<ShipTroopsDB>().TargetId, Is.EqualTo(theirs.Id));
        Run(_game, TimeSpan.FromMinutes(1));
        Assert.That(theirs.HasDataBlob<InteriorFightDB>(), Is.False, "it is on its way");
        Run(_game, TimeSpan.FromMinutes(_game.GroundCombat.Rules.Boarding!.TransitMinutes - 1) + TimeSpan.FromSeconds(1));

        var db = theirs.Blob<InteriorFightDB>();
        Assert.That((db.IsShip, db.Over, db.Fight!.Beat), Is.EqualTo((true, false, 0)));
        Assert.That(db.Factions, Is.EqualTo(new[] { _faction.Id, _enemy.Id }));
        Assert.That(ours.Blob<ShipTroopsDB>().Groups, Is.Empty, "they are over there");
        var crew = db.Fight.Groups.Where(g => g.Side == 1).ToList();
        int armed = crew.Sum(g => g.State.Members.Sum(m => m.Count));
        TestContext.Out.WriteLine($"{ShipCrew.CrewAboard(theirs)} crew, {armed} of them armed, in {crew.Count} groups");
        Assert.That(armed, Is.EqualTo((int)(ShipCrew.CrewAboard(theirs) * _game.GroundCombat.Rules.Boarding.CrewMilitiaShare)));
        Assert.That(crew.Select(g => g.Suited), Is.All.True);
        Run(_game, TimeSpan.FromMinutes(3));
        Assert.That(db.Fight!.Beat, Is.EqualTo(6), "two beats a minute");
        Assert.That(db.Frames, Has.Count.EqualTo(7));
    }

    [Test]
    public void AParty_WhoseTargetIsGone_TurnsBack()
    {
        var (ours, theirs) = Meet();
        Assert.That(BoardShipOrder.Give(_game, _faction.Id, ours, theirs.Id), Is.Null);
        ShipFactory.DestroyShip(theirs);
        Run(_game, TimeSpan.FromMinutes(10));
        Assert.That((ours.Blob<ShipTroopsDB>().TargetId, ShipBoarding.TroopsAboard(ours)), Is.EqualTo((-1, 60)));
    }

    /// <summary>The charges and fires of the fight are damage to the ship itself, and stay after it.</summary>
    [TestCase(SimpleDamageEngine.EngineId)]
    [TestCase(DamageEngineRegistry.DamageSim3DEngineId)]
    public void ChargesAndFires_DamageTheLiveShip(string engineId)
    {
        if (engineId != SimpleDamageEngine.EngineId && !(_game.Damage.Registry.TryGet(engineId, out var factory) && factory.Info.Has(DamageCaps.Interiors)))
            Assert.Ignore("The DamageSim3D package here is older than 0.13.0 and has no Interiors.");
        UseEngine(engineId);
        var (ours, theirs) = Meet();
        float whole = Health(theirs);
        Board(ours, theirs);
        var db = theirs.Blob<InteriorFightDB>();
        while (ShipBoarding.IsFoughtOver(theirs) && !db.Fight!.Events.OfType<ChargesWentOff>().Any())
            Run(_game, TimeSpan.FromMinutes(1));
        Assert.That(db.Fight!.Events.OfType<ChargesWentOff>(), Is.Not.Empty);
        float afterCharges = Health(theirs);
        Assert.That(afterCharges, Is.LessThan(whole), "the charges have damaged the ship");
        if (!ShipBoarding.IsFoughtOver(theirs))
            return;

        // A fire that boarders start burns the component that the room is.
        var room = db.Fight.Map.Rooms.First(r => theirs.Blob<ComponentInstancesDB>().BySlot.ContainsKey(r.SlotId));
        var part = theirs.Blob<ComponentInstancesDB>().BySlot[room.SlotId];
        float before = part.HealthPercent;
        db.Fight = db.Fight with { Map = db.Fight.Map with { Rooms = db.Fight.Map.Rooms.Select(r => r with { Fire = r.Id == room.Id ? 100 : 0, Air = r.Id == room.Id ? new RoomAir(21, 80) : r.Air }).ToList() } };
        Run(_game, TimeSpan.FromMinutes(1));
        TestContext.Out.WriteLine($"{engineId}: health {whole:0.000} to {afterCharges:0.000}; the fire took {room.Name} from {before:0.000} to {part.HealthPercent:0.000}");
        Assert.That(part.HealthPercent, Is.LessThan(before));
        float left = Health(theirs);
        if (ShipBoarding.IsFoughtOver(theirs))
            RunToTheEnd(_game, theirs);
        if (theirs.IsValid)
            Assert.That(Health(theirs), Is.LessThanOrEqualTo(left), "nothing of it is undone");
    }

    /// <summary>What happens to the ship from outside while it is fought over happens to the fight.</summary>
    [Test]
    public void HitsFromOutside_AreFeltInTheFight()
    {
        var (ours, theirs) = Meet();
        Board(ours, theirs);
        var db = theirs.Blob<InteriorFightDB>();
        var rules = _game.GroundCombat.Rules.Interior!;
        var there = db.Fight!.Groups.First(g => g.Side == 1);
        var map = db.Fight.Map;
        var parts = theirs.Blob<ComponentInstancesDB>().BySlot;
        // One room is hit, another is gone with who was in it, and a plate is holed.
        var hit = map.Rooms.First(r => r.Id != there.Room && map.Around(r.Id).Any(p => p.Kind == PassageKind.Door && !p.LeadsOutside && p.Beyond(r.Id) != there.Room));
        var door = map.Around(hit.Id).First(p => p.Kind == PassageKind.Door && !p.LeadsOutside && p.Beyond(hit.Id) != there.Room);
        parts[hit.SlotId].HealthPercent = 0.25f;
        theirs.RemoveComponent(parts[map.Rooms[there.Room].SlotId]);
        var plate = ShipSceneBuilder.Build(theirs).Slices[0].Blocks.First(b => b.Contents == BlockContents.Armor);
        ShipArmor.SetArmorPlateHealth(theirs, plate.SlotId, 0);

        var now = InteriorMaps.Refreshed(db.Fight, theirs, db.KnownHealth);
        Assert.That(now.Map.Passages[door.Id].HitPoints, Is.EqualTo(rules.ShipDoorHitPoints * 0.25).Within(1e-6));
        Assert.That(now.Groups.Single(g => g.State.Id == there.State.Id).InFight, Is.False);
        Assert.That(now.Events.OfType<RoomDestroyed>().Single().RoomId, Is.EqualTo(there.Room));
        Assert.That(now.Map.Around(there.Room).Where(p => p.Kind == PassageKind.Door).Select(p => p.State), Is.All.EqualTo(PassageState.Breached));
        Assert.That(now.Map.Rooms.Sum(r => r.LeakM2), Is.EqualTo(rules.ShipLeakM2).Within(1e-9));
        Assert.That(now.Events.OfType<RoomHoled>().Count(), Is.EqualTo(1));
        // It is told once.
        var again = InteriorMaps.Refreshed(now, theirs, InteriorMaps.HealthOf(theirs, now.Map));
        Assert.That(JsonConvert.SerializeObject(again), Is.EqualTo(JsonConvert.SerializeObject(now)));
        // And the fight itself takes it up in its next step.
        Run(_game, TimeSpan.FromMinutes(1));
        Assert.That(theirs.Blob<InteriorFightDB>().Fight!.Events.OfType<RoomDestroyed>().Select(e => e.RoomId), Does.Contain(there.Room));
    }

    /// <summary>Boarders without anybody in their way take the ship, with all that this changes; and it is still theirs after a save.</summary>
    [Test]
    public void ACapturedShip_IsAPrizeOfTheBoarders_AndIsSavedAsSuch()
    {
        var (ours, theirs) = Meet();
        var consort = Ship(_enemy, "Consort");
        var fleet = FleetFactory.Create(theirs.Manager, _enemy.Id, "Raider Squadron");
        var fleetDB = fleet.Blob<FleetDB>();
        fleetDB.SetParent(_enemy);
        fleetDB.AddChild(theirs);
        fleetDB.AddChild(consort);
        fleetDB.FlagShipID = theirs.Id;
        theirs.SetDataBlob(new GoalsDB { GivenGoal = new Goal(GoalType.Attack) });
        int crew = 3, boarders = ShipCrew.CrewAboard(ours);
        theirs.Blob<ShipCrewDB>().Aboard = crew;
        Board(ours, theirs);
        RunToTheEnd(_game, theirs);

        var db = theirs.Blob<InteriorFightDB>();
        TestContext.Out.WriteLine($"{db.Fight!.Outcome} after {db.Fight.Beat} beats; {ShipBoarding.TroopsAboard(theirs)} troops and {ShipCrew.CrewAboard(theirs)} crew aboard");
        Assert.That(db.Fight.Outcome, Is.EqualTo(InteriorOutcome.Captured));
        Assert.That(theirs.FactionOwnerID, Is.EqualTo(_faction.Id));
        Assert.That(theirs.Blob<NameDB>().GetName(_faction.Id), Is.EqualTo("Prize Quarry"));
        Assert.That(theirs.Blob<GoalsDB>().GivenGoal, Is.Null);
        Assert.That(theirs.Blob<ActionQueueDB>().ActionList, Is.Empty);
        Assert.That(fleetDB.Children, Is.EqualTo(new[] { consort }));
        Assert.That(fleetDB.FlagShipID, Is.EqualTo(consort.Id), "the squadron has a new flagship");
        Assert.That(_faction.Blob<FleetDB>().TryGetChild<FleetDB>(theirs)?.OwningEntity?.Blob<NameDB>().GetName(_faction.Id), Is.EqualTo("Prize Quarry"));
        Assert.That(theirs.Manager.HasSensorContact(_faction.Id, theirs.Id), Is.False);
        Assert.That(ShipBoarding.TroopsAboard(theirs), Is.GreaterThan(30));
        Assert.That(ShipBoarding.TroopsAboard(ours), Is.Zero);
        Assert.That(ShipCrew.CrewAboard(theirs), Is.EqualTo(Math.Min(WreckRules.PrizeCrew(_design.CrewReq), boarders / 2)));
        Assert.That(ShipCrew.CrewAboard(ours) + ShipCrew.CrewAboard(theirs), Is.EqualTo(boarders));
        Assert.That(SalvageFactionDB.Of(_faction).Prisoners[_enemy.Id], Is.EqualTo(crew));

        using var bytes = new MemoryStream();
        Game.Save(_game, bytes);
        var loaded = Game.Load(new MemoryStream(bytes.ToArray()));
        loaded.Settings.EnforceSingleThread = true;
        Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(theirs.Id, out var prize), Is.True);
        Assert.That((prize.FactionOwnerID, ShipBoarding.TroopsAboard(prize)), Is.EqualTo((_faction.Id, ShipBoarding.TroopsAboard(theirs))));
        Assert.That(prize.Blob<InteriorFightDB>().Fight!.Outcome, Is.EqualTo(InteriorOutcome.Captured));
        Run(loaded, TimeSpan.FromHours(2));
        // They can be sent on from the prize.
        loaded.GlobalManager.TryGetGlobalEntityById(consort.Id, out var next);
        if (!next.Manager.HasSensorContact(_faction.Id, next.Id))
            next.Manager.GetSensorContacts(_faction.Id).AddContact(new SensorContact(loaded.Factions[_faction.Id], next, next.StarSysDateTime));
        Assert.That(BoardShipOrder.Give(loaded, _faction.Id, prize, next.Id), Is.Null);
    }

    /// <summary>The officers in a taken ship's other seats go with its captain, and it is not towed on by its old owner or tracked by its new one.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void ACapturedShip_KeepsNoOfficersAndNoTow(bool isTug)
    {
        var (_, theirs) = Meet();
        var consort = Ship(_enemy, "Consort");
        var (tug, towed) = isTug ? (theirs, consort) : (consort, theirs);
        tug.SetDataBlob(new TowingDB(towed.Id));
        towed.SetDataBlob(new TowedDB(tug.Id));
        var gunner = CommanderFactory.Create(theirs.Manager, _enemy.Id, new CommanderDB("Gunner", 3, CommanderTypes.Navy) { AssignedTo = theirs.Id });
        if (!theirs.HasDataBlob<OfficerSeatsDB>())
            theirs.SetDataBlob(new OfficerSeatsDB());
        theirs.Blob<OfficerSeatsDB>().Seats.Add(new OfficerSeat { Id = 99, Role = OfficerSeatRole.Weapons, OfficerID = gunner.Id });
        _faction.Blob<FactionInfoDB>().TrackedContacts[theirs.Id] = new ContactTrack { EntityId = theirs.Id };

        ShipCapture.Take(theirs, _faction.Id, null, theirs.StarSysDateTime);

        Assert.That(OfficerSeatsDB.OfficersOn(theirs), Is.Empty);
        Assert.That(gunner.IsValid, Is.False);
        Assert.That(_enemy.Blob<FactionInfoDB>().Commanders, Does.Not.Contain(gunner));
        Assert.That((tug.HasDataBlob<TowingDB>(), towed.HasDataBlob<TowedDB>()), Is.EqualTo((false, false)));
        Assert.That(_faction.Blob<FactionInfoDB>().TrackedContacts, Does.Not.ContainKey(theirs.Id));
    }

    [Test]
    public void TroopsAboard_ThrowTheBoardersOut()
    {
        var (ours, theirs) = (Ship(_faction, "Boarder"), Ship(_enemy, "Quarry"));
        ShipBoarding.Embark(ours, new Dictionary<string, int> { ["rifle-section"] = 1 });
        ShipBoarding.Embark(theirs, new Dictionary<string, int> { ["assault-section"] = 6 });
        Sees(_faction, theirs);
        Board(ours, theirs);
        RunToTheEnd(_game, theirs);
        var fight = theirs.Blob<InteriorFightDB>().Fight!;
        int caught = SalvageFactionDB.Of(_enemy).Prisoners.GetValueOrDefault(_faction.Id);
        TestContext.Out.WriteLine($"{fight.Outcome} after {fight.Beat} beats; {ShipBoarding.TroopsAboard(theirs)} defenders left, {ShipBoarding.TroopsAboard(ours)} boarders back, {caught} caught");
        Assert.That(fight.Outcome, Is.EqualTo(InteriorOutcome.Held));
        Assert.That(theirs.FactionOwnerID, Is.EqualTo(_enemy.Id));
        Assert.That(ShipBoarding.TroopsAboard(theirs), Is.GreaterThan(40));
        Assert.That(ShipBoarding.TroopsAboard(ours) + caught, Is.LessThanOrEqualTo(10));
        Run(_game, TimeSpan.FromHours(1));
    }

    // ----- groups with vehicles -----

    /// <summary>A group of ten soldiers with two trucks.</summary>
    string Lorried(string soldier)
    {
        string id = "lorried-" + soldier;
        _game.StartingGameData.GroundGroups[id] = new GroundGroupBlueprint { UniqueID = id, Name = id, Members = new() { [soldier] = 10, ["troop-truck"] = 2 } };
        return id;
    }

    static int Trucks(Entity ship) => !ship.TryGetDataBlob<ShipTroopsDB>(out var troops) ? 0 : troops.Groups.Sum(g => g.Members.Where(m => m.DesignId == "troop-truck").Sum(m => m.Count));

    /// <summary>The soldiers of mixed groups board and defend; the trucks stay in their ships, and are with those who come back.</summary>
    [Test]
    public void MixedGroups_LeaveTheirTrucksAboard_AndFindThemAgain()
    {
        var (ours, theirs) = (Ship(_faction, "Boarder"), Ship(_enemy, "Quarry"));
        ShipBoarding.Embark(ours, new Dictionary<string, int> { [Lorried("rifle-soldier")] = 2, ["tank-squad"] = 1 });
        ShipBoarding.Embark(theirs, new Dictionary<string, int> { [Lorried("assault-trooper")] = 6 });
        Sees(_faction, theirs);
        Board(ours, theirs);
        var db = theirs.Blob<InteriorFightDB>();
        Assert.That(db.Frames[0].Groups.Where(g => g.Side == 0).Select(g => g.State.Members.Single()), Is.All.EqualTo(new GroupMembers("rifle-soldier", GroundCondition.NoEffect, 10)));
        Assert.That(db.Frames[0].Groups.SelectMany(g => g.State.Members).Any(m => m.DesignId == "troop-truck"), Is.False);
        Assert.That((Trucks(ours), Trucks(theirs)), Is.EqualTo((4, 12)));
        Assert.That(ShipBoarding.TroopsAboard(ours), Is.EqualTo(4 + 3), "trucks and tanks");
        using (var screen = new HeadlessClient(_game, _faction.Id))
            Assert.That(screen.Client.GetGroundForces().TroopShips.Single(s => s.ShipId == ours.Id).Strength, Is.EqualTo(20 + 4 + 3), "the player sees all of them, once");
        // Whoever comes aboard meanwhile changes nothing of who belongs to whom.
        ShipBoarding.Embark(ours, new Dictionary<string, int> { ["troop-truck-group"] = 1 });

        // One group gets out, and the other gives itself up.
        var boarders = db.Fight!.Groups.Where(g => g.Side == 0).ToList();
        db.Fight = db.Fight with
        {
            Groups = db.Fight.Groups.Select(g => g == boarders[0] ? g with { State = g.State with { Withdrawn = true } } : g == boarders[1] ? g with { Surrendered = true } : g).ToList(),
        };
        RunToTheEnd(_game, theirs);
        Assert.That(db.Fight!.Outcome, Is.EqualTo(InteriorOutcome.Held));
        Assert.That((Trucks(ours), Trucks(theirs)), Is.EqualTo((4 + 2, 12)), "none lost, none twice");
        var back = ours.Blob<ShipTroopsDB>().Groups;
        Assert.That(back.Select(g => g.Id), Is.EqualTo(Enumerable.Range(1, 4)));
        var whole = back.Single(g => g.Members.Any(m => m.DesignId == "rifle-soldier"));
        Assert.That(whole.Members, Is.EqualTo(new[] { new GroupMembers("rifle-soldier", GroundCondition.NoEffect, 10), new GroupMembers("troop-truck", GroundCondition.NoEffect, 2) }));
        Assert.That(whole.Ammo, Is.EquivalentTo(_game.GroundCombat.Runner.FullAmmo(whole.Members.ToDictionary(m => m.DesignId, m => m.Count))));
        Assert.That(SalvageFactionDB.Of(_enemy).Prisoners[_faction.Id], Is.EqualTo(10));
        Assert.That(theirs.Blob<ShipTroopsDB>().Groups, Has.Count.EqualTo(6));
        Assert.That(theirs.Blob<ShipTroopsDB>().Groups.All(g => g.Members.Any(m => m.DesignId == "assault-trooper") && g.Members.Any(m => m.DesignId == "troop-truck")), Is.True);

        // Vehicles alone cannot go.
        ours.Blob<ShipTroopsDB>().Groups.Remove(whole);
        Assert.That(ShipBoarding.Refusal(ours, theirs), Is.EqualTo("None of the troops aboard are fit to go."));
    }

    /// <summary>Those who take a ship stay in it, also after a load on the way, and their trucks stay where they are.</summary>
    [Test]
    public void MixedGroupsThatTakeAShip_LeaveTheirTrucksInTheirOwn()
    {
        var (ours, theirs) = (Ship(_faction, "Boarder"), Ship(_enemy, "Quarry"));
        ShipBoarding.Embark(ours, new Dictionary<string, int> { [Lorried("assault-trooper")] = 6 });
        ShipBoarding.Embark(theirs, new Dictionary<string, int> { ["troop-truck-group"] = 1 });
        theirs.Blob<ShipCrewDB>().Aboard = 3;
        Sees(_faction, theirs);
        Board(ours, theirs);
        RunToTheEnd(_game, theirs);
        Assert.That(theirs.Blob<InteriorFightDB>().Fight!.Outcome, Is.EqualTo(InteriorOutcome.Captured));
        Assert.That((Trucks(ours), Trucks(theirs)), Is.EqualTo((12, 0)));
        Assert.That(ShipBoarding.TroopsAboard(ours), Is.EqualTo(12));
        Assert.That(ShipBoarding.TroopsAboard(theirs), Is.InRange(30, 60));
        Assert.That(SalvageFactionDB.Of(_faction).Prisoners[_enemy.Id], Is.EqualTo(3), "a truck is no prisoner");
    }

    /// <summary>What each group did, in the window of the boarding: with the crew, those who stayed aboard, and the prisoners.</summary>
    [Test]
    public void TheReportOfABoarding_TellsWhatEachGroupDid_AndWhoWasTaken()
    {
        var (ours, theirs) = (Ship(_faction, "Boarder"), Ship(_enemy, "Quarry"));
        ShipBoarding.Embark(ours, new Dictionary<string, int> { [Lorried("assault-trooper")] = 6, ["tank-squad"] = 1 });
        ShipBoarding.Embark(theirs, new Dictionary<string, int> { ["rifle-section"] = 1 });
        Sees(_faction, theirs);
        Board(ours, theirs);
        RunToTheEnd(_game, theirs);
        var fight = theirs.Blob<InteriorFightDB>().Fight!;
        Assert.That(fight.Outcome, Is.EqualTo(InteriorOutcome.Captured));

        using var screen = new HeadlessClient(_game, _faction.Id);
        var report = screen.Client.GetGroundInterior(theirs.Id).Report;
        foreach (var row in report.SelectMany(s => s.Groups))
            TestContext.Out.WriteLine(string.Join(" | ", GroundAfterAction.Cells(row)));
        AfterActionTests.AssertAddsUp(report);
        var boarders = report[0].Groups.Where(g => g.Id >= 0).ToList();
        Assert.That(boarders.Select(g => (g.Force, g.Started, g.Captured)), Is.EqualTo(Enumerable.Repeat(("Boarder", 10, 0), 6)));
        Assert.That(boarders.Select(g => g.Note), Is.All.Contain("ehicles stayed aboard their ship"));
        Assert.That(report[0].Groups.Single(g => g.Id < 0).Note, Is.EqualTo("Vehicles only, stayed aboard their ship"));
        Assert.That(report[1].Groups.Select(g => g.Force).Distinct(), Is.EquivalentTo(new[] { "Troops", "Crew" }));
        Assert.That(report[1].Groups.Select(g => g.Left), Is.All.Zero, "whoever is alive is a prisoner");
        Assert.That(report[1].Groups.Sum(g => g.Captured), Is.EqualTo(fight.Groups.Where(g => g.Side == 1).Sum(g => g.State.Members.Sum(m => m.Count) - g.State.CountWithAny(GroundCondition.Out))));

        var window = GroundSiegeWindow.GetInstance();
        window.Open(theirs.Id, report: true);
        screen.Frame(3);
        window.SetActive(false);
    }

    /// <summary>The ship is lost with a fight going on in it, by its own crew's scuttling as by a hit from outside: the fight ends with it.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void AShipThatIsDestroyed_EndsTheFight(bool byAHit)
    {
        var (ours, theirs) = Meet();
        Board(ours, theirs);
        Run(_game, TimeSpan.FromMinutes(1));
        var db = theirs.Blob<InteriorFightDB>();
        int outside = db.Fight!.Groups.Where(g => g.Side == 0 && (g.Room == InteriorMap.Outside || g.State.Withdrawn)).Sum(g => g.State.Members.Sum(m => m.Count) - g.State.CountWithAny(GroundCondition.Out));
        if (byAHit)
            DamageResultApplier.Apply(theirs, new DamageResult(DamageStatus.Completed, "", theirs.Blob<ComponentInstancesDB>().BySlot.Select(c => new ComponentDamage(c.Key, c.Value.HealthPercent, 0, true)).ToList(),
                Array.Empty<Breach>(), Array.Empty<DebrisBody>()));
        else
            ShipFactory.DestroyShip(theirs);
        Assert.That((theirs.IsValid, db.Fight!.Outcome, db.NextEvent), Is.EqualTo((false, InteriorOutcome.Destroyed, (DateTime?)null)));
        Assert.That(ShipBoarding.TroopsAboard(ours), Is.InRange(outside / 2, outside), "who was still outside got away");
        Run(_game, TimeSpan.FromHours(1));
    }

    [Test]
    public void ABoardingUnderWay_GoesOnTheSame_AfterTheGameIsLoaded()
    {
        var (ours, theirs) = Meet();
        ShipBoarding.Embark(theirs, new Dictionary<string, int> { ["rifle-section"] = 2 });
        Board(ours, theirs);
        Run(_game, TimeSpan.FromMinutes(2));
        using var bytes = new MemoryStream();
        Game.Save(_game, bytes);
        var loaded = Game.Load(new MemoryStream(bytes.ToArray()));
        loaded.Settings.EnforceSingleThread = true;
        Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(theirs.Id, out var other), Is.True);
        Assert.That(JsonConvert.SerializeObject(other.Blob<InteriorFightDB>().Fight), Is.EqualTo(JsonConvert.SerializeObject(theirs.Blob<InteriorFightDB>().Fight)));
        Assert.That(ShipBoarding.IsFoughtOver(other), Is.True);
        RunToTheEnd(_game, theirs);
        RunToTheEnd(loaded, other);
        TestContext.Out.WriteLine($"{theirs.Blob<InteriorFightDB>().Fight!.Outcome} after {theirs.Blob<InteriorFightDB>().Fight!.Beat} beats");
        Assert.That(JsonConvert.SerializeObject(other.Blob<InteriorFightDB>().Fight), Is.EqualTo(JsonConvert.SerializeObject(theirs.Blob<InteriorFightDB>().Fight)));
        Assert.That(other.FactionOwnerID, Is.EqualTo(theirs.FactionOwnerID));
    }
}
