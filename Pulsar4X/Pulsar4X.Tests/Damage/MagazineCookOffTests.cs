using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// All-in-3d phase C: a destroyed magazine full of warheads cooks off and can take the ship with it; an ejectable one is thrown
/// clear with its load. On the Expanse MCRN start, whose Truman carries four magazines of MIRVs and interceptors.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MagazineCookOffTests
{
    Game _game = null!;
    Game.Scope _scope;

    [OneTimeSetUp]
    public void StartTheFight()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.ExpanseFlashpoint.MCRN");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        _game = created!.Value.game;
        _game.Settings.EnforceSingleThread = true;
    }

    [SetUp]
    public void EnterGame() => _scope = _game.EnterScope();

    [TearDown]
    public void LeaveGame() => _scope.Dispose();

    Entity Truman() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
        .Where(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design?.Name == "Truman-class Dreadnought").OrderBy(s => s.Id).First();

    /// <summary>A fresh Truman of the scenario's design, its magazines filled as the scenario's own Truman's are.</summary>
    Entity NewTruman()
    {
        var original = Truman();
        if (!original.TryGetDataBlob<ShipInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        var faction = _game.Factions[original.FactionOwnerID];
        if (!original.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Movement.PositionDB));
        var ship = ShipFactory.CreateShip(info.Design!, faction, positionDB.Parent!, "Cook-off Test");
        if (!original.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var from = cargoStorageDB.TypeStores[MagazineCookOff.OrdnanceStoreTypeId];
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var to)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        foreach (var (id, units) in from.CurrentStoreInUnits)
            to.AddCargoByUnit(from.GetCargoables()[id], units);
        return ship;
    }

    static List<ComponentInstance> Magazines(Entity ship)
        => (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot.Values.Where(MagazineCookOff.IsMagazine).OrderBy(c => c.SlotId, StringComparer.Ordinal).ToList();

    static long Ordnance(Entity ship)
        => (ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB) ? shipCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).TypeStores.TryGetValue(MagazineCookOff.OrdnanceStoreTypeId, out var s) ? s.CurrentStoreInUnits.Values.Sum() : 0;

    static DamageResult Destroy(params string[] slots)
        => new(DamageStatus.Completed, "test", slots.Select(s => new ComponentDamage(s, 1f, 0f, true)).ToList(), Array.Empty<Breach>(), Array.Empty<DebrisBody>());

    [Test]
    public void TheTrumansMissiles_CarryExplosive()
    {
        var ship = Truman();
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var store = cargoStorageDB.TypeStores[MagazineCookOff.OrdnanceStoreTypeId];
        if (!_game.Factions[ship.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var faction)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var loaded = store.GetCargoables().Values.OfType<OrdnanceDesign>().ToList();
        Assert.That(loaded, Is.Not.Empty, "the Truman starts with missiles aboard");
        foreach (var missile in loaded)
        {
            double tnt = MagazineCookOff.TntKg(missile, id => faction.MissileDesigns.GetValueOrDefault(id));
            TestContext.Progress.WriteLine($"{missile.Name}: {tnt:0.0} kg TNT, {missile.MassPerUnit} kg");
            Assert.That(tnt, Is.GreaterThan(0), missile.Name);
        }
    }

    [Test]
    public void AFixedMagazine_CooksOff_DestroyingWhatIsRoundIt_AndItsLoadIsGone()
    {
        var ship = NewTruman();
        var magazine = Magazines(ship).First();
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        int before = shipComponentInstancesDB.AllComponents.Count;
        long ordnance = Ordnance(ship);
        Assert.That(ordnance, Is.GreaterThan(0));

        var applied = DamageResultApplier.Apply(ship, Destroy(magazine.SlotId!));

        Assert.That(applied.CookOffs, Is.Not.Null.And.Not.Empty);
        var first = applied.CookOffs![0];
        TestContext.Progress.WriteLine(string.Join("\n", applied.CookOffs.Select(c =>
            $"{c.SlotId} {c.Name}: {c.TntKg:0} kg TNT, {c.OrdnanceLost} lost, {c.ComponentsDestroyed} destroyed, {c.ComponentsDamaged} damaged")));
        TestContext.Progress.WriteLine($"{applied.ComponentsDestroyed} of {before} destroyed, ship destroyed {applied.ShipDestroyed}");
        Assert.That(first.SlotId, Is.EqualTo(magazine.SlotId));
        Assert.That(first.Ejected, Is.False);
        Assert.That(first.TntKg, Is.GreaterThan(0));
        Assert.That(first.OrdnanceLost, Is.GreaterThan(0));
        Assert.That(applied.ComponentsDestroyed, Is.GreaterThan(1), "the blast destroys more than the magazine");
        if (!applied.ShipDestroyed)
            Assert.That(Ordnance(ship), Is.LessThan(ordnance), "the magazine's load went off with it");
    }

    /// <summary>
    /// The smallest ship of the scenario that carries a magazine, its magazines filled to the brim with its heaviest missile: one
    /// destroyed sets the rest off and the ship's back is broken. (The Truman survives a full load as a wreck: 3.1 t of TNT spans
    /// 73 m of its 85 m hull.)
    /// </summary>
    [Test]
    public void FullMagazines_CookingOff_BreakASmallShipsBack()
    {
        var original = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Where(s => Magazines(s).Count > 0 && (s.TryGetDataBlob<CargoStorageDB>(out var sCargoStorageDB) ? sCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).TypeStores.TryGetValue(MagazineCookOff.OrdnanceStoreTypeId, out var st)
                        && st.GetCargoables().Values.OfType<OrdnanceDesign>().Any())
            .OrderBy(s => (s.TryGetDataBlob<ShipInfoDB>(out var sShipInfoDB) ? sShipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design!.MassPerUnit).ThenBy(s => s.Id).First();
        if (!original.TryGetDataBlob<ShipInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        if (!original.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var originalPositionDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Movement.PositionDB));
        var ship = ShipFactory.CreateShip(info.Design!, _game.Factions[original.FactionOwnerID], originalPositionDB.Parent!, "Cook-off Small");
        if (!original.TryGetDataBlob<CargoStorageDB>(out var originalCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var missile = originalCargoStorageDB.TypeStores[MagazineCookOff.OrdnanceStoreTypeId].GetCargoables().Values
            .OfType<OrdnanceDesign>().OrderByDescending(o => o.MassPerUnit).First();
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargo.AddCargoByUnit(missile, 100000);
        long held = cargo.TypeStores[MagazineCookOff.OrdnanceStoreTypeId].CurrentStoreInUnits.Values.Sum();

        var applied = DamageResultApplier.Apply(ship, Destroy(Magazines(ship).First().SlotId!));

        double tnt = applied.CookOffs!.Sum(c => c.TntKg);
        TestContext.Progress.WriteLine($"{info.Design!.Name}: {held} x {missile.Name} aboard, {applied.CookOffs!.Count} magazines, {tnt:0} kg TNT, ship destroyed {applied.ShipDestroyed}");
        Assert.That(tnt, Is.GreaterThan(0));
        Assert.That(applied.ShipDestroyed, Is.True);
        Assert.That(ship.IsValid, Is.False);
    }

    [Test]
    public void AnEjectableMagazine_IsThrownClear_WithItsLoad_AndNothingElseIsHurt()
    {
        var ship = NewTruman();
        var magazine = Magazines(ship).First();
        var design = magazine.Design;
        var fixedAtb = design.AttributesByType.GetValueOrDefault(typeof(MagazineAtb));
        design.AttributesByType[typeof(MagazineAtb)] = new MagazineAtb(1);
        try
        {
            long ordnance = Ordnance(ship);
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var health = componentInstancesDB.BySlot.ToDictionary(kv => kv.Key, kv => kv.Value.HealthPercent);

            var applied = DamageResultApplier.Apply(ship, Destroy(magazine.SlotId!));

            var cook = applied.CookOffs!.Single();
            Assert.That(cook.Ejected, Is.True);
            Assert.That(cook.OrdnanceLost, Is.GreaterThan(0), "its load goes with it");
            Assert.That(cook.ComponentsDestroyed + cook.ComponentsDamaged, Is.Zero);
            Assert.That(applied.ComponentsDestroyed, Is.EqualTo(1), "only the magazine");
            Assert.That(applied.ShipDestroyed, Is.False);
            Assert.That(Ordnance(ship), Is.EqualTo(ordnance - cook.OrdnanceLost));
            foreach (var (slot, component) in (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB2) ? componentInstancesDB2 : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot)
                Assert.That(component.HealthPercent, Is.EqualTo(health[slot]), slot);
        }
        finally
        {
            if (fixedAtb != null)
                design.AttributesByType[typeof(MagazineAtb)] = fixedAtb;
            else
                design.AttributesByType.Remove(typeof(MagazineAtb));
        }
    }

    [Test]
    public void AnEmptyMagazine_IsJustLost()
    {
        var ship = NewTruman();
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var store = cargoStorageDB.TypeStores[MagazineCookOff.OrdnanceStoreTypeId];
        foreach (var (id, units) in store.CurrentStoreInUnits.ToList())
            (ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2) ? cargoStorageDB2 : throw new KeyNotFoundException(nameof(CargoStorageDB))).RemoveCargoByUnit(store.GetCargoables()[id], units);
        var magazine = Magazines(ship).First();

        var applied = DamageResultApplier.Apply(ship, Destroy(magazine.SlotId!));

        var cook = applied.CookOffs!.Single();
        Assert.That(cook.TntKg, Is.Zero);
        Assert.That(applied.ComponentsDestroyed, Is.EqualTo(1));
    }

    [Test]
    public void TheMagazineTemplate_OffersEjection_ForMassAndRoom_OnlyWithTheTech()
    {
        var template = _game.StartingGameData.ComponentTemplates["ordnance-cargo-hold"];
        var ejectable = template.Properties.Single(p => p.Name == "Ejectable");
        Assert.That(ejectable.MaxFormula, Does.Contain("tech-ejectable-magazines"));
        Assert.That(template.Formulas["Mass"], Does.Contain("Ejection Mass Factor"));
        Assert.That(template.Formulas["Volume"], Does.Contain("Ejection Volume Factor"));
        Assert.That(_game.StartingGameData.Techs.ContainsKey("tech-ejectable-magazines"), Is.True);
        Assert.That(_game.StartingGameData.Techs["tech-high-explosives"].Unlocks.Values.SelectMany(l => l), Does.Contain("tech-ejectable-magazines"));
        Assert.That(Magazines(Truman()).All(m => m.Design.TryGetAttribute<MagazineAtb>(out var atb) && !atb.Ejectable), Is.True,
            "the stock magazines are fixed");
    }
}
