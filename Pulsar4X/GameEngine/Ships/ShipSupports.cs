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
/// <see cref="ShipSupports.MinLengthM"/> long), across the width both parts share. A <paramref name="Radial"/> support's: from the
/// part's inboard edge in to what it rests on, along the length both share.</param>
/// <param name="StrutAreaM2">The cross-section of one strut, m².</param>
/// <param name="MassKg">All four struts.</param>
/// <param name="LoadKg">The mass it holds at the design load: the fore part and its share of everything fore of it.</param>
/// <param name="Radial">Designer-fixes item 1: the struts run across the ship, in toward the centreline (a part on the hull's side:
/// <see cref="ForeSlotId"/> is the part held, <see cref="AftSlotId"/> the part inboard of it it rests on, or null for the keel), not
/// along it.</param>
public sealed record SupportStrut(string Id, string ForeSlotId, string? AftSlotId, RectM PlanRect, double StrutAreaM2, double MassKg, double LoadKg,
    bool Radial = false)
{
    /// <summary>One strut's diameter, m.</summary>
    public double StrutDiameterM => 2 * Math.Sqrt(StrutAreaM2 / Math.PI);

    /// <summary>One strut's length, m: the plan rect along the ship, or across it when <see cref="Radial"/>.</summary>
    public double LengthM => Radial ? PlanRect.Width : PlanRect.Length;
}

/// <summary>
/// The structural supports of a laid-out design, worked out from its layout: every part not mounted on another part rests on the
/// nearest part aft of it whose width it shares (or the nearest aft of it, <see cref="FarGapM"/> nearer), through four struts across
/// the gap; a part inside the armour never rests on one outside it. A part through the armour on the hull's side (a turret, a
/// launcher), or outside the armour to one side of the centreline (a solar panel: <see cref="IsRadial"/>), instead rests on the nearest part
/// inboard of it whose length it shares, or on the keel (the centreline), through four struts running in toward the centreline. A strut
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

    /// <summary>
    /// Designer-fixes item 1: whether <paramref name="slot"/> is held by struts running in toward the centreline: a part through the
    /// armour (<see cref="SlotSide.Straddle"/>) on the hull's port or starboard side (<see cref="LayoutRules.FaceOf"/>), or
    /// (designer-fixes-1218 item 4) a part outside the armour on its port or starboard face (<see cref="LayoutRules.OutwardFace"/>:
    /// a solar panel, also one beside a narrow nose). A part through or outside the armour at the bow or stern (an engine, a
    /// sensor on the nose) is held along the ship. A solar panel on the hull's spine is neither: its own gimbal holds it.
    /// </summary>
    public static bool IsRadial(SlotPlacement slot, Polygon2 outline)
        => !slot.OnSpine
           && (slot.Side == SlotSide.Straddle && LayoutRules.FaceOf(slot.RectM, outline) is LayoutFace.Port or LayoutFace.Starboard
               || slot.Side == SlotSide.Outside && LayoutRules.OutwardFace(slot.RectM, outline) is LayoutFace.Port or LayoutFace.Starboard);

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
    /// the share its width is of the widest row's. A part on the hull's side (<see cref="IsRadial"/>) has one running in to the
    /// nearest other part inboard of it that shares some of its length, or to the centreline; its load is its own mass, and no other
    /// part rests on it. <paramref name="massOf"/> gives a slot's mass, kg.
    /// </summary>
    public static List<SupportStrut> For(ShipLayout layout, Func<string, double> massOf, double densityKgM3, double yieldPa, double youngsPa)
    {
        var supports = new List<SupportStrut>();
        // Designer-fixes-1218 item 4: the parts outside the armour are held too (they used to be left out, so a solar panel or a
        // sensor on the nose had no support); a part mounted on another part is held by that part.
        // Job solar-mounts-layout-1219: a solar panel on the hull's spine stands on its own gimbal at its root, not on struts.
        var all = layout.Slots.Where(s => s.MountedOnSlotId == null && !s.OnSpine)
            .OrderByDescending(s => s.RectM.Centre.X).ThenBy(s => s.SlotId, StringComparer.Ordinal).ToList();
        if (all.Count < 2)
            return supports;
        const double Tolerance = 1e-6;
        var radial = all.Where(s => IsRadial(s, layout.ArmorOutlineM)).ToList();
        foreach (var part in radial)
        {
            // In toward the centreline: from the part's inboard edge to the outboard edge of the nearest part between it and the
            // centreline that shares some of its length, or to the centreline.
            var r = part.RectM;
            int outward = r.Centre.Y >= 0 ? 1 : -1;
            double inboardEdge = outward > 0 ? r.MinY : r.MaxY;
            // Job solar-panels-1219: only a part reaching this side of the centreline; a mirrored panel across it (a pair on a
            // narrow nose) is not between this one and the keel.
            var inboard = all.Where(o => o != part && Math.Min(o.RectM.MaxX, r.MaxX) - Math.Max(o.RectM.MinX, r.MinX) > Tolerance
                    && (outward > 0 ? o.RectM.MaxY <= inboardEdge + Tolerance && o.RectM.MaxY > Tolerance
                                    : o.RectM.MinY >= inboardEdge - Tolerance && o.RectM.MinY < -Tolerance))
                .OrderBy(o => Math.Abs(inboardEdge - (outward > 0 ? o.RectM.MaxY : o.RectM.MinY))).ThenBy(o => o.SlotId, StringComparer.Ordinal)
                .FirstOrDefault();
            double reach = inboard == null ? 0 : outward > 0 ? inboard.RectM.MaxY : inboard.RectM.MinY;
            double minX = inboard == null ? r.MinX : Math.Max(inboard.RectM.MinX, r.MinX);
            double maxX = inboard == null ? r.MaxX : Math.Min(inboard.RectM.MaxX, r.MaxX);
            double length = Math.Max(MinLengthM, Math.Abs(inboardEdge - reach));
            var plan = new RectM(new Vec2((minX + maxX) / 2, inboardEdge - outward * length / 2), maxX - minX, length);
            var (area, mass) = Sized(massOf(part.SlotId), length, densityKgM3, yieldPa, youngsPa);
            supports.Add(new SupportStrut(SlotPrefix + supports.Count, part.SlotId, inboard?.SlotId, plan, area, mass, massOf(part.SlotId), Radial: true));
        }
        var held = all.Except(radial).ToList();
        if (held.Count < 2)
            return supports;
        double beam = Math.Max(1e-9, held.Max(s => s.RectM.Width));
        foreach (var part in held)
        {
            var r = part.RectM;
            // A part outside the armour holds up nothing inside it (an aft sensor past the engines is no floor for them).
            var aft = held.Where(o => o != part && o.RectM.MaxX <= r.MinX + Tolerance && (o.Side != SlotSide.Outside || part.Side == SlotSide.Outside))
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
            var (area, mass) = Sized(load, length, densityKgM3, yieldPa, youngsPa);
            supports.Add(new SupportStrut(SlotPrefix + supports.Count, part.SlotId, below.SlotId, plan, area, mass, load));
        }
        return supports;
    }

    /// <summary>One strut's cross-section (m²) and the four struts' mass (kg), holding <paramref name="loadKg"/> over <paramref name="lengthM"/>.</summary>
    static (double Area, double Mass) Sized(double loadKg, double lengthM, double densityKgM3, double yieldPa, double youngsPa)
    {
        double force = loadKg * StandardGravity * DesignLoadG * SafetyFactor / StrutsPerSupport;
        // Euler buckling of a pinned rod: F = π² E I / L², I = π d⁴ / 64.
        double bucklingD = Math.Pow(64 * force * lengthM * lengthM / (Math.Pow(Math.PI, 3) * Math.Max(youngsPa, 1)), 0.25);
        double d = Math.Max(MinStrutDiameterM, bucklingD);
        double area = Math.Max(force / Math.Max(yieldPa, 1), Math.PI * d * d / 4);
        return (area, area * lengthM * StrutsPerSupport * densityKgM3);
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
                masses[ShipFactory.SlotIdFor(design.Components, row, n)] = Math.Max(0, component.MassPerUnit);
        }
        return For(layout, slot => masses.TryGetValue(slot, out var m) ? m : 0, density, yield, youngs);
    }
}
