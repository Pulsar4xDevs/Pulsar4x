using System;
using System.Linq;
using NCalc;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Factions;

/// <summary>
/// Backlog 23, assets valuation: what a faction owns, in credits at build cost. Read-only: nothing in the game is
/// changed and nothing is saved. Build cost is embodied energy (<see cref="EmbodiedEnergy"/>) x
/// <see cref="EnergyPricing.CreditsPerKWh"/>, with no market markup. Damaged ships keep their full value.
/// Population is reported as a head count and is not in <see cref="Result.Total"/>.
/// See docs/plans/assets-valuation.md.
/// </summary>
public static class FactionAppraisal
{
    /// <summary>One faction's valuation, credits. <see cref="Total"/> is the sum of the five categories.</summary>
    public sealed record Result(
        decimal Bank,
        decimal Ships,
        decimal InstallationsAndComponents,
        decimal Stockpiles,
        decimal Tech,
        long PopulationHeadCount)
    {
        public decimal Total => Bank + Ships + InstallationsAndComponents + Stockpiles + Tech;
    }

    /// <summary>The valuation of <paramref name="factionId"/>, or null when it is not a faction with a <see cref="FactionInfoDB"/>.</summary>
    public static Result? Appraise(Game game, int factionId)
    {
        if (!game.Factions.TryGetValue(factionId, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return null;

        var energy = EmbodiedEnergy.For(info.Data);
        double shipsKWh = 0;
        double installedKWh = 0;
        double stockKWh = 0;
        long population = 0;

        foreach (var system in game.Systems)
        {
            foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                if (ship.FactionOwnerID != factionId)
                    continue;
                shipsKWh += energy.OfDesign(ship.GetDataBlob<ShipInfoDB>().Design, info);
                if (ship.TryGetDataBlob<CargoStorageDB>(out var shipCargo))
                    stockKWh += CargoKWh(shipCargo, energy, info);
            }

            foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                if (colony.FactionOwnerID != factionId)
                    continue;
                population += colony.GetDataBlob<ColonyInfoDB>().Population.Values.Sum();
                if (colony.TryGetDataBlob<ComponentInstancesDB>(out var installed))
                {
                    foreach (var instances in installed.ComponentsByDesign.Values)
                        if (instances.Count > 0)
                            installedKWh += energy.OfDesign(instances[0].Design, info) * instances.Count;
                }
                if (colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargo))
                    stockKWh += CargoKWh(colonyCargo, energy, info);
            }
        }

        return new Result(
            Math.Round(info.Money.GetCurrentFunds(), 2),
            Credits(game, shipsKWh),
            Credits(game, installedKWh),
            Credits(game, stockKWh),
            Math.Round((decimal)(ResearchPoints(info.Data) * CreditsPerResearchPoint(game, info)), 2),
            population);
    }

    /// <summary>kWh of everything in a cargo store. A crated component is its design's build cost.</summary>
    static double CargoKWh(CargoStorageDB storage, EmbodiedEnergy energy, FactionInfoDB info)
    {
        double sum = 0;
        foreach (var store in storage.TypeStores.Values)
        {
            var cargoables = store.GetCargoables();
            foreach (var (id, units) in store.CurrentStoreInUnits)
            {
                if (units <= 0 || !cargoables.TryGetValue(id, out var cargo))
                    continue;
                double perUnit = cargo is ComponentInstance crate
                    ? energy.OfDesign(crate.Design, info)
                    : energy.PerUnit(cargo.UniqueID, info);
                sum += perUnit * units;
            }
        }
        return sum;
    }

    /// <summary>Research points behind every level the faction has researched: Σ CostFormula(Level = l) for l below the tech's level.</summary>
    public static double ResearchPoints(FactionDataStore data)
    {
        double points = 0;
        foreach (var tech in data.Techs.Values)
        {
            for (int level = 0; level < tech.Level; level++)
            {
                var expression = new Expression(tech.CostFormula);
                expression.Parameters.Add("Level", level);
                points += Convert.ToDouble(expression.Evaluate());
            }
        }
        return points;
    }

    /// <summary>
    /// Credits one research point costs at the faction's reference lab (its first research lab design by UniqueID):
    /// (running cost a day + power draw x 24 h x credits per kWh) / points a day, at standard funding and no bonus.
    /// 0 when the faction has no lab design.
    /// </summary>
    public static double CreditsPerResearchPoint(Game game, FactionInfoDB info)
    {
        foreach (var design in info.ComponentDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal))
        {
            if (!design.TryGetAttribute<ResearchPointsAtbDB>(out var lab) || lab.PointsPerEconTick <= 0)
                continue;
            double drawKW = design.TryGetAttribute<PowerConsumerAtb>(out var power) ? power.Draw_kW : 0;
            double perDay = (double)lab.CostPerDay + drawKW * 24 * EnergyPricing.CreditsPerKWh(game);
            return perDay / lab.PointsPerEconTick;
        }
        return 0;
    }

    static decimal Credits(Game game, double kWh) => Math.Round((decimal)(kWh * EnergyPricing.CreditsPerKWh(game)), 2);
}
