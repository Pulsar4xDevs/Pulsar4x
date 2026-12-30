using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Fights inside a real ship of a running game: its rooms, charges that go off in the ship itself, and saving in the middle.</summary>
[TestFixture]
[NonParallelizable]
public class InteriorShipTests
{
    Game _game = null!;
    Entity _faction = null!, _planet = null!;
    ShipDesign _design = null!;

    [OneTimeSetUp]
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
        _design = _faction.Blob<FactionInfoDB>().ShipDesigns.Values.OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _planet = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).First(c => c.FactionOwnerID == _faction.Id).Blob<ColonyInfoDB>().PlanetEntity;
    }

    Entity Ship(string name, string engineId)
    {
        _game.Settings.DamageEngineId = engineId;
        _game.Damage.ResetEngines();
        return ShipFactory.CreateShip(_design, _faction, _planet, name);
    }

    [Test]
    public void AShipsLiveComponents_AreItsRooms_AndDamageShows()
    {
        var ship = Ship("Rooms", SimpleDamageEngine.EngineId);
        var map = InteriorMaps.Of(ship);
        TestContext.Out.WriteLine($"{_design.Name}: " + string.Join("; ", map.Rooms.Select(r => $"{r.Id} {r.Name} {r.VolumeM3:0} m3{(r.Objective ? " OBJECTIVE" : "")}")));
        TestContext.Out.WriteLine(string.Join("; ", map.Passages.Select(p => $"{p.RoomA}-{p.RoomB} {p.Kind} {p.State} {p.HitPoints:0}")));
        Assert.That(map.Problem(), Is.Null);
        Assert.That(map.Passages.Count(p => p.Kind == PassageKind.Door && !p.LeadsOutside), Is.EqualTo(map.Rooms.Count - 1), "doors join all the rooms, with none too many");
        Assert.That(map.Passages.Count(p => p.Kind == PassageKind.Door && p.LeadsOutside), Is.EqualTo(1), "a hatch");
        Assert.That(map.Rooms.Where(r => r.Objective), Is.Not.Empty);
        Assert.That(JsonConvert.SerializeObject(InteriorMaps.Of(ship)), Is.EqualTo(JsonConvert.SerializeObject(map)));

        // Damage it: weaker doors, and a hole in the armour leaves a room without air.
        var room = map.Rooms[0];
        ship.Blob<ComponentInstancesDB>().BySlot[room.SlotId].HealthPercent = 0.5f;
        var plate = ShipSceneBuilder.Build(ship).Slices[0].Blocks.First(b => b.Contents == BlockContents.Armor);
        ShipArmor.SetArmorPlateHealth(ship, plate.SlotId, 0);
        var hurt = InteriorMaps.Of(ship);
        Assert.That(hurt.Around(0).Where(p => p.Kind == PassageKind.Door).Select(p => p.HitPoints), Is.All.LessThanOrEqualTo(61));
        Assert.That(hurt.Rooms.Where(r => r.LeakM2 > 0).Select(r => r.Air.PressureKPa), Is.EqualTo(new[] { 0.0 }));
    }

    /// <summary>The charge goes off in the live ship: what it breaks stays broken, and on DamageSim3D the ship keeps the engine's state.</summary>
    [TestCase(SimpleDamageEngine.EngineId)]
    [TestCase(DamageEngineRegistry.DamageSim3DEngineId)]
    public void ACharge_GoesOffInTheLiveShip(string engineId)
    {
        bool simple = engineId == SimpleDamageEngine.EngineId;
        if (!simple && !(_game.Damage.Registry.TryGet(engineId, out var factory) && factory.Info.Has(DamageCaps.Interiors)))
            Assert.Ignore("The DamageSim3D package here is older than 0.13.0 and has no Interiors.");
        var ship = Ship("Charge " + engineId, engineId);
        // A spare bridge and power supply off the layout, so that losing its own does not wreck it.
        foreach (var spare in _design.Components.Select(c => c.design).Where(d => ShipCrew.IsBridge(d) || Pulsar4X.Salvage.Wrecks.IsPowerSupply(d)))
            ship.AddComponent(new ComponentInstance(spare));
        var map = InteriorMaps.Of(ship);
        double Health() => ship.Blob<ComponentInstancesDB>().BySlot.Values.Sum(c => c.HealthPercent);
        double before = Health();
        _game.Damage.Replays.Clear();
        var blast = new InteriorBlast(map.Rooms[0].CentreM, Vec3d.Fore, 10, 60, 80);
        var damage = InteriorMaps.BlastsOn(ship, null)(blast);
        TestContext.Out.WriteLine($"{engineId}: health {before:0.00} to {(damage.ShipDestroyed ? 0 : Health()):0.00}, {damage.Breaches.Count} breaches, lost {string.Join(", ", damage.SlotsLost)}");
        Assert.That(damage.ShipDestroyed || Health() < before, Is.True);
        Assert.That(_game.Damage.Replays.Snapshot().Last().EngineId, Is.EqualTo(engineId), "the engine that was asked did it");
        if (!simple && !damage.ShipDestroyed)
            Assert.That(ship.Blob<ShipDamageStateDB>().EngineBlob, Is.Not.Empty);
    }

    /// <summary>A whole boarding on the live ship, saved with the game in the middle.</summary>
    [TestCase(SimpleDamageEngine.EngineId)]
    [TestCase(DamageEngineRegistry.DamageSim3DEngineId)]
    public void ABoarding_IsFoughtInTheShip_AndGoesOnTheSameAfterTheGameIsLoaded(string engineId)
    {
        if (engineId != SimpleDamageEngine.EngineId && !(_game.Damage.Registry.TryGet(engineId, out var factory) && factory.Info.Has(DamageCaps.Interiors)))
            Assert.Ignore("The DamageSim3D package here is older than 0.13.0 and has no Interiors.");
        var ship = Ship("Boarded " + engineId, engineId);
        var runner = _game.GroundCombat.Runner;
        var clash = new InteriorClash(runner);
        var map = InteriorMaps.Of(ship);
        InteriorGroup Group(int id, int side, int room, string design) => clash.Group(side, room, GroupState.Fresh(id, _game.StartingGameData.GroundGroups[design], 1, default, 0, 0, runner));
        var fight = clash.Start(SeedTree.Root(5), map, new[]
        {
            Group(1, 0, InteriorMap.Outside, "assault-section"), Group(2, 0, InteriorMap.Outside, "assault-section"), Group(3, 0, InteriorMap.Outside, "assault-section"),
            Group(101, 1, map.Rooms.First(r => r.Objective).Id, "rifle-section"),
        });
        fight = clash.Run(fight, 3, InteriorMaps.BlastsOn(ship, null));
        Assert.That(fight.Events.OfType<ChargesWentOff>(), Is.Not.Empty);
        Assert.That(ship.IsValid, Is.True, "boarders want the ship whole, so they do not blow their way straight into the bridge");
        ship.SetDataBlob(new InteriorFightDB { Fight = fight });

        using var bytes = new MemoryStream();
        Game.Save(_game, bytes);
        var loaded = Game.Load(new MemoryStream(bytes.ToArray()));
        loaded.Settings.EnforceSingleThread = true;
        var other = loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<InteriorFightDB>()).Single(e => e.Id == ship.Id);
        var saved = other.Blob<InteriorFightDB>().Fight!;
        Assert.That(JsonConvert.SerializeObject(saved), Is.EqualTo(JsonConvert.SerializeObject(fight)));

        var here = clash.Run(fight, blasts: InteriorMaps.BlastsOn(ship, null));
        var there = new InteriorClash(loaded.GroundCombat.Runner).Run(saved, blasts: InteriorMaps.BlastsOn(other, null));
        TestContext.Out.WriteLine($"{engineId}: {here.Outcome} after {here.Beat} beats, {here.Events.OfType<ChargesWentOff>().Count()} charges, ship {(ship.IsValid ? "afloat" : "gone")}, saved after {fight.Beat}");
        Assert.That(here.Outcome, Is.Not.EqualTo(InteriorOutcome.Undecided));
        Assert.That(JsonConvert.SerializeObject(there), Is.EqualTo(JsonConvert.SerializeObject(here)));
        if (ship.IsValid)
            ship.RemoveDataBlob<InteriorFightDB>();
    }
}
