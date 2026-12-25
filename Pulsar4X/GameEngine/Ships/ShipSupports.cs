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
/// <param name="Hub">Ship designer 1222b: the central hub of a radial ring (three or more of one part round the ship's axis at one
/// station) with nothing in its middle: struts along the ship on the ring's axis, from the ring's station to the part fore of it
/// (<see cref="ForeSlotId"/>; a ring member when nothing is fore of it). The ring's <see cref="Spoke"/>s branch off it.</param>
/// <param name="Spoke">Ship designer 1222b: a spoke of a radial ring, from its hub or the central part tucked in its middle
/// (<see cref="AftSlotId"/>) out to one member (<see cref="ForeSlotId"/>), in the ring's section (Y, Z): <see cref="Radial"/> too.</param>
public sealed record SupportStrut(string Id, string ForeSlotId, string? AftSlotId, RectM PlanRect, double StrutAreaM2, double MassKg, double LoadKg,
    bool Radial = false, bool Hub = false, SpokeLine? Spoke = null)
{
    /// <summary>One strut's diameter, m.</summary>
    public double StrutDiameterM => 2 * Math.Sqrt(StrutAreaM2 / Math.PI);

    /// <summary>One strut's length, m: the plan rect along the ship, or across it when <see cref="Radial"/>; a spoke's from its hub to its member.</summary>
    public double LengthM => Spoke is { } spoke ? spoke.LengthM : Radial ? PlanRect.Width : PlanRect.Length;
}

/// <summary>A ring spoke's line in the ring's section: from (<paramref name="FromY"/>, <paramref name="FromZ"/>) at the hub or central
/// part to (<paramref name="ToY"/>, <paramref name="ToZ"/>) at the member's inner edge, metres.</summary>
public readonly record struct SpokeLine(double FromY, double FromZ, double ToY, double ToZ)
{
    public double LengthM => Math.Max(ShipSupports.MinLengthM, Math.Sqrt((ToY - FromY) * (ToY - FromY) + (ToZ - FromZ) * (ToZ - FromZ)));
}

/// <summary>
/// The structural supports of a laid-out design, worked out from its layout: every part not mounted on another part rests on the
/// nearest part aft of it whose width it shares (or the nearest aft of it, <see cref="FarGapM"/> nearer), through four struts across
/// the gap; a part inside the armour never rests on one outside it. A part through the armour on the hull's side (a turret, a
/// launcher), or outside the armour to one side of the centreline (a solar panel: <see cref="IsRadial"/>), instead rests on the nearest part
/// inboard of it whose length it shares, or on the keel (the centreline), through four struts running in toward the centreline. So does
/// (ship designer 1224) a part inside the armour, off the centreline, with no part near aft of it in its own width (<see cref="Flanks"/>:
/// one of a pair beside a long gun). A part nothing rests on, with none aft of it to rest on (the second of two engines at the stern),
/// is held to the nearest part fore of it. A strut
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

    /// <summary>
    /// Ship designer 1224: whether <paramref name="slot"/>, inside the armour and wholly off the centreline, stands beside a part nearer
    /// the centreline among <paramref name="all"/> with none aft of it in its own width, or none but one more than <see cref="FarGapM"/>
    /// further off (one of two crew quarters either side of a long gun): it is held to the part beside it.
    /// </summary>
    static bool Flanks(SlotPlacement slot, IReadOnlyList<SlotPlacement> all)
    {
        const double Tolerance = 1e-6;
        var r = slot.RectM;
        if (slot.Side != SlotSide.Inside || r.MinY < -Tolerance && r.MaxY > Tolerance)
            return false;
        bool Off(SlotPlacement o) => o == slot || o.Side == SlotSide.Outside;
        bool port = r.Centre.Y >= 0;
        double aft = all.Where(o => !Off(o) && o.RectM.MaxX <= r.MinX + Tolerance && Math.Min(o.RectM.MaxY, r.MaxY) - Math.Max(o.RectM.MinY, r.MinY) > Tolerance)
            .Select(o => r.MinX - o.RectM.MaxX).DefaultIfEmpty(double.PositiveInfinity).Min();
        double beside = all.Where(o => !Off(o) && o.ComponentDesignId != slot.ComponentDesignId && o.SharesHeightWith(slot)
                                       && Math.Min(o.RectM.MaxX, r.MaxX) - Math.Max(o.RectM.MinX, r.MinX) > Tolerance
                                       && (port ? o.RectM.MaxY <= r.MinY + Tolerance : o.RectM.MinY >= r.MaxY - Tolerance))
            .Select(o => port ? r.MinY - o.RectM.MaxY : o.RectM.MinY - r.MaxY).DefaultIfEmpty(double.PositiveInfinity).Min();
        return beside + FarGapM < aft;
    }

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
        // Ship designer 1222b: a radial ring (an engine ring, a ring of radial tanks) is held as one: spokes from a hub on its axis,
        // or from the part tucked in its middle, out to every member, instead of one strut to one member.
        var rings = RingsOf(all);
        var ringOf = new Dictionary<string, RadialRing>(StringComparer.Ordinal);
        foreach (var ring in rings)
            foreach (var member in ring.Members)
                ringOf[member.SlotId] = ring;
        var hubs = new Dictionary<RadialRing, string>();
        var radial = all.Where(s => !ringOf.ContainsKey(s.SlotId) && (IsRadial(s, layout.ArmorOutlineM) || Flanks(s, all))).ToList();
        foreach (var part in radial)
        {
            // In toward the centreline: from the part's inboard edge to the outboard edge of the nearest part between it and the
            // centreline that shares some of its length, or to the centreline.
            var r = part.RectM;
            int outward = r.Centre.Y >= 0 ? 1 : -1;
            double inboardEdge = outward > 0 ? r.MinY : r.MaxY;
            // Job solar-panels-1219: only a part reaching this side of the centreline; a mirrored panel across it (a pair on a
            // narrow nose) is not between this one and the keel.
            // Ship designer 1224: at its own height where one is (a nacelle beside a stack of decks); a part above or below it is no
            // footing while another stands level with it.
            var inboard = all.Where(o => o != part && Math.Min(o.RectM.MaxX, r.MaxX) - Math.Max(o.RectM.MinX, r.MinX) > Tolerance
                    && (outward > 0 ? o.RectM.MaxY <= inboardEdge + Tolerance && o.RectM.MaxY > Tolerance
                                    : o.RectM.MinY >= inboardEdge - Tolerance && o.RectM.MinY < -Tolerance))
                .OrderBy(o => o.SharesHeightWith(part) ? 0 : 1)
                .ThenBy(o => Math.Abs(inboardEdge - (outward > 0 ? o.RectM.MaxY : o.RectM.MinY))).ThenBy(o => o.SlotId, StringComparer.Ordinal)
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
        {
            AddSpokes();
            return supports;
        }
        double beam = Math.Max(1e-9, held.Max(s => s.RectM.Width));
        foreach (var part in held)
        {
            var r = part.RectM;
            // A ring's members are held by its spokes (below).
            if (ringOf.ContainsKey(part.SlotId))
                continue;
            // A part outside the armour holds up nothing inside it (an aft sensor past the engines is no floor for them). A ring with
            // a part in its middle is held through that part, so the part fore of it rests on that one, not on a member.
            var aft = held.Where(o => o != part && o.RectM.MaxX <= r.MinX + Tolerance && (o.Side != SlotSide.Outside || part.Side == SlotSide.Outside)
                                      && !(ringOf.TryGetValue(o.SlotId, out var oRing) && oRing.Central != null))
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
            if (ringOf.TryGetValue(below.SlotId, out var onRing))
            {
                // An empty-centred ring: the part rests on the ring's hub on its axis (the first such support is the hub), not on one
                // member, so the ring is not held lopsided.
                double hubWidth = HubWidth(onRing, r.Width);
                double hubLength = Math.Max(MinLengthM, r.MinX - onRing.CentreX);
                var hubPlan = new RectM(new Vec2((r.MinX + onRing.CentreX) / 2, onRing.AxisY), hubLength, hubWidth);
                var (hubArea, hubMass) = Sized(load, hubLength, densityKgM3, yieldPa, youngsPa);
                string id = SlotPrefix + supports.Count;
                bool first = !hubs.TryGetValue(onRing, out var hubId);
                if (first)
                    hubs[onRing] = id;
                supports.Add(new SupportStrut(id, part.SlotId, first ? null : hubId, hubPlan, hubArea, hubMass, load, Hub: first));
                continue;
            }
            double minY = Math.Max(below.RectM.MinY, r.MinY), maxY = Math.Min(below.RectM.MaxY, r.MaxY);
            if (maxY - minY <= Tolerance)
                (minY, maxY) = (r.MinY, r.MaxY);
            double length = Math.Max(MinLengthM, r.MinX - below.RectM.MaxX);
            double centreX = (r.MinX + below.RectM.MaxX) / 2;
            var plan = new RectM(new Vec2(centreX, (minY + maxY) / 2), length, maxY - minY);
            var (area, mass) = Sized(load, length, densityKgM3, yieldPa, youngsPa);
            supports.Add(new SupportStrut(SlotPrefix + supports.Count, part.SlotId, below.SlotId, plan, area, mass, load));
        }
        // Ship designer 1224: the aft-most part's neighbour (the second of two engines, where the tank rests on the first) hangs from the
        // nearest part fore of it, so none is left loose.
        foreach (var part in held.Where(p => !ringOf.ContainsKey(p.SlotId)))
        {
            if (supports.Any(s => s.ForeSlotId == part.SlotId || s.AftSlotId == part.SlotId))
                continue;
            var r = part.RectM;
            double Shared(SlotPlacement o) => Math.Min(o.RectM.MaxY, r.MaxY) - Math.Max(o.RectM.MinY, r.MinY);
            var fore = held.Where(o => o != part && o.Side != SlotSide.Outside && !ringOf.ContainsKey(o.SlotId) && o.RectM.MinX >= r.MaxX - Tolerance)
                .OrderBy(o => Shared(o) > Tolerance ? 0 : 1).ThenBy(o => o.RectM.MinX).ThenBy(o => o.SlotId, StringComparer.Ordinal).FirstOrDefault();
            if (fore == null)
                continue;
            double length = Math.Max(MinLengthM, fore.RectM.MinX - r.MaxX);
            var (minY, maxY) = Shared(fore) > Tolerance ? (Math.Max(fore.RectM.MinY, r.MinY), Math.Min(fore.RectM.MaxY, r.MaxY)) : (r.MinY, r.MaxY);
            var plan = new RectM(new Vec2((fore.RectM.MinX + r.MaxX) / 2, (minY + maxY) / 2), length, maxY - minY);
            var (area, mass) = Sized(massOf(part.SlotId), length, densityKgM3, yieldPa, youngsPa);
            supports.Add(new SupportStrut(SlotPrefix + supports.Count, fore.SlotId, part.SlotId, plan, area, mass, massOf(part.SlotId)));
        }
        AddSpokes();
        return supports;

        // Each ring's spokes: from the part in its middle, or its hub on its axis (a hub of its own, at its station, when nothing
        // fore of it rests on it), out to the inner edge of every member.
        void AddSpokes()
        {
            foreach (var ring in rings)
            {
                string anchor;
                double hubRadius = 0, centralHalfW = 0, centralHalfH = 0;
                if (ring.Central is { } central)
                {
                    anchor = central.SlotId;
                    centralHalfW = central.RectM.Width / 2;
                    centralHalfH = (central.HeightM > 0 ? central.HeightM : central.RectM.Width) / 2;
                }
                else
                {
                    if (!hubs.TryGetValue(ring, out var hubId))
                    {
                        double minX = ring.Members.Min(m => m.RectM.MinX), maxX = ring.Members.Max(m => m.RectM.MaxX);
                        double ringLoad = ring.Members.Sum(m => massOf(m.SlotId));
                        var plan = new RectM(new Vec2((minX + maxX) / 2, ring.AxisY), Math.Max(MinLengthM, maxX - minX), HubWidth(ring, double.PositiveInfinity));
                        var (area, mass) = Sized(ringLoad, plan.Length, densityKgM3, yieldPa, youngsPa);
                        hubId = SlotPrefix + supports.Count;
                        hubs[ring] = hubId;
                        supports.Add(new SupportStrut(hubId, ring.Members[0].SlotId, null, plan, area, mass, ringLoad, Hub: true));
                    }
                    anchor = hubId;
                    hubRadius = HubWidth(ring, double.PositiveInfinity) / 2;
                }
                foreach (var member in ring.Members)
                {
                    double dy = member.RectM.Centre.Y - ring.AxisY, dz = member.ZM - ring.AxisZ;
                    double dist = Math.Sqrt(dy * dy + dz * dz);
                    if (dist < Tolerance)
                        continue;
                    double uy = dy / dist, uz = dz / dist;
                    double memberHalf = 0.5 * (Math.Abs(uy) * member.RectM.Width + Math.Abs(uz) * (member.HeightM > 0 ? member.HeightM : member.RectM.Width));
                    double fromR = ring.Central != null ? Math.Abs(uy) * centralHalfW + Math.Abs(uz) * centralHalfH : hubRadius;
                    double toR = Math.Max(fromR, dist - memberHalf);
                    var spoke = new SpokeLine(ring.AxisY + uy * fromR, ring.AxisZ + uz * fromR, ring.AxisY + uy * toR, ring.AxisZ + uz * toR);
                    double lowY = Math.Min(spoke.FromY, spoke.ToY), highY = Math.Max(spoke.FromY, spoke.ToY);
                    var plan = new RectM(new Vec2(member.RectM.Centre.X, (lowY + highY) / 2), member.RectM.Length, Math.Max(MinLengthM, highY - lowY));
                    var (area, mass) = Sized(massOf(member.SlotId), spoke.LengthM, densityKgM3, yieldPa, youngsPa);
                    supports.Add(new SupportStrut(SlotPrefix + supports.Count, member.SlotId, anchor, plan, area, mass, massOf(member.SlotId),
                        Radial: true, Spoke: spoke));
                }
            }
        }
    }

    /// <summary>Parts of one design whose centres are this close along the ship stand at one station (a ring), metres.</summary>
    public const double RingToleranceM = 0.05;

    /// <summary>
    /// Ship designer 1222b: a radial ring of parts: three or more of one design at one station along the ship (<see cref="CentreX"/>),
    /// spread both across the ship and up and down round its axis (<see cref="AxisY"/>, <see cref="AxisZ"/>), in slot order; and the
    /// part tucked in its middle (<see cref="Central"/>: one that reaches the ring's station and covers its axis), or null.
    /// </summary>
    public sealed record RadialRing(IReadOnlyList<SlotPlacement> Members, double CentreX, double AxisY, double AxisZ, SlotPlacement? Central);

    /// <summary>
    /// The radial rings among <paramref name="slots"/> (parts not on the spine and not mounted on another part): three or more of one
    /// design whose centres are within <see cref="RingToleranceM"/> along the ship, spread across the ship and up and down (copies
    /// stacked in decks at one spot of the plan are no ring). Each with the part in its middle, if one is.
    /// </summary>
    public static List<RadialRing> RingsOf(IReadOnlyList<SlotPlacement> slots)
    {
        var rings = new List<RadialRing>();
        var free = slots.Where(s => !s.OnSpine && s.MountedOnSlotId == null).ToList();
        foreach (var design in free.GroupBy(s => s.ComponentDesignId).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var cluster = new List<SlotPlacement>();
            void Close()
            {
                if (cluster.Count >= 3
                    && cluster.Max(m => m.RectM.Centre.Y) - cluster.Min(m => m.RectM.Centre.Y) > RingToleranceM
                    && cluster.Max(m => m.ZM) - cluster.Min(m => m.ZM) > RingToleranceM)
                {
                    var members = cluster.OrderBy(m => m.SlotId, StringComparer.Ordinal).ToList();
                    double cx = members.Average(m => m.RectM.Centre.X), cy = members.Average(m => m.RectM.Centre.Y), cz = members.Average(m => m.ZM);
                    double minX = members.Min(m => m.RectM.MinX), maxX = members.Max(m => m.RectM.MaxX);
                    // Ship designer 1224: a member on the axis, or touching it, leaves no room for a hub: copies side by side in decks.
                    bool onAxis = members.Any(m => Math.Abs(m.RectM.Centre.Y - cy) <= m.RectM.Width / 2 + 1e-6
                                                   && Math.Abs(m.ZM - cz) <= (m.HeightM > 0 ? m.HeightM : m.RectM.Width) / 2 + 1e-6);
                    if (onAxis)
                    {
                        cluster = new List<SlotPlacement>();
                        return;
                    }
                    var central = free.Where(o => o.ComponentDesignId != design.Key
                                                  && Math.Min(o.RectM.MaxX, maxX) - Math.Max(o.RectM.MinX, minX) > RingToleranceM
                                                  && o.RectM.MinY <= cy && o.RectM.MaxY >= cy
                                                  && (o.HeightM <= 0 || Math.Abs(o.ZM - cz) <= o.HeightM / 2))
                        .OrderByDescending(o => Math.Min(o.RectM.MaxX, maxX) - Math.Max(o.RectM.MinX, minX)).ThenBy(o => o.SlotId, StringComparer.Ordinal)
                        .FirstOrDefault();
                    rings.Add(new RadialRing(members, cx, cy, cz, central));
                }
                cluster = new List<SlotPlacement>();
            }
            foreach (var slot in design.OrderBy(s => s.RectM.Centre.X).ThenBy(s => s.SlotId, StringComparer.Ordinal))
            {
                if (cluster.Count > 0 && slot.RectM.Centre.X - cluster[0].RectM.Centre.X > RingToleranceM)
                    Close();
                cluster.Add(slot);
            }
            Close();
        }
        return rings;
    }

    /// <summary>How wide a ring's hub stands across the ship: a third of a member's smaller side, no wider than <paramref name="most"/>.</summary>
    static double HubWidth(RadialRing ring, double most)
    {
        var m = ring.Members[0];
        double side = Math.Min(m.RectM.Width, m.HeightM > 0 ? m.HeightM : m.RectM.Width);
        return Math.Max(MinLengthM, Math.Min(most, side / 3));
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
        // A ship built on hull mounts is held together by them.
        if (layout == null || material == null || factionData == null || layout.Slots.Any(s => s.Pose != null))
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
