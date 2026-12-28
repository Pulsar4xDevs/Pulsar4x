using System;
using System.Linq;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Chooses a map zoom level for "Zoom to this" and applies it together with the existing
    /// camera pin/follow. The camera moves there smoothly when the target is near
    /// (<see cref="MovesSmoothly"/>, <see cref="Camera.FlyTo(int, string, GlobalUIState, float, bool)"/>) and goes there at once otherwise.
    /// </summary>
    /// <remarks>
    /// ZoomLevel is pixels per AU, the same unit <see cref="Camera.ViewDistance"/> uses.
    /// A world radius is fitted so it occupies <see cref="ViewportRadiusFitFraction"/> of the
    /// shorter viewport side (diameter ≈ 75%), matching the existing warp-order SOI fit in
    /// <c>WarpOrderWindow</c>. The result is clamped to <see cref="Camera.MinZoomLevel"/> and
    /// <see cref="Camera.MaxZoomLevel"/>. There is no tighter Zoom-to-this cap: the system-map
    /// orbit drawer already clips segments to the viewport (<c>DrawPrimitive.TryClipLine</c> /
    /// <c>PolylineBatch</c>), which is what stops SDL locking on far endpoints.
    ///
    /// Fit radius, by entity kind:
    /// <list type="bullet">
    /// <item>Star: outermost celestial child's apoapsis (fit the system). If none, a few times the star's radius.</item>
    /// <item>Planet, moon, dwarf: largest celestial child's apoapsis (typically moons),
    /// or <see cref="BodyRadiusFactor"/> times its own radius if it has none,
    /// but never tighter than <see cref="LocalNeighborhoodDiameterM"/>. A moonless
    /// irregular like Sinope is only ~18 km across; 8× that radius is a ~150 km frame
    /// (~3e8 px/AU) and freezes the map. The floor is the same local neighbourhood
    /// already used for ships, small bodies and anomalies.</item>
    /// <item>Asteroid, comet, or ship: a fixed local neighbourhood of
    /// <see cref="LocalNeighborhoodDiameterM"/> around the target, not the body's own solar
    /// or parent orbit. "Zoom to this" means the thing itself, not its path.</item>
    /// <item>Unknown and any other unclassified point-like entity (gravitational anomalies,
    /// jump points): the same local neighbourhood. Anomalies are stored with a 1 m
    /// mass-volume and no orbit; 8× that radius requests the camera's maximum zoom
    /// (~1 px/metre) and freezes the map.</item>
    /// <item>Colony with a site on its body: its ground patch (<see cref="ColonyGroundZoom"/>).
    /// Without one: the parent body's fit, so a colony on a planet keeps that planet's
    /// moon-or-radius frame, and a colony on an asteroid or comet gets the same local
    /// neighbourhood as the rock.</item>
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
        /// Width of the local area framed around an asteroid, comet, ship, colony on one,
        /// or any unclassified point-like entity such as a gravitational anomaly.
        /// 1.5 million km: tight enough to look at the object, wide enough that nearby rocks
        /// and short ship legs stay in view, without pulling out to a solar orbit.
        /// </summary>
        public const double LocalNeighborhoodDiameterM = 1_500_000_000;

        /// <summary>Fit radius for <see cref="LocalNeighborhoodDiameterM"/> (half the width).</summary>
        public const double LocalNeighborhoodRadiusM = LocalNeighborhoodDiameterM / 2.0;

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

            // Ship model prewarm 1227: start fetching the ship's 3D model now, so it is built while the camera moves there
            // instead of only once the ship is close enough to be drawn in 3D.
            if (snapshot.GetView<ShipView>() is { HullOutlineM: { } outline })
                Rendering.ShipModelCache.Shared.Prefetch(state.GameClient, snapshot.Id, outline as double[] ?? outline.ToArray());

            float zoom = TargetZoom(snapshot, system, state.Camera) ?? state.Camera.ZoomLevel;
            bool onSurface = SiteBody(snapshot, system) != null;
            if (systemId == state.SelectedStarSystemId && state.TrafficFollow is not { Active: true } && state.Camera.CanTransition
                && MovesSmoothly(state.Camera, snapshot, system, new SnapshotPosition(state, systemId, snapshot.Id).AbsolutePosition))
            {
                state.Camera.FlyTo(snapshot.Id, systemId, state, zoom, onSurface);
                return;
            }

            state.Camera.SetZoomLevel(zoom);
            state.Camera.PinToEntity(snapshot.Id, systemId, state);
            state.Camera.PinnedOnSurface = onSurface;
        }

        /// <summary>
        /// The zoom "Zoom to this" ends at. A colony with a site is zoomed to its ground patch. Map-zoom item 2: an object with a 3D look
        /// is zoomed inside its render distance (where it turns 3D and the view tilts): a body, star or jump point to <see cref="BodyFull3DFactor"/> times it, a ship further in, where its 3D model is fully
        /// drawn (<see cref="ZoomToLookFor"/>), a colony with no site to its body's. Anything else
        /// is framed by its fit radius.
        /// </summary>
        public static float? TargetZoom(EntitySnapshot snapshot, IClientSystem system, Camera camera)
            => ColonyGroundZoom(snapshot, system, ShortSide(camera))
                ?? (float?)ZoomToLookFor(snapshot, system)
                ?? ZoomLevelForWorldRadiusM(FitRadiusMetres(snapshot, system.Entities), ShortSide(camera));

        /// <summary>
        /// How far inside its render distance a ship is zoomed to: its 3D model starts to fade in at
        /// <see cref="Rendering.MapLod.ShipModelMinPx"/> of hull length and is fully in at 1.25 times that, so 1.5 times puts the
        /// hull at 96 px, clearly 3D, with room before a small zoom out drops it back to the flat hull.
        /// </summary>
        public const double ShipFull3DFactor = 1.5;

        /// <summary>
        /// How far inside its render distance a body, star or jump point is zoomed to: at the render distance itself its radius is
        /// <see cref="Rendering.MapLod.BodySphereMinPx"/>, and rounding (the zoom is a float) or the perspective could leave it just
        /// under, drawn as a flat disc. 1.5 times puts a body's radius at 72 px, clearly a textured sphere, with room before a small
        /// zoom out drops it back to the disc. Only "Zoom to this" uses it: the zoom the view tilts from stays the render distance.
        /// </summary>
        public const double BodyFull3DFactor = 1.5;

        /// <summary>
        /// The zoom "Zoom to this" ends at for an object with a 3D look: its render distance, or for a ship far enough inside it
        /// that the 3D model is fully drawn (<see cref="ShipFull3DFactor"/>). At the render distance itself a ship's model has only
        /// just begun to fade in, so the ship still looked flat in a tilted view. Null when it has no 3D look.
        /// </summary>
        public static double? ZoomToLookFor(EntitySnapshot snapshot, IClientSystem system)
        {
            if (RenderZoomFor(snapshot, system) is not { } zoom)
                return null;
            if (snapshot.HasView<ShipView>())
                zoom = Math.Min(zoom * ShipFull3DFactor, Camera.MaxZoomLevel);
            else
                zoom = Math.Min(zoom * BodyFull3DFactor, Camera.MaxZoomLevel);
            return zoom;
        }

        /// <summary>The side of the ground framed for a colony whose layout we are not sent (another faction's), metres.</summary>
        public const double UnknownColonySpanM = 1000;

        /// <summary>
        /// The zoom at which a colony's ground patch fills the usual share of the window (<see cref="ViewportRadiusFitFraction"/>: its
        /// longest side three quarters of the window's shorter one); null when it has no site on a body in this system.
        /// </summary>
        public static float? ColonyGroundZoom(EntitySnapshot colony, IClientSystem system, float viewportShortSidePx)
        {
            if (SiteBody(colony, system) == null)
                return null;
            double spanM = colony.GetView<ColonyLayoutView>() is { } layout
                ? Rendering.ColonyGroundPatchCache.Shared.Get(colony.Id, layout, colony.GetView<ColonyView>()!.SpaceportStyle, colony.GetView<ColonyGroundView>()).SpanM
                : UnknownColonySpanM;
            return ZoomLevelForWorldRadiusM(spanM / 2, viewportShortSidePx);
        }

        // The body a colony's site is on; null for anything else, and for a colony with no site.
        static EntitySnapshot? SiteBody(EntitySnapshot colony, IClientSystem system)
            => Rendering.ColonyPin.Site(colony) is { } site ? system.GetEntity(site.BodyId) : null;

        /// <summary>How near the camera's point a target counts as near, in window widths at the zoom now.</summary>
        public const double NearViewWidths = 2;

        /// <summary>
        /// Whether Zoom to this moves the camera smoothly to <paramref name="target"/>, at <paramref name="targetM"/> (world metres) in the
        /// system on screen: it shares an orbital well (<see cref="OrbitalWell"/>) with what the camera is pinned to and still looks at,
        /// or it is near the camera's point, within <see cref="NearViewWidths"/> or <see cref="LocalNeighborhoodDiameterM"/>.
        /// </summary>
        public static bool MovesSmoothly(Camera camera, EntitySnapshot target, IClientSystem system, Vector3 targetM)
        {
            double near = Math.Max(LocalNeighborhoodDiameterM, NearViewWidths * camera.WorldDistance_m((float)camera.ViewPortSize.X));
            var cam = camera.CameraWorldPosition;
            if (Math.Sqrt((targetM.X - cam.X) * (targetM.X - cam.X) + (targetM.Y - cam.Y) * (targetM.Y - cam.Y)) <= near)
                return true;
            // Panned far off what it is pinned to, the camera is not in that well.
            return camera.IsPinnedToEntity && (camera.InTransition || camera._camWorldPos_m.Length() <= near)
                && system.GetEntity(camera.PinnedEntityGuid) is { } pinned
                && OrbitalWell(target, system) is { } well && well == OrbitalWell(pinned, system);
        }

        /// <summary>
        /// The orbital well an entity is in, as an entity id: up its parents to the last one below the star, so a moon, its planet, a
        /// colony on either and a ship round either are all in the planet's. What orbits the star itself is its own well, and a star
        /// has none: a star does not make its system one well.
        /// </summary>
        public static int? OrbitalWell(EntitySnapshot entity, IClientSystem system)
        {
            if (IsStar(entity))
                return null;
            var visited = new HashSet<int>();
            while (visited.Add(entity.Id)
                && (entity.GetView<ColonyView>()?.PlanetEntityId ?? ParentId(entity)) is { } parentId
                && system.GetEntity(parentId) is { } parent && !IsStar(parent))
                entity = parent;
            return entity.Id;
        }

        static bool IsStar(EntitySnapshot entity) => entity.Kind == BodyKind.Star || entity.HasView<StarView>();

        /// <summary>
        /// The right-hand entity list's zoom (<see cref="Selector"/>): shows the entity's system if another is on
        /// screen, then zooms and pins by <see cref="ZoomAndPin(GlobalUIState, EntityState)"/>, the entity card's
        /// zoom icon, so both end with the same zoom level, pin and camera position. Returns false, leaving the
        /// camera alone, when the entity is not in that system's snapshot.
        /// </summary>
        public static bool ZoomAndPin(GlobalUIState state, int entityId, string systemId)
        {
            var snapshot = state.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(entityId);
            if (snapshot == null)
                return false;
            if (state.SelectedStarSystemId != systemId)
                state.SetActiveSystem(systemId);
            ZoomAndPin(state, new EntityState(snapshot, systemId));
            return true;
        }

        /// <summary>The render distance zoom of <paramref name="snapshot"/> (<see cref="Rendering.MapLod.RenderZoom"/>), or of the
        /// body a colony is on; null when it has no 3D look.</summary>
        public static double? RenderZoomFor(EntitySnapshot snapshot, IClientSystem system)
        {
            if (snapshot.GetView<ColonyView>() is { PlanetEntityId: { } planetId } && system.GetEntity(planetId) is { } planet)
                snapshot = planet;
            double zoom = Rendering.MapLod.RenderZoom(snapshot);
            return zoom > 0 && double.IsFinite(zoom) ? Math.Clamp(zoom, Camera.MinZoomLevel, Camera.MaxZoomLevel) : null;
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
            return (float)Math.Clamp(zoom, Camera.MinZoomLevel, Camera.MaxZoomLevel);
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
                BodyKind.Planet or BodyKind.DwarfPlanet or BodyKind.Moon => BodyFit(target, systemEntities, visited),
                BodyKind.Ship => ShipOrFleetFit(target, systemEntities, visited),
                BodyKind.Colony => ColonyFit(target, systemEntities, visited),
                BodyKind.Asteroid or BodyKind.Comet => SmallBodyFit(target, systemEntities, visited),
                // Unknown (gravitational anomalies, jump points) and any future point-like kind.
                _ => LocalNeighborhoodRadiusM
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
            double raw;
            if (TryPositive(LargestCelestialChildExtentM(body.Id, systemEntities), out var childExtent))
                raw = childExtent;
            else if (TryPositive(BodyRadiusOrZero(body), out var radius))
                raw = radius;
            else if (TryPositive(OwnOrbitExtentM(body), out var ownOrbit))
                raw = ownOrbit;
            else
                raw = ParentFitOrDefault(body, systemEntities, visited);
            // Small moons (Sinope ~17.5 km) and tight moonlets of Mars would otherwise
            // request a few-hundred-km frame — deep enough to freeze the map.
            return IsFinitePositive(raw) ? Math.Max(raw, LocalNeighborhoodRadiusM) : raw;
        }

        static double SmallBodyFit(EntitySnapshot body, IReadOnlyCollection<EntitySnapshot> systemEntities, HashSet<int> visited)
        {
            return LocalNeighborhoodRadiusM;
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
            return LocalNeighborhoodRadiusM;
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

        static int? ParentId(EntitySnapshot entity)
            => entity.GetView<OrbitView>()?.ParentId
                ?? entity.GetView<PositionView>()?.ParentId
                ?? entity.GetView<NewtonMoveView>()?.SoiParentId
                ?? entity.GetView<NewtonSimpleMoveView>()?.SoiParentId;

        static EntitySnapshot? ParentBody(EntitySnapshot entity, IReadOnlyCollection<EntitySnapshot> systemEntities)
        {
            if (ParentId(entity) is not int id || id == entity.Id)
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
