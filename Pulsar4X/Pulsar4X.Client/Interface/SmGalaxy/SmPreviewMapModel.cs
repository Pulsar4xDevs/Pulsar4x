using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client
{
    /// <summary>A fixed position for a previewed body: the absolute and parent-relative positions the copy had.</summary>
    public sealed class SmPreviewPosition : IPosition
    {
        public SmPreviewPosition(Vector3 absolute, Vector3 relative)
        {
            AbsolutePosition = absolute;
            RelativePosition = relative;
        }

        public Vector3 AbsolutePosition { get; }
        public Vector3 RelativePosition { get; }
    }

    /// <summary>Which icon the map draws for a previewed entity.</summary>
    public enum SmMapIconKind { None, Star, Body, JumpPoint }

    /// <summary>Which orbit line the map draws for a previewed entity.</summary>
    public enum SmMapOrbitRing { None, Ellipse, Hyperbola }

    /// <summary>One entity's place on the preview map: its icon, its orbit line, and the parent the orbit is drawn around.</summary>
    internal sealed record SmMapIconPlan(
        int Id,
        string Name,
        SmMapIconKind Icon,
        SmMapOrbitRing Ring,
        int? OrbitParentId,
        UserOrbitSettings.OrbitBodyType BodyType);

    /// <summary>
    /// The adapter between a <see cref="SmSystemPreview"/> (plain data from the throwaway copy) and the main system map's
    /// icons. The main map builds its icons from <see cref="EntitySnapshot"/>s and positions read through the live
    /// replicated galaxy; this makes the same snapshots and fixed positions from the preview instead, and makes the same
    /// icon choices as <c>SystemMapRendering.AddIconable</c>. Pure: no ImGui, no SDL, no game.
    /// </summary>
    internal static class SmPreviewMapModel
    {
        /// <summary>The entity as the main map would receive it from the server.</summary>
        public static EntitySnapshot ToSnapshot(SmMapEntity entity)
        {
            var views = new List<IComponentView> { new NameView(entity.Name) };
            if (entity.Position != null) views.Add(entity.Position);
            if (entity.Orbit != null) views.Add(entity.Orbit);
            if (entity.MassVolume != null) views.Add(entity.MassVolume);
            if (entity.Star != null) views.Add(entity.Star);
            if (entity.Body != null) views.Add(entity.Body);
            if (entity.IsJumpPoint) views.Add(new JumpPointView());
            return new EntitySnapshot
            {
                Id = entity.Id,
                Kind = entity.Kind,
                Relation = OwnerRelation.Neutral,
                Views = views,
            };
        }

        public static Vector3 ToVector(Vec3 v) => new(v.X, v.Y, v.Z);

        /// <summary>The fixed position a previewed entity had in the copy (the origin when it had none).</summary>
        public static SmPreviewPosition PositionOf(SmMapEntity entity)
            => entity.Position is { } p
                ? new SmPreviewPosition(ToVector(p.AbsolutePosition), ToVector(p.RelativePosition))
                : new SmPreviewPosition(new Vector3(), new Vector3());

        /// <summary>
        /// The icon and orbit line for each entity, by the main map's rules: an ellipse for a bound orbit with a size and a
        /// gravitational parameter, a hyperbola only when the parent's sphere of influence clips it, a star icon for a star
        /// with mass and volume, a body icon for any other body with mass and volume. Jump points, which the main map only
        /// labels, get a jump point marker here.
        /// </summary>
        public static IReadOnlyList<SmMapIconPlan> Plan(SmSystemPreview preview)
        {
            var ids = new HashSet<int>(preview.Map.Select(e => e.Id));
            var plans = new List<SmMapIconPlan>(preview.Map.Count);
            foreach (var e in preview.Map)
            {
                var ring = SmMapOrbitRing.None;
                if (e.Orbit is { } orbit && orbit.SemiMajorAxisM != 0 && orbit.StandardGravParameter > 0)
                {
                    if (orbit.Eccentricity < 1)
                        ring = SmMapOrbitRing.Ellipse;
                    else if (orbit.ParentSoiRadiusM > 0 && double.IsFinite(orbit.ParentSoiRadiusM))
                        ring = SmMapOrbitRing.Hyperbola;
                }
                int? parent = e.Orbit?.ParentId is int pid && ids.Contains(pid) ? pid : null;

                var icon = SmMapIconKind.None;
                if (e.Star != null && e.MassVolume != null)
                    icon = SmMapIconKind.Star;
                else if (e.Body != null && e.Kind != BodyKind.Star && e.MassVolume != null)
                    icon = SmMapIconKind.Body;
                else if (e.IsJumpPoint)
                    icon = SmMapIconKind.JumpPoint;

                if (icon == SmMapIconKind.None && ring == SmMapOrbitRing.None)
                    continue;
                plans.Add(new SmMapIconPlan(e.Id, e.Name, icon, ring, parent, UserOrbitSettings.FromBodyKind(e.Kind)));
            }
            return plans;
        }

        /// <summary>The primary star's position, where the map starts centred: the heaviest star, else the origin.</summary>
        public static Vector3 Centre(SmSystemPreview preview)
        {
            var primary = preview.Map.Where(e => e.Star != null)
                .OrderByDescending(e => e.MassVolume?.MassKg ?? 0).ThenBy(e => e.Id).FirstOrDefault();
            return primary == null ? new Vector3() : PositionOf(primary).AbsolutePosition;
        }

        /// <summary>
        /// Pixels per AU that fit the whole system (every position and every apoapsis around its parent) into a
        /// <paramref name="width"/> x <paramref name="height"/> view centred on <see cref="Centre"/>, with a margin.
        /// </summary>
        public static float FitZoom(SmSystemPreview preview, double width, double height)
        {
            const double MetresPerAu = 1.495978707e11;
            var centre = Centre(preview);
            var byId = preview.Map.ToDictionary(e => e.Id);
            double extent = 0;
            foreach (var e in preview.Map)
            {
                var abs = PositionOf(e).AbsolutePosition;
                extent = Math.Max(extent, Distance2D(abs, centre));
                if (e.Orbit is { } o && o.Eccentricity < 1 && o.SemiMajorAxisM > 0)
                {
                    var parentAbs = o.ParentId is int pid && byId.TryGetValue(pid, out var parent)
                        ? PositionOf(parent).AbsolutePosition : centre;
                    extent = Math.Max(extent, Distance2D(parentAbs, centre) + o.SemiMajorAxisM * (1 + o.Eccentricity));
                }
            }
            double side = Math.Min(width, height);
            if (!(extent > 0) || !double.IsFinite(extent) || !(side > 0))
                return 200;
            double zoom = 0.45 * side / (extent / MetresPerAu);
            return (float)Math.Clamp(zoom, Camera.MinZoomLevel, Camera.MaxZoomLevel);
        }

        static double Distance2D(Vector3 a, Vector3 b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>The id of the point nearest (<paramref name="x"/>, <paramref name="y"/>) within <paramref name="radius"/> pixels, if any.</summary>
        public static int? Nearest(IEnumerable<(int Id, double X, double Y)> points, double x, double y, double radius)
        {
            int? best = null;
            double bestSq = radius * radius;
            foreach (var (id, px, py) in points)
            {
                double dx = px - x, dy = py - y, d = dx * dx + dy * dy;
                if (d <= bestSq)
                {
                    bestSq = d;
                    best = id;
                }
            }
            return best;
        }

        /// <summary>One line of hover text for a previewed entity.</summary>
        public static string Describe(SmMapEntity e)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            var parts = new List<string> { e.Name, e.IsJumpPoint ? "Jump point" : e.Star != null ? "Star " + e.Star.SpectralClass : e.Body?.BodyType ?? e.Kind.ToString() };
            if (e.IsJumpPoint && e.JumpTargetStarId is int target)
                parts.Add("to star " + target.ToString(c) + (e.JumpLinked ? " (linked)" : " (stub)"));
            if (e.Orbit is { } o && o.SemiMajorAxisM > 0)
                parts.Add("a " + (o.SemiMajorAxisM / 1.495978707e11).ToString("0.###", c) + " AU, e " + o.Eccentricity.ToString("0.###", c));
            if (e.MassVolume is { } mv && mv.RadiusMetres > 0)
                parts.Add("r " + (mv.RadiusMetres / 1000).ToString("N0", c) + " km");
            if (e.Body?.SupportsPopulations == true)
                parts.Add("habitable");
            return string.Join("  ·  ", parts);
        }
    }
}
