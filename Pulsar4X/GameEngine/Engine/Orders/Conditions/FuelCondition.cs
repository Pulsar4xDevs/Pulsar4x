using System;
using System.Linq;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Ships;

namespace Pulsar4X.Engine.Orders
{
    public class FuelCondition : ComparisonCondition
    {
        public FuelCondition(float threshold, ComparisonType comparisonType) : base(threshold, comparisonType)
        {
            Description = "percent";
            MaxValue = 100;
            MinValue = 0;
        }

        public override bool Evaluate(Entity fleet)
        {
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            var ships = fleetDB.Children.Where(c => c.HasDataBlob<ShipInfoDB>());
            if (!fleet.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var cargoLibrary = factionInfoDB.Data.CargoGoods;

            if(ships.Count() == 0) return false;

            double totalFuelPercentage = 0;
            foreach(var ship in ships)
            {
                double fuelPercent = ship.GetFuelPercent(cargoLibrary);
                totalFuelPercentage += fuelPercent;
            }

            // Round the average so the equals to have a change to fire in the comparisons
            var average = Math.Round(totalFuelPercentage / ships.Count());

            switch(ComparisionType)
            {
                case ComparisonType.LessThan:
                    return average < Threshold;
                case ComparisonType.LessThanOrEqual:
                    return average <= Threshold;
                case ComparisonType.EqualTo:
                    return average == Threshold;
                case ComparisonType.GreaterThan:
                    return average > Threshold;
                case ComparisonType.GreaterThanOrEqual:
                    return average >= Threshold;
                default:
                    throw new InvalidOperationException("Unknown comparison type.");
            }
        }
    }
}