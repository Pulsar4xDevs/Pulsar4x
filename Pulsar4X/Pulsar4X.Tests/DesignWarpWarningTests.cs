using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Ship designer warp warnings (WarpMath.DesignWarpWarnings) on the Quickstart Tanker design and
/// variants of it. The design totals must match what the built Tanker I carries.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DesignWarpWarningTests
{
    Entity _tanker = null!;
    List<(ComponentDesign design, int count)> _tankerParts = null!;
    Pulsar4X.Factions.FactionInfoDB _info = null!;

    [OneTimeSetUp]
    public void StartQuickstart()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store,
            GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        var game = created!.Value.game;
        var player = created.Value.faction;
        _tanker = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => s.FactionOwnerID == player.Id && (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(player.Id) == "Tanker I");
        if (!_tanker.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        _tankerParts = shipInfoDB.Design.Components.ToList();
        if (!player.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
        _info = factionInfoDB;

        // Two-tier warp (24 Dec 2026): four 330 kg drives at EvP 4, one 10 t reactor, three 2 t batteries.
        Assert.That(Count<WarpDriveAtb>(_tankerParts), Is.EqualTo(4));
        Assert.That(Count<EnergyGenerationAtb>(_tankerParts), Is.EqualTo(1));
        Assert.That(Count<EnergyStoreAtb>(_tankerParts), Is.EqualTo(3));
    }

    static int Count<T>(List<(ComponentDesign design, int count)> parts) where T : IComponentDesignAttribute
        => parts.Where(p => p.design.HasAttribute<T>()).Sum(p => p.count);

    List<(ComponentDesign design, int count)> Tanker(int drives, int reactors, int batteries)
    {
        return _tankerParts.Select(p =>
            p.design.HasAttribute<WarpDriveAtb>() ? (p.design, drives)
            : p.design.HasAttribute<EnergyGenerationAtb>() ? (p.design, reactors)
            : p.design.HasAttribute<EnergyStoreAtb>() ? (p.design, batteries)
            : p).ToList();
    }

    [Test]
    public void Tanker_AsBuilt_HasNoWarnings()
    {
        Assert.That(WarpMath.DesignWarpWarnings(_tankerParts), Is.Empty);
    }

    [Test]
    public void DesignTotals_MatchTheBuiltTanker()
    {
        // The sums DesignWarpWarnings makes, written out, equal what installation gave the built ship.
        if (!_tanker.TryGetDataBlob<WarpAbilityDB>(out var warp)) throw new KeyNotFoundException(nameof(WarpAbilityDB));
        if (!_tanker.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        double liveStore = power.EnergyStoreMax[warp.EnergyType];
        double liveOutput = power.MaxOutputFromReactor;

        double designSustain = 0, designCreation = 0, designOutput = 0, designStore = 0;
        foreach (var (design, count) in _tankerParts)
        {
            if (design.TryGetAttribute<WarpDriveAtb>(out var d)) { designSustain += d.BubbleSustainCost * count; designCreation += d.BubbleCreationCost * count; }
            if (design.TryGetAttribute<EnergyGenerationAtb>(out var g)) { designOutput += g.PowerOutputMax * count; designStore += g.PowerOutputMax * count; }
            if (design.TryGetAttribute<EnergyStoreAtb>(out var b)) designStore += b.MaxStore * count;
        }
        Assert.That(designSustain, Is.EqualTo(warp.BubbleSustainCost));
        Assert.That(designCreation, Is.EqualTo(warp.BubbleCreationCost));
        Assert.That(designOutput, Is.EqualTo(liveOutput));
        // Summed in a different order from installation, so allow float noise (the 10 t reactor is not a round number).
        Assert.That(designStore, Is.EqualTo(liveStore).Within(1e-6), "batteries plus one second of each reactor");
    }

    [Test]
    public void EightDrivesOneReactor_WarnsSustainOnly()
    {
        // Eight drives' sustain (about 123 kW) plus life support is past the one 10 t reactor; six batteries hold the bubble.
        var warnings = WarpMath.DesignWarpWarnings(Tanker(drives: 8, reactors: 1, batteries: 6));
        Assert.That(warnings, Has.Count.EqualTo(1));
        // Crew plan phase 4: the sustain line counts the crew's life support (1 kW per crew at tech 0).
        // Item 73: the power warning is a ledger: needed, supply, then the shortfall.
        Assert.That(warnings[0], Does.StartWith("Can't warp: power shortfall"));
        Assert.That(warnings[0], Does.Contain("Life support"));
        Assert.That(warnings[0], Does.Contain("Plant"));
        Assert.That(warnings[0], Does.Contain("Shortfall"));
    }

    [Test]
    public void FourDrivesTwoBatteries_WarnsCreationOnly()
    {
        // The built Tanker's four drives and reactor with one battery fewer: the plant holds sustain plus the crew's
        // life support (crew plan phase 4), but two batteries cannot hold the 4.1 GJ bubble.
        var warnings = WarpMath.DesignWarpWarnings(Tanker(drives: 4, reactors: 1, batteries: 2));
        Assert.That(warnings, Has.Count.EqualTo(1));
        Assert.That(warnings[0], Does.StartWith("Can't warp: bubble creation needs"));
        Assert.That(warnings[0], Does.Contain("batteries hold"));
    }

    [Test]
    public void LifeSupport_CountsInTheSustainCheck()
    {
        // Crew plan phase 4: one drive and the 10 t reactor (122 kW) holds the 15 kW bubble alone,
        // but not with the crew's life support on top. The life support per crew is set here so that it overflows the
        // spare output whatever crew the stock parts need.
        var parts = Tanker(drives: 1, reactors: 1, batteries: 4);
        double output = parts.Where(p => p.design.HasAttribute<EnergyGenerationAtb>()).Sum(p => p.design.GetAttribute<EnergyGenerationAtb>().PowerOutputMax * p.count);
        double sustain = parts.Where(p => p.design.HasAttribute<WarpDriveAtb>()).Sum(p => p.design.GetAttribute<WarpDriveAtb>().BubbleSustainCost * p.count);
        int crew = (int)ShipCrew.DesignLifeSupportPeople(parts);
        Assume.That(crew, Is.GreaterThan(0));
        double kWPerCrew = 1.5 * (output - sustain) / crew;
        Assert.That(output, Is.GreaterThan(sustain));
        Assert.That(output, Is.LessThan(sustain + crew * kWPerCrew));
        Assert.That(WarpMath.DesignWarpWarnings(parts, kWPerCrew: 0.5 * (output - sustain) / crew), Is.Empty, "life support inside the spare output");
        var warnings = WarpMath.DesignWarpWarnings(parts, kWPerCrew: kWPerCrew);
        Assert.That(warnings, Has.Count.EqualTo(1));
        Assert.That(warnings[0], Does.Contain("Life support"));
    }

    // ---- mixed warp tiers (two-tier warp, 24 Dec 2026) ----

    [Test]
    public void AlcubierreAndSuperluminalTogether_WarnButDoNotRefuse()
    {
        var ftl = SuperluminalDrive();
        var mixed = _tankerParts.ToList();
        mixed.Add((ftl, 1));
        var warnings = WarpMath.DesignWarpWarnings(mixed);
        var mixedLines = warnings.Where(w => w.StartsWith("Mixed warp drives")).ToList();
        Assert.That(mixedLines, Has.Count.EqualTo(1));
        Assert.That(mixedLines[0], Does.Contain("speeds add"));
        Assert.That(mixedLines[0], Does.Contain("gravitational coupling"));

        // Either tier alone gives no mixed-tier line.
        Assert.That(WarpMath.DesignWarpWarnings(_tankerParts).Where(w => w.StartsWith("Mixed")), Is.Empty);
        var ftlOnly = _tankerParts.Where(p => !p.design.HasAttribute<WarpDriveAtb>()).ToList();
        ftlOnly.Add((ftl, 1));
        Assert.That(WarpMath.DesignWarpWarnings(ftlOnly).Where(w => w.StartsWith("Mixed")), Is.Empty);
    }

    ComponentDesign SuperluminalDrive()
    {
        _info.Data.Unlock("ftl-warp-drive");
        var blueprint = new Pulsar4X.Blueprints.ComponentDesignBlueprint
        {
            UniqueID = "test-ftl-warp-drive",
            Name = "Test Superluminal Drive",
            TemplateId = "ftl-warp-drive",
        };
        bool researched = ComponentDesigner.StartResearched;
        ComponentDesigner.StartResearched = true;
        try
        {
            var design = Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(_tanker.GetFactionOwner, _info.Data, blueprint);
            Assert.That(design.TemplateID, Is.EqualTo("ftl-warp-drive"));
            Assert.That(design.GetAttribute<WarpDriveAtb>().Coupling, Is.EqualTo(0));
            return design;
        }
        finally
        {
            ComponentDesigner.StartResearched = researched;
        }
    }

    [Test]
    public void NoDrive_HasNoWarnings()
    {
        Assert.That(WarpMath.DesignWarpWarnings(Tanker(drives: 0, reactors: 0, batteries: 0)
            .Where(p => !p.design.HasAttribute<WarpDriveAtb>()).ToList()), Is.Empty);
    }

    // ---- closed-loop life support (fix 6) ----

    [Test]
    public void ClosedLoopTech_LowersTheLifeSupportInTheSustainCheck()
    {
        // The LifeSupport_CountsInTheSustainCheck case warns at factor 1; a researched factor that brings the
        // crew's life support inside the plant's spare output clears it.
        var parts = Tanker(drives: 1, reactors: 1, batteries: 4);
        double output = parts.Where(p => p.design.HasAttribute<EnergyGenerationAtb>()).Sum(p => p.design.GetAttribute<EnergyGenerationAtb>().PowerOutputMax * p.count);
        double sustain = parts.Where(p => p.design.HasAttribute<WarpDriveAtb>()).Sum(p => p.design.GetAttribute<WarpDriveAtb>().BubbleSustainCost * p.count);
        int crew = (int)ShipCrew.DesignLifeSupportPeople(parts);
        Assume.That(crew, Is.GreaterThan(0));
        double kWPerCrew = 1.5 * (output - sustain) / crew;   // as in LifeSupport_CountsInTheSustainCheck: it overflows at factor 1
        double fits = (output - sustain) / (crew * kWPerCrew) * 0.9;
        Assert.That(fits, Is.GreaterThan(0).And.LessThan(1));

        Assert.That(WarpMath.DesignWarpWarnings(parts, lifeSupportFactor: 1, kWPerCrew: kWPerCrew), Has.Count.EqualTo(1), "default factor 1 is unchanged");
        Assert.That(WarpMath.DesignWarpWarnings(parts, lifeSupportFactor: fits, kWPerCrew: kWPerCrew), Is.Empty, "the closed-loop factor applies");
        var warned = WarpMath.DesignWarpWarnings(parts, lifeSupportFactor: 1, kWPerCrew: kWPerCrew);
        Assert.That(warned[0], Does.Contain(Pulsar4X.Api.Stringify.Power(crew * kWPerCrew)));
        // CrewTech's factor for the faction's research is what the designer passes: 1 before any research.
        Assert.That(CrewTech.LifeSupportFactor(_info.Data), Is.EqualTo(1).Within(1e-9), "no research at the start");
    }

    // ---- Newtonian engine with no fuel storage (fix 8) ----

    static bool IsEngine(ComponentDesign d) => d.HasAttribute<NewtonionThrustAtb>();

    bool StoresFuel(ComponentDesign d, string fuelId)
    {
        if (!d.TryGetAttribute<Pulsar4X.Storage.CargoStorageAtb>(out var hold))
            return false;
        var fuel = _info.Data.CargoGoods.GetAny(fuelId);
        return fuel != null && hold.StoreTypeID == fuel.CargoTypeID;
    }

    string TankerFuel => _tankerParts.First(p => IsEngine(p.design)).design.GetAttribute<NewtonionThrustAtb>().FuelType;

    [Test]
    public void EngineWithFuelTank_HasNoFuelWarning()
    {
        Assume.That(_tankerParts.Any(p => IsEngine(p.design)), "the Tanker has a Newtonian engine");
        Assert.That(_tankerParts.Any(p => StoresFuel(p.design, TankerFuel)), Is.True, "and a tank for its fuel");
        Assert.That(WarpMath.DesignFuelWarnings(_tankerParts, _info.Data.CargoGoods), Is.Empty);
        Assert.That(WarpMath.DesignWarpWarnings(_tankerParts, cargoGoods: _info.Data.CargoGoods), Is.Empty);
    }

    [Test]
    public void EngineWithNoFuelTank_Warns()
    {
        string fuel = TankerFuel;
        var parts = _tankerParts.Where(p => !StoresFuel(p.design, fuel)).ToList();
        var warnings = WarpMath.DesignFuelWarnings(parts, _info.Data.CargoGoods);
        Assert.That(warnings, Has.Count.EqualTo(1));
        Assert.That(warnings[0], Does.StartWith("No fuel storage: "));
        Assert.That(warnings[0], Does.Contain(_info.Data.CargoGoods.GetAny(fuel)!.Name));
        Assert.That(WarpMath.DesignWarpWarnings(parts, cargoGoods: _info.Data.CargoGoods), Does.Contain(warnings[0]), "shown with the designer's warnings");
    }

    [Test]
    public void EngineWithOnlyAHoldForOtherCargo_Warns()
    {
        string fuel = TankerFuel;
        var otherHold = _info.ComponentDesigns.Values.FirstOrDefault(d =>
            d.TryGetAttribute<Pulsar4X.Storage.CargoStorageAtb>(out var h) && h.MaxVolume > 0 && !StoresFuel(d, fuel));
        if (otherHold == null)
            Assert.Ignore("no non-fuel cargo hold design in this start");
        var parts = _tankerParts.Where(p => !StoresFuel(p.design, fuel)).ToList();
        parts.Add((otherHold!, 1));
        Assert.That(WarpMath.DesignFuelWarnings(parts, _info.Data.CargoGoods), Has.Count.EqualTo(1), "a hold that can't store the fuel doesn't count");
        // Without the cargo goods to tell them apart, any hold counts.
        Assert.That(WarpMath.DesignFuelWarnings(parts), Is.Empty);
    }

    [Test]
    public void NoNewtonianEngine_HasNoFuelWarning()
    {
        string fuel = TankerFuel;
        var parts = _tankerParts.Where(p => !IsEngine(p.design) && !StoresFuel(p.design, fuel)).ToList();
        Assert.That(WarpMath.DesignFuelWarnings(parts, _info.Data.CargoGoods), Is.Empty);
    }
}
