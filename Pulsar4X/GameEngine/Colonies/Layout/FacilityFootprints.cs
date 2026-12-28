using System;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;

namespace Pulsar4X.Colonies.Layout
{
    /// <summary>A facility's own size on the ground: plan length (east-west) and width (north-south), and height, metres.</summary>
    public readonly record struct FacilityFootprint(double LengthM, double WidthM, double HeightM)
    {
        public double AreaM2 => LengthM * WidthM;
    }

    /// <summary>
    /// The shape, kind and ground footprint of a component installed on a colony. A shape with a <see cref="ShapeSite"/> covers
    /// its Site area (the design's AreaProperty, else Volume / HeightM) at the envelope's aspect; a component without one (a ship
    /// part installed on a colony) is a box with a square cross-section, as the Component Designer's preview draws it.
    /// </summary>
    public static class FacilityFootprints
    {
        /// <summary>Smallest side, metres, so a facility with no volume still has a footprint.</summary>
        public const double MinSideM = 0.1;

        /// <summary>Kind of a facility whose Site names none and whose attributes say nothing either.</summary>
        public const string OtherKind = "other";

        /// <summary>
        /// The footprint of a volume laid out by <paramref name="shape"/>; <paramref name="lookup"/> reads the design's numbers, including
        /// the aspect a slider sets (<see cref="ShapeDrives.AspectOf"/>: a fuel tank's length over diameter).
        /// </summary>
        public static FacilityFootprint Of(double volumeM3, ComponentShapeSpec shape, Func<string, double?>? lookup)
        {
            double v = double.IsFinite(volumeM3) ? Math.Max(volumeM3, 0) : 0;
            double aspect = ShapeDrives.AspectOf(shape, lookup);
            if (!(aspect > 0) || !double.IsFinite(aspect))
                aspect = 1.0;
            if (shape.Site == null)
            {
                double side = Math.Max(Math.Cbrt(v / aspect), MinSideM);
                return new FacilityFootprint(side * aspect, side, side);
            }
            double height = shape.Site.HeightM > 0 && double.IsFinite(shape.Site.HeightM) ? shape.Site.HeightM : 10;
            double area = v / height;
            if (shape.Site.AreaProperty is { Length: > 0 } property && lookup?.Invoke(property) is double a && a > 0 && double.IsFinite(a))
                area = a;
            double width = Math.Max(Math.Sqrt(area / aspect), MinSideM);
            return new FacilityFootprint(Math.Max(width * aspect, MinSideM), width, height);
        }

        /// <summary>The footprint of an installed design.</summary>
        public static FacilityFootprint Of(ComponentDesign design, ModDataStore? data)
            => Of(design.VolumePerUnit, ShapeOf(design, data), ShapeDrives.LookupOf(design));

        /// <summary>
        /// The shape of an installed design: its template's own (drives resolved), a tank for storage without one, the
        /// <see cref="ComponentShapes.Facility"/> building for a ground-only installation without one, else one solid block.
        /// </summary>
        public static ComponentShapeSpec ShapeOf(ComponentDesign design, ModDataStore? data)
        {
            var own = ShipDesignLayout.TemplateShapeOf(design, data);
            if (own != null)
                return own;
            bool groundOnly = design.ComponentMountType.HasFlag(ComponentMountType.PlanetInstallation)
                              && !design.ComponentMountType.HasFlag(ComponentMountType.ShipComponent);
            if (groundOnly && !design.TryGetAttribute<CargoStorageAtb>(out _))
                return ComponentShapes.Facility(design.ResourceCosts);
            return ShipDesignLayout.ShapeOf(design, data);
        }

        /// <summary>The facility's kind: its Site's Kind, else a word from what it does, else <see cref="OtherKind"/>.</summary>
        public static string KindOf(ComponentDesign design, ComponentShapeSpec shape)
        {
            if (shape.Site is { Kind.Length: > 0 } site)
                return site.Kind;
            var names = design.AttributesByType.Keys.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
            if (names.Contains("MineResourcesAtbDB"))
                return "mine";
            if (names.Contains("ResearchPointsAtbDB"))
                return "research";
            if (names.Contains("PowerPlantAtb") || names.Contains("EnergySolarGenerationAtb") || names.Contains("EnergyStoreAtb"))
                return "power";
            if (names.Contains("PopulationSupportAtbDB"))
                return "habitat";
            if (names.Contains("AdminSpaceAtb"))
                return "admin";
            if (names.Contains("LogiBaseAtb"))
                return "logistics";
            if (names.Contains("CargoTransferAtb"))
                return "spaceport";
            if (names.Contains("NavalAcademyAtb"))
                return "academy";
            if (names.Contains("AirfieldAtb"))
                return "airfield";
            if (names.Contains("GroundSurveyAtb"))
                return "survey";
            if (names.Contains("IndustryAtb") || names.Contains("ConstructionAtb"))
                return "industry";
            if (design.TryGetAttribute<CargoStorageAtb>(out var storage))
                return storage.StoreTypeID == ShipDesignLayout.FuelStoreTypeId ? "fuel" : "storage";
            return OtherKind;
        }
    }
}
