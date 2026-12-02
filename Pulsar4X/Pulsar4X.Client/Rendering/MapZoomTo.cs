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
    /// <see cref="Camera.MaxZoomLevel"/>.
    ///
    /// Fit radius, by entity kind:
    /// <list type="bullet">
    /// <item>Star: outermost celestial child's apoapsis (fit the system). If none, a few times the star's radius.</item>
    /// <item>Planet, moon, dwarf, asteroid, comet: largest celestial child's apoapsis (typically moons),
    /// or <see cref="BodyRadiusFactor"/> times its own radius if it has no such children.</item>
    /// <item>Ship: its own orbit (apoapsis), unless that orbit sits inside the parent body;
    /// otherwise the nearby parent body's fit, as above.</item>
    /// <item>Colony: the parent body's fit, so the world the colony sits on is in view.</item>
    /// </list>
    /// BodyRadiusFactor is 8: tight enough to inspect the disk, with a little surrounding space,
    /// without zooming so close the body fills the screen.
    /// </remarks>
    public static class MapZoomTo
    {
        /// <summary>World radius, as a fraction of the shorter viewport side, matching WarpOrderWindow's SOI fit.</summary>
        public const float ViewportRadiusFitFraction = 0.375f;

        /// <summary>When a body has no child orbits, fit this many times its radius.</summary>
        public const float BodyRadiusFactor = 8f;

        /// <summary>Fallback short side when the camera viewport has not been sized yet (default window height).</summary>
        public const float DefaultViewportShortSidePx = 720f;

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
            return shortSide > 0 ? shortSide : DefaultViewportShortSidePx;
        }

        /// <summary>
        /// ZoomLevel (pixels per AU) that fits <paramref name="radiusMetres"/> to
        /// <see cref="ViewportRadiusFitFraction"/> of <paramref name="viewportShortSidePx"/>.
        /// Returns null when the radius is not a usable positive finite value.
        /// </summary>
        public static float? ZoomLevelForWorldRadiusM(double radiusMetres, float viewportShortSidePx)
        {
            if (double.IsNaN(radiusMetres) || double.IsInfinity(radiusMetres) || radiusMetres <= 0)
                return null;
            if (float.IsNaN(viewportShortSidePx) || float.IsInfinity(viewportShortSidePx) || viewportShortSidePx <= 0)
                viewportShortSidePx = DefaultViewportShortSidePx;

            double radiusAu = Distance.MToAU(radiusMetres);
            if (double.IsNaN(radiusAu) || double.IsInfinity(radiusAu) || radiusAu <= 0)
                return null;

            double zoom = (viewportShortSidePx * ViewportRadiusFitFraction) / radiusAu;
            if (double.IsNaN(zoom) || double.IsInfinity(zoom))
                return null;
            return (float)Math.Clamp(zoom, Camera.MinZoomLevel, Camera.MaxZoomLevel);
        }

        public static double FitRadiusMetres(EntitySnapshot target, IReadOnlyCollection<EntitySnapshot> systemEntities)
        {
            return target.Kind switch
            {
                BodyKind.Star => StarOrSystemFit(target, systemEntities),
                BodyKind.Ship => ShipOrFleetFit(target, systemEntities),
                BodyKind.Colony => ColonyFit(target, systemEntities),
                _ => BodyFit(target, systemEntities)
            };
        }

        static double StarOrSystemFit(EntitySnapshot star, IReadOnlyCollection<EntitySnapshot> systemEntities)
        {
            double extent = LargestCelestialChildExtentM(star.Id, systemEntities);
            if (extent > 0)
                return extent;
            return BodyRadiusOrZero(star);
        }

        static double BodyFit(EntitySnapshot body, IReadOnlyCollection<EntitySnapshot> systemEntities)
        {
            double childExtent = LargestCelestialChildExtentM(body.Id, systemEntities);
            if (childExtent > 0)
                return childExtent;
            return BodyRadiusOrZero(body);
        }

        static double ColonyFit(EntitySnapshot colony, IReadOnlyCollection<EntitySnapshot> systemEntities)
        {
            var parent = ParentBody(colony, systemEntities);
            if (parent != null)
                return BodyFit(parent, systemEntities);
            return BodyFit(colony, systemEntities);
        }

        static double ShipOrFleetFit(EntitySnapshot ship, IReadOnlyCollection<EntitySnapshot> systemEntities)
        {
            var parent = ParentBody(ship, systemEntities);
            double parentClearanceM = parent != null
                ? (parent.GetView<MassVolumeView>()?.RadiusMetres ?? 0) * 2
                : 0;

            double ownOrbit = OwnOrbitExtentM(ship);
            if (ownOrbit > 0 && ownOrbit >= parentClearanceM)
                return ownOrbit;

            if (parent != null)
                return BodyFit(parent, systemEntities);

            return ownOrbit;
        }

        static double BodyRadiusOrZero(EntitySnapshot body)
        {
            double radius = body.GetView<MassVolumeView>()?.RadiusMetres ?? 0;
            return radius > 0 ? radius * BodyRadiusFactor : 0;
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
                if (extent <= 0)
                    extent = RelativeDistanceM(entity);
                if (extent > max)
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
            if (parentId is not int id)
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
            if (sma <= 0)
                sma = orbit.SemiMajorAxisKm * 1000.0;
            // Hyperbolic / parabolic (e >= 1) or a non-positive SMA: not a closed orbit we can frame.
            if (sma <= 0 || orbit.Eccentricity >= 1)
                return 0;
            return sma * (1.0 + orbit.Eccentricity);
        }

        static double RelativeDistanceM(EntitySnapshot entity)
        {
            var pos = entity.GetView<PositionView>();
            if (pos == null)
                return 0;
            var r = pos.RelativePosition;
            return Math.Sqrt(r.X * r.X + r.Y * r.Y + r.Z * r.Z);
        }
    }
}
