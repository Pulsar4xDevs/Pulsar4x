using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Industry;

/// <summary>
/// The job points a line does for a design against the points it is rated for, and what makes the difference: the factors
/// <see cref="IndustryTools.ConstructStuff"/> works with, gathered for the player to read. Made once for a place, then asked for each line
/// and design.
/// </summary>
internal sealed class ProductionEfficiency
{
    readonly Entity _place;
    readonly double _powerShare;
    readonly double _energyFactor;
    readonly List<EfficiencyPart> _placeParts = new();

    internal ProductionEfficiency(Entity place, FactionInfoDB faction)
    {
        _place = place;
        _energyFactor = EnergyTech.IndustrialEnergyFactor(faction.Data);
        double power = ColonyPowerProcessor.Satisfaction(place, PowerTier.Industry);
        double staff = Workforce.Share(place, StaffTier.Industry);
        double output = ColonyNeeds.OutputFactor(place);
        double occupied = Pulsar4X.GroundCombat.ColonyOccupations.OutputShare(place);
        double mood = occupied > 0 ? output / occupied : 1;
        _powerShare = power * staff * output;
        Add(_placeParts, "Infrastructure", InfrastructureProcessor.GetEfficiency(place));
        Add(_placeParts, "Power supply", power);
        Add(_placeParts, "Workers", staff);
        Add(_placeParts, mood > 1 ? "Content colonists" : "Discontent colonists", mood);
        Add(_placeParts, "Occupied colony", occupied);
        Add(_placeParts, "Crew aboard", Pulsar4X.Ships.ShipCrew.WorkRate(place));
    }

    /// <summary>Kilowatt-hours the line may spend in a day, for <see cref="Parts"/>.</summary>
    internal double EnergyBudget_kWh(string lineId) => IndustryTools.LineEnergyBudget_kWh(_place, lineId, _powerShare);

    /// <summary>Every factor that is not 1. Their product (<see cref="Total"/>) times the line's rate is the job points it does a day.</summary>
    internal IReadOnlyList<EfficiencyPart> Parts(IndustryAbilityDB.ProductionLine line, IConstructableDesign design, double energyBudget_kWh)
    {
        var parts = new List<EfficiencyPart>();
        double zeroG = Sectors.HasZeroGBonus(line, design) ? Sectors.ZeroGPoints : 1;
        double sector = Sectors.PointFactor(line, design) / zeroG;
        if (!string.IsNullOrEmpty(line.Sector))
        {
            string name = char.ToUpperInvariant(line.Sector[0]) + line.Sector[1..] + " specialist";
            Add(parts, sector < 1 ? name + ", other work" : name, sector);
        }
        Add(parts, "Zero-G", zeroG);
        Add(parts, "Practised", RepeatEfficiency.Factor(line, design));
        parts.AddRange(_placeParts);

        // A recipe that takes more power than the facility can draw is done slower.
        double rate = line.IndustryTypeRates.TryGetValue(design.IndustryTypeID, out var points) ? points : 0;
        double wanted = rate * Total(parts) * IndustryJob.PerPoint(design) * _energyFactor * Sectors.EnergyFactor(line, design);
        if (wanted > energyBudget_kWh)
            Add(parts, "Power-hungry job", energyBudget_kWh / wanted);
        return parts;
    }

    internal static double Total(IEnumerable<EfficiencyPart> parts) => parts.Aggregate(1.0, (total, part) => total * part.Factor);

    static void Add(List<EfficiencyPart> parts, string name, double factor)
    {
        if (Math.Abs(factor - 1) > 0.0005)
            parts.Add(new EfficiencyPart(name, factor));
    }
}
