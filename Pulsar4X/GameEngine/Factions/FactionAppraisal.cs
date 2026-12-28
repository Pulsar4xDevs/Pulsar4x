using System;
using System.Collections.Generic;
using System.Linq;
using NCalc;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Technology;
using Pulsar4X.Weapons;

namespace Pulsar4X.Factions;

/// <summary>
/// Backlog 23, assets valuation: what a faction owns, in credits, each category at build cost and at market price.
/// Read-only: nothing in the game is changed and nothing is saved. Build cost is embodied energy
/// (<see cref="EmbodiedEnergy"/>) x <see cref="EnergyPricing.CreditsPerKWh"/>. Market price is the engine's own price:
/// <see cref="MarketAppraisal.MarketUnitPrice"/> for goods, crates, mounted parts and ordnance (the lowest ask on the
/// body, else the seed ask); the seed-ask formula <see cref="EnergyPricing.Credits"/> for ships and hulls (there is no
/// ship market). Bank, tech and part-built jobs have no market price: market equals build. Damaged ships keep their
/// full value. Population is reported as a head count and is not in <see cref="Result.Total"/>.
/// See docs/plans/assets-valuation.md.
/// </summary>
public static class FactionAppraisal
{
    /// <summary>
    /// Tech value = base research energy cost x this. Base research energy cost is the kWh the reference lab draws
    /// for the tech's research points (<see cref="ResearchKWhPerPoint"/>) x credits per kWh. Jon, 7 Dec 2026: "a small
    /// multiplier".
    /// </summary>
    public const double TechValueMultiplier = 1.5;

    /// <summary>One faction's valuation, credits. <see cref="Total"/> is the sum of the six categories.</summary>
    public sealed record Result(
        AssetsValue Bank,
        AssetsValue Ships,
        AssetsValue InstallationsAndComponents,
        AssetsValue Stockpiles,
        AssetsValue InProduction,
        AssetsValue Tech,
        decimal LedgerBalance,
        decimal AccruedWages,
        decimal AccruedLabCosts,
        long PopulationHeadCount)
    {
        public AssetsValue Total => Bank + Ships + InstallationsAndComponents + Stockpiles + InProduction + Tech;
    }

    /// <summary>The valuation of <paramref name="factionId"/>, or null when it is not a faction with a <see cref="FactionInfoDB"/>.</summary>
    public static Result? Appraise(Game game, int factionId)
    {
        if (!game.Factions.TryGetValue(factionId, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return null;

        var energy = EmbodiedEnergy.For(info.Data);
        double shipsKWh = 0;
        double installedKWh = 0;
        decimal installedMarket = 0;
        double stockKWh = 0;
        decimal stockMarket = 0;
        double inProductionKWh = 0;
        long population = 0;

        foreach (var system in game.Systems)
        {
            foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                if (ship.FactionOwnerID != factionId)
                    continue;
                if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                shipsKWh += energy.OfDesign(shipInfoDB.Design, info);
                if (ship.TryGetDataBlob<CargoStorageDB>(out var shipCargo))
                    AddCargo(game, ship, shipCargo, energy, info, ref stockKWh, ref stockMarket);
                AddMagazines(game, ship, energy, info, ref stockKWh, ref stockMarket);
            }

            foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                if (colony.FactionOwnerID != factionId)
                    continue;
                if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                population += colonyInfoDB.Population.Values.Sum();
                if (colony.TryGetDataBlob<ComponentInstancesDB>(out var installed))
                {
                    foreach (var instances in installed.ComponentsByDesign.Values)
                    {
                        if (instances.Count == 0)
                            continue;
                        var design = instances[0].Design;
                        double kWh = energy.OfDesign(design, info);
                        installedKWh += kWh * instances.Count;
                        installedMarket += UnitMarketPrice(game, colony, info, design.UniqueID, kWh) * instances.Count;
                    }
                }
                if (colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargo))
                    AddCargo(game, colony, colonyCargo, energy, info, ref stockKWh, ref stockMarket);
                AddMagazines(game, colony, energy, info, ref stockKWh, ref stockMarket);

                if (colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                {
                    foreach (var line in industry.ProductionLines.Values)
                    {
                        // A finished hull waiting on a slip is a ship that has not launched: Ships.
                        foreach (var hull in line.Hulls)
                            shipsKWh += energy.PerUnit(hull.DesignId, info);
                        foreach (var job in line.Jobs)
                            inProductionKWh += SpentKWh(job, energy, info);
                    }
                }

                // The colony body itself counts only as the value of its scan data / intel (Jon, 7 Dec 2026).
                // TODO: there is no engine price for a body's survey data yet (an intel listing's ask is set by its
                // seller per office), so the body is 0 until one exists.
            }
        }

        decimal ledger = info.Money.GetCurrentFunds();
        decimal wages = info.AccruedWages + info.AccruedStaffWages + info.AccruedArmyWages;
        decimal labs = info.AccruedResearch;
        var bank = Math.Round(ledger - wages - labs, 2);
        var tech = Math.Round((decimal)TechCredits(game, factionId, info), 2);
        var inProduction = Credits(game, inProductionKWh);

        return new Result(
            new AssetsValue(bank, bank),
            new AssetsValue(Credits(game, shipsKWh), EnergyPricing.Round(EnergyPricing.Credits(game, shipsKWh))),
            new AssetsValue(Credits(game, installedKWh), Math.Round(installedMarket, 2)),
            new AssetsValue(Credits(game, stockKWh), Math.Round(stockMarket, 2)),
            new AssetsValue(inProduction, inProduction),
            new AssetsValue(tech, tech),
            Math.Round(ledger, 2),
            Math.Round(wages, 2),
            Math.Round(labs, 2),
            population);
    }

    /// <summary>Everything in a cargo store. A crated component is its design's build cost and its design's price.</summary>
    static void AddCargo(Game game, Entity holder, CargoStorageDB storage, EmbodiedEnergy energy, FactionInfoDB info,
        ref double kWh, ref decimal market)
    {
        foreach (var store in storage.TypeStores.Values)
        {
            var cargoables = store.GetCargoables();
            foreach (var (id, units) in store.CurrentStoreInUnits)
            {
                if (units <= 0 || !cargoables.TryGetValue(id, out var cargo))
                    continue;
                double perUnit;
                string priceId;
                if (cargo is ComponentInstance crate)
                {
                    perUnit = energy.OfDesign(crate.Design, info);
                    priceId = crate.Design.UniqueID;
                }
                else
                {
                    perUnit = energy.PerUnit(cargo.UniqueID, info);
                    priceId = cargo.UniqueID;
                }
                kWh += perUnit * units;
                market += UnitMarketPrice(game, holder, info, priceId, perUnit) * units;
            }
        }
    }

    /// <summary>
    /// Ordnance loaded in the internal magazines of the holder's launchers: whole rounds
    /// (<see cref="WeaponState.InternalMagCurAmount"/> / <see cref="GenericWeaponAtb.AmountPerShot"/>) of the assigned
    /// ordnance design. Ordnance in the hold is cargo and is counted there. Counted as stockpiles.
    /// </summary>
    static void AddMagazines(Game game, Entity holder, EmbodiedEnergy energy, FactionInfoDB info,
        ref double kWh, ref decimal market)
    {
        if (!holder.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            || !instances.TryGetStates<WeaponState>(out List<WeaponState> weapons))
            return;
        foreach (var weapon in weapons)
        {
            if (!weapon.TryGetOrdnance(out var ordnance))
                continue;
            if (!weapon.ComponentInstance.Design.TryGetAttribute<GenericWeaponAtb>(out var generic) || generic.AmountPerShot <= 0)
                continue;
            long rounds = weapon.InternalMagCurAmount / generic.AmountPerShot;
            if (rounds <= 0)
                continue;
            double perRound = energy.OfDesign(ordnance, info);
            kWh += perRound * rounds;
            market += UnitMarketPrice(game, holder, info, ordnance.UniqueID, perRound) * rounds;
        }
    }

    /// <summary>
    /// What a queued job has already used on the item it is building: the inputs taken from stores
    /// (ResourcesCosts less ResourcesRequiredRemaining) and the build energy of the points done
    /// (EnergyPerPoint x (ProductionPointsCost - ProductionPointsLeft)). Finished items are already counted where they
    /// went. Refit and recycle jobs take no inputs and are not counted.
    /// </summary>
    static double SpentKWh(IndustryJob job, EmbodiedEnergy energy, FactionInfoDB info)
    {
        if (job.Refit != null || job.Recycle != null)
            return 0;
        double kWh = 0;
        if (job.ResourcesCosts != null)
        {
            foreach (var (id, cost) in job.ResourcesCosts)
            {
                long remaining = job.ResourcesRequiredRemaining != null && job.ResourcesRequiredRemaining.TryGetValue(id, out var r) ? r : cost;
                long taken = cost - remaining;
                if (taken > 0)
                    kWh += taken * energy.PerUnit(id, info);
            }
        }
        long pointsDone = job.ProductionPointsCost - job.ProductionPointsLeft;
        if (pointsDone > 0 && job.EnergyPerPoint > 0)
            kWh += pointsDone * job.EnergyPerPoint;
        return kWh;
    }

    /// <summary>The engine's market price of one unit (<see cref="MarketAppraisal.MarketUnitPrice"/>), else the seed-ask
    /// formula on its build energy.</summary>
    static decimal UnitMarketPrice(Game game, Entity holder, FactionInfoDB info, string id, double perUnitKWh)
        => MarketAppraisal.MarketUnitPrice(game, holder, info.Data, id, out _)
           ?? EnergyPricing.Round(EnergyPricing.Credits(game, perUnitKWh));

    /// <summary>Tech value, credits: Σ over researched techs of research points x <see cref="ResearchKWhPerPoint"/> x
    /// credits per kWh x <see cref="TechValueMultiplier"/> x <see cref="TechRarityFactor"/>.</summary>
    static double TechCredits(Game game, int factionId, FactionInfoDB info)
    {
        double perPoint = ResearchKWhPerPoint(info) * EnergyPricing.CreditsPerKWh(game) * TechValueMultiplier;
        double credits = 0;
        foreach (var tech in info.Data.Techs.Values)
        {
            if (tech.Level <= 0)
                continue;
            credits += ResearchPoints(tech) * perPoint * TechRarityFactor(game, factionId, tech);
        }
        return credits;
    }

    /// <summary>
    /// Hook for later (Jon, 7 Dec 2026): once factions can see each other's tech, a tech is worth more the fewer other
    /// factions have it. Not built: always 1.
    /// </summary>
    public static double TechRarityFactor(Game game, int factionId, Tech tech) => 1;

    /// <summary>Research points behind every level the faction has researched: Σ CostFormula(Level = l) for l below the tech's level.</summary>
    public static double ResearchPoints(FactionDataStore data)
    {
        double points = 0;
        foreach (var tech in data.Techs.Values)
            points += ResearchPoints(tech);
        return points;
    }

    /// <summary>Research points behind one tech's researched levels.</summary>
    public static double ResearchPoints(Tech tech)
    {
        double points = 0;
        for (int level = 0; level < tech.Level; level++)
        {
            var expression = new Expression(tech.CostFormula);
            expression.Parameters.Add("Level", level);
            points += Convert.ToDouble(expression.Evaluate());
        }
        return points;
    }

    /// <summary>
    /// Base research energy cost, kWh per research point, at the faction's reference lab (its first research lab design
    /// by UniqueID): power draw x 24 h / points a day, at standard funding and no bonus. The lab's running cost in
    /// credits is not energy and is not counted. 0 when the faction has no lab design.
    /// </summary>
    public static double ResearchKWhPerPoint(FactionInfoDB info)
    {
        foreach (var design in info.ComponentDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal))
        {
            if (!design.TryGetAttribute<ResearchPointsAtbDB>(out var lab) || lab.PointsPerEconTick <= 0)
                continue;
            double drawKW = design.TryGetAttribute<PowerConsumerAtb>(out var power) ? power.Draw_kW : 0;
            return drawKW * 24 / lab.PointsPerEconTick;
        }
        return 0;
    }

    static decimal Credits(Game game, double kWh) => Math.Round((decimal)(kWh * EnergyPricing.CreditsPerKWh(game)), 2);
}
