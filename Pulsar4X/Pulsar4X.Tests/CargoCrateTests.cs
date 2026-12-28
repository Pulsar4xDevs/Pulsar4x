using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Salvage crates: cargo forced out of a destroyed hold survives in part as neutral crates that any ship with a
/// shuttlebay can collect, and a crate removes itself once it is emptied.
/// </summary>
[TestFixture]
[NonParallelizable]
public class CargoCrateTests
{
    const string General = "general-storage";

    Game _game = null!;
    Entity _faction = null!;
    StarSystem _sol = null!;
    Entity _earth = null!;
    ShipDesign _design = null!;
    ComponentDesign _shuttlebay = null!;
    List<ICargoable> _goods = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        _game = result!.Value.game;
        _faction = result.Value.faction;
        _game.Settings.EnforceSingleThread = true;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        // Since the Early Tech tutorial 1219 the Starship starts with no hold or shuttle bay; these tests fly the cargo
        // Starship the tutorial has the player design.
        var starship = info.ShipDesigns["early-ship-design-starship"];
        var parts = starship.Components.ToList();
        parts.Add((info.ComponentDesigns["default-design-cargo-hold-1t"], 1));
        parts.Add((info.ComponentDesigns["default-design-shuttlebay-light-1"], 1));
        _design = new ShipDesign(info, "Starship Cargo", parts, starship.Armor);
        _shuttlebay = info.ComponentDesigns["default-design-shuttlebay"];
        _goods = info.Data.CargoGoods.GetAll().Values
            .Where(c => c.CargoTypeID == General && c.MassPerUnit > 0 && c.VolumePerUnit > 0)
            .OrderBy(c => c.ID).Take(2).ToList();
        Assert.That(_goods, Has.Count.EqualTo(2));
    }

    /// <summary>A second faction that knows the same goods, so it can own and fly ships.</summary>
    Entity Rival()
    {
        var rival = FactionFactory.CreateFaction(_game, "Rival");
        if (!rival.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var goods = factionInfoDB.Data.CargoGoods;
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        foreach (var good in factionFactionInfoDB.Data.CargoGoods.GetAll().Values)
            if (!goods.Contains(good.ID))
            {
                if (good is Pulsar4X.Industry.Mineral mineral)
                    goods.Add(mineral);
                else if (good is Pulsar4X.Industry.ProcessedMaterial material)
                    goods.Add(material);
                else
                    goods.Add(good);
            }
        return rival;
    }

    Entity NewShip(Entity owner, string name, double xOffset = 0)
    {
        if (!_earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = massVolumeDB.RadiusInM * 6;
        return ShipFactory.CreateShip(_design, owner, new Vector3(r + xOffset, 0, 0), _earth, name);
    }

    /// <summary>Loads about <paramref name="kg"/> of the item. Returns the units stored.</summary>
    static long Load(Entity ship, ICargoable item, double kg)
    {
        long units = Math.Max(10, (long)(kg / item.MassPerUnit));
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long stored = cargoStorageDB.AddCargoByUnit(item, units);
        Assert.That(stored, Is.EqualTo(units), "the hold takes the test cargo");
        return stored;
    }

    static ComponentInstance GeneralHold(Entity ship) =>
        (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Values
            .Single(c => c.Design.TryGetAttribute<CargoStorageAtb>(out var hold) && hold.StoreTypeID == General);

    static DamageApplication Destroy(Entity ship, params ComponentInstance[] parts)
    {
        var changes = parts.Select(p => new ComponentDamage(p.SlotId!, 1f, 0f, true)).ToList();
        return DamageResultApplier.Apply(ship, new DamageResult(DamageStatus.Completed, "test", changes, Array.Empty<Breach>(), Array.Empty<DebrisBody>()));
    }

    List<Entity> Crates() => _sol.GetAllEntitiesWithDataBlob<CargoCrateDB>().ToList();

    static long UnitsIn(IEnumerable<Entity> crates, ICargoable item) =>
        crates.Sum(c => (c.TryGetDataBlob<CargoStorageDB>(out var cCargoStorageDB) ? cCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(item, false));

    void Run(TimeSpan span, TimeSpan step)
    {
        var end = _game.TimePulse.GameGlobalDateTime + span;
        while (_game.TimePulse.GameGlobalDateTime < end)
        {
            _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + step);
            _game.TimePulse.WaitUntilStopped();
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
        }
    }

    [Test]
    public void ADestroyedLoadedHold_ThrowsAFewNeutralCrates_HoldingPartOfTheLostCargo()
    {
        var ship = NewShip(_faction, "Hauler");
        long ironUnits = Load(ship, _goods[0], 400_000);
        long copperUnits = Load(ship, _goods[1], 200_000);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var parts = shipComponentInstancesDB.AllComponents.Count;

        var applied = Destroy(ship, GeneralHold(ship));

        Assert.That(applied.ComponentsDestroyed, Is.EqualTo(1));
        Assert.That(applied.ShipDestroyed, Is.False);
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB.AllComponents.Count, Is.EqualTo(parts - 1));
        var general = hold.TypeStores[General];
        Assert.That(general.MaxVolume, Is.EqualTo(0).Within(1e-9), "the hold took its volume with it");
        Assert.That(general.FreeVolume, Is.EqualTo(0).Within(1e-9));
        Assert.That(hold.GetUnitsStored(_goods[0], false), Is.EqualTo(0));
        Assert.That(hold.GetUnitsStored(_goods[1], false), Is.EqualTo(0));

        var crates = Crates();
        Assert.That(crates.Count, Is.InRange(2, CargoCrates.MaxCratesPerLoss), "two kinds of cargo make at least two crates, never more than the cap");
        long ironSaved = UnitsIn(crates, _goods[0]);
        long copperSaved = UnitsIn(crates, _goods[1]);
        Assert.That(ironSaved, Is.InRange((long)Math.Floor(ironUnits * CargoCrates.MinSurvival), (long)Math.Ceiling(ironUnits * CargoCrates.MaxSurvival)));
        Assert.That(copperSaved, Is.InRange((long)Math.Floor(copperUnits * CargoCrates.MinSurvival), (long)Math.Ceiling(copperUnits * CargoCrates.MaxSurvival)));
        Assert.That(ironSaved, Is.GreaterThan(0).And.LessThan(ironUnits), "some was destroyed in the blast");

        if (!ship.TryGetDataBlob<PositionDB>(out var shipPos)) throw new KeyNotFoundException(nameof(PositionDB));
        foreach (var crate in crates)
        {
            Assert.That(crate.FactionOwnerID, Is.EqualTo(Game.NeutralFactionId));
            Assert.That(crate.HasDataBlob<ActionQueueDB>(), Is.True);
            Assert.That(crate.HasDataBlob<MassVolumeDB>(), Is.True);
            if (!crate.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            Assert.That(store.TransferRate, Is.EqualTo(0), "the crate does no work of its own");
            foreach (var type in store.TypeStores.Values)
                Assert.That(type.FreeVolume, Is.GreaterThanOrEqualTo(-1e-6).And.LessThan(1e-6), "a crate is exactly as big as its contents");
            if (!crate.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
            Assert.That(pos.Parent, Is.SameAs(shipPos.Parent));
            Assert.That(double.IsFinite(pos.RelativePosition.X + pos.RelativePosition.Y + pos.RelativePosition.Z), Is.True);
            Assert.That((pos.RelativePosition - shipPos.RelativePosition).Length(), Is.LessThan(400));
            if (!crate.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            Assert.That(orbit.Parent, Is.SameAs(shipPos.Parent));
            Assert.That(double.IsFinite(orbit.SemiMajorAxis) && double.IsFinite(orbit.Eccentricity), Is.True);
            Assert.That(orbit.Eccentricity, Is.LessThan(0.99));
        }

        // The crates are real members of the system: they keep orbiting without a fault.
        Run(TimeSpan.FromHours(6), TimeSpan.FromMinutes(30));
        foreach (var crate in crates)
        {
            if (!crate.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var p = positionDB.AbsolutePosition;
            Assert.That(double.IsFinite(p.X + p.Y + p.Z), Is.True);
        }
    }

    [Test]
    public void ANeutralCrate_IsSeenByEveryFactionWithAShipThere()
    {
        var rival = Rival();
        var ship = NewShip(_faction, "Hauler");
        NewShip(rival, "Scout", 5_000);
        Load(ship, _goods[0], 100_000);

        Destroy(ship, GeneralHold(ship));

        var crates = Crates();
        Assert.That(crates, Is.Not.Empty);
        var seenByRival = _sol.GetFilteredEntities(EntityFilter.Neutral, rival.Id).Select(e => e.Id).ToHashSet();
        var seenByOwner = _sol.GetFilteredEntities(EntityFilter.Neutral, _faction.Id).Select(e => e.Id).ToHashSet();
        foreach (var crate in crates)
        {
            Assert.That(seenByRival, Does.Contain(crate.Id));
            Assert.That(seenByOwner, Does.Contain(crate.Id));
        }
    }

    [Test]
    public void AShipWithAShuttlebay_CollectsACrate_AndTheEmptyCrateRemovesItself()
    {
        var ship = NewShip(_faction, "Hauler");
        long ironUnits = Load(ship, _goods[0], 20_000);
        Destroy(ship, GeneralHold(ship));
        var crates = Crates();
        Assert.That(crates, Is.Not.Empty);
        var crate = crates[0];
        long inCrates = UnitsIn(crates, _goods[0]);

        var collector = NewShip(_faction, "Collector", 100);
        collector.AddComponent(new ComponentInstance(_shuttlebay));
        if (!collector.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(hold.TransferRate, Is.GreaterThan(0), "the shuttlebay gives the ship a transfer rate");
        long before = hold.GetUnitsStored(_goods[0], false);
        if (!crate.TryGetDataBlob<CargoStorageDB>(out var crateCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long crateUnits = crateCargoStorageDB.GetUnitsStored(_goods[0], false);

        Assert.That(CargoTransferOrder.CreateCollectCommands(_faction.Id, collector, crate), Is.True);

        var id = crate.Id;
        for (int i = 0; i < 400 && crate.IsValid && _sol.TryGetEntityById(id, out _); i++)
            Run(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));

        Assert.That(_sol.TryGetEntityById(id, out _), Is.False, "the emptied crate removed itself");
        if (!collector.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        for (int i = 0; i < 12 && queue.ActionList.OfType<CargoTransferOrder>().Any(); i++)
            Run(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10)); // the ship's half is tidied in a later pass
        Assert.That(hold.GetUnitsStored(_goods[0], false), Is.EqualTo(before + crateUnits), "everything in the crate arrived on the collecting ship");
        Assert.That(hold.EscroItems, Is.Empty);
        Assert.That(collector.HasDataBlob<CargoTransferDB>(), Is.False);
        if (!collector.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB.ActionList.OfType<CargoTransferOrder>().Select(o => o.Status + "/" + o.PollFinished()).ToList(), Is.Empty);
        Assert.That(inCrates, Is.LessThanOrEqualTo(ironUnits));
    }

    [Test]
    public void AShipOfAnotherFaction_CanCollectFromAnAbandonedCrateToo()
    {
        var rival = Rival();
        var ship = NewShip(_faction, "Hauler");
        Load(ship, _goods[0], 20_000);
        Destroy(ship, GeneralHold(ship));
        var crate = Crates()[0];
        if (!crate.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long crateUnits = cargoStorageDB.GetUnitsStored(_goods[0], false);
        Assert.That(crateUnits, Is.GreaterThan(0));

        var raider = NewShip(rival, "Raider", 100);
        raider.AddComponent(new ComponentInstance(_shuttlebay));
        if (!raider.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));

        Assert.That(CargoTransferOrder.CreateCollectCommands(rival.Id, raider, crate), Is.True);
        var id = crate.Id;
        for (int i = 0; i < 400 && _sol.TryGetEntityById(id, out _); i++)
            Run(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));

        Assert.That(hold.GetUnitsStored(_goods[0], false), Is.EqualTo(crateUnits));
        Assert.That(_sol.TryGetEntityById(id, out _), Is.False);
    }

    [Test]
    public void DestroyingAnEmptyHold_SpawnsNoCrates_AndDoesNotThrow()
    {
        var ship = NewShip(_faction, "Empty");
        Assert.DoesNotThrow(() => Destroy(ship, GeneralHold(ship)));
        Assert.That(Crates(), Is.Empty);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(shipCargoStorageDB.TypeStores[General].MaxVolume, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void AColonyStoreThatShrinks_ThrowsNoCrates()
    {
        var hq = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == _faction.Id);
        if (!hq.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var type = store.TypeStores.First(t => t.Value.CurrentStoreInUnits.Values.Any(u => u > 0));
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var library = factionInfoDB.Data.CargoGoods;
        Assert.DoesNotThrow(() => store.ChangeMaxVolume(type.Key, -type.Value.MaxVolume, library));
        Assert.That(Crates(), Is.Empty);
    }

    [Test]
    public void ADestroyedShip_ThrowsItsCargoOnce_NotOncePerPart()
    {
        var ship = NewShip(_faction, "Doomed");
        long units = Load(ship, _goods[0], 200_000);
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var all = componentInstancesDB.AllComponents.Values.ToArray();

        var applied = Destroy(ship, all);

        Assert.That(applied.ShipDestroyed, Is.True);
        var crates = Crates();
        Assert.That(crates, Is.Not.Empty);
        Assert.That(crates.Count, Is.LessThanOrEqualTo(CargoCrates.MaxCratesPerLoss));
        Assert.That(UnitsIn(crates, _goods[0]), Is.InRange(1L, (long)Math.Ceiling(units * CargoCrates.MaxSurvival)), "one loss, one roll");
    }

    [Test]
    public void AShipRemovedWithCargoAboard_ThrowsSalvageToo()
    {
        var ship = NewShip(_faction, "Scuttled");
        long units = Load(ship, _goods[0], 200_000);

        ShipFactory.DestroyShip(ship);

        var crates = Crates();
        Assert.That(crates, Is.Not.Empty);
        Assert.That(UnitsIn(crates, _goods[0]), Is.InRange(1L, (long)Math.Ceiling(units * CargoCrates.MaxSurvival)));
    }

    [Test]
    public void ACrate_SurvivesSaveAndLoad()
    {
        var ship = NewShip(_faction, "Hauler");
        Load(ship, _goods[0], 50_000);
        Load(ship, _goods[1], 50_000);
        Destroy(ship, GeneralHold(ship));
        var crates = Crates();
        Assert.That(crates, Is.Not.Empty);
        var expected = crates.ToDictionary(c => c.Id, c => (iron: UnitsIn(new[] { c }, _goods[0]), copper: UnitsIn(new[] { c }, _goods[1])));

        string path = Path.Combine(Path.GetTempPath(), "cargo-crates-" + Guid.NewGuid().ToString("N") + ".sav");
        try
        {
            Game.SaveToFile(_game, path);
            var loaded = Game.LoadFromFile(path);
            var sol = loaded.Systems.Single(s => s.ID == "system-sol");
            var back = sol.GetAllEntitiesWithDataBlob<CargoCrateDB>().ToDictionary(c => c.Id);
            Assert.That(back.Keys, Is.EquivalentTo(expected.Keys));
            foreach (var (id, want) in expected)
            {
                var crate = back[id];
                Assert.That(crate.FactionOwnerID, Is.EqualTo(Game.NeutralFactionId));
                if (!crate.TryGetDataBlob<CargoCrateDB>(out var cargoCrateDB)) throw new KeyNotFoundException(nameof(CargoCrateDB));
                Assert.That(cargoCrateDB.SourceName, Is.Not.Empty);
                if (!crate.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                store.TypeStores[General].CurrentStoreInUnits.TryGetValue(_goods[0].ID, out var iron);
                store.TypeStores[General].CurrentStoreInUnits.TryGetValue(_goods[1].ID, out var copper);
                Assert.That((iron, copper), Is.EqualTo(want));
                if (!crate.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
                Assert.That(orbitDB.Parent, Is.Not.Null);
                Assert.That(crate.HasDataBlob<ActionQueueDB>(), Is.True);
            }
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
