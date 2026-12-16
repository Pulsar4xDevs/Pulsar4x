using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Weapons;

/// <summary>
/// A missile's casing as the air sees it, read from the mod data: the shell zones of its components' shapes (<see cref="ZoneOp.Shell"/>),
/// under its armour skin when it has one.
/// </summary>
/// <param name="PartMat">The casing's material, a PartMat id (the resource with most mass in the shell zones; null: none found).</param>
/// <param name="WallToDiameter">The thickest shell's wall over its component's smaller size (<see cref="ShapeZone.Thickness"/>).</param>
/// <param name="CasingKg">Mass of every shell zone, from the components' resource costs and the zones' shares of them.</param>
/// <param name="WarheadKg">Mass of the payloads (<see cref="OrdnancePayloadAtb.Mass"/>).</param>
public sealed record MissileCasing(string? PartMat, double WallToDiameter, double CasingKg, double WarheadKg);

/// <summary>What the air did to a missile on its way down to a colony (<see cref="MissileEntry.Run"/>).</summary>
/// <param name="Fall">Its fall from the top of the air.</param>
/// <param name="BurnedThroughAltitudeM">Where ablation had taken its whole casing (NaN: it never did).</param>
public sealed record MissileEntryOutcome(AtmosphericEntry Fall, MissileCasing Casing, double BurnedThroughAltitudeM)
{
    public bool BurnedThrough => !double.IsNaN(BurnedThroughAltitudeM);
    /// <summary>The casing held to the ground: the missile arrives whole, its warhead with it.</summary>
    public bool Survives => !Fall.BrokeUp && !BurnedThrough;
    /// <summary>Where it came apart, metres up (0 when it survives): the higher of the breakup and the burn-through.</summary>
    public double FailAltitudeM => Survives ? 0 : Math.Max(Fall.BrokeUp ? Fall.BreakupAltitudeM : 0, BurnedThrough ? BurnedThroughAltitudeM : 0);
    /// <summary>Its speed where it failed, or at the ground.</summary>
    public double FailSpeedMs => Survives ? Fall.EndSpeedMs : Fall.Samples.First(s => s.AltitudeM <= FailAltitudeM).SpeedMs;
    /// <summary>Share of the warhead that reaches the ground: all of it when the casing holds, else none (it goes off, or burns, where the casing fails).</summary>
    public double WarheadShareAtGround => Survives ? 1 : 0;
}

/// <summary>
/// A missile coming down through a body's air (docs/plans/colony-impact.md §4.5). It is the <see cref="AtmosphericEntry"/> of the rocks,
/// with the missile's own numbers. Everything that describes the missile comes from the mod data (<see cref="CasingOf"/>):
/// <list type="bullet">
/// <item>Its front is its body's diameter, nose first (drag coefficient <see cref="DragCoefficient"/>; verify), with its real mass.</item>
/// <item>It breaks up when the ram pressure ρv² on its nose passes what its casing carries end on. That is a thin-walled tube:
/// the axial stress is p·d/(4t), so the limit is 4·σ·t/d. σ is the casing PartMat's tensile strength and t/d its shell zone's
/// thickness (verify).</item>
/// <item>It ablates with the casing PartMat's ablation heat. When the mass ablated reaches the casing's mass, the casing has
/// burned through.</item>
/// <item>Its motor burns the fuel it has left on the way down: against its path when it is braking onto the ground (<c>retro</c>, a
/// missile at a colony; it has spent what it could on its retro burn before the air), else along it.</item>
/// </list>
/// Where the casing fails, by breakup or burn-through, the warhead goes off in the air at that height (Pulsar's choice). A
/// missile whose casing holds reaches the ground at the slowed speed, warhead whole.
/// </summary>
public static class MissileEntry
{
    /// <summary>A slender body flying nose first at hypersonic speed (verify; a rock's is 2).</summary>
    public const double DragCoefficient = 0.5;
    /// <summary>Wall over diameter when no component has a shell zone (Pulsar's choice).</summary>
    public const double DefaultWallToDiameter = 0.02;

    /// <summary>The casing of a missile made of <paramref name="components"/>, from their shapes in <paramref name="data"/>.</summary>
    public static MissileCasing CasingOf(IEnumerable<(ComponentDesign design, int count)> components, ModDataStore? data)
    {
        var byMaterial = new Dictionary<string, double>();
        double casing = 0, wall = 0, warhead = 0;
        foreach (var (component, count) in components)
        {
            foreach (var atb in component.AttributesByType.Values)
                if (atb is OrdnancePayloadAtb payload)
                    warhead += payload.Mass * count;
            var shape = ShipDesignLayout.ShapeOf(component, data);
            var shells = shape.Zones.Where(z => z.Op == ZoneOp.Shell).ToList();
            if (shells.Count == 0)
                continue;
            wall = Math.Max(wall, shells.Max(z => z.Thickness));
            double costSum = component.ResourceCosts.Values.Sum();
            if (!(costSum > 0))
                continue;
            foreach (var (resource, cost) in component.ResourceCosts)
            {
                double all = shape.Zones.Sum(z => z.Resources.TryGetValue(resource, out var share) ? share : 0);
                double inShells = shells.Sum(z => z.Resources.TryGetValue(resource, out var share) ? share : 0);
                if (!(all > 0) || !(inShells > 0))
                    continue;
                double kg = component.MassPerUnit * count * cost / costSum * inShells / all;
                casing += kg;
                string? partMat = data == null ? null : data.ParticleMaterials.ContainsKey(resource) ? resource : MaterialTable.PartMatIdOf(data, resource);
                if (partMat != null)
                    byMaterial[partMat] = byMaterial.GetValueOrDefault(partMat) + kg;
            }
        }
        string? material = byMaterial.Count > 0 ? byMaterial.OrderByDescending(kv => kv.Value).First().Key : null;
        return new MissileCasing(material, wall > 0 ? wall : DefaultWallToDiameter, casing, warhead);
    }

    /// <summary>
    /// The casing of a missile of <paramref name="design"/>: its parts' shells (<see cref="CasingOf(IEnumerable{ValueTuple{ComponentDesign,int}},ModDataStore)"/>)
    /// under its armour skin (<see cref="OrdnanceDesign.Armor"/>), when it has one. The skin is the outside, so it is what the air
    /// meets: its PartMat is the casing's material (its strength and its ablation heat), its thickness over the body's diameter is
    /// added to the shells' wall, and its mass to the casing's (the air must ablate the skin and the shells to burn through).
    /// </summary>
    public static MissileCasing CasingOf(OrdnanceDesign design, ModDataStore? data)
    {
        var casing = CasingOf(design.Components, data);
        if (!(design.ArmorThickness_m > 0) || data == null)
            return casing;
        string resource = design.Armor.type.ResourceID;
        string? partMat = data.ParticleMaterials.ContainsKey(resource) ? resource : MaterialTable.PartMatIdOf(data, resource);
        double inner = Math.Max(design.Body.Diameter_m, 1e-3);
        return casing with
        {
            PartMat = partMat ?? casing.PartMat,
            WallToDiameter = casing.WallToDiameter + design.ArmorThickness_m / inner,
            CasingKg = casing.CasingKg + design.ArmorMass_kg,
        };
    }

    /// <summary>
    /// The missile as an <see cref="EntryRock"/>: its diameter, a density that gives a sphere of that diameter its mass (so drag and the
    /// pancake see its real ballistic coefficient), the casing's end-on strength 4·σ·t/d, and the casing's ablation heat.
    /// </summary>
    public static EntryRock BodyOf(MissileCasing casing, ModDataStore? data, double diameterM, double massKg)
    {
        double d = Math.Max(diameterM, 0.01);
        double density = massKg / (Math.PI / 6 * d * d * d);
        var mat = casing.PartMat != null && data != null && data.ParticleMaterials.TryGetValue(casing.PartMat, out var m) ? m : null;
        double sigma = mat == null ? 400e6 : mat.TensileStrength > 0 ? mat.TensileStrength * 1e6 : mat.YieldStrength;
        double q = mat == null ? 8e6 : EntryRock.FromPartMat(casing.PartMat!, mat, d, density).AblationHeatJPerKg;
        return new EntryRock(casing.PartMat ?? "steel", d, density, 4 * sigma * casing.WallToDiameter, q) { DragCoefficient = DragCoefficient };
    }

    /// <summary>
    /// A missile of <paramref name="components"/> (<paramref name="diameterM"/> across, <paramref name="massKg"/> now, with
    /// <paramref name="fuelKg"/> left for a motor of <paramref name="thrustN"/> and <paramref name="exhaustMs"/>) entering
    /// <paramref name="air"/> at <paramref name="speedMs"/>, <paramref name="angleDeg"/> above the horizontal.
    /// </summary>
    /// <param name="casing">The casing, when the caller has it (an armoured design's, <see cref="CasingOf(OrdnanceDesign,ModDataStore)"/>); null: from the components.</param>
    /// <param name="retro">The motor brakes (burns against the path) instead of pushing on.</param>
    /// <param name="holdMs">The motor holds this speed (<see cref="EntryThrust.HoldMs"/>); NaN: full thrust.</param>
    public static MissileEntryOutcome Run(EntryAir air, IEnumerable<(ComponentDesign design, int count)> components, ModDataStore? data, double diameterM,
        double massKg, double fuelKg, double thrustN, double exhaustMs, double speedMs, double angleDeg, MissileCasing? casing = null, bool retro = false,
        double holdMs = double.NaN)
    {
        casing ??= CasingOf(components, data);
        var body = BodyOf(casing, data, diameterM, massKg);
        var thrust = fuelKg > 0 && thrustN > 0 && exhaustMs > 0 ? new EntryThrust(thrustN, fuelKg, exhaustMs) { Retro = retro, HoldMs = holdMs } : null;
        var fall = AtmosphericEntry.Run(air, body, speedMs, angleDeg, massKg, thrust);
        double burned = double.NaN;
        if (casing.CasingKg > 0)
            foreach (var s in fall.Samples)
                if (s.AblatedKg >= casing.CasingKg)
                {
                    burned = s.AltitudeM;
                    break;
                }
        return new MissileEntryOutcome(fall, casing, burned);
    }

    /// <summary><see cref="Run"/> for a missile of <paramref name="design"/> with full tanks less <paramref name="fuelUsedKg"/>.</summary>
    public static MissileEntryOutcome Run(EntryAir air, OrdnanceDesign design, ModDataStore? data, double fuelUsedKg, double speedMs, double angleDeg)
    {
        double fuel = Math.Max(0, design.WetMass - design.DryMass - fuelUsedKg);
        return Run(air, design.Components, data, design.BodyDiameter_m, design.DryMass + fuel, fuel, design.ExaustVelocity * design.BurnRate,
            design.ExaustVelocity, speedMs, angleDeg, CasingOf(design, data));
    }
}
