using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Client.Host;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>Item 73: the refit Warp Tech Freighter (10 t reactor and three solar arrays) warps with full passenger berths, counting solar at 1 AU.</summary>
[TestFixture]
public class Item73FreighterPowerTests
{
    static (Game game, Entity player) Start()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        created!.Value.game.Settings.EnforceSingleThread = true;
        return (created.Value.game, created.Value.faction);
    }

    [Test]
    public void RefitFreighter_WarpsFull_WithSolarAt1AU_AndTheLedgerShowsTheMargin()
    {
        var (game, player) = Start();
        var info = player.GetDataBlob<FactionInfoDB>();
        var parts = info.ShipDesigns["default-ship-design-freighter"].Components;
        Assert.That(parts.Where(c => c.design.UniqueID == "default-design-reactor-10t").Sum(c => c.count), Is.EqualTo(1));
        Assert.That(parts.Where(c => c.design.UniqueID == "default-design_solarpanel").Sum(c => c.count), Is.EqualTo(3));
        Assert.That(parts.Any(c => c.design.UniqueID == "default-design-reactor-7t"), Is.False);

        var star = SolarAt1AU.MainStar(game.Systems.Single(s => s.ID == "system-sol"))!;
        double solar = SolarAt1AU.AtDistance(star, Pulsar4X.Orbital.UniversalConstants.Units.MetersPerAu, parts);
        var power = WarpMath.DesignWarpPower(parts);
        double needed = power.sustainKW + power.lifeSupportKW;
        double supply = power.plantKW + solar;
        TestContext.Out.WriteLine($"Freighter refit: sustain {power.sustainKW:0.###}, life support {power.lifeSupportKW:0.###}, needed {needed:0.###}, "
            + $"plant {power.plantKW:0.###}, solar {solar:0.###}, supply {supply:0.###}, margin {supply - needed:0.###} kW ({supply / needed - 1:P1}); "
            + $"crew line {ShipCrew.DesignCrewLifeSupportPeople(parts)} people, full line {ShipCrew.DesignFullLifeSupportPeople(parts)} people");
        TestContext.Out.WriteLine(WarpMath.DesignWarpPowerLedger(power.sustainKW, power.lifeSupportKW, power.plantKW, solar));

        Assert.That(ShipCrew.DesignCrewLifeSupportPeople(parts), Is.EqualTo(18), "17 needed crew plus the captain");
        Assert.That(ShipCrew.DesignFullLifeSupportPeople(parts), Is.EqualTo(118), "plus 100 passenger berths");
        Assert.That(supply, Is.GreaterThanOrEqualTo(1.1 * needed), "at least 10 % margin at 1 AU");
        Assert.That(WarpMath.DesignWarpWarnings(parts, solarKW: solar), Is.Empty);
        // Without its panels the 10 t reactor alone cannot hold the bubble with full berths.
        Assert.That(WarpMath.DesignWarpWarnings(parts).Any(w => w.StartsWith("Can't warp: power shortfall")), Is.True);
    }

    [Test]
    public void Ledger_ListsNeededSupplyAndShortfall()
    {
        string ledger = WarpMath.DesignWarpPowerLedger(46.464, 118, 76.450, 0);
        var lines = ledger.Split('\n');
        Assert.That(lines[0], Is.EqualTo("Can't warp: power shortfall"));
        Assert.That(lines, Has.Some.StartsWith("Needed"));
        Assert.That(lines, Has.Some.StartsWith("Supply"));
        Assert.That(lines[^1].Trim(), Does.StartWith("Shortfall"));
        string covered = WarpMath.DesignWarpPowerLedger(46.464, 118, 121.549, 61.25);
        Assert.That(covered.Split('\n')[^1].Trim(), Does.StartWith("Margin"));
    }
}
