using System;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Weapons
{
    /// <summary>One axial section of a missile body: a part row, or the fuel tank (<see cref="Design"/> null).</summary>
    public sealed record MissileBodySection(ComponentDesign? Design, int Count, double Diameter_m, double Length_m);

    /// <summary>
    /// The body of a missile: a cylinder of <see cref="Diameter_m"/> made of axial sections, nose part first as the
    /// components are listed. <see cref="Length_m"/> is the sum of the section lengths.
    /// </summary>
    public sealed record MissileBodyGeometry(double Diameter_m, IReadOnlyList<MissileBodySection> Sections)
    {
        public double Length_m
        {
            get
            {
                double length = 0;
                foreach (var section in Sections)
                    length += section.Length_m;
                return length;
            }
        }
    }

    /// <summary>
    /// The physical body of a missile: volume, and the cylinder it is drawn and hit as.
    /// The engine is designed to a diameter (its calibre), and that is the missile's diameter. Warheads are designed to a
    /// diameter too and keep their own length; one wider than the engine makes the design invalid. A part with no designed
    /// diameter (the electronics suite) fills the body diameter and is as long as its volume needs. The fuel tank fills the
    /// body diameter, so fuel makes the missile longer, not wider.
    /// </summary>
    public static class MissileBody
    {
        /// <summary>Density used when a design has no component volume at all, kg/m^3.</summary>
        public const double FallbackDensity_kgm3 = 1500;

        /// <summary>Propellant density when the engine's fuel type cannot be looked up, kg/m^3 (about RP-1).</summary>
        public const double FallbackFuelDensity_kgm3 = 810;

        /// <summary>
        /// Body length over body diameter of a design none of whose parts has a designed diameter (parts from before
        /// calibre-driven geometry): its diameter comes from its part volume at this slenderness.
        /// </summary>
        public const double LengthToDiameter = 4;

        /// <summary>
        /// Volume of one missile's parts, m^3: the sum of the volumes of its missile-mountable components
        /// (the same parts <see cref="OrdnanceDesign"/> counts for mass). A design whose parts have
        /// no volume falls back to wet mass / <see cref="FallbackDensity_kgm3"/>. Fuel is not counted.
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

        /// <summary>Radius of a cylinder of <see cref="LengthToDiameter"/> slenderness: V = pi r^2 L with L = 2 r * LengthToDiameter.</summary>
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

        /// <summary>The diameter a part was designed to (its "Diameter" property, mm), in metres; null for a part without one.</summary>
        public static double? DesignedDiameter_m(ComponentDesign design)
        {
            double? mm = ShapeDrives.LookupOf(design)("Diameter");
            return mm is > 0 ? mm.Value / 1000 : null;
        }

        /// <summary>
        /// The axial length of one part designed to a diameter, m: its "Length" property, or its volume over the area of
        /// its diameter for a design saved without one. Null for a part without a designed diameter.
        /// </summary>
        public static double? DesignedLength_m(ComponentDesign design)
        {
            if (DesignedDiameter_m(design) is not double diameter)
                return null;
            double? length = ShapeDrives.LookupOf(design)("Length");
            if (length is > 0)
                return length.Value;
            return design.VolumePerUnit / (Math.PI * diameter * diameter / 4);
        }

        static bool IsMissilePart(ComponentDesign design)
            => (design.ComponentMountType & ComponentMountType.Missile) == ComponentMountType.Missile;

        static bool IsEngine(ComponentDesign design) => design.HasAttribute<NewtonionThrustAtb>();

        /// <summary>
        /// The body of a missile of <paramref name="components"/> carrying <paramref name="fuel_kg"/> of propellant at
        /// <paramref name="fuelDensity_kgm3"/>. The diameter is the first engine's designed diameter; with no engine, the
        /// widest designed part's; with no designed part at all, the old <see cref="LengthToDiameter"/> cylinder of the parts'
        /// volume. Sections follow the component order, then the fuel tank.
        /// </summary>
        public static MissileBodyGeometry Compute(IEnumerable<(ComponentDesign design, int count)> components, double fuel_kg, double fuelDensity_kgm3)
        {
            var rows = new List<(ComponentDesign design, int count)>();
            double? engineDiameter = null;
            double widest = 0, dryMass = 0;
            foreach (var (design, count) in components)
            {
                if (!IsMissilePart(design) || count <= 0)
                    continue;
                rows.Add((design, count));
                dryMass += design.MassPerUnit * (double)count;
                if (DesignedDiameter_m(design) is double d)
                {
                    widest = Math.Max(widest, d);
                    if (engineDiameter == null && IsEngine(design))
                        engineDiameter = d;
                }
            }

            fuel_kg = double.IsFinite(fuel_kg) ? Math.Max(0, fuel_kg) : 0;
            double diameter = engineDiameter ?? (widest > 0 ? widest : 2 * BodyRadius_m(ComputeVolume_m3(rows, dryMass + fuel_kg)));
            double area = Math.PI * diameter * diameter / 4;

            var sections = new List<MissileBodySection>();
            foreach (var (design, count) in rows)
            {
                if (DesignedLength_m(design) is double length)
                    sections.Add(new MissileBodySection(design, count, DesignedDiameter_m(design)!.Value, length * count));
                else
                    sections.Add(new MissileBodySection(design, count, diameter, area > 0 ? design.VolumePerUnit * count / area : 0));
            }
            if (fuel_kg > 0)
            {
                double density = fuelDensity_kgm3 > 0 ? fuelDensity_kgm3 : FallbackFuelDensity_kgm3;
                sections.Add(new MissileBodySection(null, 1, diameter, area > 0 ? fuel_kg / density / area : 0));
            }
            return new MissileBodyGeometry(diameter, sections);
        }

        /// <summary>
        /// Propellant density of <paramref name="fuelType"/>, kg/m^3: the cargo good's mass over its volume, else
        /// <see cref="FallbackFuelDensity_kgm3"/>.
        /// </summary>
        public static double FuelDensity_kgm3(FactionDataStore? data, string? fuelType)
        {
            if (data != null && !string.IsNullOrEmpty(fuelType))
            {
                var good = data.CargoGoods.GetAny(fuelType) ?? data.LockedCargoGoods.GetAny(fuelType);
                if (good != null && good.MassPerUnit > 0 && good.VolumePerUnit > 0)
                    return good.MassPerUnit / good.VolumePerUnit;
            }
            return FallbackFuelDensity_kgm3;
        }

        /// <summary>
        /// Why these parts cannot make one missile: more than one engine, or a part designed wider than the engine that
        /// sets the calibre. Empty when the body is fine.
        /// </summary>
        public static List<string> Validate(IEnumerable<(ComponentDesign design, int count)> components)
        {
            var errors = new List<string>();
            int engines = 0;
            ComponentDesign? engine = null;
            var rows = new List<ComponentDesign>();
            foreach (var (design, count) in components)
            {
                if (!IsMissilePart(design) || count <= 0)
                    continue;
                if (IsEngine(design))
                {
                    engines += count;
                    engine ??= design;
                }
                else
                {
                    rows.Add(design);
                }
            }
            if (engines > 1)
                errors.Add($"A missile takes one engine; this design has {engines}.");

            if (engine != null && DesignedDiameter_m(engine) is double calibre)
            {
                foreach (var part in rows)
                {
                    if (DesignedDiameter_m(part) is double d && d > calibre * (1 + 1e-9))
                        errors.Add($"{part.Name} is {d * 1000:0} mm wide, wider than the {calibre * 1000:0} mm engine ({engine.Name}) that sets the missile's calibre.");
                }
            }
            return errors;
        }
    }
}
