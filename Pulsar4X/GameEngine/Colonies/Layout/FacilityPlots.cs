using System;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>
    /// The ground a facility holds on a colony's layout, known from its design alone: its building's footprint (<see cref="FacilityFootprints"/>, the
    /// size its 3D model is built to), a yard at its sides and back, and a forecourt at its front between it and the street, which its drive crosses.
    /// The front is the long side the model has on the south (-Y), with the entrance node (<see cref="Entrance"/>) in the middle of it.
    /// </summary>
    public readonly record struct FacilityPlot(FacilityFootprint Building, double YardM, double ForecourtM)
    {
        /// <summary>Along the street.</summary>
        public double LengthM => Building.LengthM + 2 * YardM;

        /// <summary>Back from the street.</summary>
        public double WidthM => Building.WidthM + YardM + ForecourtM;

        public static FacilityPlot Of(FacilityFootprint building)
        {
            double side = Math.Min(building.LengthM, building.WidthM);
            return new FacilityPlot(building, Math.Clamp(0.06 * side, 1.5, 6), Math.Clamp(0.25 * side, 3, 18));
        }

        /// <summary>Where the building stands on a plot at least this size: in the middle along the street, a forecourt back from it.</summary>
        public RotatedRect On(RotatedRect plot)
            => new(Entrance(plot) + plot.Across * (ForecourtM + Building.WidthM / 2), Building.LengthM, Building.WidthM, plot.HeadingRad);

        /// <summary>The middle of a plot's front, where its drive meets the street.</summary>
        public static Vec2 Entrance(RotatedRect plot) => plot.Centre - plot.Across * (plot.Width / 2);
    }
}
