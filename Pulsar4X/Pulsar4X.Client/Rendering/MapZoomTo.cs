using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Chooses a map zoom level for "Zoom to this" and applies it together with the existing
    /// camera pin/follow. Zoom is instant: the camera has no smooth-zoom animation
    /// (only stepwise <see cref="Camera.ZoomIn"/> / <see cref="Camera.ZoomOut"/>).
    /// </summary>
    /// <remarks>
    /// ZoomLevel is pixels per AU, the same unit <see cref="Camera.ViewDistance"/> uses.
    /// A world radius is fitted so it occupies <see cref="ViewportRadiusFitFraction"/> of the
    /// shorter viewport side (diameter ≈ 75%), matching the existing warp-order SOI fit in
    /// <c>WarpOrderWindow</c>. The result is clamped to <see cref="Camera.MinZoomLevel"/> and
    /// <see cref="MaxZoomToThisLevel"/> (itself within <see cref="Camera.MaxZoomLevel"/>).
    ///
    /// Fit radius, by entity kind:
    /// <list type="bullet">
    /// <item>Star: outermost celestial child's apoapsis (fit the system). If none, a few times the star's radius.</item>
    /// <item>Planet, moon, dwarf: largest celestial child's apoapsis (typically moons),
    /// or <see cref="BodyRadiusFactor"/> times its own radius if it has none.</item>
    /// <item>Asteroid or comet: largest child orbit if any; otherwise its own bound orbit
    /// (the rock in the belt / around its parent). 8× a kilometre-scale radius is not used —
    /// that zoom is tight enough that drawing the rest of the system's orbits freezes the client.
    /// If the orbit is missing or hyperbolic, the parent body's fit is used.</item>
    /// <item>Ship: its own orbit (apoapsis), unless that orbit sits inside the parent body;
    /// otherwise the nearby parent body's fit, as above.</item>
    /// <item>Colony: the parent body's fit, so the world the colony sits on is in view.</item>
    /// </list>
    /// BodyRadiusFactor is 8: tight enough to inspect the disk, with a little surrounding space,
    /// without zooming so close the body fills the screen. Every path returns a finite positive
    /// radius (falling back to <see cref="DefaultFitRadiusM"/>); parent walks are cycle-guarded.
    /// </remarks>
    public static class MapZoomTo
    {
        /// <summary>World radius, as a fraction of the shorter viewport side, matching WarpOrderWindow's SOI fit.</summary>
        public const float ViewportRadiusFitFraction = 0.375f;

        /// <summary>When a body has no child orbits, fit this many times its radius.</summary>
        public const float BodyRadiusFactor = 8f;

        /// <summary>Fallback short side when the camera viewport has not been sized yet (default window height).</summary>
        public const float DefaultViewportShortSidePx = 720f;

        /// <summary>
        /// Tightest Zoom-to-this zoom (pixels per AU). The camera's absolute max is about 1 px/metre,
        /// which is far too close for the system-map orbit renderer: it will lock the client.
        /// ~200,000 px/AU is a little tighter than a lunar-orbit frame and stays usable.
        /// </summary>
        public const float MaxZoomToThisLevel = 200_000f;

        /// <summary>When no orbit, parent or radius is usable, frame 1 AU.</summary>
        public static readonly double DefaultFitRadiusM = Distance.AuToMt(1);

        public static void ZoomAndPin(GlobalUIState state, EntityState entityState)
        {
            if (entityState.StarSystemId is not { } systemId)
                return;

            var system = state.GameClient?.Galaxy.GetSystem(systemId);
            var snapshot = system?.GetEntity(entityState.Id);
            if (snapshot == null || system == null)
                return;

            double fitRadiusM = FitRadiusMetres(snapshot, system.Entities);
            float shortSide = ShortSide(state.Camera);
            if (ZoomLevelForWorldRadiusM(fitRadiusM, shortSide) is float zoom)
                state.Camera.SetZoomLevel(zoom);

            state.Camera.PinToEntity(entityState.Id, systemId, state);
        }

        public static float ShortSide(Camera camera)
        {
            var size = camera.ViewPortSize;
            float shortSide = (float)Math.Min(size.X, size.Y);
            return IsFinitePositive(shortSide) ? shortSide : DefaultViewportShortSidePx;
        }

        /// <summary>
        /// ZoomLevel (pixels per AU) that fits <paramref name="radiusMetres"/> to
        /// <see cref="ViewportRadiusFitFraction"/> of <paramref name="viewportShortSidePx"/>.
        /// Returns null when the radius is not a usable positive finite value.
        /// </summary>
        public static float? ZoomLevelForWorldRadiusM(double radiusMetres, float viewportShortSidePx)
        {
            if (!IsFinitePositive(radiusMetres))
                return null;
            if (!IsFinitePositive(viewportShortSidePx))
                viewportShortSidePx = DefaultViewportShortSidePx;

            double radiusAu = Distance.MToAU(radiusMetres);
            if (!IsFinitePositive(radiusAu))
                return null;

            double zoom = (viewportShortSidePx * ViewportRadiusFitFraction) / radiusAu;
            if (!IsFinitePositive(zoom))
                return null;
            double maxZoom = Math.Min(Camera.MaxZoomLevel, MaxZoomToThisLevel);
            return (float)Math.Clamp(zoom, Camera.MinZoomLevel, maxZoom);
        }

        public static double FitRadiusMetres(EntitySnapshot target, IReadOnlyCollection<EntitySnapshot> systemEntities)
            => FitRadiusMetres(target, systemEntities, new HashSet<int>());

        static double FitRadiusMetres(EntitySnapshot target, IReadOnlyCollection<EntitySnapshot> systemEntities, HashSet<int> visited)
        {
            if (!visited.Add(target.Id))
                return DefaultFitRadiusM;

            double raw = target.Kind switch
            {
                BodyKind.Star => StarOrSystemFit(target, systemEntities),
                BodyKind.Ship => ShipOrFleetFit(target, systemEntities, visited),
                BodyKind.Colony => ColonyFit(target, systemEntities, visited),
                BodyKind.Asteroid or BodyKind.Comet => SmallBodyFit(target, systemEntities, visited),
                _ => BodyFit(target, systemEntities, visited)
            };
            return IsFinitePositive(raw) ? raw : DefaultFitRadiusM;
        }

        static double StarOrSystemFit(EntitySnapshot star, IReadOnlyCollection<EntitySnapshot> systemEntities)
        {
            if (TryPositive(LargestCelestialChildExtentM(star.Id, systemEntities), out var extent))
                return extent;
            if (TryPositive(BodyRadiusOrZero(star), out var radius))
                return radius;
            return DefaultFitRadiusM;
        }

        static double BodyFit(EntitySnapshot body, IReadOnlyCollection<EntitySnapshot> systemEntities, HashSet<int> visited)
        {
            if (TryPositive(LargestCelestialChildExtentM(body.Id, systemEntities), out var childExtent))
                return childExtent;
            if (TryPositive(BodyRadiusOrZero(body), out var radius))
                return radius;
            if (TryPositive(OwnOrbitExtentM(body), out var ownOrbit))
                return ownOrbit;
            return ParentFitOrDefault(body, systemEntities, visited);
        }

        static double SmallBodyFit(EntitySnapshot body, IReadOnlyCollection<EntitySnapshot> systemEntities, HashSet<int> visited)
        {
            if (TryPositive(LargestCelestialChildExtentM(body.Id, systemEntities), out var childExtent))
                return childExtent;
            // Prefer the bound orbit over 8× a kilometre-scale radius: that zoom is close enough
            // that the system-map orbit renderer locks the client (every belt orbit is "on screen"
            // at billions of pixels).
            if (TryPositive(OwnOrbitExtentM(body), out var ownOrbit))
                return ownOrbit;
            return ParentFitOrDefault(body, systemEntities, visited);
        }

        static double ColonyFit(EntitySnapshot colony, IReadOnlyCollection<EntitySnapshot> systemEntities, HashSet<int> visited)
        {
            var parent = ParentBody(colony, systemEntities);
            if (parent != null)
                return FitRadiusMetres(parent, systemEntities, visited);
            return BodyFit(colony, systemEntities, visited);
        }

        static double ShipOrFleetFit(EntitySnapshot ship, IReadOnlyCollection<EntitySnapshot> systemEntities, HashSet<int> visited)
        {
            var parent = ParentBody(ship, systemEntities);
            double parentClearanceM = 0;
            if (parent != null && TryPositive(parent.GetView<MassVolumeView>()?.RadiusMetres ?? 0, out var parentRadius))
                parentClearanceM = parentRadius * 2;

            if (TryPositive(OwnOrbitExtentM(ship), out var ownOrbit) && ownOrbit >= parentClearanceM)
                return ownOrbit;

            if (parent != null)
                return FitRadiusMetres(parent, systemEntities, visited);

            return IsFinitePositive(ownOrbit) ? ownOrbit : DefaultFitRadiusM;
        }

        static double ParentFitOrDefault(EntitySnapshot entity, IReadOnlyCollection<EntitySnapshot> systemEntities, HashSet<int> visited)
        {
            var parent = ParentBody(entity, systemEntities);
            if (parent != null)
                return FitRadiusMetres(parent, systemEntities, visited);
            if (TryPositive(BodyRadiusOrZero(entity), out var radius))
                return radius;
            return DefaultFitRadiusM;
        }

        static double BodyRadiusOrZero(EntitySnapshot body)
        {
            double radius = body.GetView<MassVolumeView>()?.RadiusMetres ?? 0;
            return IsFinitePositive(radius) ? radius * BodyRadiusFactor : 0;
        }

        static double LargestCelestialChildExtentM(int parentId, IReadOnlyCollection<EntitySnapshot> systemEntities)
        {
            double max = 0;
            foreach (var entity in systemEntities)
            {
                if (entity.Id == parentId || !IsCelestial(entity.Kind))
                    continue;
                if (!IsChildOf(entity, parentId))
                    continue;
                double extent = OwnOrbitExtentM(entity);
                if (!IsFinitePositive(extent))
                    extent = RelativeDistanceM(entity);
                if (IsFinitePositive(extent) && extent > max)
                    max = extent;
            }
            return max;
        }

        static bool IsCelestial(BodyKind kind) => kind is
            BodyKind.Star or BodyKind.Planet or BodyKind.DwarfPlanet
            or BodyKind.Moon or BodyKind.Asteroid or BodyKind.Comet;

        static bool IsChildOf(EntitySnapshot entity, int parentId)
        {
            return entity.GetView<OrbitView>()?.ParentId == parentId
                || entity.GetView<PositionView>()?.ParentId == parentId
                || entity.GetView<NewtonMoveView>()?.SoiParentId == parentId
                || entity.GetView<NewtonSimpleMoveView>()?.SoiParentId == parentId;
        }

        static EntitySnapshot? ParentBody(EntitySnapshot entity, IReadOnlyCollection<EntitySnapshot> systemEntities)
        {
            int? parentId = entity.GetView<OrbitView>()?.ParentId
                ?? entity.GetView<PositionView>()?.ParentId
                ?? entity.GetView<NewtonMoveView>()?.SoiParentId
                ?? entity.GetView<NewtonSimpleMoveView>()?.SoiParentId;
            if (parentId is not int id || id == entity.Id)
                return null;
            foreach (var candidate in systemEntities)
            {
                if (candidate.Id == id)
                    return candidate;
            }
            return null;
        }

        static double OwnOrbitExtentM(EntitySnapshot entity)
        {
            var orbit = entity.GetView<OrbitView>()
                ?? entity.GetView<NewtonMoveView>()?.Trajectory
                ?? entity.GetView<NewtonSimpleMoveView>()?.CurrentTrajectory;
            return ApoapsisM(orbit);
        }

        /// <summary>Apoapsis for elliptical orbits; 0 when there is no usable bound orbit.</summary>
        public static double ApoapsisM(OrbitView? orbit)
        {
            if (orbit == null)
                return 0;
            double sma = orbit.SemiMajorAxisM;
            if (double.IsNaN(sma) || double.IsInfinity(sma))
                return 0;
            if (sma <= 0)
                sma = orbit.SemiMajorAxisKm * 1000.0;
            // Hyperbolic / parabolic (e >= 1) or a non-positive / non-finite SMA: not a closed orbit we can frame.
            if (!IsFinitePositive(sma) || !IsFinite(orbit.Eccentricity) || orbit.Eccentricity < 0 || orbit.Eccentricity >= 1)
                return 0;
            double apo = sma * (1.0 + orbit.Eccentricity);
            return IsFinitePositive(apo) ? apo : 0;
        }

        static double RelativeDistanceM(EntitySnapshot entity)
        {
            var pos = entity.GetView<PositionView>();
            if (pos == null)
                return 0;
            var r = pos.RelativePosition;
            if (!IsFinite(r.X) || !IsFinite(r.Y) || !IsFinite(r.Z))
                return 0;
            double d = Math.Sqrt(r.X * r.X + r.Y * r.Y + r.Z * r.Z);
            return IsFinitePositive(d) ? d : 0;
        }

        static bool TryPositive(double value, out double result)
        {
            if (IsFinitePositive(value))
            {
                result = value;
                return true;
            }
            result = 0;
            return false;
        }

        public static bool IsFinitePositive(double value)
            => IsFinite(value) && value > 0;

        static bool IsFinite(double value)
            => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
