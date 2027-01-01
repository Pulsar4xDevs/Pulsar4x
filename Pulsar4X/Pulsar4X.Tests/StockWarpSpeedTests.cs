using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Warp speed and power progression (24 Dec 2026, two-tier warp): Warp Tech Start begins with the Alcubierre
/// creation and sustain lines at level 2, bleed and coupling at level 1, battery capacity and engine max power at
/// level 2, and its stock drives are sized to what each ship's batteries can open. Every stock warp ship flies
/// at about 800 to 2,500 km/s in open space and climbs out of 1 AU, start fuel aboard, without being refused or
/// crawling (Decision 3: the climb is still charged on MassTotal).
/// </summary>
[TestFixture]
[NonParallelizable]
public class StockWarpSpeedTests
{
    const double AU = 1.495978707e11;
    const double GmSun = 1.32712440018e20;
    static readonly double G1AU = GmSun / (AU * AU);

    static (Game game, Entity player) Start()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        return (created!.Value.game, created.Value.faction);
    }

    [Test]
    public void StockWarpShips_FlyFast_AndClimbOutOfOneAU_WithTheirStartFuel()
    {
        var (game, player) = Start();
        var ships = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Where(s => s.HasDataBlob<WarpAbilityDB>()).ToList();
        Assert.That(ships.Count(s => s.FactionOwnerID == player.Id), Is.GreaterThanOrEqualTo(5));
        var seen = new HashSet<string>();
        Assert.Multiple(() =>
        {
        foreach (var ship in ships)
        {
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            if (!ship.TryGetDataBlob<MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            if (!ship.TryGetDataBlob<WarpAbilityDB>(out var warp)) throw new KeyNotFoundException(nameof(WarpAbilityDB));
            string name = (ship.TryGetDataBlob<NameDB>(out var n) ? n.DefaultName : "?") + " (" + info.Design.Name + ")";
            seen.Add(info.Design.Name);

            var free = MoveCostCalculator.Warp(ship, AU);
            var inbound = MoveCostCalculator.Warp(ship, AU, G1AU, -1);
            var outbound = MoveCostCalculator.Warp(ship, AU, G1AU, 1);
            TestContext.Out.WriteLine($"{name}: dry {mass.MassDry / 1000:N1} t, total {mass.MassTotal / 1000:N1} t,"
                + $" open {free.Speed / 1000:N0} km/s, inbound {inbound.Speed / 1000:N0} km/s, outbound at 1 AU {outbound.Speed / 1000:N1} km/s"
                + $" (1 AU out in {outbound.Duration_s / 3600:N1} h), bubble {warp.BubbleCreationCost / 1e6:N2} GJ, sustain {warp.BubbleSustainCost:N1} kW,"
                + $" store {MoveCostShip.FromEntity(ship).EnergyStored / 1e6:N2} / {MoveCostShip.FromEntity(ship).EnergyStoreMax / 1e6:N2} GJ (charge wait {outbound.ChargeWait_s / 3600:N1} h),"
                + $" coupling {warp.Coupling:G3}, bleed {warp.BleedFraction:G3} {outbound.Reason}");

            Assert.That(free.Feasible, Is.True, name + " open space: " + free.Reason);
            Assert.That(free.Speed, Is.InRange(800e3, 2_500e3), name + " open-space speed");
            Assert.That(inbound.Feasible, Is.True, name + " inbound: " + inbound.Reason);
            Assert.That(inbound.Speed, Is.EqualTo(free.Speed * warp.BleedFraction).Within(1e-6 * free.Speed), name + " inbound runs at drive x bleed");
            Assert.That(outbound.Feasible, Is.True, name + " outbound at 1 AU: " + outbound.Reason);
            Assert.That(outbound.Speed, Is.GreaterThanOrEqualTo(100e3), name + " climbs out of 1 AU at 100 km/s or more, start fuel aboard");
            // Stores start empty; the plant charges the first bubble.
            Assert.That(outbound.ChargeWait_s, Is.LessThan(86400), name + " charges its first bubble within a day");
        }
        });
        foreach (var design in new[] { "Tanker", "Miner", "Surveyor", "Cargo Courier", "Sanctum Adroit Gunship" })
            Assert.That(seen, Does.Contain(design));
    }

    [Test]
    public void StockWarpDesigns_OpenTheirBubbles_AndPassTheDesigner()
    {
        var (game, player) = Start();
        if (!player.TryGetDataBlob<FactionInfoDB>(out var faction)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.Multiple(() =>
        {
        foreach (var design in faction.ShipDesigns.Values.Where(d => d.Components.Any(c => c.design.HasAttribute<WarpDriveAtb>())).OrderBy(d => d.Name))
        {
            double power = design.Components.Where(c => c.design.TryGetAttribute<WarpDriveAtb>(out _)).Sum(c => c.design.GetAttribute<WarpDriveAtb>().WarpPower * c.count);
            double creation = design.Components.Where(c => c.design.TryGetAttribute<WarpDriveAtb>(out _)).Sum(c => c.design.GetAttribute<WarpDriveAtb>().BubbleCreationCost * c.count);
            double speed = WarpMath.MaxSpeedCalc(power, design.MassPerUnit);
            // Item 73: the designer's check counts solar at 1 AU from the system's main star.
            double solar = Pulsar4X.Client.SolarAt1AU.AtDistance(Pulsar4X.Client.SolarAt1AU.MainStar(game.Systems.Single(s => s.ID == "system-sol"))!,
                Pulsar4X.Orbital.UniversalConstants.Units.MetersPerAu, design.Components);
            var warnings = WarpMath.DesignWarpWarnings(design.Components, solarKW: double.IsFinite(solar) ? solar : 0);
            TestContext.Out.WriteLine($"{design.Name}: dry {design.MassPerUnit / 1000:N1} t, open {speed / 1000:N0} km/s, bubble {creation / 1e6:N2} GJ {string.Join(" ", warnings)}");
            Assert.That(warnings.Where(w => w.StartsWith("Can't warp")), Is.Empty, design.Name);
            Assert.That(speed, Is.InRange(800e3, 2_500e3), design.Name + " open-space speed");
        }
        });
    }
}
