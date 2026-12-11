using System;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// The physical body of a missile: volume, and the cylinder it is drawn and hit as.
    /// </summary>
    public static class MissileBody
    {
        /// <summary>Density used when a design has no component volume at all, kg/m^3.</summary>
        public const double FallbackDensity_kgm3 = 1500;

        /// <summary>Body length over body diameter. The body is a cylinder of this slenderness.</summary>
        public const double LengthToDiameter = 4;

        /// <summary>
        /// Volume of one missile, m^3: the sum of the volumes of its missile-mountable components
        /// (the same parts <see cref="OrdnanceDesign"/> counts for mass). A design whose parts have
        /// no volume falls back to wet mass / <see cref="FallbackDensity_kgm3"/>.
        /// </summary>
        public static double ComputeVolume_m3(IEnumerable<(ComponentDesign design, int count)> components, double wetMass_kg)
        {
            double volume = 0;
            foreach (var (design, count) in components)
            {
                if ((design.ComponentMountType & ComponentMountType.Missile) != ComponentMountType.Missile)
                    continue;
                volume += design.VolumePerUnit * count;
            }

            if (volume > 0)
                return volume;
            return wetMass_kg / FallbackDensity_kgm3;
        }

        public static double ComputeVolume_m3(OrdnanceDesign design)
        {
            return ComputeVolume_m3(design.Components, design.WetMass);
        }

        /// <summary>Radius of the body cylinder, m: V = pi r^2 L with L = 2 r * LengthToDiameter.</summary>
        public static double BodyRadius_m(double volume_m3)
        {
            if (volume_m3 <= 0)
                return 0;
            return Math.Cbrt(volume_m3 / (2 * Math.PI * LengthToDiameter));
        }

        public static double BodyLength_m(double volume_m3)
        {
            return 2 * BodyRadius_m(volume_m3) * LengthToDiameter;
        }
    }
}
