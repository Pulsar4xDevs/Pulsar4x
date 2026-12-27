using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Client
{
    /// <summary>The component's own size in metres: length fore-aft, width port-starboard, depth through the plan slice.</summary>
    public readonly record struct ComponentFootprint(double LengthM, double WidthM, double DepthM)
    {
        public double PlanAreaM2 => LengthM * WidthM;
    }

    /// <summary>The scale of the detail preview canvas: how many metres the canvas width spans, and the pixels per metre.</summary>
    public readonly record struct PreviewScale(double SpanM, double PxPerM);

    /// <summary>
    /// The preview grid while the scale eases between steps: the finer and coarser grid spacings and how much of the coarser
    /// one is shown (the finer one shows the rest).
    /// </summary>
    public readonly record struct GridFade(double FineStepM, double CoarseStepM, double CoarseAlpha)
    {
        public double FineAlpha => 1 - CoarseAlpha;

        /// <summary>The spacing named in the "grid" readout: whichever of the two is more visible.</summary>
        public double LabelStepM => CoarseAlpha < 0.5 ? FineStepM : CoarseStepM;
    }

    /// <summary>How heavy one zone is: its share of the component's structure and that share of the live mass.</summary>
    public readonly record struct ZoneMassShare(int Index, double MassKg, double Fraction, IReadOnlyDictionary<string, long> Resources);

    /// <summary>
    /// The pure side of the read-only component detail preview in the Component Designer: the live metre size of the part being
    /// designed, the stepped reference scale that lets it visibly grow and shrink as the sliders move, where its zones, armour
    /// line and hardpoints land on the canvas (nose left, port down), and the zone masses for the hover tooltip.
    /// </summary>
    public static class ComponentDetailPreviewMath
    {
        /// <summary>Smallest size used for a part with no volume, so the drawing never divides by zero.</summary>
        public const double MinSizeM = 1e-3;

        /// <summary>The part of the canvas the component may fill before the reference span steps up.</summary>
        public const double FillFraction = 0.84;

        /// <summary>
        /// The aspect (length over width) the Ship Designer lays this component out with: the Shape envelope's aspect, else the
        /// design's own aspect ratio, else 1 (see <see cref="ShipDesignLayout.SlotInput"/>).
        /// </summary>
        public static double AspectOf(ComponentShapeSpec? ownShape, double designAspectRatio)
            => ownShape != null ? (ownShape.Envelope.Aspect > 0 ? ownShape.Envelope.Aspect : 1.0)
                : designAspectRatio > 0 ? designAspectRatio : 1.0;

        /// <summary>
        /// The component's own physical size from its volume and aspect, taking it as a box with a square cross-section:
        /// V = L x W x W with L / W = aspect, so W = cbrt(V / aspect). The plan keeps the aspect and the area proportional to the
        /// volume over the depth exactly as the Ship Designer's layout does (L = sqrt(area x aspect), W = sqrt(area / aspect),
        /// area = V / depth); only the depth is the part's own width here, since the ship slice depth depends on the hull.
        /// </summary>
        public static ComponentFootprint Footprint(double volumeM3, double aspect)
        {
            double v = double.IsFinite(volumeM3) ? Math.Max(volumeM3, 0) : 0;
            double a = double.IsFinite(aspect) && aspect > 0 ? aspect : 1.0;
            double width = Math.Cbrt(v / a);
            double length = a * width;
            if (!(width > 0) || !double.IsFinite(width) || !double.IsFinite(length))
                return new ComponentFootprint(MinSizeM * a, MinSizeM, MinSizeM);
            return new ComponentFootprint(Math.Max(length, MinSizeM), Math.Max(width, MinSizeM), Math.Max(width, MinSizeM));
        }

        /// <summary>
        /// The footprint of the live design in the Component Designer. A ground installation (a Shape with a Site) covers its
        /// ground area and is as tall as its Site says (see <see cref="FacilityFootprints"/>); the depth is then its height.
        /// </summary>
        public static ComponentFootprint FootprintOf(ComponentDesigner designer, ComponentTemplateBlueprint template)
        {
            if (template.Shape?.Site != null)
            {
                var site = FacilityFootprints.Of(designer.VolumeM3Value, template.Shape, ShapeDrives.LookupOf(designer));
                return new ComponentFootprint(site.LengthM, site.WidthM, site.HeightM);
            }
            if (PackOf(designer, template) is { } pack)
                return new ComponentFootprint(pack.LengthM, pack.WidthM, pack.HeightM);
            if (designer.TryGetAttribute<Pulsar4X.Ships.Hulls.HullSectionAtb>(out var section) && new Pulsar4X.Ships.Hulls.SectionShape(section).SizeM is var hull)
                return new ComponentFootprint(hull.X, hull.Y, hull.Z);
            if (ArrayOf(designer) is { } array)
                return new ComponentFootprint(array.SizeM.X, array.SizeM.Y, array.SizeM.Z);
            if (template.Shape != null && template.Shape.Zones.Count > 0 && !template.MountType.HasFlag(ComponentMountType.Missile))
            {
                // A missile part keeps the cube-ish footprint (a missile body still lays its parts into a capped slice). A ship
                // part shows its own shape, sized from its volume as the ship's layout sizes it (job component-shapes): its length and
                // width, and the height of its tallest solid as the depth.
                var spec = ShapeFor(template, designer, out _);
                bool thruster = designer.TryGetAttribute<Pulsar4X.Movement.NewtonionThrustAtb>(out _);
                var forms = spec.Zones.Select(z => ComponentShapes.FormOf(spec, z, thruster)).ToList();
                var (length, width, height) = Pulsar4X.Damage.ZoneSolids.OwnSize(spec, forms, designer.VolumeM3Value);
                if (length > 0 && width > 0 && double.IsFinite(length) && double.IsFinite(width))
                    return new ComponentFootprint(Math.Max(length, MinSizeM), Math.Max(width, MinSizeM), Math.Max(height, MinSizeM));
            }
            return Footprint(designer.VolumeM3Value, AspectOf(template.Shape, 1.0));
        }

        /// <summary>The smallest 1, 2, 5 x 10^n step that is at least <paramref name="value"/>.</summary>
        static double StepUp(double value)
        {
            double p = Math.Pow(10, Math.Floor(Math.Log10(value)));
            double ratio = value / p;
            if (ratio <= 1 + 1e-9) return p;
            if (ratio <= 2 + 1e-9) return 2 * p;
            if (ratio <= 5 + 1e-9) return 5 * p;
            return 10 * p;
        }

        /// <summary>
        /// The metres the canvas width spans: the smallest 1, 2, 5 x 10^n step that shows the whole component within
        /// <see cref="FillFraction"/> of the canvas in both directions. It only changes when the part crosses a step, so between
        /// steps the part grows and shrinks smoothly against the grid as its volume changes.
        /// </summary>
        public static double ReferenceSpanM(ComponentFootprint footprint, double canvasWidthPx, double canvasHeightPx)
        {
            double w = Math.Max(canvasWidthPx, 1), h = Math.Max(canvasHeightPx, 1);
            double needed = Math.Max(footprint.LengthM, footprint.WidthM * w / h) / FillFraction;
            if (!(needed > 0) || !double.IsFinite(needed))
                needed = 1;
            return StepUp(needed);
        }

        /// <summary>The scale for a canvas: the span across its width and the resulting pixels per metre.</summary>
        public static PreviewScale ScaleFor(ComponentFootprint footprint, double canvasWidthPx, double canvasHeightPx)
        {
            double span = ReferenceSpanM(footprint, canvasWidthPx, canvasHeightPx);
            return new PreviewScale(span, Math.Max(canvasWidthPx, 1) / span);
        }

        /// <summary>The grid spacing in metres: a 1, 2, 5 x 10^n step of about a tenth of the span.</summary>
        public static double GridStepM(double spanM) => spanM > 0 ? StepUp(spanM / 10 * (1 - 1e-9)) : 1;

        /// <summary>
        /// The background grid for any span, including the in-between spans the preview shows while it zooms: the largest
        /// 1, 2, 5 x 10^n step at or below a tenth of the span, the next step up, and how far the grid has faded from the finer
        /// to the coarser one (0 to 1, by where a tenth of the span lies between them in log space). At a reference span it is
        /// the plain <see cref="GridStepM"/> grid; as the span grows the grid squares shrink on screen and the coarser grid
        /// fades in, and the reverse as it shrinks, with no jump anywhere.
        /// </summary>
        public static GridFade GridFadeFor(double spanM)
        {
            if (!(spanM > 0) || !double.IsFinite(spanM))
                return new GridFade(1, 2, 0);
            double ideal = spanM / 10;
            double fine = LargestStep(ideal * (1 + 1e-9));
            double coarse = StepUp(fine * 1.5);
            double t = Math.Log(ideal / fine) / Math.Log(coarse / fine);
            t = Math.Clamp(t, 0, 1);
            if (t < 1e-6)
                t = 0;
            return new GridFade(fine, coarse, t);
        }

        static double LargestStep(double value)
        {
            double p = Math.Pow(10, Math.Floor(Math.Log10(value)));
            double ratio = value / p;
            return ratio >= 5 ? 5 * p : ratio >= 2 ? 2 * p : p;
        }

        /// <summary>The scale bar length in metres: the largest 1, 2, 5 x 10^n that fits in a fifth of the canvas width.</summary>
        public static double ScaleBarM(double spanM) => spanM > 0 ? LargestStep(spanM / 5) : 1;

        /// <summary>
        /// A placement of the component alone, centred on the origin, unturned, at its own footprint, so the Ship Designer's
        /// <see cref="ShipLayoutShapes"/> projection puts the zones and hardpoints exactly where the layout view would.
        /// </summary>
        public static SlotPlacement PlacementFor(ComponentFootprint footprint)
            => new()
            {
                SlotId = "preview",
                ComponentDesignId = "preview",
                RectM = new RectM(0, 0, footprint.LengthM, footprint.WidthM),
                RotationDeg = 0,
            };

        /// <summary>A plan point (metres, +X fore, +Y port) on the canvas. Nose left, port down, like the Ship Designer.</summary>
        public static (double Px, double Py) ToScreen(double xM, double yM, double centrePx, double centrePy, double pxPerM)
            => (centrePx - xM * pxPerM, centrePy + yM * pxPerM);

        /// <summary>The plan point under a canvas pixel; the inverse of <see cref="ToScreen"/>.</summary>
        public static Vec2 ToPlan(double px, double py, double centrePx, double centrePy, double pxPerM)
            => pxPerM > 0 ? new Vec2(-(px - centrePx) / pxPerM, (py - centrePy) / pxPerM) : new Vec2(0, 0);

        /// <summary>The component's fore and aft edges on the canvas (fore is the left edge).</summary>
        public static (double LeftPx, double RightPx) EnvelopeX(ComponentFootprint footprint, double centrePx, double pxPerM)
            => (centrePx - footprint.LengthM / 2 * pxPerM, centrePx + footprint.LengthM / 2 * pxPerM);

        /// <summary>Where the armour line X fraction (0 aft .. 1 fore) falls on the canvas.</summary>
        public static double ArmorLinePx(double armorLineX, ComponentFootprint footprint, double centrePx, double pxPerM)
            => centrePx - (armorLineX - 0.5) * footprint.LengthM * pxPerM;

        /// <summary>
        /// The armour line of an External (straddling) component: the mean of the zones' ArmorLineX, or null when it is not
        /// External or no zone has one.
        /// </summary>
        public static double? ArmorLineOf(ComponentShapeSpec spec)
        {
            if (spec.Placement.Exposure != ShapeExposure.External)
                return null;
            var lines = spec.Zones.Where(z => z.ArmorLineX != null).Select(z => z.ArmorLineX!.Value).ToList();
            return lines.Count == 0 ? null : lines.Average();
        }

        /// <summary>
        /// Whether the exposed part of a straddling component lies aft of the armour line (an engine) rather than fore (a nose
        /// sensor). Decided by the faces it must touch; aft when it names neither.
        /// </summary>
        public static bool ExposedAft(ComponentShapeSpec spec)
        {
            var faces = spec.Placement.Faces;
            if (faces.HasFlag(ShapeFaces.Fore) && !faces.HasFlag(ShapeFaces.Aft))
                return false;
            return true;
        }

        /// <summary>The shape the preview draws: the template's own, a tank for storage without one, else one solid block.</summary>
        /// <summary>
        /// The pack of the shuttlebay being designed (its Shuttle Count, Shuttle Class and volume), or null for any other part:
        /// the preview then draws its shuttles, doors and handling as the ship's layout lays them out (spaceport rework 1219).
        /// </summary>
        public static ShuttlebayPack? PackOf(ComponentDesigner designer, ComponentTemplateBlueprint template)
        {
            if (template.Shape?.Placement.SpansBeam != true
                || !designer.TryGetProperty("Shuttle Count", out var count) || !designer.TryGetProperty("Shuttle Class", out var cls))
                return null;
            try
            {
                var shuttleClass = (ShuttleClass)Math.Clamp((int)Math.Round(cls.Value), 1, 3);
                return ShuttlebayPack.Of((int)Math.Round(count.Value), shuttleClass, designer.VolumeM3Value > 0 ? designer.VolumeM3Value : null);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Works out the size of a hull section or solar array just opened, which the designer does not do until a value is changed: its
        /// view is drawn from it.
        /// </summary>
        public static void EnsureSized(ComponentDesigner designer)
        {
            bool Missing<T>() where T : IComponentDesignAttribute
                => designer.ComponentDesignProperties.Values.Any(p => p.AttributeType == typeof(T) && p.IsEnabled) && !designer.TryGetAttribute<T>(out _);
            if (Missing<Pulsar4X.Ships.Hulls.HullSectionAtb>() || Missing<Pulsar4X.Ships.Hulls.SolarArrayAtb>())
                designer.SetAttributes();
        }

        /// <summary>The unfolded solar array being designed (<see cref="Pulsar4X.Ships.Hulls.SolarArrayModel"/>); null for any other part.</summary>
        public static Pulsar4X.Ships.Hulls.SolarArrayModel? ArrayOf(ComponentDesigner designer)
            => designer.TryGetAttribute<Pulsar4X.Ships.Hulls.SolarArrayAtb>(out var array) ? Pulsar4X.Ships.Hulls.SolarArrayModel.Of(array, designer.VolumeM3Value) : null;

        public static ComponentShapeSpec ShapeFor(ComponentTemplateBlueprint template, ComponentDesigner designer, out bool ownShape)
        {
            ownShape = template.Shape != null;
            if (template.Shape != null && PackOf(designer, template) is { } pack)
                return pack.Shape(template.Shape);
            if (ArrayOf(designer) is { } array)
                return array.Shape(template.Shape);
            if (template.Shape != null)
                return ShapeDrives.Resolve(template.Shape, ShapeDrives.LookupOf(designer));
            if (designer.TryGetAttribute<CargoStorageAtb>(out var storage))
                return ComponentShapes.Tank(designer.ResourceCostValues, storage.StoreTypeID == ShipDesignLayout.FuelStoreTypeId ? "fuel" : "cargo");
            if (IsGroundOnly(template))
                return ComponentShapes.Facility(designer.ResourceCostValues);
            return ComponentShapes.Default(designer.ResourceCostValues);
        }

        /// <summary>A template that only goes on colonies: its fallback shape is a facility building (<see cref="FacilityFootprints.ShapeOf"/>).</summary>
        public static bool IsGroundOnly(ComponentTemplateBlueprint template)
            => template.MountType.HasFlag(ComponentMountType.PlanetInstallation) && !template.MountType.HasFlag(ComponentMountType.ShipComponent);

        /// <summary>
        /// What a component is for, from its live attributes, or from the attribute types its template's properties make when
        /// the designer has not built them yet (a fresh missile engine); the same first-match order as <see cref="ShipDesignLayout.CategoryOf"/>.
        /// </summary>
        public static CoreCategory CategoryOf(ComponentDesigner designer)
        {
            bool Has<T>() where T : IComponentDesignAttribute
                => designer.TryGetAttribute<T>(out _) || designer.ComponentDesignProperties.Values.Any(p => p.AttributeType == typeof(T) && p.IsEnabled);

            if (Has<NewtonionThrustAtb>() || Has<WarpDriveAtb>())
                return CoreCategory.Engines;
            if (Has<GenericBeamWeaponAtb>() || Has<GenericWeaponAtb>())
                return CoreCategory.Weapons;
            if (Has<SensorReceiverAtb>())
                return CoreCategory.Sensors;
            if (Has<EnergySolarGenerationAtb>())
                return CoreCategory.Solar;
            if (Has<PowerPlantAtb>() || Has<EnergyGenerationAtb>())
                return CoreCategory.Reactor;
            if (Has<OfficerSlotsAtb>())
                return CoreCategory.Bridge;
            if (Has<CrewQuartersAtb>())
                return CoreCategory.Crew;
            if (designer.TryGetAttribute<CargoStorageAtb>(out var storage))
                return storage.StoreTypeID == ShipDesignLayout.FuelStoreTypeId ? CoreCategory.Fuel : CoreCategory.Cargo;
            return CoreCategory.Other;
        }

        /// <summary>The exposure of the shape, worded for the readout.</summary>
        public static string ExposureLabel(ComponentShapeSpec spec, bool ownShape)
        {
            if (spec.Site != null)
                return spec.Site.Kind.Length > 0 ? $"Ground installation: {spec.Site.Kind}" : "Ground installation";
            if (!ownShape)
                return "Internal (no shape spec)";
            return spec.Placement.Exposure switch
            {
                ShapeExposure.External => "External (straddles hull)",
                ShapeExposure.Surface => "Surface (outside hull)",
                _ => "Internal",
            };
        }

        public static string Metres(double m)
            => m >= 100 ? m.ToString("0", CultureInfo.InvariantCulture) + " m"
             : m >= 10 ? m.ToString("0.0", CultureInfo.InvariantCulture) + " m"
             : m >= 0.1 ? m.ToString("0.00", CultureInfo.InvariantCulture) + " m"
             : m.ToString("0.###", CultureInfo.InvariantCulture) + " m";

        /// <summary>The dimension readout, e.g. "L 4.20 m  x  W 1.40 m  x  D 1.40 m".</summary>
        public static string DimensionText(ComponentFootprint f)
            => $"L {Metres(f.LengthM)}  x  W {Metres(f.WidthM)}  x  D {Metres(f.DepthM)}";

        /// <summary>The dimension readout of a ground installation, e.g. "E-W 40.0 m  x  N-S 25.0 m  x  H 12.0 m  (1,000 m²)".</summary>
        public static string SiteDimensionText(ComponentFootprint f)
            => string.Format(CultureInfo.InvariantCulture, "E-W {0}  x  N-S {1}  x  H {2}  ({3:N0} m²)",
                Metres(f.LengthM), Metres(f.WidthM), Metres(f.DepthM), f.PlanAreaM2);

        /// <summary>
        /// The view buttons over the preview: a facility (a Shape with a Site) is Plan, Side and 3D; a ship part 2D and 3D. The 3D
        /// view needs the game's mod data; without it a facility keeps Plan and Side and a ship part has no buttons.
        /// </summary>
        public static IReadOnlyList<string> ViewModes(ComponentShapeSpec spec, bool hasModData)
            => spec.Site != null
                ? hasModData ? new[] { "Plan", "Side", "3D" } : new[] { "Plan", "Side" }
                : hasModData ? new[] { "2D", "3D" } : Array.Empty<string>();

        /// <summary>
        /// Each zone's share of the component's structure mass (from the live resource costs, split as the damage scene does) and
        /// that share of the live <paramref name="massPerUnitKg"/>. Empty when the shape has no zones or cannot be split.
        /// </summary>
        public static List<ZoneMassShare> ZoneMasses(ComponentShapeSpec spec, IReadOnlyDictionary<string, long> resourceCost, double massPerUnitKg)
        {
            var list = new List<ZoneMassShare>();
            if (spec.Zones.Count == 0)
                return list;
            ZoneMassResult result;
            try
            {
                result = ZoneMassNormalizer.Normalize(spec, resourceCost);
            }
            catch (ArgumentException)
            {
                return list;
            }
            double total = result.Zones.Sum(z => (double)z.Total);
            for (int i = 0; i < result.Zones.Count; i++)
            {
                double fraction = total > 0 ? result.Zones[i].Total / total : 0;
                list.Add(new ZoneMassShare(i, fraction * Math.Max(massPerUnitKg, 0), fraction, result.Zones[i].Masses));
            }
            return list;
        }

        /// <summary>The hover tooltip text for a zone.</summary>
        public static string ZoneTooltip(ComponentShapeSpec spec, int index, IReadOnlyList<ZoneMassShare> masses, ComponentFootprint footprint)
        {
            var zone = spec.Zones[index];
            var lines = new List<string>
            {
                $"{(zone.Id.Length > 0 ? zone.Id : "#" + index)} ({zone.Op}, {zone.Bond})",
            };
            if (zone.Contents != null)
                lines.Add($"Holds: {zone.Contents}");
            var share = masses.FirstOrDefault(m => m.Index == index);
            if (masses.Count > 0)
            {
                string materials = share.Resources.Count > 0
                    ? string.Join(", ", share.Resources.OrderByDescending(r => r.Value).ThenBy(r => r.Key, StringComparer.Ordinal).Select(r => r.Key))
                    : "none";
                lines.Add($"Material: {materials}");
                lines.Add(string.Format(CultureInfo.InvariantCulture, "Mass: {0:0.#}% of structure, about {1:N0} kg", share.Fraction * 100, share.MassKg));
            }
            lines.Add($"Size: {Metres(zone.W * footprint.LengthM)} x {Metres(zone.H * footprint.WidthM)}");
            if (zone.ArmorLineX is double line && spec.Placement.Exposure == ShapeExposure.External)
                lines.Add(string.Format(CultureInfo.InvariantCulture, "Armour line at X {0:0.###}", line));
            return string.Join("\n", lines);
        }
    }
}

