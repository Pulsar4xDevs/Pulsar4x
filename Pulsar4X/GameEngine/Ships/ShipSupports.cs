using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Factions;
using Pulsar4X.Storage;

namespace Pulsar4X.Ships;

/// <summary>
/// One structural support: four struts across the gap between a part and the part it rests on aft of it (job designer-3d item 7).
/// </summary>
/// <param name="Id">The support's slot id in the damage scene ("support.&lt;n&gt;").</param>
/// <param name="ForeSlotId">The part it holds up (fore of the gap).</param>
/// <param name="AftSlotId">The part it stands on (aft of the gap).</param>
/// <param name="PlanRect">The gap it spans in the plan: from the aft part's fore edge to the fore part's aft edge (at least
/// <see cref="ShipSupports.MinLengthM"/> long), across the width both parts share.</param>
/// <param name="StrutAreaM2">The cross-section of one strut, m².</param>
/// <param name="MassKg">All four struts.</param>
/// <param name="LoadKg">The mass it holds at the design load: the fore part and its share of everything fore of it.</param>
public sealed record SupportStrut(string Id, string ForeSlotId, string AftSlotId, RectM PlanRect, double StrutAreaM2, double MassKg, double LoadKg)
{
    /// <summary>One strut's diameter, m.</summary>
    public double StrutDiameterM => 2 * Math.Sqrt(StrutAreaM2 / Math.PI);
}

/// <summary>
/// The structural supports of a laid-out design, worked out from its layout: every part inside the hull or through the armour (not
/// the parts outside it) rests on the nearest such part aft of it whose width it shares (or the nearest aft of it, <see cref="FarGapM"/> nearer), through four struts across the gap. A strut
/// set is sized to hold its load at <see cref="DesignLoadG"/> with a <see cref="SafetyFactor"/>: each strut, a solid rod, neither
/// yields (the material's yield strength) nor buckles (Euler, pinned ends: the material's Young's modulus), and is never thinner than
/// <see cref="MinStrutDiameterM"/>; its mass is its volume at the material's density. The material is an armour
/// material (<see cref="ShipDesign.SupportMaterialId"/>; aluminium by default): its PartMat gives the density and yield.
/// </summary>
public static class ShipSupports
{
    /// <summary>Slot id prefix of the supports in the damage scene; their health is kept with the armour plates'.</summary>
    public const string SlotPrefix = "support.";

    /// <summary>The acceleration a support holds its load at, in g (verify: a hard-burning warship is about 1 to 3 g).</summary>
    public const double DesignLoadG = 3;

    /// <summary>Margin on the material's yield strength.</summary>
    public const double SafetyFactor = 2;

    /// <summary>A gap shorter than this (parts touching) still gets struts this long: brackets.</summary>
    public const double MinLengthM = 0.1;

    /// <summary>
    /// A part rests on the nearest part aft of it in its own width unless the nearest part aft of it at all is more than this nearer
    /// (m); then on that one.
    /// </summary>
    public const double FarGapM = 2.0;

    /// <summary>The thinnest strut, m.</summary>
    public const double MinStrutDiameterM = 0.02;

    /// <summary>Struts in one support.</summary>
    public const int StrutsPerSupport = 4;

    /// <summary>The support material a design uses when it names none, or one the faction lacks.</summary>
    public const string DefaultMaterialId = "aluminium-armor";

    const double StandardGravity = 9.80665;

    /// <summary>Yield strength used when the material has no PartMat (Pa): a plain structural aluminium (verify).</summary>
    const double FallbackYieldPa = 2.0e8;

    /// <summary>Young's modulus used when the material has no PartMat (Pa): aluminium's (verify).</summary>
    const double FallbackYoungsPa = 7.0e10;

    public static bool IsSupportSlot(string slotId) => slotId.StartsWith(SlotPrefix, StringComparison.Ordinal);

    /// <summary>The design's support material: its own, else <see cref="DefaultMaterialId"/>, else the faction's first armour; null with none.</summary>
    public static ArmorBlueprint? MaterialOf(ShipDesign design, FactionDataStore? data)
    {
        if (data == null)
            return null;
        if (design.SupportMaterialId != null && data.Armor.TryGetValue(design.SupportMaterialId, out var own))
            return own;
        if (data.Armor.TryGetValue(DefaultMaterialId, out var aluminium))
            return aluminium;
        return data.Armor.Values.OrderBy(a => a.UniqueID, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>The material's density (kg/m³), yield strength and Young's modulus (Pa): its PartMat's, as armour's (<see cref="ShipDesign.ArmorDensity"/>).</summary>
    public static (double Density, double YieldPa, double YoungsPa) Properties(ArmorBlueprint material, CargoDefinitionsLibrary cargo, ModDataStore? data)
    {
        double density = ShipDesign.ArmorDensity(material, cargo, data);
        double yield = FallbackYieldPa, youngs = FallbackYoungsPa;
        if (data != null)
        {
            string? partMatId = !string.IsNullOrEmpty(material.PartMatUniqueID) ? material.PartMatUniqueID : MaterialTable.PartMatIdOf(data, material.ResourceID);
            if (partMatId != null && data.ParticleMaterials.TryGetValue(partMatId, out var partMat))
            {
                if (partMat.YieldStrength > 0)
                    yield = partMat.YieldStrength;
                if (partMat.YoungsModulus > 0)
                    youngs = partMat.YoungsModulus;
            }
        }
        return (density, yield, youngs);
    }

    /// <summary>
    /// The supports of <paramref name="layout"/>: for each part inside the hull or through the armour, fore to aft, one to the nearest
    /// such part aft of it that shares some of its width (or the nearest aft of it at all, when that is <see cref="FarGapM"/> nearer). Its load is the part's mass plus, of the mass of the parts wholly fore of it,
    /// the share its width is of the widest row's. <paramref name="massOf"/> gives a slot's mass, kg.
    /// </summary>
    public static List<SupportStrut> For(ShipLayout layout, Func<string, double> massOf, double densityKgM3, double yieldPa, double youngsPa)
    {
        var supports = new List<SupportStrut>();
        var held = layout.Slots.Where(s => s.Side != SlotSide.Outside && s.MountedOnSlotId == null)
            .OrderByDescending(s => s.RectM.Centre.X).ThenBy(s => s.SlotId, StringComparer.Ordinal).ToList();
        if (held.Count < 2)
            return supports;
        double beam = Math.Max(1e-9, held.Max(s => s.RectM.Width));
        const double Tolerance = 1e-6;
        foreach (var part in held)
        {
            var r = part.RectM;
            var aft = held.Where(o => o != part && o.RectM.MaxX <= r.MinX + Tolerance)
                .OrderByDescending(o => o.RectM.MaxX).ThenBy(o => Math.Abs(o.RectM.Centre.Y - r.Centre.Y)).ThenBy(o => o.SlotId, StringComparer.Ordinal)
                .ToList();
            var below = aft.FirstOrDefault(o => Math.Min(o.RectM.MaxY, r.MaxY) - Math.Max(o.RectM.MinY, r.MinY) > Tolerance);
            // Job component-shapes: parts keep their own width, so a narrow part off the centreline may have no part aft of it in its
            // own width for a long way. It then rests on the nearest part aft of it (struts along the ship at its own width) when
            // that is more than FarGapM nearer.
            var nearest = aft.FirstOrDefault();
            if (nearest != null && (below == null || nearest.RectM.MaxX - below.RectM.MaxX > FarGapM))
                below = nearest;
            if (below == null)
                continue;
            double fore = held.Where(o => o != part && o.RectM.MinX >= r.MaxX - Tolerance).Sum(o => massOf(o.SlotId));
            double load = massOf(part.SlotId) + fore * Math.Min(1, r.Width / beam);
            double minY = Math.Max(below.RectM.MinY, r.MinY), maxY = Math.Min(below.RectM.MaxY, r.MaxY);
            if (maxY - minY <= Tolerance)
                (minY, maxY) = (r.MinY, r.MaxY);
            double length = Math.Max(MinLengthM, r.MinX - below.RectM.MaxX);
            double centreX = (r.MinX + below.RectM.MaxX) / 2;
            var plan = new RectM(new Vec2(centreX, (minY + maxY) / 2), length, maxY - minY);
            double force = load * StandardGravity * DesignLoadG * SafetyFactor / StrutsPerSupport;
            // Euler buckling of a pinned rod: F = π² E I / L², I = π d⁴ / 64.
            double bucklingD = Math.Pow(64 * force * length * length / (Math.Pow(Math.PI, 3) * Math.Max(youngsPa, 1)), 0.25);
            double d = Math.Max(MinStrutDiameterM, bucklingD);
            double area = Math.Max(force / Math.Max(yieldPa, 1), Math.PI * d * d / 4);
            double mass = area * length * StrutsPerSupport * densityKgM3;
            supports.Add(new SupportStrut(SlotPrefix + supports.Count, part.SlotId, below.SlotId, plan, area, mass, load));
        }
        return supports;
    }

    /// <summary>
    /// The supports of a design laid out as <paramref name="layout"/>, with its support material, each part at its design mass (a lost
    /// part's support stays as it was built); empty with no layout, no material or no data.
    /// </summary>
    public static List<SupportStrut> Of(ShipDesign design, ShipLayout? layout, FactionDataStore? factionData, ModDataStore? data)
    {
        var material = MaterialOf(design, factionData);
        if (layout == null || material == null || factionData == null)
            return new List<SupportStrut>();
        var (density, yield, youngs) = Properties(material, factionData.CargoGoods, data);
        var masses = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int row = 0; row < design.Components.Count; row++)
        {
            var (component, count) = design.Components[row];
            for (int n = 0; n < count; n++)
                masses[ShipFactory.SlotIdFor(row, n, component)] = Math.Max(0, component.MassPerUnit);
        }
        return For(layout, slot => masses.TryGetValue(slot, out var m) ? m : 0, density, yield, youngs);
    }
}
