using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;

namespace Pulsar4X.Ships.Shapes
{
    public static class ComponentShapes
    {
        /// <summary>The template's own Shape block, or the default shape when it has none.</summary>
        public static ComponentShapeSpec For(ComponentTemplateBlueprint template, IReadOnlyDictionary<string, long> resourceCost)
        {
            return template.Shape ?? Default(resourceCost);
        }

        /// <summary>
        /// Fallback for a template without a Shape block: one internal rectangle filling the envelope that holds all
        /// of the ResourceCost. Its shares are the mass fractions of the cost, so the zone's material is in proportion
        /// to it (one zone gets every resource whole whatever its share, see <see cref="ZoneMassNormalizer"/>).
        /// </summary>
        public static ComponentShapeSpec Default(IReadOnlyDictionary<string, long> resourceCost)
        {
            long total = resourceCost.Values.Where(v => v > 0).Sum();
            var zone = new ShapeZone { Id = "body" };
            foreach (var (id, amount) in resourceCost.OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                if (amount > 0)
                    zone.Resources[id] = (double)amount / total;
            }
            return new ComponentShapeSpec { Zones = { zone } };
        }

        /// <summary>
        /// Fallback for a storage template without a Shape block: a wall holding all of the ResourceCost round a hollow
        /// that holds <paramref name="contents"/> ("fuel", "cargo"). The hollow has no structure of its own; what it holds
        /// is the ship's stored goods, not part of the component. In 3D it is a <see cref="ZoneForm.Cylinder"/>.
        /// </summary>
        public static ComponentShapeSpec Tank(IReadOnlyDictionary<string, long> resourceCost, string contents)
        {
            var wall = Default(resourceCost).Zones[0];
            wall.Id = "wall";
            wall.Op = ZoneOp.Shell;
            wall.Thickness = 0.05;
            var hollow = new ShapeZone { Id = "contents", X = 0.05, W = 0.9, H = 0.9, Contents = contents };
            return new ComponentShapeSpec { Form = ZoneForm.Cylinder, Zones = { wall, hollow } };
        }

        /// <summary>
        /// A zone's 3D form: its own <see cref="ShapeZone.Form"/>; else a <see cref="ZoneOp.Bell"/> zone is a
        /// <see cref="ZoneForm.Bell"/>; else the shape's <see cref="ComponentShapeSpec.Form"/>; else a
        /// <see cref="ZoneForm.Cylinder"/> for a thruster (<paramref name="thruster"/>) and a <see cref="ZoneForm.Column"/> for
        /// anything else.
        /// </summary>
        public static ZoneForm FormOf(ComponentShapeSpec spec, ShapeZone zone, bool thruster)
        {
            if (zone.Form is ZoneForm own)
                return own;
            if (zone.Op == ZoneOp.Bell)
                return ZoneForm.Bell;
            return spec.Form ?? (thruster ? ZoneForm.Cylinder : ZoneForm.Column);
        }

        /// <summary>
        /// Fallback for a ground installation template without a Shape block: a building in the middle of its lot inside a
        /// perimeter wall. The wall gets a fifth of each resource, the building the rest.
        /// </summary>
        public static ComponentShapeSpec Facility(IReadOnlyDictionary<string, long> resourceCost)
        {
            var wall = Default(resourceCost).Zones[0];
            wall.Id = "perimeter-wall";
            wall.Op = ZoneOp.Shell;
            wall.Thickness = 0.03;
            var ids = wall.Resources.Keys.ToList();
            foreach (var id in ids)
                wall.Resources[id] *= 0.2;
            var building = new ShapeZone { Id = "building", X = 0.2, W = 0.6, H = 0.6 };
            foreach (var id in ids)
                building.Resources[id] = wall.Resources[id] * 4;
            return new ComponentShapeSpec
            {
                Envelope = { Aspect = 1.4 },
                Site = new ShapeSite(),
                Zones = { wall, building },
            };
        }

        /// <summary>Problems with a spec: empty or repeated zone ids, zones outside the envelope, bad shares. Empty when fine.</summary>
        public static List<string> Validate(ComponentShapeSpec spec)
        {
            var problems = new List<string>();
            if (spec.Envelope.Aspect <= 0)
                problems.Add("Envelope.Aspect must be above 0");
            if (spec.Placement.ClearArcDeg < 0 || spec.Placement.ClearArcDeg > 360)
                problems.Add("Placement.ClearArcDeg must be 0..360");
            if (spec.Zones.Count == 0)
                problems.Add("no zones");
            if (spec.Site != null && !(spec.Site.HeightM > 0 && double.IsFinite(spec.Site.HeightM)))
                problems.Add("Site.HeightM must be a finite number above 0");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var zone in spec.Zones)
            {
                if (string.IsNullOrEmpty(zone.Id))
                    problems.Add("zone without Id");
                else if (!ids.Add(zone.Id))
                    problems.Add($"zone id '{zone.Id}' repeated");
                if (zone.X < 0 || zone.W <= 0 || zone.X + zone.W > 1 + 1e-9)
                    problems.Add($"zone '{zone.Id}': X and W must lie inside 0..1");
                if (zone.H <= 0 || zone.H > 1)
                    problems.Add($"zone '{zone.Id}': H must be in (0, 1]");
                if (zone.Op == ZoneOp.Shell && (zone.Thickness <= 0 || zone.Thickness > 0.5))
                    problems.Add($"zone '{zone.Id}': a shell needs Thickness in (0, 0.5]");
                if (zone.ArmorLineX is double line && (line < zone.X || line > zone.X + zone.W))
                    problems.Add($"zone '{zone.Id}': ArmorLineX must lie inside the zone");
                foreach (var (id, share) in zone.Resources)
                {
                    if (share < 0 || double.IsNaN(share) || double.IsInfinity(share))
                        problems.Add($"zone '{zone.Id}': share of '{id}' must be a finite number >= 0");
                }
            }
            foreach (var zone in spec.Zones)
            {
                foreach (var (dimension, drive) in new[] { ("DriveW", zone.DriveW), ("DriveH", zone.DriveH), ("DriveThickness", zone.DriveThickness) })
                {
                    if (drive == null)
                        continue;
                    string at = $"zone '{zone.Id}' {dimension}";
                    if (string.IsNullOrWhiteSpace(drive.Property))
                        problems.Add($"{at}: Property is empty");
                    if (!(drive.Ref > 0) || double.IsInfinity(drive.Ref))
                        problems.Add($"{at}: Ref must be a finite number above 0");
                    if (!(drive.Min > 0) || !(drive.Max >= drive.Min) || double.IsInfinity(drive.Max))
                        problems.Add($"{at}: Min and Max must be finite with 0 < Min <= Max");
                    if (!double.IsFinite(drive.Exponent))
                        problems.Add($"{at}: Exponent must be a finite number");
                    if (drive.Floor is double f && drive.Ceiling is double c && f > c)
                        problems.Add($"{at}: Floor is above Ceiling");
                }
            }
            foreach (var hardpoint in spec.Hardpoints)
            {
                if (hardpoint.X < 0 || hardpoint.X > 1 || hardpoint.Y < 0 || hardpoint.Y > 1)
                    problems.Add($"hardpoint '{hardpoint.Id}' outside the envelope");
            }
            return problems;
        }
    }
}
