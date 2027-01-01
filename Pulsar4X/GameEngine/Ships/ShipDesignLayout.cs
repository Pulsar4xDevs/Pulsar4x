using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;
using Pulsar4X.Api;

namespace Pulsar4X.Ships
{
    /// <summary>
    /// Turns ship designs and component designs into the plain inputs of <see cref="AutoLayoutSolver"/>, so the layout
    /// code does not need to know about designs. Slot ids are the ones live components carry
    /// (<see cref="ShipFactory.SlotIdFor"/>), so a layout placement and a <see cref="ComponentInstance"/> share an id.
    /// </summary>
    public static class ShipDesignLayout
    {
        /// <summary>A component with no volume still gets a small footprint, so it can be hit and drawn.</summary>
        public const double MinSlotVolumeM3 = 1e-3;

        /// <summary>Smallest hull diameter worked out from the volume.</summary>
        public const double MinHullDiameterM = 1.0;

        /// <summary>The store type of fuel tanks (see cargoTypes.json).</summary>
        public const string FuelStoreTypeId = CoreIds.FuelStorage;

        /// <summary>The store type of ordnance (missile) holds (see cargoTypes.json); an <see cref="Weapons.OrdnanceDesign"/> is stored in it.</summary>
        public const string OrdnanceStoreTypeId = CoreIds.OrdnanceStorage;

        /// <summary>
        /// The style <paramref name="design"/> is laid out in: the house style of its faction or the preset its
        /// <see cref="ShipDesign.LayoutStyleId"/> names (else the defaults), with its <see cref="ShipDesign.LayoutStyleOverrides"/> on top.
        /// </summary>
        public static ResolvedLayoutStyle StyleFor(ShipDesign? design)
            => StyleFor(design?.LayoutStyleId, design?.LayoutFaction?.LayoutStyles, design?.LayoutStyleOverrides);

        /// <summary>
        /// The style <paramref name="styleId"/> names: one of <paramref name="houseStyles"/> or a preset by id, else the defaults;
        /// with <paramref name="overrides"/> on top (its fields that are set win, the rest inherit). The result keeps the named
        /// style's id. A nose or stern set by the override or by the faction's house style makes the solver keep those ends
        /// (<see cref="ResolvedLayoutStyle.KeepEnds"/>); one from a preset or the defaults may fall back.
        /// </summary>
        public static ResolvedLayoutStyle StyleFor(string? styleId, IReadOnlyList<LayoutStyle>? houseStyles = null, LayoutStyle? overrides = null)
        {
            var house = houseStyles?.FirstOrDefault(s => string.Equals(s.Id, styleId, StringComparison.Ordinal));
            var named = house ?? LayoutStylePresets.All.FirstOrDefault(s => string.Equals(s.Id, styleId, StringComparison.Ordinal));
            bool houseEnds = house != null && SetsEnds(house);
            if (overrides == null || overrides.IsEmpty)
            {
                var resolved = named != null ? LayoutStyle.Resolve(named) : ResolvedLayoutStyle.Defaults;
                return houseEnds ? resolved with { KeepEnds = true } : resolved;
            }
            var basis = named ?? new LayoutStyle { Id = ResolvedLayoutStyle.Defaults.Id, Name = ResolvedLayoutStyle.Defaults.Name };
            return LayoutStyle.Resolve(basis, overrides with { Id = basis.Id, Name = null }) with
            {
                KeepEnds = houseEnds || SetsEnds(overrides),
            };
        }

        static bool SetsEnds(LayoutStyle style)
            => style.NoseShape != null || style.NoseFineness != null || style.SternShape != null || style.SternFineness != null;

        /// <summary>
        /// Diameter of a cylinder of the given volume whose length is <paramref name="aspect"/> diameters:
        /// V = PI D^2 / 4 x aspect D, so D = cbrt(4 V / (PI aspect)). At least <see cref="MinHullDiameterM"/>.
        /// </summary>
        public static double DiameterForVolume(double volumeM3, double aspect)
        {
            double a = aspect > 0 ? aspect : 1.0;
            return Math.Max(MinHullDiameterM, Math.Cbrt(4 * Math.Max(volumeM3, 0) / (Math.PI * a)));
        }

        /// <summary>The hull a design is laid out on: its own diameter if set, else one from its volume and the style.</summary>
        public static LayoutHullInput HullFor(ShipDesign design, ResolvedLayoutStyle style)
        {
            double diameter = design.HullDiameterM is > 0 ? design.HullDiameterM.Value
                : DiameterForVolume(design.Components.Sum(c => Math.Max(c.design.VolumePerUnit, 0) * c.count), style.TargetAspect);
            double armorM = design.Armor.type != null ? Math.Max(0, design.Armor.thickness) / 1000.0 : 0;
            // A diameter worked out from the volume grows to hold the tallest part; one the design sets is kept, and a part too
            // big for it is reported (job component-shapes).
            return new LayoutHullInput(diameter, null, armorM, FixedDiameter: design.HullDiameterM is > 0);
        }

        // The resolved shape of a design is kept until its template's Shape block is replaced (the Shape Editor does that).
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ComponentDesign, ResolvedShape> ResolvedShapes = new();

        sealed class ResolvedShape
        {
            public ComponentShapeSpec Source = null!;
            public ComponentShapeSpec Resolved = null!;
        }

        /// <summary>
        /// The template's own Shape block (a Thrumbrood organ's organic shape, <see cref="Pulsar4X.Thrumbrood.ThrumbroodShapes"/>) with the design's property values applied (see <see cref="ShapeDrives"/>: a calibre sets the
        /// barrel's width, a magazine its length), or null when it has none (or the template is unknown).
        /// </summary>
        public static ComponentShapeSpec? TemplateShapeOf(ComponentDesign design, ModDataStore? data)
        {
            var shape = Pulsar4X.Thrumbrood.ThrumbroodShapes.Of(design); // a Thrumbrood organ's organic shape (slice H)
            if (shape == null)
            {
                if (data == null || design.TemplateID == null || !data.ComponentTemplates.TryGetValue(design.TemplateID, out var template))
                    return null;
                shape = template.Shape;
            }
            // Shuttlebay rework 1219: a shuttlebay's shape is its own shuttles' packing (rows, decks, side by side, a door per column),
            // from its Shuttle Count and Shuttle Class alone, never from the hull it is in.
            var pack = shape != null && shape.Placement.SpansBeam ? Pulsar4X.Storage.ShuttlebayPack.Of(design) : null;
            if (shape == null || pack == null && !ShapeDrives.HasDrives(shape) && !shape.Zones.Any(z => z.Round))
                return shape;
            if (ResolvedShapes.TryGetValue(design, out var cached) && ReferenceEquals(cached.Source, shape))
                return cached.Resolved;
            var resolved = pack != null ? pack.Shape(shape) : ShapeDrives.Resolve(shape, ShapeDrives.LookupOf(design));
            ResolvedShapes.AddOrUpdate(design, new ResolvedShape { Source = shape, Resolved = resolved });
            return resolved;
        }

        /// <summary>The shape of a component: its template's Shape block, a tank for storage without one, else one solid block.</summary>
        public static ComponentShapeSpec ShapeOf(ComponentDesign design, ModDataStore? data)
        {
            var own = TemplateShapeOf(design, data);
            if (own != null)
                return own;
            if (design.TryGetAttribute<CargoStorageAtb>(out var storage))
                return ComponentShapes.Tank(design.ResourceCosts, storage.StoreTypeID == FuelStoreTypeId ? "fuel" : "cargo");
            return ComponentShapes.Default(design.ResourceCosts);
        }

        /// <summary>Plan aspect of the default box of a part with no shape of its own, at most 2:1 either way.</summary>
        public const double MaxDefaultAspect = 2.0;

        /// <summary>
        /// The shape a part is sized by (job component-shapes): <see cref="ShapeOf"/>, and for a part with no Shape block of its own
        /// its design's aspect (held to 1:2..2:1) on the default box or tank.
        /// </summary>
        public static ComponentShapeSpec SizingShapeOf(ComponentDesign design, ModDataStore? data)
        {
            var shape = ShapeOf(design, data);
            if (shape.Zones.Count == 0)
                shape = ComponentShapes.Default(design.ResourceCosts);
            if (TemplateShapeOf(design, data) == null && design.AspectRatio > 0 && double.IsFinite(design.AspectRatio))
                shape.Envelope = new ShapeEnvelope { Aspect = Math.Clamp(design.AspectRatio, 1 / MaxDefaultAspect, MaxDefaultAspect), Height = shape.Envelope.Height };
            return shape;
        }

        /// <summary>
        /// The part's own length, width and height (job component-shapes): its shape (<see cref="SizingShapeOf"/>) sized so its
        /// solids hold its design volume (<see cref="Pulsar4X.Damage.ZoneSolids.OwnSize"/>). The layout gives it exactly this
        /// footprint and height; it is never squashed or stretched to fit the ship.
        /// </summary>
        public static (double LengthM, double WidthM, double HeightM) OwnSizeOf(ComponentDesign design, ModDataStore? data)
        {
            if (Pulsar4X.Ships.Hulls.SectionShape.Of(design) is { SizeM: var section })
                return (section.X, section.Y, section.Z);
            var shape = SizingShapeOf(design, data);
            if (ShuttlebayPackOf(design, shape) is { } pack)
                return (pack.LengthM, pack.WidthM, pack.HeightM);
            bool thruster = design.HasAttribute<NewtonionThrustAtb>();
            var forms = shape.Zones.Select(z => ComponentShapes.FormOf(shape, z, thruster)).ToList();
            return Pulsar4X.Damage.ZoneSolids.OwnSize(shape, forms, OwnVolumeOf(design, shape, forms));
        }

        /// <summary>
        /// The volume a part's solids hold in a ship: its design volume (at least <see cref="MinSlotVolumeM3"/>). A store is its design
        /// volume too, walls and all; what it holds fills part of its contents zone (<see cref="Pulsar4X.Damage.ShipSceneBuilder"/>).
        /// </summary>
        public static double OwnVolumeOf(ComponentDesign design, ComponentShapeSpec shape, IReadOnlyList<ZoneForm> forms)
            => ShuttlebayPackOf(design, shape) is { } pack ? pack.SolidVolumeM3(shape) : Math.Max(MinSlotVolumeM3, design.VolumePerUnit);

        /// <summary>
        /// The shuttle packing of a shuttlebay laid out by its packed shape (<paramref name="shape"/> spans the beam), else null. Its
        /// solids hold <see cref="Pulsar4X.Storage.ShuttlebayPack.SolidVolumeM3"/> so they stand the bay's height (shuttlebay rework 1219).
        /// </summary>
        static Pulsar4X.Storage.ShuttlebayPack? ShuttlebayPackOf(ComponentDesign design, ComponentShapeSpec shape)
            => shape.Placement.SpansBeam ? Pulsar4X.Storage.ShuttlebayPack.Of(design) : null;

        /// <summary>What a component is for, from its attributes. The first match wins, in the order below.</summary>
        public static CoreCategory CategoryOf(ComponentDesign design)
        {
            if (design.HasAttribute<NewtonionThrustAtb>() || design.HasAttribute<WarpDriveAtb>())
                return CoreCategory.Engines;
            if (design.HasAttribute<GenericBeamWeaponAtb>() || design.HasAttribute<GenericWeaponAtb>())
                return CoreCategory.Weapons;
            if (design.HasAttribute<SensorReceiverAtb>())
                return CoreCategory.Sensors;
            if (design.HasAttribute<EnergySolarGenerationAtb>())
                return CoreCategory.Solar;
            if (design.HasAttribute<PowerPlantAtb>() || design.HasAttribute<EnergyGenerationAtb>())
                return CoreCategory.Reactor;
            if (design.HasAttribute<OfficerSlotsAtb>())
                return CoreCategory.Bridge;
            if (design.HasAttribute<CrewQuartersAtb>())
                return CoreCategory.Crew;
            if (design.TryGetAttribute<CargoStorageAtb>(out var storage))
                return storage.StoreTypeID == FuelStoreTypeId ? CoreCategory.Fuel : CoreCategory.Cargo;
            return CoreCategory.Other;
        }

        /// <summary>
        /// Where a component sits against the armour. Sensors are always <see cref="LayoutMountKind.Surface"/> (a dish flush on
        /// the hull). Warp drives are internal machinery. Otherwise a template's Shape block says it (Internal; External, which
        /// crosses the hull, is a straddler; Surface, mounted outside, is external); without one the category decides.
        /// </summary>
        public static LayoutMountKind MountKindOf(ComponentDesign design, CoreCategory category, ComponentShapeSpec? ownShape)
        {
            if (category == CoreCategory.Sensors)
                return LayoutMountKind.Surface;
            if (design.HasAttribute<WarpDriveAtb>() && !design.HasAttribute<NewtonionThrustAtb>())
                return LayoutMountKind.Internal;
            if (ownShape == null)
                return LayoutMountKind.Auto;
            return ownShape.Placement.Exposure switch
            {
                ShapeExposure.Internal => LayoutMountKind.Internal,
                ShapeExposure.External => LayoutMountKind.Straddle,
                ShapeExposure.Surface => LayoutMountKind.External,
                _ => LayoutMountKind.Auto,
            };
        }

        public static LayoutFace FacesOf(ShapeFaces faces)
        {
            var result = LayoutFace.None;
            if (faces.HasFlag(ShapeFaces.Fore))
                result |= LayoutFace.Fore;
            if (faces.HasFlag(ShapeFaces.Aft))
                result |= LayoutFace.Aft;
            if (faces.HasFlag(ShapeFaces.Port))
                result |= LayoutFace.Port;
            if (faces.HasFlag(ShapeFaces.Starboard))
                result |= LayoutFace.Starboard;
            return result;
        }

        /// <summary>One layout slot for one component in slot <paramref name="slotId"/>.</summary>
        public static LayoutSlotInput SlotInput(string slotId, ComponentDesign design, ModDataStore? data)
        {
            var own = TemplateShapeOf(design, data);
            var category = CategoryOf(design);
            double arc = own?.Placement.ClearArcDeg ?? 0;
            var (length, width, height) = OwnSizeOf(design, data);
            return new LayoutSlotInput
            {
                SlotId = slotId,
                ComponentDesignId = design.UniqueID,
                VolumeM3 = Math.Max(MinSlotVolumeM3, design.VolumePerUnit),
                Category = category,
                MountKind = MountKindOf(design, category, own),
                AspectHint = length / width,
                // The part's own shape, sized from its volume: the footprint and height the layout gives it.
                LengthM = length,
                WidthM = width,
                HeightM = height,
                PreferredLengthM = null,
                AllowedFaces = own != null ? FacesOf(own.Placement.Faces) : LayoutFace.None,
                ClearArc = arc > 0 ? new ClearArcRequirement(LayoutFace.None, arc / 2, 0) : null,
                SpansBeam = own?.Placement.SpansBeam ?? false,
                Scanner = IsScanner(design, category),
                DorsalMount = own != null && own.Placement.Faces.HasFlag(ShapeFaces.Dorsal),
                BayDoors = own != null ? (own.Placement.SpansBeam ? Pulsar4X.Storage.ShuttlebayPack.Of(design)?.Doors() : null) ?? BayDoorsOf(own, length) : null,
            };
        }

        /// <summary>
        /// Job dorsal-ventral-sensors-1219: whether <paramref name="design"/> is a sensor or survey scanner, which the player may
        /// mount dorsal or ventral when it is outside the armour (<see cref="LayoutSlotInput.Scanner"/>): a sensor receiver, or a
        /// geological or gravitational surveyor. Fire control is targeting electronics inside the hull, not a scanner.
        /// </summary>
        public static bool IsScanner(ComponentDesign design, CoreCategory category)
            => category == CoreCategory.Sensors
               || category == CoreCategory.Other && (design.HasAttribute<Pulsar4X.GeoSurveys.GeoSurveyAtb>() || design.HasAttribute<Pulsar4X.JumpPoints.GravSurveyAtb>());

        /// <summary>
        /// The doors of <paramref name="shape"/>: its door zones (ids starting "bay-doors", on its port or starboard side), or, with
        /// none and <see cref="ShapePlacement.SideDoors"/>, a cargo hatch each side in its wall (<see cref="BayDoorSpans.CargoDoors"/>,
        /// <see cref="BayDoorSpans.CargoDoorWidthM"/> wide in the middle of its <paramref name="lengthM"/>); null when it has none.
        /// </summary>
        public static IReadOnlyList<BayDoorInput>? BayDoorsOf(ComponentShapeSpec shape, double lengthM = 0)
        {
            var doors = shape.Zones
                .Where(z => BayDoorSpans.IsDoorZone(z.Id) && z.Side is ShapeSide.Port or ShapeSide.Starboard && z.W > 0)
                .Select(z => new BayDoorInput(z.Id, z.Side == ShapeSide.Port ? 1 : -1, z.X, z.X + z.W, z.H))
                .ToList();
            if (doors.Count == 0 && shape.Placement.SideDoors)
                doors.AddRange(BayDoorSpans.CargoDoors(lengthM));
            return doors.Count > 0 ? doors : null;
        }

        /// <summary>Every slot of the design, row by row, with the ids <see cref="ShipFactory.CreateShip"/> gives.</summary>
        public static List<LayoutSlotInput> SlotInputs(ShipDesign design, ModDataStore? data)
        {
            var slots = new List<LayoutSlotInput>();
            for (int row = 0; row < design.Components.Count; row++)
            {
                var (component, count) = design.Components[row];
                for (int n = 0; n < count; n++)
                    slots.Add(SlotInput(ShipFactory.SlotIdFor(design.Components, row, n), component, data) with { ListOrder = row });
            }
            return slots;
        }

        /// <summary>
        /// Lays out <paramref name="slots"/> for <paramref name="design"/>. A slot pinned in <paramref name="previous"/> is pinned
        /// again, so it keeps its placement and the rest flow around it. A solar panel that was not on the hull's spine in
        /// <paramref name="previous"/> stays on its side (job solar-mounts-layout-1219: the player's mount choice); one new to the
        /// layout stands on the spine, the default.
        /// </summary>
        public static ShipLayout Solve(ShipDesign design, IReadOnlyList<LayoutSlotInput> slots, ShipLayout? previous)
        {
            // A ship built from hull sections stands as the player put it together. (A ship that has parts its design does not is laid out as any other.)
            if (Pulsar4X.Ships.Hulls.HullAssembly.Of(design, design.LayoutFaction is { } owner ? DataFor(owner) : null) is { Parts.Count: > 0 } assembly
                && slots.All(s => assembly.Find(s.SlotId) != null))
                return assembly.LayoutOf(design, slots, previous);
            var style = StyleFor(design);
            // Job dorsal-ventral-sensors-1219: a scanner keeps the side of the hull it was mounted on (only while the slot holds
            // the same part).
            SpineMount SpineOf(LayoutSlotInput s, SlotPlacement p) => p.ComponentDesignId == s.ComponentDesignId ? p.Spine : SpineMount.None;
            // ADA-340: a solar panel new to the layout (its design's count went up) takes the mount of its design's other panels, so
            // the copies stay one group (one ring, or one pair on the sides) instead of the new ones standing on the spine.
            bool SideLikeItsDesign(LayoutSlotInput s)
                => LayoutRules.CanMountOnSpine(s) && LayoutRules.SpineByDefault(s)
                   && previous?.Slots.FirstOrDefault(p => p.ComponentDesignId == s.ComponentDesignId) is { SpineMounted: false };
            // Ship designer 1224: copies the player stood side by side stay so, and a copy new to the layout joins them.
            bool Abreast(LayoutSlotInput s) => LayoutRules.ClassifyKind(s) == LayoutMountKind.Internal
                && (previous?.Find(s.SlotId) ?? previous?.Slots.FirstOrDefault(p => p.ComponentDesignId == s.ComponentDesignId)) is { SideBySide: true };
            slots = slots.Select(s => Abreast(s) ? s with { SideBySide = true } : s).ToList();
            var inputs = slots.Select(s => previous?.Find(s.SlotId) switch
            {
                { Pinned: true } p => s with { Pinned = true, SideMount = !p.SpineMounted, Spine = SpineOf(s, p) },
                { Held: true } p => s with { Held = true, SideMount = !p.SpineMounted, Spine = SpineOf(s, p) },
                { SpineMounted: false } => s with { SideMount = true },
                { } p => s with { Spine = SpineOf(s, p) },
                _ => SideLikeItsDesign(s) ? s with { SideMount = true } : s,
            }).ToList();
            var hull = HullFor(design, style);
            var layout = new AutoLayoutSolver().Solve(inputs, hull, style, previous);
            // Ship designer 1224: a part new to the design goes where the list has it. When the parts inside the hull, held where they
            // were as another was moved, leave it no room there, they are let go and laid out in the list's order round it.
            bool Inside(string id) => inputs.Any(i => i.SlotId == id && LayoutRules.ClassifyKind(i) == LayoutMountKind.Internal);
            if (previous != null && inputs.Any(i => i.Held)
                && LayoutRules.OutOfListOrder(layout, inputs).Any(p => (previous.Find(p.Before) == null || previous.Find(p.After) == null) && Inside(p.Before) && Inside(p.After)))
            {
                inputs = inputs.Select(i => i.Held && LayoutRules.ClassifyKind(i) == LayoutMountKind.Internal ? i with { Held = false } : i).ToList();
                layout = new AutoLayoutSolver().Solve(inputs, hull, style, previous);
            }
            // Designer overhaul phase 3: an outer part the solver left with an error (a gun whose arc the rounded nose blocks, a
            // sensor on a face it may not use) is moved to the nearest spot where it has none; failing that, an outer part next to it
            // (the sensor in front of the gun) is moved instead. A part the player pinned or holds stays.
            var validator = new LayoutValidator();
            var tried = new HashSet<string>(StringComparer.Ordinal);
            bool Free(SlotPlacement? p) => p is { Pinned: false, Held: false };
            ShipLayout Fixed(ShipLayout layout)
            {
                tried.Clear();
                for (int round = 0; round < MaxAutoFixes; round++)
                {
                    var stuck = validator.Validate(layout, inputs, style).Errors
                        .Select(e => layout.Find(e.SlotId))
                        .FirstOrDefault(p => Free(p) && !tried.Contains(p!.SlotId));
                    if (stuck == null)
                        break;
                    tried.Add(stuck.SlotId);
                    if (MirrorTwinOf(layout, stuck.SlotId) is { } twin)
                        tried.Add(twin);
                    var found = ValidSpot(layout, stuck.SlotId, inputs, style, hull, inOrder: true) ?? ValidSpot(layout, stuck.SlotId, inputs, style, hull);
                    var kinds = inputs.ToDictionary(i => i.SlotId, i => LayoutRules.ClassifyKind(i), StringComparer.Ordinal);
                    foreach (var near in layout.Slots
                                 .Where(o => found == null && o.SlotId != stuck.SlotId && Free(o) && o.MountedOnSlotId == null
                                             && kinds.TryGetValue(o.SlotId, out var k) && k != LayoutMountKind.Internal)
                                 .OrderBy(o => o.RectM.DistanceTo(stuck.RectM))
                                 .Take(MaxNeighbourFixes))
                        found = ValidSpot(layout, near.SlotId, inputs, style, hull, evenWithoutError: true);
                    if (found != null)
                        layout = found;
                }
                return layout;
            }
            layout = Fixed(layout);
            // Ship designer 1224: a clear field of fire comes before the list's order. Where errors are left (two rows of guns either side of
            // one of turrets), the guns, sensors and panels are placed by the style's rules alone, if that leaves fewer.
            int errors = validator.Validate(layout, inputs, style).Errors.Count;
            if (errors > 0)
            {
                var free = Fixed(new AutoLayoutSolver().Solve(inputs.Select(i => Inside(i.SlotId) || LayoutRules.HasPlume(i) ? i : i with { AnyOrder = true }).ToList(), hull, style, previous));
                if (validator.Validate(free, inputs, style).Errors.Count < errors)
                    layout = free;
            }
            // Ship designer 1224: then an outer part still out of the list's order (a sensor listed behind the gun beside it) goes to the
            // nearest spot in it where nothing is made worse; it stays where it is when there is none. Engines (a ring of them stands as
            // one) and the parts on the spine are where the solver has them.
            bool Movable(string id) => layout.Find(id) is { OnSpine: false } p && Free(p) && !Inside(id) && !LayoutRules.HasPlume(inputs.First(i => i.SlotId == id));
            tried.Clear();
            for (int round = 0; round < MaxAutoFixes; round++)
            {
                var stray = LayoutRules.OutOfListOrder(layout, inputs).SelectMany(p => new[] { p.After, p.Before })
                    .FirstOrDefault(id => Movable(id) && !tried.Contains(id));
                if (stray == null)
                    break;
                tried.Add(stray);
                if (MirrorTwinOf(layout, stray) is { } twin)
                    tried.Add(twin);
                layout = ValidSpot(layout, stray, inputs, style, hull, evenWithoutError: true, inOrder: true) ?? layout;
            }
            return layout;
        }

        /// <summary>How many outer parts a solve moves to a valid spot at most (<see cref="Solve"/>).</summary>
        public const int MaxAutoFixes = 8;

        /// <summary>How many outer parts next to a part with an error a solve tries to move out of its way (<see cref="Solve"/>).</summary>
        public const int MaxNeighbourFixes = 2;

        /// <summary>How many spots <see cref="ValidSpot"/> tries at most, and how many of those it checks in full.</summary>
        public const int MaxSpotTries = 400, MaxFullChecks = 12;

        /// <summary>
        /// Designer overhaul point 6 (Q6) and the rounded nose (Q3): <paramref name="layout"/> with outer slot <paramref name="slotId"/>
        /// (a gun, launcher, sensor, panel or engine, not mounted on another part) and its mirror twin moved to the nearest spot where
        /// neither has a layout error and the layout as a whole has fewer errors than now; null when no such spot is near, or neither
        /// has an error (unless <paramref name="evenWithoutError"/>: moving it out of another part's way). Spots are tried nearest first,
        /// around where it is and on each face it may go on, along and across the ship (aft before fore at each distance, so a gun the
        /// nose blocks moves back along the curve). Each sits on the armour the other parts give, turned out of the face it lands on; its
        /// arc is tried straight and then at free angles of up to 45° either way (Q5). A spot that passes these cheap checks is checked
        /// in full, with the armour wrapped round it again. No other part moves. The slot and its twin keep their pinned and held flags.
        /// Ship designer 1224: with <paramref name="inOrder"/> only spots in the parts list's order will do
        /// (<see cref="LayoutRules.OutOfListOrder"/>), and for a part out of it now a spot that leaves no more errors than there are.
        /// An engine at the stern keeps to it, and one on a side to the sides, stood off the hull so its plume passes it.
        /// </summary>
        public static ShipLayout? ValidSpot(ShipLayout layout, string slotId, IReadOnlyList<LayoutSlotInput> inputs, ResolvedLayoutStyle style,
            LayoutHullInput hull, bool evenWithoutError = false, bool inOrder = false)
        {
            var slot = layout.Find(slotId);
            var input = inputs.FirstOrDefault(i => i.SlotId == slotId);
            if (slot == null || input == null || input.MountedOnSlotId != null || LayoutRules.ClassifyKind(input) == LayoutMountKind.Internal
                || slot.OnSpine)
                return null;
            var validator = new LayoutValidator();
            var now = validator.Validate(layout, inputs, style).Errors;
            string? twinId = MirrorTwinOf(layout, slotId);
            var twin = twinId != null ? layout.Find(twinId) : null;
            bool Mine(LayoutIssue e) => e.SlotId == slotId || (twinId != null && e.SlotId == twinId);
            // How far along the ship the list lets it (and its twin) stand.
            double least = double.NegativeInfinity, most = double.PositiveInfinity;
            if (inOrder)
                foreach (var other in inputs.Where(i => i.ListOrder != input.ListOrder))
                {
                    if (layout.Find(other.SlotId) is not { } o)
                        continue;
                    if (other.ListOrder < input.ListOrder)
                        most = Math.Min(most, o.RectM.Centre.X);
                    else
                        least = Math.Max(least, o.RectM.Centre.X);
                }
            bool stray = slot.RectM.Centre.X < least - MirrorToleranceM || slot.RectM.Centre.X > most + MirrorToleranceM;
            if (least > most + MirrorToleranceM || !stray && (now.Count == 0 || (!evenWithoutError && !now.Any(Mine))))
                return null;

            var allowed = LayoutRules.AllowedFaces(input, style);
            if (LayoutRules.HasPlume(input))
                allowed &= LayoutRules.FaceOf(slot.RectM, layout.ArmorOutlineM) is LayoutFace.Port or LayoutFace.Starboard ? LayoutFace.Both : ~LayoutFace.Both;
            var box = layout.ArmorOutlineM.Bounds;
            var at = slot.RectM.Centre;
            // Where to start: where it is, and the nearest point of each face it may go on (a twin keeps to its own side).
            var starts = new List<Vec2> { at };
            if ((allowed & LayoutFace.Fore) != 0)
                starts.Add(new Vec2(box.MaxX, twin == null ? 0 : at.Y));
            if ((allowed & LayoutFace.Aft) != 0)
                starts.Add(new Vec2(box.MinX, twin == null ? 0 : at.Y));
            double level = Math.Max(least, Math.Min(most, at.X)); // where it is, or the nearest the list lets it stand
            if ((allowed & LayoutFace.Port) != 0 && (twin == null || at.Y >= 0))
                starts.Add(new Vec2(level, box.MaxY));
            if ((allowed & LayoutFace.Starboard) != 0 && (twin == null || at.Y <= 0))
                starts.Add(new Vec2(level, box.MinY));
            double[] steps = { 0, -0.5, 0.5, -1, 1, -1.5, 1.5, -2, 2, -3, 3, -4, 4, -6, 6, -8, 8 };
            var spots = starts
                .SelectMany(start => steps.SelectMany(dx => steps.Select(dy => (Centre: new Vec2(start.X + dx, start.Y + dy),
                    // A face it may go on counts as near (a quarter of the way there); aft before fore at one distance.
                    Cost: (start - at).Length / 4 + Math.Abs(dx) + Math.Abs(dy) + (dx > 0 ? 0.01 : 0)))))
                .Where(t => t.Centre.X >= least - LayoutSettings.Default.DistanceToleranceM && t.Centre.X <= most + LayoutSettings.Default.DistanceToleranceM)
                .OrderBy(t => t.Cost)
                .Take(MaxSpotTries);
            double[] tilts = LayoutRules.HasPlume(input) ? new double[] { 0 } : new double[] { 0, 15, -15, 30, -30, 45, -45 };

            // The armour the other parts give (as the snap uses): each try sits on it, and is checked against it cheaply first.
            var settings = style.ApplyTo(LayoutSettings.Default);
            var kind = LayoutRules.ClassifyKind(input);
            double inside = kind == LayoutMountKind.Straddle ? settings.StraddleInsideFraction : 0;
            var kinds = inputs.GroupBy(i => i.SlotId).ToDictionary(g => g.Key, g => LayoutRules.ClassifyKind(g.First()), StringComparer.Ordinal);
            // A spine panel stands above or below the hull, out of the way of the plan's outer parts.
            var others = layout.Slots.Where(o => o.SlotId != slotId && o.SlotId != twinId && o.MountedOnSlotId != slotId && !o.OnSpine).ToList();
            var parts = HullContour.PartsOf(layout with { Slots = others }, inputs);
            var armour = HullContour.Outline(parts, style.ArmorClearanceM, hull.ArmorThicknessM, settings.StraddleInsideFraction, 0, layout.Ends);
            // Other parts' arcs, which the spot must stay out of.
            var otherArcs = others
                .Where(o => kinds.TryGetValue(o.SlotId, out var k) && k != LayoutMountKind.Internal)
                .Select(o => (o, input: inputs.FirstOrDefault(i => i.SlotId == o.SlotId)))
                .Where(x => x.input != null)
                .Select(x => LayoutRules.EffectiveArc(x.input!, kinds[x.o.SlotId], x.o.RectM, LayoutRules.OutwardFace(x.o.RectM, layout.ArmorOutlineM), settings) is { } arc
                    ? LayoutRules.ArcPolygon(x.o.RectM, arc, x.o.TiltDeg) : null)
                .OfType<Polygon2>()
                .ToList();

            // Open bay doors, which it must stay off (job bay-doors-1218).
            var doors = BayDoorSpans.Of(layout, inputs, style.ArmorClearanceM).Where(d => d.SlotId != slotId && d.SlotId != twinId).ToList();

            var seen = new HashSet<(long, long, int)>();
            int fullChecks = 0;
            foreach (var (centre, _) in spots)
            {
                var face = LayoutRules.OutwardFace(slot.RectM with { Centre = centre }, armour);
                if ((allowed & face) == 0)
                    continue;
                int rotation = LayoutRules.RotationOn(input, face);
                bool turned = (slot.RotationDeg / 90) % 2 != (rotation / 90) % 2;
                var rect = new RectM(centre.X, centre.Y, turned ? slot.RectM.Width : slot.RectM.Length, turned ? slot.RectM.Length : slot.RectM.Width);
                if (LayoutSnap.ArmourInset(rect, face, armour, LayoutRules.HullKind(input, face) == LayoutMountKind.External ? 0 : inside) is not { } inset)
                    continue;
                var outward = LayoutRules.Direction(face);
                rect = rect with { Centre = rect.Centre - outward * inset };
                rect = rect with { Centre = rect.Centre + outward * LayoutRules.PlumeStandoffM(input, rect, face, armour, settings) };
                // On the armour it must still face that way (a spot can land on a step it does not face).
                if (LayoutRules.OutwardFace(rect, armour) != face)
                    continue;
                // Out past any part it overlaps there, as the snap does (the armour then grows round it).
                for (int push = 0; push < 4; push++)
                {
                    var hits = others.Where(o => o.RectM.OverlapArea(rect) > settings.AreaToleranceM2 && slot.MountedOnSlotId != o.SlotId).ToList();
                    if (hits.Count == 0)
                        break;
                    double shift = hits.Max(b => face switch
                    {
                        LayoutFace.Port => b.RectM.MaxY - rect.MinY,
                        LayoutFace.Starboard => rect.MaxY - b.RectM.MinY,
                        LayoutFace.Fore => b.RectM.MaxX - rect.MinX,
                        _ => rect.MaxX - b.RectM.MinX,
                    });
                    rect = rect with { Centre = rect.Centre + outward * (shift + Math.Max(0, style.BulkheadGapM)) };
                }
                // Spots that land in the same place once on the armour are checked once.
                if (!seen.Add(((long)Math.Round(rect.Centre.X * 100), (long)Math.Round(rect.Centre.Y * 100), rotation)))
                    continue;
                // A pair never overlaps across the centreline.
                if (twin != null && (Math.Abs(rect.Centre.Y) < rect.Width / 2 || Math.Sign(rect.Centre.Y) != Math.Sign(at.Y)))
                    continue;
                if (others.Any(o => o.RectM.OverlapArea(rect) > settings.AreaToleranceM2 && slot.MountedOnSlotId != o.SlotId)
                    || otherArcs.Any(a => a.IntersectionArea(rect) > settings.AreaToleranceM2)
                    || BayDoorSpans.Blocked(rect, doors, settings.AreaToleranceM2).Any())
                    continue;
                var arc = LayoutRules.EffectiveArc(input, kind, rect, face, settings);
                double? tilt = arc == null ? 0 : tilts.Cast<double?>().FirstOrDefault(t =>
                {
                    var region = LayoutRules.ArcPolygon(rect, arc.Value, t!.Value);
                    return armour.IntersectionArea(region) <= settings.AreaToleranceM2
                           && !others.Any(o => region.IntersectionArea(o.RectM) > settings.AreaToleranceM2);
                });
                if (tilt == null)
                    continue;

                var candidate = WithPinned(layout, slotId, rect.Centre.X, rect.Centre.Y, rotation, tilt.Value)!;
                if (twin != null)
                    candidate = WithPinned(candidate, twin.SlotId, rect.Centre.X, -rect.Centre.Y, LayoutRules.RotationOn(input, LayoutRules.MirrorFace(face)), -tilt.Value)!;
                candidate = Recontour(candidate, inputs, style, hull);
                var errors = validator.Validate(candidate, inputs, style).Errors;
                if (stray ? errors.Count <= now.Count : !errors.Any(Mine) && errors.Count < now.Count)
                {
                    return candidate with
                    {
                        Slots = candidate.Slots.Select(s => s.SlotId == slotId ? s with { Pinned = slot.Pinned, Held = slot.Held }
                            : twin != null && s.SlotId == twin.SlotId ? s with { Pinned = twin.Pinned, Held = twin.Held }
                            : s).ToList(),
                    };
                }
                if (++fullChecks >= MaxFullChecks)
                    break;
            }
            return null;
        }

        /// <summary>
        /// Moves outer slot <paramref name="slotId"/> (and its mirror twin) of <paramref name="design"/> to the nearest valid spot
        /// (<see cref="ValidSpot"/>). It stays there: a part that was not pinned is held (<see cref="SlotPlacement.Held"/>). False when
        /// it has no error or no valid spot is near.
        /// </summary>
        public static bool FixSlot(ShipDesign design, string slotId, ModDataStore? data)
        {
            if (design.Layout == null)
                return false;
            var style = StyleFor(design);
            var found = ValidSpot(design.Layout, slotId, SlotInputs(design, data), style, HullFor(design, style));
            if (found == null)
                return false;
            string? twin = MirrorTwinOf(design.Layout, slotId);
            design.Layout = found with
            {
                Slots = found.Slots.Select(s => (s.SlotId == slotId || s.SlotId == twin) && !s.Pinned ? s with { Held = true } : s).ToList(),
            };
            return true;
        }

        /// <summary>
        /// Fix all (designer overhaul point 6): every outer part with a layout error, and its mirror twin, moved to the nearest valid
        /// spot (<see cref="FixSlot"/>). How many parts were moved (a pair counts once).
        /// </summary>
        public static int FixAll(ShipDesign design, ModDataStore? data)
        {
            if (design.Layout == null)
                return 0;
            int fixedCount = 0;
            var tried = new HashSet<string>(StringComparer.Ordinal);
            for (int round = 0; round < design.Layout.Slots.Count; round++)
            {
                string? next = design.ValidateLayout(data).Errors.Select(e => e.SlotId).FirstOrDefault(id => !tried.Contains(id) && design.Layout.Find(id) != null);
                if (next == null)
                    break;
                tried.Add(next);
                if (MirrorTwinOf(design.Layout, next) is { } twin)
                    tried.Add(twin);
                if (FixSlot(design, next, data))
                    fixedCount++;
            }
            return fixedCount;
        }

        /// <summary>The mod data a faction's designs are laid out with (component template shapes), or null when the faction is not in a game.</summary>
        public static ModDataStore? DataFor(FactionInfoDB faction) => faction.OwningEntity?.Manager?.Game?.StartingGameData;

        /// <summary>The style choices a designer offers: the defaults first, then every preset, then the faction's <paramref name="houseStyles"/>.</summary>
        public static IReadOnlyList<(string Id, string Name)> StyleChoices(IReadOnlyList<LayoutStyle>? houseStyles = null)
        {
            var choices = new List<(string Id, string Name)> { (ResolvedLayoutStyle.Defaults.Id, ResolvedLayoutStyle.Defaults.Name) };
            foreach (var preset in LayoutStylePresets.All)
                choices.Add((preset.Id, preset.Name ?? preset.Id));
            foreach (var house in houseStyles ?? Array.Empty<LayoutStyle>())
                choices.Add((house.Id, house.Name ?? house.Id));
            return choices;
        }

        /// <summary>
        /// <paramref name="layout"/> with slot <paramref name="slotId"/> moved so its centre is at (<paramref name="x"/>, <paramref name="y"/>),
        /// turned to <paramref name="rotationDeg"/> and pinned. A quarter turn from the current rotation swaps the footprint's length and width.
        /// Nothing else moves. Null when the layout has no such slot.
        /// </summary>
        public static ShipLayout? WithPinned(ShipLayout layout, string slotId, double x, double y, int rotationDeg, double? tiltDeg = null, double? zM = null)
        {
            if (!LayoutRules.IsValidRotation(rotationDeg))
                throw new ArgumentOutOfRangeException(nameof(rotationDeg), rotationDeg, "Rotation must be 0, 90, 180 or 270.");
            if (!double.IsFinite(x) || !double.IsFinite(y))
                throw new ArgumentException("The slot centre must be a finite point.");
            var slot = layout.Find(slotId);
            if (slot == null)
                return null;
            bool quarterTurn = (slot.RotationDeg / 90) % 2 != (rotationDeg / 90) % 2;
            double length = quarterTurn ? slot.RectM.Width : slot.RectM.Length;
            double width = quarterTurn ? slot.RectM.Length : slot.RectM.Width;
            var rect = new RectM(x, y, length, width);
            var moved = slot with
            {
                RectM = rect,
                RotationDeg = rotationDeg,
                TiltDeg = tiltDeg ?? slot.TiltDeg,
                ZM = zM ?? slot.ZM,
                Side = slot.OnSpine ? SlotSide.Outside : LayoutRules.SideOf(rect, layout.ArmorOutlineM, LayoutSettings.Default.AreaToleranceM2),
                Pinned = true,
                Held = false,
            };
            return layout with { Slots = layout.Slots.Select(s => ReferenceEquals(s, slot) ? moved : s).ToList() };
        }

        /// <summary>
        /// <paramref name="layout"/> with its armour outline (and spaced-armour skin) wrapped again round its slots where they are
        /// now, and every slot's side worked out against it. Nothing moves. The designer calls it while a slot is dragged, so the
        /// armour follows the slot before the drop lays the rest out again. A straddler crosses on the face of the old outline it is nearest.
        /// </summary>
        public static ShipLayout Recontour(ShipDesign design, ShipLayout layout, ModDataStore? data)
        {
            var style = StyleFor(design);
            return Recontour(layout, SlotInputs(design, data), style, HullFor(design, style));
        }

        /// <summary><see cref="Recontour(ShipDesign, ShipLayout, ModDataStore)"/> from the slot inputs, style and hull.</summary>
        public static ShipLayout Recontour(ShipLayout layout, IReadOnlyList<LayoutSlotInput> inputs, ResolvedLayoutStyle style, LayoutHullInput hull)
        {
            var settings = style.ApplyTo(LayoutSettings.Default);
            var parts = HullContour.PartsOf(layout, inputs);
            // Armour-standoff-1219: the armour stands the bulkhead gap and the armour standoff off the parts.
            double gap = style.ArmorClearanceM;
            // The ends the layout was made with, which may be simpler than the style's (see AutoLayoutSolver).
            var outline = HullContour.Outline(parts, gap, hull.ArmorThicknessM, settings.StraddleInsideFraction, 0, layout.Ends);
            var skin = style.SpacedArmor && style.SpacedArmorGapM > 0
                ? HullContour.Outline(parts, gap, hull.ArmorThicknessM, settings.StraddleInsideFraction, style.SpacedArmorGapM, layout.Ends)
                : null;
            var wrapped = layout with
            {
                ArmorOutlineM = outline,
                SpacedArmorOutlineM = skin,
                Slots = layout.Slots.Select(s => s.OnSpine ? s : s with { Side = LayoutRules.SideOf(s.RectM, outline, settings.AreaToleranceM2) }).ToList(),
            };
            var sunk = inputs.Where(i => i.DorsalMount && !i.Scanner).Select(i => i.SlotId).ToHashSet(StringComparer.Ordinal);
            return SpineMounts.Settle(wrapped, hull, style, sunk);
        }

        /// <summary>How many times a drop snaps and lays out again, at most, before it settles.</summary>
        public const int MaxSnapRounds = 3;

        /// <summary>Two slot centres closer than this (metres) count as mirror images.</summary>
        public const double MirrorToleranceM = 1e-3;

        /// <summary>
        /// The slot that mirrors <paramref name="slotId"/> across the centreline, which the designer moves with it, or null. It has
        /// the same component design and footprint. The slot exactly at (x, -y) wins; failing that, the nearest slot of the same
        /// design that is off the centreline and has no mirror of its own (a pair the player split earlier is paired again). A slot
        /// on the centreline has none: it is the odd one out and moves alone. A solar panel on the hull's spine (job
        /// solar-mounts-layout-1219) is mirrored across the plan instead: its twin is the panel of its design on the other side of
        /// the hull (dorsal for ventral) at the same spot along the ship, or failing that the nearest such one along the ship that
        /// has no twin of its own there. A panel of a ring at an angle (job mount-roll-thirds-1220) has none: its ring moves as one
        /// (<see cref="MoveSlot"/>).
        /// </summary>
        public static string? MirrorTwinOf(ShipLayout layout, string slotId)
        {
            var slot = layout.Find(slotId);
            if (slot is { OnSpine: true })
            {
                if (slot.RadialDeg != null)
                    return null;
                var other = layout.Slots
                    .Where(o => o.Spine != SpineMount.None && o.Spine != slot.Spine && o.ComponentDesignId == slot.ComponentDesignId && o.RadialDeg == null
                                && o.SideRing == slot.SideRing)
                    .OrderBy(o => o.SlotId, StringComparer.Ordinal)
                    .ToList();
                bool Level(SlotPlacement a, SlotPlacement b) => Math.Abs(a.RectM.Centre.X - b.RectM.Centre.X) <= MirrorToleranceM;
                return (other.FirstOrDefault(o => Level(o, slot))
                        ?? other.Where(o => !layout.Slots.Any(p => p.OnSpine && p.Spine != o.Spine && p.ComponentDesignId == o.ComponentDesignId && Level(p, o)))
                            .OrderBy(o => Math.Abs(o.RectM.Centre.X - slot.RectM.Centre.X)).FirstOrDefault())?.SlotId;
            }
            if (slot == null || Math.Abs(slot.RectM.Centre.Y) <= MirrorToleranceM)
                return null;
            bool Mirrors(SlotPlacement a, SlotPlacement b)
                => Math.Abs(a.RectM.Centre.X - b.RectM.Centre.X) <= MirrorToleranceM && Math.Abs(a.RectM.Centre.Y + b.RectM.Centre.Y) <= MirrorToleranceM;
            var same = layout.Slots
                .Where(o => !ReferenceEquals(o, slot) && o.ComponentDesignId == slot.ComponentDesignId
                            && Math.Abs(o.RectM.Length - slot.RectM.Length) <= MirrorToleranceM
                            && Math.Abs(o.RectM.Width - slot.RectM.Width) <= MirrorToleranceM)
                .OrderBy(o => o.SlotId, StringComparer.Ordinal)
                .ToList();
            var exact = same.FirstOrDefault(o => Mirrors(o, slot));
            if (exact != null)
                return exact.SlotId;
            var mirror = new Vec2(slot.RectM.Centre.X, -slot.RectM.Centre.Y);
            return same
                .Where(o => Math.Abs(o.RectM.Centre.Y) > MirrorToleranceM && !same.Append(slot).Any(p => !ReferenceEquals(p, o) && Mirrors(p, o)))
                .OrderBy(o => (o.RectM.Centre - mirror).Length)
                .FirstOrDefault()?.SlotId;
        }

        /// <summary>
        /// Moves slot <paramref name="slotId"/> so its centre is at (<paramref name="x"/>, <paramref name="y"/>) and pins it; with
        /// <paramref name="twinId"/>, pins that slot at the mirror image (x, -y) too. A pair never overlaps across the centreline:
        /// the slot stays at least half its width off it (on the side <paramref name="y"/> is, or the side it was on). The copies
        /// standing on its decks (same design, same spot of the plan, another height) always go with it, and its twin's with the twin
        /// (designer-fixes item 4: a stack moves as one). Nothing else moves. False when the design has no layout or no such slot.
        /// </summary>
        public static bool MoveSlot(ShipDesign design, string slotId, string? twinId, double x, double y)
        {
            var layout = design.Layout;
            var slot = layout?.Find(slotId);
            if (slot == null)
                return false;
            var twin = twinId != null && twinId != slotId ? layout!.Find(twinId) : null;
            // Job mount-roll-thirds-1220: a solar panel on the spine moves with its whole ring (its design's panels of its mount at
            // its spot along the ship), each keeping its angle; only the spot along the ship counts.
            if (slot.OnSpine && layout!.Slots.Count(o => InRingWith(o, slot)) > 1)
            {
                foreach (var member in layout.Slots.Where(o => InRingWith(o, slot)).ToList())
                    design.PinSlot(member.SlotId, x, member.RectM.Centre.Y, member.RotationDeg);
                return true;
            }
            // Ship designer 1222b: a thruster of a ring moves along the ship with its whole ring, each keeping its spot round the
            // axis. (Warp drives are internal machinery: a stack of them moves as any other part.)
            bool thruster = design.Components.FirstOrDefault(c => c.design.UniqueID == slot.ComponentDesignId).design?.HasAttribute<NewtonionThrustAtb>() == true;
            if (thruster && EngineRingOf(design, layout!, slotId) is { Count: > 0 } engines)
            {
                double dx = x - slot.RectM.Centre.X;
                foreach (var member in engines.Select(layout!.Find).OfType<SlotPlacement>().ToList())
                    design.PinSlot(member.SlotId, member.RectM.Centre.X + dx, member.RectM.Centre.Y, member.RotationDeg, member.TiltDeg, member.ZM);
                return true;
            }
            // A spine panel stays on the centreline (job solar-mounts-layout-1219); its twin is across the plan, not the centreline.
            if (slot.OnSpine)
                y = 0;
            else if (twin != null)
            {
                double half = slot.RectM.Width / 2;
                double side = y != 0 ? Math.Sign(y) : slot.RectM.Centre.Y < 0 ? -1 : 1;
                if (Math.Abs(y) < half)
                    y = side * half;
            }
            List<SlotPlacement> DecksOf(SlotPlacement bottom) => layout!.Slots
                .Where(o => !ReferenceEquals(o, bottom) && o.ComponentDesignId == bottom.ComponentDesignId
                            && (o.RectM.Centre - bottom.RectM.Centre).Length <= MirrorToleranceM && o.SlotId != twin?.SlotId
                            && o.Spine == bottom.Spine)
                .ToList();
            var decks = DecksOf(slot);
            var twinDecks = twin != null ? DecksOf(twin) : new List<SlotPlacement>();
            design.PinSlot(slotId, x, y, slot.RotationDeg);
            foreach (var deck in decks)
                design.PinSlot(deck.SlotId, x, y, deck.RotationDeg);
            if (twin != null)
            {
                design.PinSlot(twin.SlotId, x, -y, twin.RotationDeg);
                foreach (var deck in twinDecks)
                    design.PinSlot(deck.SlotId, x, -y, deck.RotationDeg);
            }
            return true;
        }

        /// <summary>
        /// Job mount-roll-thirds-1220: whether <paramref name="other"/> stands in one ring with <paramref name="slot"/>: both on the
        /// spine, of one design and one mount (<see cref="SlotPlacement.SideRing"/>), at one spot along the ship.
        /// </summary>
        static bool InRingWith(SlotPlacement other, SlotPlacement slot)
            => other.OnSpine && slot.OnSpine && other.ComponentDesignId == slot.ComponentDesignId && other.SideRing == slot.SideRing
               && Math.Abs(other.RectM.Centre.X - slot.RectM.Centre.X) <= MirrorToleranceM;

        /// <summary>
        /// Job solar-mounts-layout-1219: the Ship Designer's mount switch. Solar panel <paramref name="slotId"/> stands on the hull's
        /// spine, dorsal/ventral (<paramref name="spine"/>, the default), or goes on the sides (<see cref="ShipDesign.SetSideMountSlots"/>).
        /// Job mount-roll-thirds-1220: with <paramref name="mirror"/> every panel of its design mounted as it is goes with it (its
        /// ring, or the pair on the sides: the mount is the ring's roll about the ship's axis); without, it goes alone. The other
        /// panels keep their mounts. False when the design has no layout, no such slot, the slot may not mount on the spine, or it
        /// is mounted that way already.
        /// </summary>
        public static bool MountOnSpine(ShipDesign design, string slotId, bool spine, ModDataStore? data, bool mirror = true)
        {
            var slot = design.Layout?.Find(slotId);
            var component = slot != null ? design.Components.FirstOrDefault(c => c.design.UniqueID == slot.ComponentDesignId).design : null;
            if (slot == null || component == null || slot.SpineMounted == spine)
                return false;
            var input = SlotInput(slotId, component, data);
            if (!LayoutRules.CanMountOnSpine(input) || !LayoutRules.SpineByDefault(input))
                return false;
            var inputs = SlotInputs(design, data);
            bool Panel(SlotPlacement s) => inputs.Any(i => i.SlotId == s.SlotId && LayoutRules.CanMountOnSpine(i) && LayoutRules.SpineByDefault(i));
            var ids = design.Layout!.Slots.Where(s => !s.SpineMounted && Panel(s)).Select(s => s.SlotId).ToHashSet(StringComparer.Ordinal);
            var group = mirror
                ? design.Layout.Slots.Where(s => s.ComponentDesignId == slot.ComponentDesignId && s.SpineMounted == slot.SpineMounted && Panel(s)).Select(s => s.SlotId).ToList()
                : new List<string> { slotId };
            foreach (var id in group)
            {
                if (spine)
                    ids.Remove(id);
                else
                    ids.Add(id);
            }
            design.SetSideMountSlots(ids, data);
            return true;
        }

        /// <summary>
        /// Job dorsal-ventral-sensors-1219: the Ship Designer's mount switch for a sensor or scanner. Slot <paramref name="slotId"/>
        /// sits on top of the hull (<see cref="SpineMount.Dorsal"/>), under it (<see cref="SpineMount.Ventral"/>), or at its usual
        /// mount (<see cref="SpineMount.None"/>). With <paramref name="mirror"/> its mirror twin (<see cref="MirrorTwinOf"/>) goes to
        /// the other side of the hull (dorsal for ventral), so a pair stays balanced, or back to its usual mount with it. The other
        /// scanners keep their mounts (<see cref="ShipDesign.SetSpineMountSlots"/>). False when the design has no layout, no such
        /// slot, the slot is no scanner that may mount on the spine (a solar panel uses <see cref="MountOnSpine"/>), or it is mounted
        /// that way already.
        /// </summary>
        public static bool SetSpineMount(ShipDesign design, string slotId, SpineMount mount, ModDataStore? data, bool mirror = true)
        {
            var slot = design.Layout?.Find(slotId);
            var component = slot != null ? design.Components.FirstOrDefault(c => c.design.UniqueID == slot.ComponentDesignId).design : null;
            if (slot == null || component == null || slot.Spine == mount)
                return false;
            var input = SlotInput(slotId, component, data);
            if (!LayoutRules.CanMountOnSpine(input) || LayoutRules.SpineByDefault(input))
                return false;
            // Item 47 R3: a Command Room may sit on top of the hull, never under it; it has no twin to balance.
            if (mount == SpineMount.Ventral && !LayoutRules.CanMountVentral(input))
                return false;
            var mounts = design.Layout!.Slots.Where(s => s.OnSpine).ToDictionary(s => s.SlotId, s => s.Spine, StringComparer.Ordinal);
            string? twin = mirror && input.Scanner ? MirrorTwinOf(design.Layout, slotId) : null;
            void Set(string id, SpineMount m)
            {
                if (m == SpineMount.None)
                    mounts.Remove(id);
                else
                    mounts[id] = m;
            }
            Set(slotId, mount);
            if (twin != null)
                Set(twin, mount switch { SpineMount.Dorsal => SpineMount.Ventral, SpineMount.Ventral => SpineMount.Dorsal, _ => SpineMount.None });
            design.SetSpineMountSlots(mounts, data);
            return true;
        }

        /// <summary>
        /// Job dorsal-ventral-sensors-1219: the mount after <paramref name="mount"/> in the designer's mount button for a scanner:
        /// its usual mount, then dorsal, then ventral, then back.
        /// </summary>
        public static SpineMount NextScannerMount(SpineMount mount) => mount switch
        {
            SpineMount.None => SpineMount.Dorsal,
            SpineMount.Dorsal => SpineMount.Ventral,
            _ => SpineMount.None,
        };

        /// <summary>
        /// The arrow-key nudge: slot <paramref name="slotId"/> moves by (<paramref name="dx"/>, <paramref name="dy"/>) metres and is
        /// pinned; with <paramref name="mirror"/> its mirror twin (<see cref="MirrorTwinOf"/>) moves by (dx, -dy) so the pair stays
        /// mirrored. Then the rest are laid out again around them, which wraps the armour round the new spot. No snapping, so a
        /// nudge is never undone. False when the design has no layout or no such slot.
        /// </summary>
        public static bool NudgeSlot(ShipDesign design, string slotId, double dx, double dy, ModDataStore? data, bool mirror = true)
        {
            var before = design.Layout;
            var slot = before?.Find(slotId);
            if (slot == null)
                return false;
            string? twin = mirror ? MirrorTwinOf(before!, slotId) : null;
            MoveSlot(design, slotId, twin, slot.RectM.Centre.X + dx, slot.RectM.Centre.Y + dy);
            Settle(design, before!, new[] { slotId }, data);
            return true;
        }

        /// <summary>
        /// The stack slot <paramref name="slotId"/> is in: the copies of one component at one station (same design, centres the
        /// same distance along the ship), which the 3D scene stands round the ship's axis as one unit; the slot alone when it has
        /// no copies there.
        /// </summary>
        public static List<string> StackOf(ShipLayout layout, string slotId)
        {
            var slot = layout.Find(slotId);
            if (slot == null)
                return new List<string>();
            return layout.Slots
                .Where(o => o.SlotId == slotId || o.ComponentDesignId == slot.ComponentDesignId
                            && Math.Abs(o.RectM.Centre.X - slot.RectM.Centre.X) <= MirrorToleranceM)
                .Select(o => o.SlotId)
                .ToList();
        }

        /// <summary>
        /// The obvious spots along the ship for slot <paramref name="slotId"/>'s centre X, sorted aft to fore (designer snap buttons):
        /// against every other slot (its mirror twin, the rest of its stack (<see cref="StackOf"/>) and anything mounted on them left
        /// out; for a part inside the armour, only the other inside parts) just in front of it, our front edge in line
        /// with its front edge, our centre on its centre, our back edge in line with its back edge, and just behind it, the gap
        /// being the style's bulkhead gap; and the middle of the hull's length.
        /// </summary>
        public static List<double> AlongStops(ShipDesign design, ShipLayout layout, string slotId)
        {
            var slot = layout.Find(slotId);
            var stops = new List<double>();
            if (slot == null)
                return stops;
            var together = StackOf(layout, slotId);
            if (MirrorTwinOf(layout, slotId) is { } twin)
                together.Add(twin);
            double gap = Math.Max(0, StyleFor(design).BulkheadGapM);
            double half = slot.RectM.Length / 2;
            foreach (var other in layout.Slots)
            {
                if (together.Contains(other.SlotId) || other.MountedOnSlotId != null && together.Contains(other.MountedOnSlotId))
                    continue;
                // A part inside the armour snaps against the other inside parts only: the guns and sensors on the armour move
                // with the hull's shape, so chasing them would never end at the front (designer overhaul point 7).
                if (slot.Side == SlotSide.Inside && other.Side != SlotSide.Inside)
                    continue;
                var r = other.RectM;
                stops.Add(r.MaxX + gap + half);
                stops.Add(r.MaxX - half);
                stops.Add(r.Centre.X);
                stops.Add(r.MinX + half);
                stops.Add(r.MinX - gap - half);
            }
            var bounds = layout.ArmorOutlineM.Bounds;
            stops.Add((bounds.MinX + bounds.MaxX) / 2);
            return Distinct(stops);
        }

        /// <summary>
        /// The obvious distances from the centreline for slot <paramref name="slotId"/>'s centre (|Y|, sorted inward to outward;
        /// designer snap buttons). Close to the centreline: on it, and its inner edge on it. Against each slot alongside it (one
        /// whose fore-aft span meets ours, its mirror twin left out; every slot when none is): our outer edge in line with its outer
        /// edge, and our inner edge on its outer edge. And where the armour line would be if this slot (and its twin) were not pushing
        /// it out (the outline wrapped round the rest, <see cref="Recontour"/>, at its widest over our span): an internal slot just
        /// inside it (the armour and the bulkhead gap kept), any other with its centre on it (half in, half out).
        /// </summary>
        public static List<double> AcrossStops(ShipDesign design, ShipLayout layout, string slotId, ModDataStore? data)
        {
            var slot = layout.Find(slotId);
            var stops = new List<double>();
            if (slot == null)
                return stops;
            string? twin = MirrorTwinOf(layout, slotId);
            double half = slot.RectM.Width / 2;
            stops.Add(0);
            stops.Add(half);
            var others = layout.Slots.Where(o => o.SlotId != slotId && o.SlotId != twin && o.MountedOnSlotId != slotId).ToList();
            var alongside = others.Where(o => o.RectM.MinX < slot.RectM.MaxX && o.RectM.MaxX > slot.RectM.MinX).ToList();
            foreach (var other in alongside.Count > 0 ? alongside : others)
            {
                double outer = Math.Max(Math.Abs(other.RectM.MinY), Math.Abs(other.RectM.MaxY));
                stops.Add(outer - half);
                stops.Add(outer + half);
            }

            var rest = layout with { Slots = layout.Slots.Where(o => o.SlotId != slotId && o.SlotId != twin).ToList() };
            if (rest.Slots.Count > 0)
            {
                var outline = Recontour(design, rest, data).ArmorOutlineM;
                double side = slot.RectM.Centre.Y < 0 ? -1 : 1;
                double edge = HalfWidthOver(outline, slot.RectM.MinX, slot.RectM.MaxX, side);
                if (edge > 0)
                {
                    var style = StyleFor(design);
                    var input = SlotInputs(design, data).FirstOrDefault(i => i.SlotId == slotId);
                    var kind = input != null ? LayoutRules.ClassifyKind(input) : LayoutMountKind.Internal;
                    stops.Add(kind == LayoutMountKind.Internal
                        ? edge - HullFor(design, style).ArmorThicknessM - style.ArmorClearanceM - half
                        : edge);
                    // Ship designer 1224: an engine beside the hull, as near as its plume passes clear.
                    if (input != null && LayoutRules.HasPlume(input))
                    {
                        var beside = slot.RectM with { Centre = new Vec2(slot.RectM.Centre.X, side * (edge + half)) };
                        stops.Add(edge + half + LayoutRules.PlumeStandoffM(input, beside, side > 0 ? LayoutFace.Port : LayoutFace.Starboard, outline, style.ApplyTo(LayoutSettings.Default)));
                    }
                }
            }
            return Distinct(stops.Where(y => y >= 0));
        }

        /// <summary>The outline's widest |Y| on one side (<paramref name="side"/> +1 port, -1 starboard) between two X, sampled; 0 when it misses.</summary>
        static double HalfWidthOver(Polygon2 outline, double minX, double maxX, double side)
        {
            var v = outline.Vertices;
            double widest = 0;
            const int Samples = 9;
            for (int k = 0; k < Samples; k++)
            {
                double x = minX + (maxX - minX) * k / (Samples - 1);
                for (int i = 0; i < v.Count; i++)
                {
                    var p = v[i];
                    var q = v[(i + 1) % v.Count];
                    if (x < Math.Min(p.X, q.X) || x > Math.Max(p.X, q.X))
                        continue;
                    double y = p.X == q.X ? (side > 0 ? Math.Max(p.Y, q.Y) : Math.Min(p.Y, q.Y)) : p.Y + (q.Y - p.Y) * (x - p.X) / (q.X - p.X);
                    if (y * side > widest)
                        widest = y * side;
                }
            }
            return widest;
        }

        static List<double> Distinct(IEnumerable<double> values)
        {
            var sorted = new List<double>();
            foreach (double value in values.OrderBy(x => x))
                if (sorted.Count == 0 || value - sorted[^1] > SnapStepToleranceM)
                    sorted.Add(value);
            return sorted;
        }

        /// <summary>Stops closer than this count as one, and a snap moves at least this far.</summary>
        public const double SnapStepToleranceM = 0.01;

        /// <summary>
        /// The designer's Fore/Aft snap buttons: slot <paramref name="slotId"/> jumps to the next of its <see cref="AlongStops"/> fore
        /// (or aft), is pinned there, and the rest are laid out again; its mirror twin and the rest of its stack (<see cref="StackOf"/>)
        /// follow, each keeping its distance from the centreline, unless <paramref name="mirror"/> is false (Shift: it moves alone).
        /// False when there is no further stop that way (nothing moves).
        /// </summary>
        public static bool SnapAlong(ShipDesign design, string slotId, bool fore, ModDataStore? data, bool mirror = true)
            => SnapAlong(design, slotId, fore, data, mirror, EndStepM, out _);

        /// <summary>How far Fore (Aft) moves the front (rear) part, with no part further that way (designer overhaul point 7), metres.</summary>
        public const double EndStepM = 1.0;

        /// <summary>The end step with Ctrl held, metres.</summary>
        public const double FineEndStepM = 0.25;

        /// <summary>
        /// <see cref="SnapAlong(ShipDesign, string, bool, ModDataStore?, bool)"/>, saying what it did in <paramref name="message"/>. With
        /// no stop further that way (the front part's Fore, the rear part's Aft) the part steps <paramref name="endStepM"/> further
        /// instead, past the end, and the armour follows it (designer overhaul point 7); with a step of 0 nothing moves. The other
        /// parts stay where they are unless the move overlaps them (<see cref="Settle"/>).
        /// </summary>
        public static bool SnapAlong(ShipDesign design, string slotId, bool fore, ModDataStore? data, bool mirror, double endStepM, out string message)
        {
            var layout = design.Layout;
            var slot = layout?.Find(slotId);
            message = "";
            if (slot == null)
                return false;
            double x = slot.RectM.Centre.X;
            var stops = AlongStops(design, layout!, slotId);
            double? next = fore ? stops.Where(s => s > x + SnapStepToleranceM).Cast<double?>().FirstOrDefault()
                : stops.Where(s => s < x - SnapStepToleranceM).Cast<double?>().LastOrDefault();
            string way = fore ? "fore" : "aft";
            // Ship designer 1222b (beads on a string): a part inside the hull never passes a part it would meet along the spine.
            if (slot.Side == SlotSide.Inside && !IsEngine(design, slot) && PushAlong(design, slotId, fore, data, mirror, endStepM, next, out message) is { } pushed)
                return pushed;
            if (next != null)
                message = string.Format(System.Globalization.CultureInfo.InvariantCulture, "Moved {0} {1:0.##} m to the next spot against a part.", way, Math.Abs(next.Value - x));
            else if (endStepM > 0)
            {
                next = x + (fore ? endStepM : -endStepM);
                message = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "No part further {0}: stepped {1:0.##} m past the {2}; the armour follows.", way, endStepM, fore ? "nose end" : "stern end");
            }
            else
            {
                message = $"No part further {way}: nothing to snap to.";
                return false;
            }
            MoveSlot(design, slotId, mirror ? MirrorTwinOf(layout!, slotId) : null, next.Value, slot.RectM.Centre.Y);
            if (mirror)
                foreach (var other in StackOf(layout!, slotId).Where(id => id != slotId).Select(id => layout!.Find(id)!))
                    design.PinSlot(other.SlotId, next.Value, other.RectM.Centre.Y, other.RotationDeg);
            Settle(design, layout!, StackOf(layout!, slotId), data);
            return true;
        }

        /// <summary>Whether <paramref name="slot"/> holds an engine of <paramref name="design"/>.</summary>
        static bool IsEngine(ShipDesign design, SlotPlacement slot)
            => design.Components.FirstOrDefault(c => c.design.UniqueID == slot.ComponentDesignId).design is { } component && CategoryOf(component) == CoreCategory.Engines;

        /// <summary>
        /// Ship designer 1222b (beads on a string): whether two parts would meet moving along the spine: they overlap across the ship and
        /// share some height. A part radially clear of another (a ring of radial tanks moved Out past a core part's side, a core part
        /// tucked inside an engine ring) may slide alongside it; one that is not pushes it.
        /// </summary>
        public static bool BlocksAlongSpine(SlotPlacement a, SlotPlacement b)
            => Math.Min(a.RectM.MaxY, b.RectM.MaxY) - Math.Max(a.RectM.MinY, b.RectM.MinY) > SnapStepToleranceM && a.SharesHeightWith(b);

        /// <summary>
        /// Ship designer 1222b (beads on a string): Fore (Aft) on a part inside the hull. It moves with its stack and mirror twin
        /// (unless <paramref name="mirror"/> is false). When a part it would meet (<see cref="BlocksAlongSpine"/>: an inside part, or
        /// going aft, a stern engine) is ahead that way, it slides up to that part, the bulkhead gap kept (or to the nearer of
        /// <paramref name="stop"/>); already against it, it pushes: it and every part wholly that way of it (and the parts mounted on
        /// them) move <paramref name="endStepM"/> on together, opening a gap behind it, never passing one another (pushed aft against
        /// the stern, the stern engines go too: the ship grows aft and nothing ends behind them). The parts that
        /// move are pinned; the rest stay (<see cref="Settle"/>). Null when nothing ahead blocks it (the usual stops apply, so it may
        /// slide alongside a part it is radially clear of).
        /// </summary>
        static bool? PushAlong(ShipDesign design, string slotId, bool fore, ModDataStore? data, bool mirror, double endStepM, double? stop, out string message)
        {
            message = "";
            var layout = design.Layout!;
            var slot = layout.Find(slotId)!;
            var group = new HashSet<string>(StackOf(layout, slotId), StringComparer.Ordinal) { slotId };
            if (mirror && MirrorTwinOf(layout, slotId) is { } twin)
            {
                group.Add(twin);
                group.UnionWith(StackOf(layout, twin));
            }
            var members = group.Select(layout.Find).OfType<SlotPlacement>().ToList();
            double front = members.Max(m => m.RectM.MaxX), back = members.Min(m => m.RectM.MinX);
            const double Tol = 1e-6;
            var blockers = layout.Slots.Where(o => !group.Contains(o.SlotId) && o.MountedOnSlotId == null && !o.OnSpine
                                                   && (o.Side == SlotSide.Inside || !fore && IsEngine(design, o))
                                                   && (fore ? o.RectM.MinX >= front - Tol : o.RectM.MaxX <= back + Tol)
                                                   && members.Any(m => BlocksAlongSpine(m, o))).ToList();
            if (blockers.Count == 0)
                return null;
            double gap = Math.Max(0, StyleFor(design).BulkheadGapM);
            double room = fore ? blockers.Min(o => o.RectM.MinX) - gap - front : back - gap - blockers.Max(o => o.RectM.MaxX);
            string way = fore ? "fore" : "aft";
            double dx;
            var moved = new HashSet<string>(group, StringComparer.Ordinal);
            if (room > SnapStepToleranceM)
            {
                double x = slot.RectM.Centre.X;
                double reach = stop is double s && Math.Abs(s - x) < room - SnapStepToleranceM ? Math.Abs(s - x) : room;
                dx = fore ? reach : -reach;
                message = string.Format(System.Globalization.CultureInfo.InvariantCulture, "Slid {0} {1:0.##} m, up to the next part.", way, reach);
            }
            else
            {
                if (!(endStepM > 0))
                {
                    message = $"Against the next part {way}: nothing to snap to.";
                    return false;
                }
                dx = fore ? endStepM : -endStepM;
                // Everything wholly that way of it goes with it, so nothing passes anything: a gap opens behind it.
                foreach (var o in layout.Slots.Where(o => o.MountedOnSlotId == null && !o.OnSpine
                                                          && (fore ? o.RectM.MinX >= front - Tol : o.RectM.MaxX <= back + Tol)))
                    moved.Add(o.SlotId);
                message = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Pushed {0} {1:0.##} m with every part {0} of it; a gap opens behind it.", way, endStepM);
            }
            foreach (var o in layout.Slots.Where(o => o.MountedOnSlotId != null && moved.Contains(o.MountedOnSlotId)).ToList())
                moved.Add(o.SlotId);
            foreach (var o in layout.Slots.Where(o => moved.Contains(o.SlotId)).ToList())
                design.PinSlot(o.SlotId, o.RectM.Centre.X + dx, o.RectM.Centre.Y, o.RotationDeg, o.TiltDeg, o.ZM);
            Settle(design, layout, moved, data);
            return true;
        }

        /// <summary>
        /// Ship designer 1224: how the copies of a part inside the hull at slot <paramref name="slotId"/>'s station stand (<see cref="StackOf"/>):
        /// true side by side (port and starboard of the centreline), false in decks on it. Null when there is nothing to choose: a
        /// part outside the hull or through its armour, one alone there, or one laid across the ship.
        /// </summary>
        public static bool? IsSideBySide(ShipDesign design, string slotId, ModDataStore? data)
        {
            var layout = design.Layout;
            var input = SlotInputs(design, data).FirstOrDefault(i => i.SlotId == slotId);
            if (layout?.Find(slotId) == null || input == null || input.SpansBeam || LayoutRules.ClassifyKind(input) != LayoutMountKind.Internal)
                return null;
            var group = StackOf(layout, slotId).Select(id => layout.Find(id)!).ToList();
            return group.Count < 2 ? null : group.Any(s => Math.Abs(s.RectM.Centre.Y) > MirrorToleranceM);
        }

        /// <summary>
        /// Ship designer 1224: the designer's Arrangement switch. The copies of a part inside the hull at slot <paramref name="slotId"/>'s
        /// station stand side by side: half of them each side of the centreline, in decks alike, an odd one left on it, close in or
        /// just clear of a part they share the station with (a long gun they flank). Or they stand in decks on the centreline again.
        /// They stay at their station, are pinned there, and keep the arrangement when the design is laid out again
        /// (<see cref="SlotPlacement.SideBySide"/>); the rest settle round them (<see cref="Settle"/>). False, and why in
        /// <paramref name="message"/>, when there is nothing to arrange (<see cref="IsSideBySide"/>), they stand so already, or the
        /// hull's fixed diameter is too low for them in decks.
        /// </summary>
        public static bool SetSideBySide(ShipDesign design, string slotId, bool sideBySide, ModDataStore? data, out string message)
        {
            message = "";
            if (IsSideBySide(design, slotId, data) is not { } now || now == sideBySide)
            {
                message = "Nothing to arrange: only copies of a part inside the hull, at one spot along the ship, stand in decks or side by side.";
                return false;
            }
            var before = design.Layout!;
            var group = StackOf(before, slotId).Select(id => before.Find(id)!).OrderBy(s => s.SlotId, StringComparer.Ordinal).ToList();
            double x = before.Find(slotId)!.RectM.Centre.X, width = group[0].RectM.Width, height = group[0].HeightM;
            var style = StyleFor(design);
            var hull = HullFor(design, style);
            double gap = Math.Max(0, style.ApplyTo(LayoutSettings.Default).InternalSpacingM);
            double Tall(int decks) => decks * height + (decks - 1) * gap;
            int middle = sideBySide ? group.Count % 2 : group.Count, each = (group.Count - middle) / 2;
            double room = hull.DiameterM - 2 * (hull.ArmorThicknessM + style.ArmorClearanceM);
            if (hull.FixedDiameter && Tall(Math.Max(middle, each)) > room + SnapStepToleranceM && !sideBySide)
            {
                message = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Too tall in decks: {0:0.##} m, and the hull's fixed diameter leaves {1:0.##} m.", Tall(middle), room);
                return false;
            }
            // Clear of the parts they stand beside, which stay where they are: those on the centreline at their station and height.
            double off = middle > 0 ? width + gap : (width + gap) / 2;
            if (sideBySide && middle == 0)
                foreach (var o in before.Slots.Where(o => !group.Contains(o) && !o.OnSpine && o.MountedOnSlotId == null
                                                          && Math.Min(o.RectM.MaxX, group[0].RectM.MaxX) - Math.Max(o.RectM.MinX, group[0].RectM.MinX) > SnapStepToleranceM
                                                          && o.RectM.MinY < 0 && o.RectM.MaxY > 0))
                    off = Math.Max(off, Math.Max(-o.RectM.MinY, o.RectM.MaxY) + gap + width / 2);
            void Stand(IEnumerable<SlotPlacement> decks, int count, double y)
            {
                double z = -Tall(count) / 2 + height / 2;
                foreach (var part in decks)
                {
                    design.PinSlot(part.SlotId, x, y, part.RotationDeg, part.TiltDeg, z);
                    z += height + gap;
                }
            }
            Stand(group.Take(middle), middle, 0);
            Stand(group.Skip(middle).Take(each), each, off);
            Stand(group.Skip(middle + each), each, -off);
            var ids = group.Select(s => s.SlotId).ToHashSet(StringComparer.Ordinal);
            design.Layout = design.Layout! with { Slots = design.Layout.Slots.Select(s => ids.Contains(s.SlotId) ? s with { SideBySide = sideBySide } : s).ToList() };
            Settle(design, before, ids, data);
            message = sideBySide ? "Side by side: port and starboard of the centreline." : "In decks on the centreline.";
            return true;
        }

        /// <summary>
        /// The designer's In/Out snap buttons: slot <paramref name="slotId"/> jumps to the next of its <see cref="AcrossStops"/> out
        /// from the centreline (or in), on the side it is on (port when on the centreline), is pinned there, and the rest are laid
        /// out again; its mirror twin takes the mirror spot unless <paramref name="mirror"/> is false. Ship designer 1224: Out on copies
        /// standing in decks on the centreline splits them into a pair each side of it, and In on such a pair as close in as it goes
        /// stands them in decks again (<see cref="SetSideBySide"/>); without <paramref name="mirror"/> the decks move as one. False
        /// when there is no further stop that way.
        /// </summary>
        public static bool SnapAcross(ShipDesign design, string slotId, bool outward, ModDataStore? data, bool mirror = true)
            => SnapAcross(design, slotId, outward, data, mirror, out _);

        /// <summary><see cref="SnapAcross(ShipDesign, string, bool, ModDataStore?, bool)"/>, saying what it did in <paramref name="message"/>.</summary>
        public static bool SnapAcross(ShipDesign design, string slotId, bool outward, ModDataStore? data, bool mirror, out string message)
        {
            var layout = design.Layout;
            var slot = layout?.Find(slotId);
            message = "";
            if (slot == null)
                return false;
            // ADA-340: an engine of a ring widens or tightens the whole ring, which stays even and symmetric about its axis.
            if (mirror && EngineRingOf(design, layout!, slotId) is { Count: > 0 } ring)
                return ScaleRing(design, ring, outward, data, out message);
            // A panel of a ring on the hull's skin stands out from the hull as far as its span: In and Out do not move it.
            if (slot.OnSpine && layout!.Slots.Count(o => InRingWith(o, slot)) > 1)
            {
                message = "A ring of panels stands on the hull's skin: In and Out do not move it. Fore and Aft slide it along the hull.";
                return false;
            }
            var abreast = mirror ? IsSideBySide(design, slotId, data) : null;
            if (outward && abreast == false)
                return SetSideBySide(design, slotId, true, data, out message);
            double y = Math.Abs(slot.RectM.Centre.Y);
            double side = slot.RectM.Centre.Y < -MirrorToleranceM ? -1 : 1;
            string? twin = mirror ? MirrorTwinOf(layout!, slotId) : null;
            // A pair cannot meet closer than half a width off the centreline (MoveSlot), so those stops are skipped.
            double least = twin != null ? slot.RectM.Width / 2 - SnapStepToleranceM : 0;
            // Copies either side of one left on the centreline come no closer than beside it.
            if (abreast == true && twin != null && StackOf(layout!, slotId).Any(id => Math.Abs(layout!.Find(id)!.RectM.Centre.Y) <= MirrorToleranceM))
                least = slot.RectM.Width - SnapStepToleranceM;
            var stops = AcrossStops(design, layout!, slotId, data).Where(s => s >= least).ToList();
            double? next = outward ? stops.Where(s => s > y + SnapStepToleranceM).Cast<double?>().FirstOrDefault()
                : stops.Where(s => s < y - SnapStepToleranceM).Cast<double?>().LastOrDefault();
            if (next == null && !outward && abreast == true && twin != null)
                return SetSideBySide(design, slotId, false, data, out message);
            if (next == null)
            {
                message = outward ? "Already at the outermost spot: nothing further out to snap to."
                    : twin != null ? "Already as close to the centreline as its mirror twin allows." : "Already on the centreline.";
                return false;
            }
            message = string.Format(System.Globalization.CultureInfo.InvariantCulture, "Moved {0} {1:0.##} m.", outward ? "out" : "in", Math.Abs(next.Value - y));
            MoveSlot(design, slotId, twin, slot.RectM.Centre.X, side * next.Value);
            Settle(design, layout!, new[] { slotId }, data);
            return true;
        }

        /// <summary>
        /// ADA-340: the engines of the ring slot <paramref name="slotId"/> stands in (designer-fixes item 2: three or more of one engine
        /// design round the stern at one spot along the ship), in slot order; empty when it is not an engine of a ring. The ring's
        /// engines are of one design and one size, at one spot along the ship, and spread both across the ship and up and down
        /// (copies stacked in decks at one spot of the plan are no ring).
        /// </summary>
        public static List<string> EngineRingOf(ShipDesign design, ShipLayout layout, string slotId)
        {
            var slot = layout.Find(slotId);
            var component = slot != null ? design.Components.FirstOrDefault(c => c.design.UniqueID == slot.ComponentDesignId).design : null;
            if (slot == null || slot.OnSpine || component == null || CategoryOf(component) != CoreCategory.Engines)
                return new List<string>();
            var ring = layout.Slots.Where(o => !o.OnSpine && o.ComponentDesignId == slot.ComponentDesignId
                                               && Math.Abs(o.RectM.Centre.X - slot.RectM.Centre.X) <= MirrorToleranceM
                                               && Math.Abs(o.RectM.Length - slot.RectM.Length) <= MirrorToleranceM
                                               && Math.Abs(o.RectM.Width - slot.RectM.Width) <= MirrorToleranceM).ToList();
            bool spreadAcross = ring.Any(o => Math.Abs(o.RectM.Centre.Y - slot.RectM.Centre.Y) > MirrorToleranceM);
            bool spreadUp = ring.Any(o => Math.Abs(o.ZM - slot.ZM) > MirrorToleranceM);
            if (ring.Count < 3 || !spreadAcross || !spreadUp)
                return new List<string>();
            return ring.Select(o => o.SlotId).OrderBy(id => id, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// ADA-340: the designer's In and Out on an engine of a ring (<see cref="EngineRingOf"/>): every engine of the ring moves
        /// straight in or out from the ring's axis by <see cref="RingStep"/>, keeping its angle, so the ring stays even and
        /// symmetric. Tightening stops where two engines would overlap. Each is pinned at its new spot and height and the rest settle
        /// round them (<see cref="Settle"/>). False when the ring cannot tighten further.
        /// </summary>
        public static bool ScaleRing(ShipDesign design, IReadOnlyList<string> ring, bool outward, ModDataStore? data, out string message)
        {
            var before = design.Layout!;
            var members = ring.Select(before.Find).OfType<SlotPlacement>().ToList();
            double cy = members.Average(m => m.RectM.Centre.Y), cz = members.Average(m => m.ZM);
            double radius = members.Average(m => Math.Sqrt(Math.Pow(m.RectM.Centre.Y - cy, 2) + Math.Pow(m.ZM - cz, 2)));
            double step = RingStep(members[0]);
            double next = outward ? radius + step : radius - step;
            var angles = members.Select(m => Math.Atan2(m.ZM - cz, m.RectM.Centre.Y - cy)).ToList();
            bool Clear(double r)
            {
                for (int a = 0; a < members.Count; a++)
                    for (int b = a + 1; b < members.Count; b++)
                    {
                        double dy = Math.Abs(r * (Math.Cos(angles[a]) - Math.Cos(angles[b])));
                        double dz = Math.Abs(r * (Math.Sin(angles[a]) - Math.Sin(angles[b])));
                        if (dy < members[a].RectM.Width - LayoutSettings.Default.DistanceToleranceM
                            && dz < members[a].HeightM - LayoutSettings.Default.DistanceToleranceM)
                            return false;
                    }
                return true;
            }
            if (!outward && (next <= 0 || !Clear(next)))
            {
                message = "The ring is as tight as it goes: its engines would overlap.";
                return false;
            }
            for (int k = 0; k < members.Count; k++)
                design.PinSlot(members[k].SlotId, members[k].RectM.Centre.X, cy + next * Math.Cos(angles[k]), members[k].RotationDeg,
                    zM: cz + next * Math.Sin(angles[k]));
            Settle(design, before, ring, data);
            message = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "The ring of {0} moved {1} {2:0.##} m, to {3:0.##} m from its axis; it stays even.", members.Count, outward ? "out" : "in", step, next);
            return true;
        }

        /// <summary>ADA-340: how far one In or Out moves a ring's engines from its axis: half the engine's larger size across, metres.</summary>
        public static double RingStep(SlotPlacement engine) => Math.Max(engine.RectM.Width, engine.HeightM) / 2;

        /// <summary>
        /// <see cref="DropSlot(ShipDesign, string, ModDataStore, bool, string)"/>, then (designer overhaul Q6), when snapping, an outer
        /// part the drop left with an error it did not have before goes on to the nearest valid spot (<see cref="ValidSpot"/>), and
        /// <paramref name="message"/> says so; it says why when no valid spot is near. Null when there was nothing to say.
        /// <paramref name="dragStart"/>: the layout before the drag began (see <see cref="DropSlot(ShipDesign, string, ModDataStore, bool, string, ShipLayout)"/>).
        /// </summary>
        public static bool DropSlot(ShipDesign design, string slotId, ModDataStore? data, bool snap, string? twinId, out string? message,
            ShipLayout? dragStart = null)
        {
            message = null;
            var start = dragStart ?? design.Layout;
            if (!DropSlot(design, slotId, data, snap, twinId, dragStart))
                return false;
            if (!snap)
                return true;
            var errorsBefore = start != null ? new LayoutValidator().Validate(start, SlotInputs(design, data), StyleFor(design)).Errors
                .Select(e => (e.Code, e.SlotId)).ToHashSet() : new HashSet<(LayoutIssueCode, string)>();
            var dropped = design.Layout!.Find(slotId)!;
            var newErrors = design.ValidateLayout(data).Errors
                .Where(e => (e.SlotId == slotId || e.SlotId == twinId) && !errorsBefore.Contains((e.Code, e.SlotId))).ToList();
            if (newErrors.Count == 0)
                return true;
            if (FixSlot(design, slotId, data))
            {
                var now = design.Layout!.Find(slotId)!;
                message = FormattableString.Invariant($"Moved {(now.RectM.Centre - dropped.RectM.Centre).Length:0.#} m to the nearest spot with a clear arc and an allowed face")
                          + (now.TiltDeg != 0 ? FormattableString.Invariant($", turned {now.TiltDeg:0}°.") : ".");
            }
            else
                message = "No valid spot near here: " + newErrors[0].Code + ".";
            return true;
        }

        /// <summary>
        /// What the designer does when a dragged slot is let go: the rest are laid out around it where it was dropped, then, with
        /// <paramref name="snap"/>, it snaps against the slot it is next to (<see cref="LayoutSnap.SnapSlot"/>; a straddler onto the
        /// armour), is pinned there and the rest are laid out again, until it stays put (at most <see cref="MaxSnapRounds"/> times).
        /// With <paramref name="twinId"/> (its mirror twin, see <see cref="MirrorTwinOf"/>) the twin is left out of the snap and
        /// pinned at the mirror image of wherever the slot ends up. When snapping, a surface, external or straddling slot that is
        /// not mounted on another is first turned to point out of the armour face it is on (<see cref="LayoutRules.OutwardFace"/>,
        /// <see cref="LayoutRules.RotationFor"/>), and its twin takes the mirrored turn. False when the design has no layout or no such slot.
        /// <paramref name="dragStart"/> (designer-fixes-1218): the layout before the drag began, which the rest are settled against
        /// (<see cref="Settle"/>): the armour followed the slot while it was dragged (<see cref="Recontour(ShipDesign, ShipLayout, ModDataStore)"/>),
        /// so an outer part that shape change left with an error (the Tug's solar panel in front of a nose shortened to its sensor)
        /// counts as left with a new error, and is placed again. Without it, the layout now.
        /// </summary>
        public static bool DropSlot(ShipDesign design, string slotId, ModDataStore? data, bool snap, string? twinId = null, ShipLayout? dragStart = null)
        {
            var before = dragStart ?? design.Layout;
            var dropped = design.Layout?.Find(slotId);
            if (dropped == null || before == null)
                return false;
            if (twinId != null)
                MoveSlot(design, slotId, twinId, dropped.RectM.Centre.X, dropped.RectM.Centre.Y);
            Settle(design, before!, new[] { slotId }, data);
            if (!snap)
                return true;
            var inputs = SlotInputs(design, data);
            var style = StyleFor(design);
            double armorM = HullFor(design, style).ArmorThicknessM;
            var input = inputs.FirstOrDefault(i => i.SlotId == slotId);
            bool exposed = input != null && input.MountedOnSlotId == null && LayoutRules.ClassifyKind(input) != LayoutMountKind.Internal;
            for (int round = 0; round < MaxSnapRounds; round++)
            {
                var slot = design.Layout!.Find(slotId);
                if (slot == null)
                    break;
                // A surface, external or straddling slot turns to point out of the armour face it was dropped on; its twin
                // takes the mirrored turn. (Not a panel of a ring at an angle, job mount-roll-thirds-1220: its angle points it.)
                if (exposed && slot.RadialDeg == null)
                {
                    var face = LayoutRules.OutwardFace(slot.RectM, design.Layout.ArmorOutlineM);
                    int rotation = LayoutRules.RotationOn(input!, face);
                    if (rotation != slot.RotationDeg)
                    {
                        design.PinSlot(slotId, slot.RectM.Centre.X, slot.RectM.Centre.Y, rotation);
                        var twin = twinId != null ? design.Layout.Find(twinId) : null;
                        if (twin != null)
                            design.PinSlot(twin.SlotId, twin.RectM.Centre.X, twin.RectM.Centre.Y, LayoutRules.RotationOn(input!, LayoutRules.MirrorFace(face)));
                        Settle(design, before!, new[] { slotId }, data);
                        slot = design.Layout.Find(slotId)!;
                    }
                }
                var to = LayoutSnap.SnapSlot(design.Layout, slotId, inputs, style, armorM, twinId);
                if (to == null || to.Value.Centre == slot.RectM.Centre)
                    break;
                MoveSlot(design, slotId, twinId, to.Value.Centre.X, to.Value.Centre.Y);
                Settle(design, before!, new[] { slotId }, data);
            }
            return true;
        }

        /// <summary>Two rows whose parts' centres along the ship are closer than this (metres) are level: the list keeps the order it has
        /// (<see cref="ReorderRowByPlan"/>), so a part dropped level with another does not flip it.</summary>
        public const double ReorderMarginM = 1e-3;

        /// <summary>
        /// Designer overhaul phase 4 (plan to list, Q2): after slot <paramref name="slotId"/> was moved along the ship, its row moves in
        /// the design's component list to where it stands on the plan, by the centres of the rows' parts: the place that leaves the
        /// fewest other rows on the wrong side of it, the nearest one when several do as well. Ship designer 1224: every part counts,
        /// inside or outside the armour, engines too. Nothing moves on the plan: slot ids do not depend on the order of other
        /// designs' rows, and it never passes another row of its own design. False when the row stayed where it was.
        /// </summary>
        public static bool ReorderRowByPlan(ShipDesign design, string? slotId, ModDataStore? data)
        {
            var layout = design.Layout;
            var rows = design.Components;
            int moved = slotId == null || layout == null ? -1
                : Enumerable.Range(0, rows.Count).Cast<int?>().FirstOrDefault(row => RowSlots(rows, row!.Value).Contains(slotId)) ?? -1;
            if (moved < 0)
                return false;
            int to = RowPlace(rows, moved, RowStations(rows, layout!));
            if (to == moved)
                return false;
            var item = rows[moved];
            rows.RemoveAt(moved);
            rows.Insert(to, item);
            return true;
        }

        static IEnumerable<string> RowSlots(List<(ComponentDesign design, int count)> rows, int row)
            => Enumerable.Range(0, rows[row].count).Select(n => ShipFactory.SlotIdFor(rows, row, n));

        /// <summary>Each row's place along the ship: the mean of its parts' centres in <paramref name="layout"/>; null when it has none there.</summary>
        static double?[] RowStations(List<(ComponentDesign design, int count)> rows, ShipLayout layout)
            => Enumerable.Range(0, rows.Count).Select(row => RowSlots(rows, row).Select(layout.Find).OfType<SlotPlacement>()
                .Select(p => (double?)p.RectM.Centre.X).Average()).ToArray();

        /// <summary>
        /// Where row <paramref name="moved"/> belongs among the others by <paramref name="station"/>, as its index once it has left its old
        /// place: the fewest rows out of order with it, then the nearest to where it is. It does not pass a row of its own design.
        /// </summary>
        static int RowPlace(List<(ComponentDesign design, int count)> rows, int moved, double?[] station)
        {
            if (station[moved] is not { } at)
                return moved;
            var others = Enumerable.Range(0, rows.Count).Where(row => row != moved).ToList();
            bool Own(int row) => rows[row].design.UniqueID == rows[moved].design.UniqueID;
            int first = others.FindLastIndex(row => row < moved && Own(row)) + 1;
            int last = others.FindIndex(row => row > moved && Own(row));
            if (last < 0)
                last = others.Count;
            int Wrong(int place) => others.Where((row, i) => i < place ? station[row] < at - ReorderMarginM : station[row] > at + ReorderMarginM).Count();
            return Enumerable.Range(first, last - first + 1).OrderBy(Wrong).ThenBy(place => Math.Abs(place - moved)).First();
        }

        /// <summary>
        /// Ship designer 1224: where each row's parts stand when the design's style alone orders them (<see cref="ResolvedLayoutStyle.CoreOrderForeToAft"/>:
        /// by default the fuel aft, the engines at the stern), whatever the list's order, pins and mounts.
        /// </summary>
        static double?[] StyleStations(ShipDesign design, ModDataStore? data)
        {
            var style = StyleFor(design);
            var inputs = SlotInputs(design, data).Select(i => i with { ListOrder = 0 }).ToList();
            return RowStations(design.Components, new AutoLayoutSolver().Solve(inputs, HullFor(design, style), style));
        }

        /// <summary>
        /// Ship designer 1224: puts the rows of the design's component list in its style's order, fore to aft (<see cref="StyleStations"/>);
        /// rows the style leaves level keep the order they have. The style only suggests: this is done when a stock design is made
        /// and when the player picks a style, and the list's order is followed from then on. Nothing moves on the plan until the
        /// next layout. False when the rows were in that order already.
        /// </summary>
        public static bool OrderRowsByStyle(ShipDesign design, ModDataStore? data)
            => design.Components.Count > 1 && OrderRows(design, StyleStations(design, data));

        /// <summary>
        /// Ship designer 1224: holds every part of a saved design where it is (<see cref="SlotPlacement.Held"/>) when its plan is out of the
        /// list's order (one saved before the outer parts and engines followed the list, or whose list asks for what cannot be), so
        /// opening it does not lay it out afresh; reordering the list, or Auto-Layout, then does. True when it held them.
        /// </summary>
        public static bool HoldSavedPlan(ShipDesign design, ModDataStore? data)
        {
            if (design.Layout == null || !LayoutRules.OutOfListOrder(design.Layout, SlotInputs(design, data)).Any())
                return false;
            design.Layout = design.Layout with { Slots = design.Layout.Slots.Select(s => s.Pinned ? s : s with { Held = true }).ToList() };
            return true;
        }

        static bool OrderRows(ShipDesign design, double?[] station)
        {
            var rows = design.Components;
            var order = Enumerable.Range(0, rows.Count).OrderByDescending(row => Math.Round(station[row] ?? double.NegativeInfinity, 3)).ToList();
            // Rows of one design keep their order among themselves: their slot ids follow it.
            foreach (var own in order.GroupBy(row => rows[row].design.UniqueID).Where(g => g.Count() > 1).ToList())
            {
                var places = own.Select(row => order.IndexOf(row)).ToList();
                foreach (var (place, row) in places.Zip(own.OrderBy(row => row).ToList()))
                    order[place] = row;
            }
            if (order.SequenceEqual(Enumerable.Range(0, rows.Count)))
                return false;
            var sorted = order.Select(row => rows[row]).ToList();
            rows.Clear();
            rows.AddRange(sorted);
            return true;
        }

        /// <summary>
        /// Ship designer 1224: adds a row of <paramref name="count"/> of <paramref name="component"/> to the design's component list where its
        /// style would have it (a fuel tank toward the stern, a thruster last), among the rows as the player has ordered them. The
        /// player may move it anywhere after. Returns its index.
        /// </summary>
        public static int AddRowByStyle(ShipDesign design, ComponentDesign component, int count, ModDataStore? data)
        {
            var rows = design.Components;
            rows.Add((component, count));
            int to = RowPlace(rows, rows.Count - 1, StyleStations(design, data));
            rows.RemoveAt(rows.Count - 1);
            rows.Insert(to, (component, count));
            return to;
        }

        /// <summary>
        /// Designer overhaul Q4 (stable layout): after the player moved or turned a part, every other part stays where it is unless it
        /// truly has to move. The moved parts are those named in <paramref name="movedIds"/> and every slot placed differently from
        /// <paramref name="before"/> (its twin, its stack, the copies on its decks). A part one of them now overlaps is pushed along
        /// the ship, away from it, just clear, with its twin, stack and the parts mounted on it (and in turn anything that push
        /// overlaps); a pinned part is never pushed. Every part that was not moved is then held (<see cref="SlotPlacement.Held"/>) and
        /// the armour wrapped round them all. An outer part the move leaves with a new error (buried by the armour that followed, or
        /// its arc blocked) is let go and placed again by the solver, kept only when that gives fewer errors.
        /// </summary>
        public static void Settle(ShipDesign design, ShipLayout before, IEnumerable<string> movedIds, ModDataStore? data)
        {
            var layout = design.Layout;
            if (layout == null)
                return;
            var style = StyleFor(design);
            var settings = style.ApplyTo(LayoutSettings.Default);
            double gap = Math.Max(0, settings.InternalSpacingM);
            var slots = layout.Slots.ToDictionary(s => s.SlotId, StringComparer.Ordinal);
            var moved = new HashSet<string>(movedIds.Where(slots.ContainsKey), StringComparer.Ordinal);
            foreach (var s in layout.Slots)
            {
                var b = before.Find(s.SlotId);
                if (b == null || !b.RectM.Equals(s.RectM) || b.RotationDeg != s.RotationDeg || b.TiltDeg != s.TiltDeg)
                    moved.Add(s.SlotId);
            }

            // A part's group: its stack and deck copies, its mirror twin, and the parts mounted on any of them.
            List<string> GroupOf(string id)
            {
                var current = layout with { Slots = slots.Values.ToList() };
                var group = new HashSet<string>(StackOf(current, id), StringComparer.Ordinal) { id };
                var self = slots[id];
                foreach (var o in slots.Values.Where(o => o.ComponentDesignId == self.ComponentDesignId && (o.RectM.Centre - self.RectM.Centre).Length <= MirrorToleranceM))
                    group.Add(o.SlotId);
                if (MirrorTwinOf(current, id) is { } twin)
                {
                    group.Add(twin);
                    foreach (var t in StackOf(current, twin))
                        group.Add(t);
                }
                foreach (var o in slots.Values.Where(o => o.MountedOnSlotId != null && group.Contains(o.MountedOnSlotId)).ToList())
                    group.Add(o.SlotId);
                return group.ToList();
            }
            // ADA-340: a part on the hull's skin (a spine panel, a panel of a ring) and a part in or on the hull never push each other:
            // the panel stands outside the armour, and sliding it along the ship leaves the internal stack (and the engines) where
            // they are. The validator still reports a real clash.
            bool Overlap(SlotPlacement a, SlotPlacement b)
                => a.OnSpine == b.OnSpine && a.RectM.OverlapArea(b.RectM) > settings.AreaToleranceM2 && a.SharesHeightWith(b)
                   && a.MountedOnSlotId != b.SlotId && b.MountedOnSlotId != a.SlotId;

            var pushers = new List<string>(moved.OrderBy(id => id, StringComparer.Ordinal));
            var settled = new HashSet<string>(moved, StringComparer.Ordinal);
            for (int round = 0; round < 4 * slots.Count + 8; round++)
            {
                SlotPlacement? by = null, hit = null;
                foreach (var p in pushers)
                {
                    hit = slots.Values.Where(o => !settled.Contains(o.SlotId) && !o.Pinned && Overlap(slots[p], o))
                        .OrderBy(o => o.SlotId, StringComparer.Ordinal).FirstOrDefault();
                    if (hit != null)
                    {
                        by = slots[p];
                        break;
                    }
                }
                if (hit == null || by == null)
                    break;
                var group = GroupOf(hit.SlotId);
                if (group.Any(id => slots[id].Pinned && !moved.Contains(id)))
                {
                    settled.UnionWith(group); // something in it is pinned: it stays, overlapping, and the check says so
                    continue;
                }
                bool foreward = hit.RectM.Centre.X >= by.RectM.Centre.X;
                double dx = foreward ? by.RectM.MaxX + gap - hit.RectM.MinX : by.RectM.MinX - gap - hit.RectM.MaxX;
                foreach (var id in group.Where(id => !moved.Contains(id)))
                {
                    var o = slots[id];
                    slots[id] = o with { RectM = new RectM(o.RectM.Centre.X + dx, o.RectM.Centre.Y, o.RectM.Length, o.RectM.Width) };
                    settled.Add(id);
                    pushers.Add(id);
                }
            }

            // Everything not moved is held where it is now; the solve wraps the armour round them all.
            design.Layout = layout with
            {
                Slots = layout.Slots.Select(s => slots[s.SlotId] is var o && (o.Pinned || moved.Contains(s.SlotId)) ? o with { Held = false } : o with { Held = true }).ToList(),
            };
            design.RefreshLayout(data);

            // An outer part left with a new error is let go and placed again, when that helps.
            var inputs = SlotInputs(design, data);
            var validator = new LayoutValidator();
            var old = validator.Validate(before, inputs, style).Errors.Select(e => (e.Code, e.SlotId)).ToHashSet();
            var settledLayout = design.Layout!;
            var now = validator.Validate(settledLayout, inputs, style).Errors;
            var kinds = inputs.ToDictionary(i => i.SlotId, i => LayoutRules.ClassifyKind(i), StringComparer.Ordinal);
            var release = now.Where(e => !old.Contains((e.Code, e.SlotId)) && settledLayout.Find(e.SlotId) is { Held: true }
                                         && kinds.TryGetValue(e.SlotId, out var k) && k != LayoutMountKind.Internal)
                .Select(e => e.SlotId).ToHashSet(StringComparer.Ordinal);
            if (release.Count == 0)
                return;
            design.Layout = settledLayout with { Slots = settledLayout.Slots.Select(s => release.Contains(s.SlotId) ? s with { Held = false } : s).ToList() };
            design.RefreshLayout(data);
            if (validator.Validate(design.Layout!, inputs, style).Errors.Count >= now.Count)
                design.Layout = settledLayout;
        }

        /// <summary>
        /// Turns slot <paramref name="slotId"/> to <paramref name="angleDeg"/> (counter-clockwise; any angle, kept as a quarter turn
        /// plus a tilt within -45..45, <see cref="SlotPlacement.TiltDeg"/>) about its centre and pins it; its mirror twin takes the mirror
        /// angle unless <paramref name="mirror"/> is false. The other parts stay put unless it now overlaps them (<see cref="Settle"/>).
        /// False when there is no such slot.
        /// </summary>
        public static bool TurnSlot(ShipDesign design, string slotId, double angleDeg, ModDataStore? data, bool mirror = true)
        {
            var before = design.Layout;
            var slot = before?.Find(slotId);
            if (slot == null)
                return false;
            var (quarter, tilt) = SplitAngle(angleDeg);
            string? twin = mirror ? MirrorTwinOf(before!, slotId) : null;
            design.PinSlot(slotId, slot.RectM.Centre.X, slot.RectM.Centre.Y, quarter, tilt);
            if (twin != null && before!.Find(twin) is { } t)
            {
                var (tq, tt) = SplitAngle(-angleDeg);
                design.PinSlot(twin, t.RectM.Centre.X, t.RectM.Centre.Y, tq, tt);
            }
            Settle(design, before!, new[] { slotId }, data);
            return true;
        }

        /// <summary>An angle (degrees) as the nearest quarter turn (0, 90, 180 or 270) and the tilt left over (-45..45).</summary>
        public static (int Quarter, double Tilt) SplitAngle(double angleDeg)
        {
            double a = angleDeg % 360;
            if (a < 0)
                a += 360;
            int turns = (int)Math.Round(a / 90);
            double tilt = a - turns * 90;
            if (Math.Abs(tilt) < 1e-9)
                tilt = 0;
            return (turns % 4 * 90, tilt);
        }

        /// <summary><paramref name="layout"/> with every held slot (<see cref="SlotPlacement.Held"/>) let go (left where it is until the next solve).</summary>
        public static ShipLayout WithUnheld(ShipLayout layout)
            => layout.Slots.Any(s => s.Held) ? layout with { Slots = layout.Slots.Select(s => s.Held ? s with { Held = false } : s).ToList() } : layout;

        /// <summary><paramref name="layout"/> with the named slots unpinned (left where they are), or every slot when <paramref name="slotIds"/> is null.</summary>
        public static ShipLayout WithUnpinned(ShipLayout layout, IReadOnlyCollection<string>? slotIds)
            => layout with { Slots = layout.Slots.Select(s => s.Pinned && (slotIds == null || slotIds.Contains(s.SlotId)) ? s with { Pinned = false } : s).ToList() };

        /// <summary>True when the two layouts place the same slots in the same spots on the same outline (the version is not compared).</summary>
        public static bool SamePlan(ShipLayout a, ShipLayout b)
            => a.StyleId == b.StyleId
               && a.SliceDepthM.Equals(b.SliceDepthM)
               && a.SliceAreaScale.Equals(b.SliceAreaScale)
               && a.Ends == b.Ends
               && a.ArmorOutlineM.Equals(b.ArmorOutlineM)
               && Equals(a.SpacedArmorOutlineM, b.SpacedArmorOutlineM)
               && a.Slots.SequenceEqual(b.Slots);

        /// <summary>A name for each slot of the design: the component's name, with "#n" when its row holds more than one.</summary>
        public static Dictionary<string, string> SlotNames(ShipDesign design)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int row = 0; row < design.Components.Count; row++)
            {
                var (component, count) = design.Components[row];
                for (int n = 0; n < count; n++)
                    names[ShipFactory.SlotIdFor(design.Components, row, n)] = count > 1 ? $"{component.Name} #{n + 1}" : component.Name;
            }
            return names;
        }

        /// <summary>
        /// One line per issue, errors first: "Error: Laser #2: Slot 'Laser #2' overlaps slot 'Bridge'." Slot ids in the text are
        /// replaced by the slot names from <paramref name="slotNames"/>.
        /// </summary>
        public static List<string> Describe(LayoutValidationResult result, IReadOnlyDictionary<string, string> slotNames)
        {
            string Named(string text)
            {
                // Longest ids first so "s10:x" is not half-replaced by "s1:x".
                foreach (var (id, name) in slotNames.OrderByDescending(kv => kv.Key.Length))
                    text = text.Replace(id, name, StringComparison.Ordinal);
                return text;
            }

            var lines = new List<string>();
            foreach (var issue in result.Errors)
                lines.Add($"Error: {Named(issue.SlotId)}: {Named(issue.Message)}");
            foreach (var issue in result.Warnings)
                lines.Add($"Warning: {Named(issue.SlotId)}: {Named(issue.Message)}");
            return lines;
        }

        /// <summary>True when <paramref name="layout"/> places exactly these slots, each with the same component design.</summary>
        public static bool Matches(ShipLayout layout, IReadOnlyList<LayoutSlotInput> slots)
        {
            if (layout.Slots.Count != slots.Count)
                return false;
            foreach (var slot in slots)
            {
                var placed = layout.Find(slot.SlotId);
                if (placed == null || placed.ComponentDesignId != slot.ComponentDesignId)
                    return false;
            }
            return true;
        }
    }
}
