using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.Concurrent;
using Pulsar4X.Api;
using Pulsar4X.Orbital;
using SDL3;

using Pulsar4X.Client;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>Pure map-icon helpers, kept out of ImGui / SDL so they can be unit tested.</summary>
    public static class SystemMapIcons
    {
        /// <summary>
        /// False when a snapshot has no views. SM mode can surface those (the GameMaster sees
        /// entities the player projection left empty). <c>Views[0]</c> used to throw on them.
        /// </summary>
        public static bool CanIcon(EntitySnapshot entity)
            => entity.Views is { Count: > 0 };

        /// <summary>True for a jump point the faction has discovered (only then is it projected) that has a place on the map.</summary>
        public static bool IsJumpPoint(EntitySnapshot entity)
            => entity.HasView<JumpPointView>() && entity.HasView<PositionView>();

        /// <summary>
        /// Body icons stay clickable when the name is hidden at this zoom.
        /// Labels are only enabled when the type is shown and the layout has chosen
        /// to draw the name. View prefs hide both.
        /// </summary>
        public static bool InteractableEnabled(bool viewPrefAllows, bool isLabel, bool labelShown)
        {
            if (!viewPrefAllows)
                return false;
            if (isLabel)
                return labelShown;
            return true;
        }
    }

    internal class SystemMapRendering : UpdateWindowState
    {
        static readonly ProfileMarker s_DrawUpdatePerfMark = new("DrawUpdate");
        static readonly ProfileMarker s_MapUpdatePerfMark = new("MapUpdate");

        GlobalUIState _state;
        string? _systemId;
        Camera _camera;
        SDL3Window _window;
        SystemLabelDistributor _distributor;

        internal Dictionary<string, IDrawData> UIWidgets = new ();
        /// <summary>The system's stars, which light the bodies and ships.</summary>
        readonly MapLight _light = new ();

        ConcurrentDictionary<int, Icon> _testIcons = new ();
        ConcurrentDictionary<int, Icon> _orbitRings = new ();
        ConcurrentDictionary<int, Icon> _moveIcons = new ();
        ConcurrentDictionary<int, Icon> _entityIcons = new ();
        ConcurrentDictionary<int, Icon> _bodyIcons = new ();
        // Burn orientation 1220: each ship's drawn nose heading, turned smoothly; kept across its icon's rebuilds, dropped when the
        // ship leaves the system.
        ConcurrentDictionary<int, ShipAttitude> _attitudes = new ();
        // Planetary traffic 1222: drop pods coming down and Spaceport launches going up, drawn round the planet spheres.
        readonly PlanetaryTrafficLayer _traffic = new ();
        readonly ArmyGlobeLayer _armies = new ();

        HashSet<EntityLabel> _allLabels = new ();
        HashSet<EntityLabel> _visibleLabels = new ();

        // The entities left out this frame and last, tilted and zoomed in (MapDistanceCull): their icon, label and orbit or move
        // lines are not drawn and cannot be clicked. A star keeps its disc (it lights the map) and loses only its label and ring.
        HashSet<int> _culled = new ();
        HashSet<int> _culledBefore = new ();
        // Nearer spheres' discs this frame (screen centre, radius, view depth, entity id), for hiding the labels behind them.
        readonly List<(double x, double y, double r, double depth, int id)> _occluders = new ();

        // The last snapshot reference each entity's icons were built from. Snapshots are immutable,
        // so a reference change means the entity changed and its icons need rebuilding. This is
        // sync bookkeeping only — nothing reads game data from it.
        Dictionary<int, EntitySnapshot> _iconedSnapshots = new ();
        readonly HashSet<int> _syncSeen = new ();
        IClientSystem? _syncedSystem;
        int _syncedVersion;

        DateTime _lastPhysicsTime;
        readonly System.Diagnostics.Stopwatch _viewClock = System.Diagnostics.Stopwatch.StartNew();
        double _lastViewTime;

        // Per-body-type minimum camera zoom for the label to render. Lower-tier
        // bodies (moons, ships, asteroids, comets) only show labels once you've
        // zoomed in enough that they aren't just visual clutter. Stars, planets,
        // dwarf planets and colonies are always shown (subject to view prefs).
        // Unknown is the gravitational anomalies and the jump points.
        internal static readonly Dictionary<UserOrbitSettings.OrbitBodyType, float> _minZoomForLabel = new ()
        {
            { UserOrbitSettings.OrbitBodyType.Star,         0f },
            { UserOrbitSettings.OrbitBodyType.Planet,       0f },
            { UserOrbitSettings.OrbitBodyType.DwarfPlanet,  0f },
            { UserOrbitSettings.OrbitBodyType.Colony,       0f },
            { UserOrbitSettings.OrbitBodyType.Moon,        1e4f },
            { UserOrbitSettings.OrbitBodyType.Ship,        2e4f },
            { UserOrbitSettings.OrbitBodyType.Asteroid,    5e4f },
            { UserOrbitSettings.OrbitBodyType.Comet,       2e4f },
            { UserOrbitSettings.OrbitBodyType.Unknown,      0f },
        };

        ConcurrentDictionary<int, InteractableState[]> _interactable = new ();
        IOrderedEnumerable<IGrouping<byte, InteractableState>> _interactableGrouped = null!;

        internal List<IDrawData> SelectedEntityExtras = new List<IDrawData>();
        MissileInterceptOverlay? _missileInterceptOverlay;
        PredictedTrajectoryOverlay? _predictedTrajectoryOverlay;
        internal Vector2 GalacticMapPosition = new Vector2();

        bool _updateLabels = false;

        internal SystemMapRendering(SDL3Window window, GlobalUIState state)
        {
            _state = state;

            _distributor = EntityLabelDistributor.Group;

            _camera = _state.Camera;
            _window = window;

            // Initialize ship icon texture
            ShipIcon.InitializeTexture(window.Renderer);

            // Ship model prewarm 1227: paint the ship texture atlas in the background now, not when the first 3D ship is drawn.
            ShipTextureAtlas.Shared.WarmUp();

            foreach (var item in TestDrawIconData.GetTestIcons())
            {
                _testIcons.TryAdd(-1, item);
            }

            var mainWin = (PulsarMainWindow)window;
            mainWin.MouseButtonDownOccured += (object? sender, SDL.Event e) => {
                if (!_isDisplayed || mainWin.PlatformBackend.WantsMouseCapture())
                    return;

                foreach (var i in _interactableGrouped)
                {
                    var key = i.Key;

                    foreach (var j in i)
                    {
                        if (j.IsDisabled)
                            continue;

                        var item = j.Item;

                        var c = item.Contains(new (e.Motion.X, e.Motion.Y));

                        if (c)
                        {
                            j.IsPressed = true;
                            if (item.OnPointerDown(e))
                                return;
                        }
                    }
                }
            };
            mainWin.MouseButtonUpOccured += (object? sender, SDL.Event e) => {
                if (!_isDisplayed || mainWin.PlatformBackend.WantsMouseCapture())
                    return;
                // A right drag turned the view (map-zoom item 1): no object menu on its release.
                if (e.Button.Button == 3 && _camera.RightDragTurned)
                    return;

                foreach (var i in _interactableGrouped)
                {
                    var key = i.Key;

                    foreach (var j in i)
                    {
                        if (j.IsDisabled)
                            continue;

                        var item = j.Item;

                        var c = item.Contains(new (e.Motion.X, e.Motion.Y));

                        if (c)
                        {
                            j.IsPressed = false;
                            if (item.OnPointerUp(e))
                                return;
                        }
                    }
                }
            };
            mainWin.MouseMoveOccured += (object? sender, SDL.Event e) => {
                if (!_isDisplayed)
                    return;
                foreach (var i in _interactableGrouped)
                {
                    var key = i.Key;

                    foreach (var j in i)
                    {
                        if (j.IsDisabled)
                            continue;

                        var item = j.Item;

                        if (mainWin.PlatformBackend.WantsMouseCapture())
                        {
                            if (j.IsHovered)
                            {
                                j.IsHovered = false;
                                if (item.OnPointerExit(e))
                                    return;
                            }
                            continue;
                        }

                        var c = item.Contains(new (e.Motion.X, e.Motion.Y));

                        if (j.IsHovered)
                        {
                            if (c)
                            {
                                if (item.OnPointerMove(e))
                                    return;
                            }
                            else
                            {
                                j.IsHovered = false;
                                if (item.OnPointerExit(e))
                                    return;
                            }
                        }
                        else if (c)
                        {
                            j.IsHovered = true;
                            if (item.OnPointerEnter(e))
                                return;
                        }
                    }
                }
            };

            _camera.PanOccured +=
                (object? sender, Orbital.Vector3 pos) => _updateLabels = true;

            _camera.ZoomOccured +=
                (object? sender, float zoom) => _updateLabels = true;

            SystemViewPreferences.GetInstance().ViewUpdateOccured +=
                (object? sender, SystemViewPreferences.View view) => _updateLabels = true;

            // should be empty
            _interactableGrouped = _interactable
                .Values
                .SelectMany(x => x)
                .GroupBy(x => x.Item.Priority)
                .OrderByDescending(x => x.Key);
        }

        internal void Initialize(string systemId)
        {
            _systemId = systemId;
            SyncIcons();
            _updateLabels = true; // update labels on first frame
        }

        void AddEntityIcon(EntitySnapshot entity, Icon icon)
        {
            var l = new EntityLabelExtCombo(_state, entity, _systemId!);
            l.Padding = 3;

            _interactable.TryAdd(
                    entity.Id,
                    icon is IInteractable clickable
                        ? new[] { new InteractableState(clickable), new InteractableState(l) }
                        : new[] { new InteractableState(l) });
            _entityIcons.TryAdd(entity.Id, icon);
            _allLabels.Add(l);
        }

        /// <summary>
        /// Shuttlebay rework 1219: a partner ship's 3D model (its docking points) and nose heading now, for the shuttles visiting it;
        /// (null, null) when it is not a ship on this map.
        /// </summary>
        Func<(ShipMapModel? Model, double? Heading)> PartnerDock(int partnerId)
        {
            string? systemId = _systemId;
            return () =>
            {
                var galaxy = _state.GameClient?.Galaxy;
                var partner = systemId == null ? null : galaxy?.GetSystem(systemId)?.GetEntity(partnerId);
                if (galaxy == null || partner?.GetView<ShipView>() is not { } view)
                    return (null, null);
                var outline = view.HullOutlineM as double[] ?? view.HullOutlineM?.ToArray();
                var model = outline == null ? null : ShipModelCache.Shared.TryGet(_state.GameClient, partnerId, outline);
                double? heading = _attitudes.TryGetValue(partnerId, out var attitude) && attitude.Heading is { } drawn
                    ? drawn
                    : MapHeading.Of(partner, MapDisplayClock.Shared.Now(galaxy.Time));
                return (model, heading);
            };
        }

        /// <summary>
        /// Stitched shuttle flight 1223: the pad of colony <paramref name="colonyId"/> on body <paramref name="bodyId"/> as the map draws
        /// it now (<see cref="ColonyGroundPatchCache.PadOf"/> through <see cref="SysBodyIcon.SurfaceInWorld"/>), for the Spaceport's
        /// ferries to ship <paramref name="shipId"/>; null when the body is not on the map or the colony has no site there.
        /// </summary>
        Func<FerryGround?> FerryGroundOf(int colonyId, int bodyId, int shipId)
        {
            string? systemId = _systemId;
            return () =>
            {
                if (systemId == null || !_bodyIcons.TryGetValue(bodyId, out var icon) || icon is not SysBodyIcon body)
                    return null;
                var colony = _state.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(colonyId);
                if (ColonyPin.Site(colony) is not { } site || site.BodyId != bodyId)
                    return null;
                var style = colony!.GetView<ColonyView>()?.SpaceportStyle ?? default;
                var layout = colony.GetView<ColonyLayoutView>();
                var siteGround = colony.GetView<ColonyGroundView>();
                var pad = ColonyGroundPatchCache.Shared.PadOf(colonyId, layout, style, siteGround);
                // How the ship goes round the body now, from its orbit a second either side.
                var orbit = _state.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(shipId)?.ResolveOrbit();
                var velocity = Orbital.Vector3.Zero;
                if (orbit != null && orbit.ParentId == bodyId && orbit.StandardGravParameter > 0 && _state.GameClient?.Galaxy.Time is { } time)
                {
                    var now = MapDisplayClock.Shared.Now(time);
                    velocity = (orbit.RelativePositionM(now.AddSeconds(1)) - orbit.RelativePositionM(now.AddSeconds(-1))) * 0.5;
                }
                var frame = body.SurfaceInWorld(site.LatDeg, site.LonDeg);
                var ground = FerryGround.Of(body.WorldPosition_m, frame, pad) with { GravityMps2 = body.GravityMps2, Style = style, Atmosphere = body.PressureAtm > PlanetaryTraffic.AtmosphereMinAtm };
                // Its colony's runway, where the patch lays it, along the saved complex's stored runway heading (east without a saved layout).
                if (layout != null && ColonyGroundPatchCache.Shared.Get(colonyId, layout, style, siteGround).Strip is { } strip)
                {
                    double runwayRad = layout.Saved?.Plots.FirstOrDefault(p => p.Role == "runway")?.HeadingRad ?? 0;
                    ground = ground with { StripM = ground.CentreM + frame.OffsetM(strip), StripAlong = frame.Direction(Math.Cos(runwayRad), Math.Sin(runwayRad), 0) };
                }
                if (velocity != Orbital.Vector3.Zero && _entityIcons.TryGetValue(shipId, out var ship))
                {
                    // Over the ground, which turns under it.
                    var from = ship.WorldPosition_m - body.WorldPosition_m;
                    velocity = new Orbital.Vector3(velocity.X, velocity.Y, 0) - Orbital.Vector3.Cross(body.TurnRadPerS, new Orbital.Vector3(from.X, from.Y, 0));
                }
                return ground with { ShipVelocityMps = velocity };
            };
        }

        /// <summary>The entity's nose heading on the map (thrust direction, else velocity), read from the replicated galaxy clock.</summary>
        Func<double?> HeadingSource(EntitySnapshot entity)
            => () => _state.GameClient?.Galaxy.Time is { } time ? MapHeading.Of(entity, MapDisplayClock.Shared.Now(time)) : null;

        /// <summary>A ship's: its burn's or warp's heading, null while it coasts (<paramref name="attitude"/> then holds the nose where
        /// it is). A ship not yet drawn starts along its velocity.</summary>
        Func<double?> ShipHeadingSource(EntitySnapshot entity, ShipAttitude attitude)
            => () => _state.GameClient?.Galaxy.Time is not { } time ? null
                : MapHeading.CommandedOf(entity, MapDisplayClock.Shared.Now(time))
                    ?? (entity.GetView<ShipView>()?.HeadingRad is { } stored && double.IsFinite(stored) ? (double?)stored : null)
                    ?? (attitude.Heading == null ? MapHeading.Of(entity, MapDisplayClock.Shared.Now(time)) : null);

        void AddIconable(EntitySnapshot entity)
        {
            if (_systemId == null || !SystemMapIcons.CanIcon(entity))
                return;
            var position = new SnapshotPosition(_state, _systemId, entity.Id);
            var bodyType = UserOrbitSettings.FromBodyKind(entity.Kind);
            var massVolume = entity.GetView<MassVolumeView>();

            if (entity.GetView<ContactView>() is { IsGhost: true } ghost)
            {
                var (r, g, b) = TrueScaleOutline.Tint(entity.Relation);
                var colour = new SDL.Color { R = r, G = g, B = b, A = GhostIcon.Alpha };
                var course = entity.GetView<OrbitView>();
                var line = entity.GetView<LinearMotionView>();
                if (course != null || line != null)
                    _orbitRings.TryAdd(entity.Id, new GhostTrackIcon(position,
                        (course?.ParentId ?? line?.ParentId) is int courseParentId ? new SnapshotPosition(_state, _systemId, courseParentId) : null,
                        course, line, ghost.LastDetection,
                        () => _state.GameClient?.Galaxy.Time is { } clock ? MapDisplayClock.Shared.Now(clock) : null, colour));
                AddEntityIcon(entity, new GhostIcon(position, colour));
                return;
            }

            // Thrust/warp trajectories own the ring while they are active. OrbitView is the
            // leftover Kepler from before the burn; TryAdd would keep that ellipse forever.
            bool thrusting = entity.HasView<NewtonMoveView>()
                || entity.HasView<NewtonSimpleMoveView>()
                || entity.HasView<WarpMovingView>();

            var orbit = entity.GetView<OrbitView>();
            if (!thrusting && orbit != null && orbit.SemiMajorAxisM != 0 && orbit.StandardGravParameter > 0)
            {
                IPosition parentPosition = orbit.ParentId is int parentId
                    ? new SnapshotPosition(_state, _systemId, parentId)
                    : position;
                if (orbit.Eccentricity < 1)
                    _orbitRings.TryAdd(entity.Id,
                        new OrbitEllipseIcon(orbit, position, parentPosition, bodyType, _state.UserOrbitSettingsMtx));
                else if (orbit.ParentSoiRadiusM > 0 && double.IsFinite(orbit.ParentSoiRadiusM))
                    _orbitRings.TryAdd(entity.Id,
                        new OrbitHyperbolicIcon2(orbit, position, parentPosition, bodyType, _state.UserOrbitSettingsMtx));
            }

            if (entity.GetView<NewtonMoveView>() is { } newton && newton.SoiParentId is int newtonParentId)
            {
                _orbitRings.TryAdd(entity.Id, new NewtonMoveIcon(
                    newton, position, new SnapshotPosition(_state, _systemId, newtonParentId),
                    bodyType, _state.UserOrbitSettingsMtx, isMissile: entity.HasView<ProjectileView>()));
            }

            if (entity.GetView<NewtonSimpleMoveView>() is { } newtonSimple && newtonSimple.SoiParentId is int simpleParentId)
            {
                var time = _state.GameClient?.Galaxy.Time.GameDateTime ?? default;
                _orbitRings.TryAdd(entity.Id, new NewtonSimpleIcon(
                    newtonSimple, position, new SnapshotPosition(_state, _systemId, simpleParentId),
                    bodyType, _state.UserOrbitSettingsMtx, time));
            }

            if (entity.GetView<WarpMovingView>() is { } warp)
            {
                IPosition? targetPosition = warp.TargetEntityId is int targetId
                    ? new SnapshotPosition(_state, _systemId, targetId)
                    : null;
                _orbitRings.TryAdd(entity.Id, new WarpMovingIcon(warp, position, targetPosition));
            }

            if (entity.GetView<StarView>() is { } star && massVolume != null)
            {
                _light.AddStar(entity.Id, position, shines: !star.IsBlackHole);
                var starIcon = new StarIcon(star, massVolume, position);
                starIcon.AttachState(_state);
                AddEntityIcon(entity, starIcon);
            }

            if (entity.HasView<BodyView>() && entity.Kind != BodyKind.Star && massVolume != null)
            {
                var i = new SysBodyIcon(entity, _systemId, position, Distance.MToAU(massVolume.RadiusMetres), _light);
                i.AttachState(_state);

                var l = new EntityLabelExtCombo(_state, entity, _systemId);
                l.Padding = 3;

                _interactable.TryAdd(
                        entity.Id,
                        new[] { new InteractableState(i), new InteractableState(l) });
                _bodyIcons.TryAdd(entity.Id, i);
                _allLabels.Add(l);
            }

            if (entity.HasView<ShipView>() && entity.HasView<PositionView>())
            {
                var shipView = entity.GetView<ShipView>()!;
                var outline = shipView.HullOutlineM as double[] ?? shipView.HullOutlineM?.ToArray();
                int shipId = entity.Id;
                var shuttles = entity.GetView<CargoShuttleView>();
                var dropPods = entity.GetView<DropPodExitView>();
                var attitude = _attitudes.GetOrAdd(shipId, _ => new ShipAttitude());
                IPosition shipPos = position;
                Func<double?> shipHeading = ShipHeadingSource(entity, attitude);
                if (entity.GetView<TowView>()?.TowedByEntityId is { } tugId)
                {
                    var tugAttitude = _attitudes.GetOrAdd(tugId, _ => new ShipAttitude());
                    Func<double?> tugHeading = () =>
                    {
                        if (tugAttitude.Heading is { } h) return h;
                        var sys = _state.GameClient?.Galaxy.GetSystem(_systemId);
                        var tug = sys?.GetEntity(tugId);
                        return tug != null && _state.GameClient?.Galaxy.Time is { } tm
                            ? MapHeading.Of(tug, MapDisplayClock.Shared.Now(tm))
                            : null;
                    };
                    shipHeading = tugHeading;
                    shipPos = new TowDockedPosition(_state, _systemId, shipId, tugId, tugHeading, position);
                }
                AddEntityIcon(entity, new ShipIcon(shipPos, outline, TrueScaleOutline.Tint(entity.Relation), shipHeading,
                    shipView.ExternalParts, shipView.ArmorBreaches,
                    outline == null ? null : () => ShipModelCache.Shared.TryGet(_state.GameClient, shipId, outline), _light,
                    entity.GetView<NewtonMoveView>() is { Burning: true } burn ? burn.ThrottleFraction
                        : entity.GetView<NewtonSimpleMoveView>() is { Burning: true } simpleBurn ? simpleBurn.ThrottleFraction : 0,
                    shuttles, shuttles != null ? new SnapshotPosition(_state, _systemId, shuttles.PartnerPositionId) : null,
                    () => _state.GameClient?.Galaxy.Time is { } t ? MapDisplayClock.Shared.Now(t) : null,
                    shuttles != null && shuttles.PartnerPositionId == shuttles.PartnerId ? PartnerDock(shuttles.PartnerId) : null,
                    dropPods, dropPods?.Streams.Select(d => (IPosition)new SnapshotPosition(_state, _systemId, d.PlanetId)).ToList(),
                    attitude,
                    entity.GetView<NewtonMoveView>()?.Propellant ?? entity.GetView<NewtonSimpleMoveView>()?.Propellant,
                    shuttles != null && shuttles.PartnerPositionId != shuttles.PartnerId ? FerryGroundOf(shuttles.PartnerId, shuttles.PartnerPositionId, shipId) : null,
                    // A foreign ship wears no colours until the sensors know whose it is.
                    entity.GetView<ContactView>() is { Level: < ContactIdLevelView.Identified } ? null : ShipLivery.Of(entity.FactionId, shipView.Livery),
                    new ShipDamage(shipId, shipView.ArmorBreaches, shipView.AverageComponentHealth), shipView.ReentryHeat));
            }

            if (entity.HasView<ProjectileView>() && entity.HasView<PositionView>())
            {
                var projectile = entity.GetView<ProjectileView>()!;
                var (bodyLength, bodyDiameter) = TrueScaleOutline.MissileDimensions(
                    projectile.BodyLengthM, projectile.BodyRadiusM, entity.GetView<MassVolumeView>()?.MassKg ?? 0);
                var move = entity.GetView<NewtonMoveView>();
                AddEntityIcon(entity, new ProjectileIcon(position, underThrust: move is { Burning: true },
                    bodyLength, bodyDiameter, TrueScaleOutline.Tint(entity.Relation), HeadingSource(entity),
                    projectile.BodyOutlineM as double[] ?? projectile.BodyOutlineM?.ToArray(), projectile.SectionSeamsM, projectile.ExternalParts,
                    move?.ThrustNewtons ?? 0, _light));
            }

            if (entity.GetView<BeamView>() is { } beam)
            {
                _entityIcons.TryAdd(entity.Id, new BeamIcon(beam, position));
            }

            // Kinetic rounds in flight: a tracer, no label (a salvo has no name and lives a few seconds).
            if (entity.GetView<KineticSalvoView>() is { } salvo && entity.HasView<PositionView>())
            {
                _entityIcons.TryAdd(entity.Id, new KineticSalvoIcon(position, salvo, TrueScaleOutline.Tint(entity.Relation)));
            }

            // A doom asteroid's debris cloud: a faint disc as wide as the cloud now is, with its label.
            if (entity.GetView<DebrisCloudView>() is { } cloud && entity.HasView<PositionView>())
            {
                AddEntityIcon(entity, new DebrisCloudIcon(position,
                    () => cloud.RadiusAt(_state.GameClient?.Galaxy?.Time is { } ct ? MapDisplayClock.Shared.Now(ct) : cloud.SplitDate), cloud.EarthShare));
            }

            // Cargo planes 1222: goods a colony sent to another on its body, flown between the two (no label: the colony has its own).
            if (entity.GetView<CargoPlaneFlightsView>() is { } planes && entity.HasView<PositionView>())
            {
                string systemId = _systemId;
                _entityIcons.TryAdd(entity.Id, new CargoPlaneIcon(position, planes,
                    id => new SnapshotPosition(_state, systemId, id),
                    () => _state.GameClient?.Galaxy.Time is { } t ? MapDisplayClock.Shared.Now(t) : null));
            }

            if (SystemMapIcons.IsJumpPoint(entity))
            {
                var jumpIcon = new JumpPointIcon(entity, _systemId, position,
                    () => _state.GameClient?.Galaxy.Time is { } t ? JumpPointClock.Shared.Seconds(MapDisplayClock.Shared.Now(t)) : 0, _light);
                jumpIcon.AttachState(_state);
                AddEntityIcon(entity, jumpIcon);
            }

            if (entity.HasView<GravSurveyView>() && entity.HasView<PositionView>())
            {
                var system = _systemId == null ? null : _state.GameClient?.Galaxy.GetSystem(_systemId);
                bool listed = IntelDisplay.ListedPin(system, entity.Id);
                AddEntityIcon(entity, new PointOfInterestIcon(position, listed));
            }
        }

        void RemoveIconable(int entityGuid)
        {
            _testIcons.TryRemove(entityGuid, out _);
            _entityIcons.TryRemove(entityGuid, out _);
            _orbitRings.TryRemove(entityGuid, out _);
            _moveIcons.TryRemove(entityGuid, out _);
            _interactable.TryRemove(entityGuid, out _);
            _bodyIcons.TryRemove(entityGuid, out _);
            _light.Remove(entityGuid);
            _allLabels.RemoveWhere(x => x.EntityId == entityGuid);
        }

        /// <summary>The entity's orbit-ring icon, for screen-space hit testing (maneuver-node
        /// placement); null when the entity has no orbit ring.</summary>
        internal OrbitIconBase? GetOrbitIcon(int entityId)
            => _orbitRings.TryGetValue(entityId, out var icon) ? icon as OrbitIconBase : null;

        /// <summary>Kepler overlay for the debug window. NewtonSimpleIcon implements
        /// IKepler without being an OrbitIconBase, so GetOrbitIcon misses it.</summary>
        internal IKepler? GetKeplerIcon(int entityId)
            => _orbitRings.TryGetValue(entityId, out var icon) ? icon as IKepler : null;

        public void UpdateUserOrbitSettings()
        {
            foreach (var item in _orbitRings.Values)
            {
                if(item is IUpdateUserSettings foo)
                {
                    foo.UpdateUserSettings();
                }
            }
        }

        /// <summary>Reconciles the icon set against the system's current snapshots: new entities
        /// gain icons, changed snapshots rebuild them, departed entities lose them.</summary>
        void SyncIcons()
        {
            var system = _systemId != null ? _state.GameClient?.Galaxy.GetSystem(_systemId) : null;
            if (system == null)
                return;

            // Nothing to reconcile when the system's entity set hasn't changed since last time.
            if (ReferenceEquals(system, _syncedSystem) && system.Version == _syncedVersion)
                return;
            _syncedSystem = system;
            _syncedVersion = system.Version;

            bool changed = false;
            var seen = _syncSeen;
            seen.Clear();
            foreach (var entity in system.Entities)
            {
                seen.Add(entity.Id);
                if (_iconedSnapshots.TryGetValue(entity.Id, out var iconed))
                {
                    if (ReferenceEquals(iconed, entity))
                        continue;
                    // Keep the fade and animation state the old icons had (clouds faded in, detail tiles, shuttle progress
                    // run on from when the shuttles were first drawn): the server re-pushes colonies, their planets and ships
                    // every clock advance, and rebuilding from scratch restarted the cloud fade and jumped the shuttles once a tick.
                    _bodyIcons.TryGetValue(entity.Id, out var oldBody);
                    _entityIcons.TryGetValue(entity.Id, out var oldEntity);
                    RemoveIconable(entity.Id);
                    _iconedSnapshots[entity.Id] = entity;
                    AddIconable(entity);
                    if (oldBody is SysBodyIcon ob && _bodyIcons.TryGetValue(entity.Id, out var newBody) && newBody is SysBodyIcon nb)
                        nb.KeepDrawnStateFrom(ob);
                    if (oldEntity is ShipIcon os && _entityIcons.TryGetValue(entity.Id, out var newEntity) && newEntity is ShipIcon ns)
                        ns.KeepShuttleRunFrom(os);
                    changed = true;
                    continue;
                }

                _iconedSnapshots[entity.Id] = entity;
                AddIconable(entity);
                changed = true;
            }

            // Every seen entity is in _iconedSnapshots, so equal counts mean nothing departed.
            if (_iconedSnapshots.Count != seen.Count)
            {
                foreach (var entityId in _iconedSnapshots.Keys.Where(id => !seen.Contains(id)).ToList())
                {
                    RemoveIconable(entityId);
                    _iconedSnapshots.Remove(entityId);
                    _attitudes.TryRemove(entityId, out _);
                    changed = true;
                }
            }

            if (changed)
                _updateLabels = true;
        }

        // Ship model prewarm 1227: the client and system version the designs on screen were last queued for.
        IGameClient? _prewarmedClient;
        int _prewarmedVersion = -1;

        /// <summary>
        /// Ship model prewarm 1227: while this system is the one drawn, queues each design of ship on it (once per design) to have
        /// its 3D model fetched ahead of time, one at a time in the background, so a ship zoomed to is already built. Redone only
        /// when the system's entities change or the game client is swapped; a swap drops what the old client had waiting.
        /// </summary>
        void PrewarmShipModels()
        {
            if (!_isDisplayed)
                return;
            var client = _state.GameClient;
            var system = client?.Galaxy.GetSystem(_systemId!);
            if (client == null || system == null)
                return;
            if (_prewarmedClient != null && !ReferenceEquals(_prewarmedClient, client))
                ShipModelCache.Shared.CancelPrewarm(_prewarmedClient);
            if (ReferenceEquals(_prewarmedClient, client) && _prewarmedVersion == system.Version)
                return;
            _prewarmedClient = client;
            _prewarmedVersion = system.Version;

            List<(int, double[])>? designs = null;
            HashSet<double[]>? seen = null;
            foreach (var entity in system.Entities)
            {
                if (entity.GetView<ShipView>() is not { HullOutlineM: { } outline })
                    continue;
                var key = outline as double[] ?? outline.ToArray();
                seen ??= new HashSet<double[]>(ReferenceEqualityComparer.Instance);
                if (!seen.Add(key))
                    continue;
                (designs ??= new List<(int, double[])>()).Add((entity.Id, key));
            }
            if (designs != null)
                ShipModelCache.Shared.Prewarm(client, designs);
        }

        // The system version its colonies' patches were last asked for ahead of time, and whether it has any.
        int _prewarmedColonies = -1;
        bool _hasColonyPatch;

        /// <summary>
        /// While this system is the one drawn, has the ground patches of our colonies built in the background and their texture atlas painted and
        /// uploaded, so that the first zoom to a colony waits for neither.
        /// </summary>
        void PrewarmColonies()
        {
            if (!_isDisplayed || _state.GameClient?.Galaxy.GetSystem(_systemId!) is not { } system)
                return;
            if (_prewarmedColonies != system.Version)
            {
                _prewarmedColonies = system.Version;
                foreach (var entity in system.Entities)
                    if (entity.GetView<ColonyLayoutView>() is { } layout && ColonyPin.Site(entity) != null)
                    {
                        ColonyGroundPatchCache.Shared.Prewarm(entity.Id, layout, entity.GetView<ColonyView>()!.SpaceportStyle, entity.GetView<ColonyGroundView>());
                        _hasColonyPatch = true;
                    }
            }
            if (_hasColonyPatch)
                ColonyTextureAtlas.Shared.Texture(_window.Renderer);
        }

        /// <summary>True while this system is the one drawn; only then do its icons follow the camera.</summary>
        bool _isDisplayed;

        internal void Update(bool frameUpdate = true)
        {
            _isDisplayed = frameUpdate;
            if (_systemId == null) return;

            SyncIcons();
            PrewarmShipModels();
            PrewarmColonies();

            // The galaxy clock only moves on server pushes; re-run the physics pass (orbit tail
            // indexes, warp curves) when it does.
            var galaxyTime = _state.GameClient?.Galaxy.Time.GameDateTime;
            if (galaxyTime is { } time && time != _lastPhysicsTime)
            {
                _lastPhysicsTime = time;
                RunPhysicsUpdate();
            }

            if (!frameUpdate)
                return;

            s_MapUpdatePerfMark.Begin();
            _camera.AutoTilt = _state.GameSettings.MapAutoTilt;
            double now = _viewClock.Elapsed.TotalSeconds;
            // Map-zoom item 2: the view tilts (and a right drag turns it) only while the pinned object is drawn in 3D, easing in
            // and out over half a second.
            // Colony ground patch 1223: a colony tilts the view from its body's render distance.
            var pinnedSystem = _state.GameClient?.Galaxy.GetSystem(_systemId);
            var pinned = _camera.IsPinnedToEntity ? pinnedSystem?.GetEntity(_camera.PinnedEntityGuid) : null;
            _camera.RenderZoom = pinned == null ? 0
                : pinned.HasView<ColonyView>() ? MapZoomTo.RenderZoomFor(pinned, pinnedSystem!) ?? 0
                : MapLod.RenderZoom(pinned);
            // Looking at a shuttle or pod over a planet, the view tilts from that planet's render distance, whatever is pinned.
            if ((_state.TrafficFollow.Active || _camera.HasFocus) && FollowGround() is { } ground)
                _camera.RenderZoom = MapLod.BodySphereMinPx / Distance.MToAU(ground.WorldRadiusM);
            _camera.AdvanceView(Math.Min(0.1, now - _lastViewTime));
            // Camera follow 1222: onto the followed pod, ferry or shuttle (where last frame's traffic put it) once the view has
            // tilted and turned for this frame, and before anything is placed on screen.
            StepFollow(now - _lastViewTime);
            PlacePinned(pinned, now - _lastViewTime);
            _lastViewTime = now;
            var matrix = _camera.GetZoomMatrix();
            foreach (var (_, item) in UIWidgets)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var (_, item) in _orbitRings)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var (_, item) in _moveIcons)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var (id, item) in _entityIcons)
            {
                // Playtest 1223: a ship whose shuttle the camera follows does not draw its shuttles' far ends in to the screen's edge.
                if (item is ShipIcon ship)
                    ship.ShuttlesFollowed = _state.TrafficFollow.FollowsShuttlesOf(id);
                // Past the render distance (as last frame's camera had it) a star is not left out: it goes in the sky, as it always
                // does over a followed shuttle or pod.
                if (item is StarIcon star)
                    star.InSky = _culled.Contains(id) || _camera.HasFocus && _camera.ViewBlend >= 1;
                item.OnFrameUpdate(matrix, _camera);
            }

            foreach (var (_, item) in _bodyIcons)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var item in SelectedEntityExtras)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var item in _allLabels)
                item.OnFrameUpdate(matrix, _camera);

            UpdateCulled();
            if (!_culled.SetEquals(_culledBefore))
                _updateLabels = true;

            if (_systemId != null && _state.GameClient?.Galaxy is { } trafficGalaxy && trafficGalaxy.GetSystem(_systemId) is { } trafficSystem)
            {
                _traffic.Followed = _state.TrafficFollow.Target;
                _traffic.Update(trafficSystem, _camera, MapDisplayClock.Shared.Now(trafficGalaxy.Time), _entityIcons, _bodyIcons, _culled, _light);
                if (_state.GameClient is { } buildClient)
                    _traffic.UpdateBuilds(buildClient, trafficSystem, _camera, _entityIcons, _bodyIcons, _light);
            }

            if (_updateLabels)
            {
                _updateLabels = false;

                var prefs = SystemViewPreferences.GetInstance();
                var zoom = _camera.ZoomLevel;

                var shownLabels = new HashSet<int>();
                var lbl = _allLabels
                    .Where(x => prefs.ShouldDisplay("map", x.BodyType)
                        && zoom >= _minZoomForLabel[x.BodyType]
                        && !_culled.Contains(x.EntityId));

                _visibleLabels.Clear();
                foreach (var i in _distributor(lbl))
                {
                    shownLabels.Add(i.EntityId);
                    _visibleLabels.Add(i);
                }

                foreach (var (entityId, states) in _interactable)
                {
                    var label = states.Select(s => s.Item).OfType<EntityLabel>().FirstOrDefault();
                    bool viewPrefAllows = label == null
                        || prefs.ShouldDisplay("map", label.BodyType);
                    bool labelShown = shownLabels.Contains(entityId);
                    bool culled = _culled.Contains(entityId);
                    foreach (var state in states)
                    {
                        bool isLabel = state.Item is EntityLabel;
                        state.IsDisabled = culled || !SystemMapIcons.InteractableEnabled(
                            viewPrefAllows, isLabel, labelShown);
                    }
                }

                _interactableGrouped = _interactable
                    .Values
                    .SelectMany(x => x)
                    .GroupBy(x => x.Item.Priority)
                    .OrderByDescending(x => x.Key);
            }
            s_MapUpdatePerfMark.End();
        }

        /// <summary>
        /// Colony ground patch 1223: with the camera pinned to a colony on a body we draw, puts the camera's point where the colony's
        /// site is drawn this frame (<see cref="ColonyPin"/>), after the view's tilt has moved on and before anything is placed on
        /// screen, and makes the map plane orthographic and the ground seen in perspective (<see cref="Camera.PinnedOnSurface"/>). The site turns with the body at the map's
        /// drawn time (<see cref="MapDisplayClock"/>), the same time the body and the patch are drawn at, so it holds still on screen.
        /// On the way to what is pinned, colony or not, moves the camera on (<see cref="Camera.StepTransition"/>).
        /// </summary>
        void PlacePinned(EntitySnapshot? pinned, double dtSeconds)
        {
            var site = SiteOf(pinned);
            _camera.PinnedOnSurface = site != null;
            // Stitched shuttle flight 1223: while the camera follows a ferry (or eases back) the follow places it, not the pin.
            if (_state.TrafficFollow.Active)
                return;
            if (_camera.StepTransition(dtSeconds, id => SiteOf(_state.GameClient?.Galaxy.GetSystem(_systemId!)?.GetEntity(id))))
                return;
            if (site is not { } at)
                return;
            _camera.ClearFocus();
            _camera.HoldSite(at);
        }

        // The site of a colony on a body we draw, where it is this frame; null for anything else.
        SurfaceSite? SiteOf(EntitySnapshot? colony)
            => ColonyPin.Site(colony) is { } site && _bodyIcons.TryGetValue(site.BodyId, out var icon) && icon is SysBodyIcon body
                ? new SurfaceSite(body.WorldPosition_m, body.SurfaceInWorld(site.LatDeg, site.LonDeg))
                : null;

        // ---- camera follow 1222 ----

        // The planet or moon the followed vehicle flies over (-1: none), kept while the camera goes back or, let go, stays where it was.
        int _followGroundId = -1;
        // The player's turn and tilt when the follow started (put back at its end), and as the follow last left them; once they
        // differ the player has turned the view, and it is theirs.
        (double Azimuth, double Tilt) _orbitAtStart, _orbitSteered;
        bool _playerTurned;

        SysBodyIcon? FollowGround() => _bodyIcons.TryGetValue(_followGroundId, out var icon) ? icon as SysBodyIcon : null;

        void StepFollow(double dtSeconds)
        {
            var follow = _state.TrafficFollow;
            if (!follow.Active)
            {
                // Let go part way: the camera stays where it was, looking at the same place, until something is pinned.
                if (_camera.HasFocus)
                    LookAt(_camera.FocusM);
                return;
            }
            // Another system is shown now: let go.
            if (follow.SystemId != _systemId)
            {
                follow.Release();
                return;
            }
            // Stitched shuttle flight 1223: a followed ferry is flown on to this frame first (the traffic is worked out after the camera is
            // placed), so the camera is on it now rather than where it was a frame ago, kilometres back at its speed.
            if (follow.Target is { Kind: TrafficVehicleKind.Shuttle, Group: -1 } target && _entityIcons.TryGetValue(target.ShipId, out var icon)
                && icon is ShipIcon ship)
            {
                ship.FlyFerries();
                _traffic.RefreshFerry(target, ship);
            }
            foreach (var vehicle in _traffic.Vehicles)
                if (vehicle.Key == follow.Target)
                    _followGroundId = vehicle.PlanetId;

            bool returning = follow.Mode == TrafficFollowController.FollowMode.Returning;
            _playerTurned |= _camera.UserOrbit != _orbitSteered;
            if (!_playerTurned)
            {
                if (returning)
                    _camera.Ease(_orbitAtStart.Azimuth, _orbitAtStart.Tilt, dtSeconds);
                else
                    _camera.SteerOverGround(dtSeconds);
                _orbitSteered = _camera.UserOrbit;
            }
            else if (!returning)
                // The view is the player's, but the ground under what they watch moves on.
                _camera.KeepOverGround();
            if (follow.Step(dtSeconds, FollowCameraNow(), _traffic.Vehicles, AnchorAt) is not { } command)
                return;
            if (command.Zoom is { } zoom)
                _camera.SetZoomLevel((float)zoom);
            LookAt(command.WorldM);
            // Back where it started: the map's own view again.
            if (returning && !follow.Active)
                _camera.ClearFocus();
        }

        void LookAt(Orbital.Vector3 worldM)
        {
            var ground = FollowGround();
            _camera.LookAt(worldM, ground?.WorldPosition_m ?? default, ground?.WorldRadiusM ?? 0);
        }

        // Pinned to a colony the camera looks at its site on the ground, not at its point on the map's plane.
        FollowCamera FollowCameraNow()
            => new(!_camera.HasFocus && _camera.PinnedOnSurface && AnchorAt(_camera.PinnedEntityGuid) is { } site ? site : _camera.FocusM,
                _camera.ZoomLevel, _camera.IsPinnedToEntity ? _camera.PinnedEntityGuid : null, _camera.ManualPans);

        // An entity's world position now as the map draws it (metres, on the map's plane; a colony's is its site on the ground); null
        // when it is not in this system.
        Orbital.Vector3? AnchorAt(int entityId)
        {
            if (_systemId == null || _state.GameClient?.Galaxy.GetSystem(_systemId)?.GetEntity(entityId) is not { } entity)
                return null;
            if (ColonyPin.Site(entity) is { } site && _bodyIcons.TryGetValue(site.BodyId, out var icon) && icon is SysBodyIcon body)
                return FerryGround.Of(body.WorldPosition_m, body.SurfaceInWorld(site.LatDeg, site.LonDeg), ColonyPadAnchor.SiteCentre).PadM;
            var at = new SnapshotPosition(_state, _systemId, entityId).AbsolutePosition;
            return new Orbital.Vector3(at.X, at.Y, 0);
        }

        /// <summary>The entities the follow button watches: the pinned one and the selected one (in this system).</summary>
        internal List<int> FollowFocus()
        {
            var focus = new List<int>(2);
            if (_camera.IsPinnedToEntity)
                focus.Add(_camera.PinnedEntityGuid);
            if (_state.PrimaryEntity is { } primary && primary.StarSystemId == _systemId && !focus.Contains(primary.Id))
                focus.Add(primary.Id);
            return focus;
        }

        /// <summary>What the follow button offers now (<see cref="TrafficFollowController.Offer"/>); null hides it.</summary>
        internal TrafficVehicle? FollowOffer() => TrafficFollowController.Offer(_traffic.Vehicles, FollowFocus());

        /// <summary>The cargo manifest of the vehicle followed now (<see cref="TrafficManifest"/>); null when none is.</summary>
        internal TrafficManifest? FollowManifest()
        {
            if (_state.TrafficFollow.Target is not { } key || _systemId == null
                || _state.GameClient?.Galaxy.GetSystem(_systemId) is not { } system || system.GetEntity(key.ShipId) is not { } ship)
                return null;
            double phase = -1;
            foreach (var vehicle in _traffic.Vehicles)
                if (vehicle.Key == key)
                    phase = vehicle.Progress;
            string Name(int id) => system.GetEntity(id)?.GetView<NameView>()?.Name ?? "?";
            if (key.Kind == TrafficVehicleKind.DropPod)
                return ship.GetView<DropPodExitView>() is { } drops && key.Group < drops.Streams.Count
                    ? TrafficManifest.OfDrop(drops.Streams[key.Group], phase, Name(key.ShipId), Name(drops.Streams[key.Group].ColonyId))
                    : null;
            return ship.GetView<CargoShuttleView>() is { } view
                ? TrafficManifest.OfShuttle(view, key.Group < 0, phase, Name(key.ShipId), Name(view.PartnerId))
                : null;
        }

        internal void FollowStart(TrafficVehicle vehicle)
        {
            _camera.CancelTransition();
            _followGroundId = vehicle.PlanetId;
            _orbitAtStart = _orbitSteered = _camera.UserOrbit;
            _playerTurned = false;
            _state.TrafficFollow.Start(vehicle, FollowFocus(), _systemId, FollowCameraNow(), AnchorAt);
        }

        internal void FollowNext() => _state.TrafficFollow.Next(_traffic.Vehicles, FollowCameraNow(), AnchorAt);

        internal void FollowBack() => _state.TrafficFollow.Back(FollowCameraNow(), AnchorAt);

        /// <summary>
        /// Fills <see cref="_culled"/> (last frame's set moves to <see cref="_culledBefore"/>): tilted, every body, star, ship and
        /// other icon farther from the camera's point than <see cref="MapDistanceCull.KeepRadius_m"/>, except the pinned object
        /// and the body it orbits. The keep radius covers the pinned object's own sphere of influence and, when it orbits a
        /// planet or moon, that parent's, so the parent's moons and nearby ships stay. Empty when not tilted. A star in it loses only
        /// its label and its clicks: it is still drawn, in the sky behind everything (<see cref="StarIcon.InSky"/>).
        /// </summary>
        void UpdateCulled()
        {
            (_culledBefore, _culled) = (_culled, _culledBefore);
            _culled.Clear();
            double tilt = _camera.DepthTiltRad;
            if (!MapDistanceCull.Active(tilt) || _systemId == null)
                return;

            var system = _state.GameClient?.Galaxy.GetSystem(_systemId);
            var cam = _camera.CameraWorldPosition;
            int pinnedId = _camera.IsPinnedToEntity ? _camera.PinnedEntityGuid : -1;
            var pinned = pinnedId >= 0 ? system?.GetEntity(pinnedId) : null;
            int parentId = -1;
            double local = 0;
            if (pinned != null)
            {
                parentId = pinned.GetView<NewtonMoveView>()?.SoiParentId
                    ?? pinned.GetView<NewtonSimpleMoveView>()?.SoiParentId
                    ?? pinned.GetView<OrbitView>()?.ParentId
                    ?? pinned.GetView<PositionView>()?.ParentId
                    ?? -1;
                double parentDistance = 0, parentSoi = 0;
                // A body icon is never a star's: a star parent adds nothing (its sphere of influence is the whole system).
                if (_bodyIcons.TryGetValue(parentId, out var parentIcon))
                {
                    parentDistance = (parentIcon.WorldPosition_m - cam).Length();
                    parentSoi = system?.GetEntity(parentId)?.GetView<OrbitView>()?.SoiRadiusM ?? 0;
                }
                local = MapDistanceCull.LocalRadius_m(pinned.GetView<OrbitView>()?.SoiRadiusM ?? 0, parentDistance, parentSoi);
            }
            // What the camera looks at (HasFocus) flies between these two: neither is far.
            int followed = _camera.HasFocus ? _followGroundId : -1;
            double keep = MapDistanceCull.KeepRadius_m(_camera.ZoomLevel, _camera.ViewPortSize.Y, local);

            foreach (var (id, icon) in _bodyIcons)
                if (id != pinnedId && id != parentId && id != followed && MapDistanceCull.IsCulled((icon.WorldPosition_m - cam).Length(), tilt, keep))
                    _culled.Add(id);
            followed = _camera.HasFocus ? _state.TrafficFollow.Target?.ShipId ?? -1 : -1;
            foreach (var (id, icon) in _entityIcons)
                if (id != pinnedId && id != parentId && id != followed && MapDistanceCull.IsCulled((icon.WorldPosition_m - cam).Length(), tilt, keep))
                    _culled.Add(id);
        }

        void RunPhysicsUpdate()
        {
            foreach (var icon in UIWidgets.Values)
            {
                icon.OnPhysicsUpdate();
            }
            foreach (var icon in _orbitRings.Values)
            {
                icon.OnPhysicsUpdate();
            }
            foreach (var icon in _entityIcons.Values)
            {
                icon.OnPhysicsUpdate();
            }
            foreach (var icon in _moveIcons.Values.ToArray())
            {
                icon.OnPhysicsUpdate();
            }
            foreach (var icon in SelectedEntityExtras)
            {
                icon.OnPhysicsUpdate();
            }
        }

        static readonly ProfileMarker s_PerfMarkDrawUI = new("DrawUI");
        static readonly ProfileMarker s_PerfMarkDrawOrbit = new("DrawOrbit");
        static readonly ProfileMarker s_PerfMarkDrawMoveIcons = new("DrawMovabbles");
        static readonly ProfileMarker s_PerfMarkDrawEntity = new("DrawEntity");
        static readonly ProfileMarker s_PerfMarkDrawBody = new("DrawBody");
        static readonly ProfileMarker s_PerfMarkDrawExtra = new("DrawExtras");
        static readonly ProfileMarker s_PerfMarkDrawLabels = new("DrawLabels");

        internal void Draw()
        {
            s_DrawUpdatePerfMark.Begin();

            s_PerfMarkDrawUI.Begin();
            DrawIcons(UIWidgets.Values);
            s_PerfMarkDrawUI.End();

            // Everything on the map lies in one plane and the view is orthographic. Seen from straight down the order is by kind:
            // the bodies' orbit rings and the stars, then the bodies, then ships, missiles and beams with their orbit and move
            // lines on top; a planet's own ring, which runs through its centre, stays under its disc. Tilted (map-zoom item 3),
            // stars, bodies and ships go far to near by Camera.ViewDepth, so a ship behind a planet is hidden where the disc
            // covers it and one in front crosses it; ship orbit and move lines are split at the biggest sphere on screen. A star or
            // body behind the camera's eye (Camera.IsBehindCamera) is left out, so a zoomed-in ship is not covered by it.
            s_PerfMarkDrawOrbit.Begin();
            foreach (var (id, item) in _orbitRings)
                if (_bodyIcons.ContainsKey(id) && !_culled.Contains(id))
                    item.Draw(_window.Renderer, _camera);
            s_PerfMarkDrawOrbit.End();

            if (MapDistanceCull.Active(_camera.DepthTiltRad))
            {
                DrawByDepth();
            }
            else
            {
                s_PerfMarkDrawBody.Begin();
                foreach (var item in _entityIcons.Values)
                    if (item is StarIcon)
                        item.Draw(_window.Renderer, _camera);
                DrawIcons(_bodyIcons.Values);
                // Jump points under the ships waiting at them.
                foreach (var item in _entityIcons.Values)
                    if (item is JumpPointIcon)
                        item.Draw(_window.Renderer, _camera);
                s_PerfMarkDrawBody.End();

                s_PerfMarkDrawMoveIcons.Begin();
                DrawShipLines();
                s_PerfMarkDrawMoveIcons.End();

                s_PerfMarkDrawEntity.Begin();
                foreach (var item in _entityIcons.Values)
                    if (item is not (StarIcon or JumpPointIcon))
                        item.Draw(_window.Renderer, _camera);
                s_PerfMarkDrawEntity.End();
            }

            // Planetary traffic over the planets (and the ships at them); what is behind a planet's disc was left out.
            _traffic.Draw(_window.Renderer);
            DrawArmies();

            // Selected missile: faint intercept overlay (predicted intercept point, ghost of the target,
            // target-relative velocity). Draws nothing unless the primary entity is a guided missile.
            if (_systemId != null)
            {
                if (_missileInterceptOverlay == null || _missileInterceptOverlay.SystemId != _systemId)
                    _missileInterceptOverlay = new MissileInterceptOverlay(_state, _systemId);
                _missileInterceptOverlay.OnFrameUpdate(_camera.GetZoomMatrix(), _camera);
                _missileInterceptOverlay.Draw(_window.Renderer, _camera);

                // Selected ship: the path ahead across sphere-of-influence crossings. Draws nothing unless the primary
                // entity carries a PredictedTrajectoryView.
                if (_predictedTrajectoryOverlay == null || _predictedTrajectoryOverlay.SystemId != _systemId)
                    _predictedTrajectoryOverlay = new PredictedTrajectoryOverlay(_state, _systemId);
                _predictedTrajectoryOverlay.Draw(_window.Renderer, _camera);

            }

            s_PerfMarkDrawExtra.Begin();
            DrawIcons(SelectedEntityExtras);
            s_PerfMarkDrawExtra.End();

            s_PerfMarkDrawLabels.Begin();
            // Tilted, a label whose entity is behind a nearer planet's disc is hidden with it (the occluders are gathered by
            // DrawByDepth). The pinned object's label always shows.
            bool tilted = MapDistanceCull.Active(_camera.DepthTiltRad);
            int pinnedId = _camera.IsPinnedToEntity ? _camera.PinnedEntityGuid : -1;
            foreach (var i in _visibleLabels)
            {
                i.Occluded = tilted && i.EntityId != pinnedId && BehindADisc(i);
                i.Draw(_window.Renderer, _camera);
            }
            s_PerfMarkDrawLabels.End();

            s_DrawUpdatePerfMark.End();
        }

        // Armies and their ways on the planets that are big enough on screen. The server is asked (at most once a second) only while there is one.
        void DrawArmies()
        {
            if (_state.GameClient is not { } client || client.Galaxy.Time is not { } time)
                return;
            bool tilted = MapDistanceCull.Active(_camera.DepthTiltRad);
            var io = ImGuiNET.ImGui.GetIO();
            foreach (var (id, icon) in _bodyIcons)
            {
                if (icon is not SysBodyIcon body || ArmyGlobeLayer.Visibility(body.TrueRadiusPx) <= 0 || _culled.Contains(id)
                    || _camera.IsBehindCamera(body.WorldPosition_m, body.WorldRadiusM) || !OnScreen(body, body.TrueRadiusPx))
                    continue;
                double depth = _camera.ViewDepth(body.WorldPosition_m);
                Func<Vector2, bool>? hidden = !tilted ? null : at =>
                {
                    foreach (var (x, y, r, discDepth, other) in _occluders)
                        if (other != id && MapDistanceCull.HiddenBehindDisc(at.X, at.Y, depth, x, y, r, discDepth))
                            return true;
                    return false;
                };
                var over = _armies.Draw(ImGuiNET.ImGui.GetBackgroundDrawList(), body.Frame(_camera), id, GroundForcesSource.Tracks(client), MapDisplayClock.Shared.Now(time),
                    io.WantCaptureMouse ? null : io.MousePos, hidden);
                if (over != null)
                    PlainText.Tooltip(ArmyMarks.Tip(over));
            }
        }

        bool BehindADisc(EntityLabel label)
        {
            if (_occluders.Count == 0)
                return false;
            var at = label.AnchorScreen;
            double depth = _camera.ViewDepth(label.WorldPosition_m);
            foreach (var (x, y, r, discDepth, id) in _occluders)
                if (id != label.EntityId && MapDistanceCull.HiddenBehindDisc(at.X, at.Y, depth, x, y, r, discDepth))
                    return true;
            return false;
        }

        // Ships' and missiles' orbit rings and move lines (not of culled ones).
        void DrawShipLines()
        {
            foreach (var (id, item) in _orbitRings)
                if (!_bodyIcons.ContainsKey(id) && !_culled.Contains(id))
                    item.Draw(_window.Renderer, _camera);
            foreach (var (id, item) in _moveIcons)
                if (!_culled.Contains(id))
                    item.Draw(_window.Renderer, _camera);
        }

        /// <summary>A sphere's disc at least this many pixels across hides the labels behind it.</summary>
        const double OccluderMinPx = MapLod.BodyDiscMinPx;

        readonly List<(double depth, int kind, Icon icon)> _depthOrder = new();

        /// <summary>The draw key of an icon under a tilt: its view depth, then kind (stars, bodies and jump points, the rest) for ties.</summary>
        static int KindOrder(Icon icon) => icon switch { StarIcon => 0, SysBodyIcon or JumpPointIcon => 1, _ => 2 };

        void DrawByDepth()
        {
            var renderer = _window.Renderer;
            _depthOrder.Clear();
            _occluders.Clear();
            Icon? big = null;
            double bigR = 0;
            // A star or body behind the camera (Camera.IsBehindCamera: past the eye's near plane where it would cover the
            // camera's point) is not drawn, nor used to split the lines, so it cannot cover the ship the camera is on.
            // Far things (_culled, MapDistanceCull) are left out too, except a star, which goes in the sky under everything else. A
            // drawn sphere's disc on screen is kept as an occluder for the labels (Draw).
            foreach (var (id, item) in _entityIcons)
            {
                if (item is StarIcon { InSky: true })
                {
                    _depthOrder.Add((double.NegativeInfinity, KindOrder(item), item));
                    continue;
                }
                if (item is StarIcon star)
                {
                    if (_camera.IsBehindCamera(item.WorldPosition_m, star.WorldRadiusM))
                        continue;
                    if (star.TrueRadiusPx > bigR && OnScreen(item, star.TrueRadiusPx))
                        (big, bigR) = (item, star.TrueRadiusPx);
                    AddOccluder(id, item, star.TrueRadiusPx);
                }
                else if (_culled.Contains(id) || _camera.IsPointBehindCamera(item.WorldPosition_m))
                {
                    continue;
                }
                _depthOrder.Add((_camera.ViewDepth(item.WorldPosition_m), KindOrder(item), item));
            }
            foreach (var (id, item) in _bodyIcons)
            {
                if (_culled.Contains(id))
                    continue;
                if (item is SysBodyIcon body)
                {
                    if (_camera.IsBehindCamera(item.WorldPosition_m, body.WorldRadiusM))
                        continue;
                    if (body.TrueRadiusPx > bigR && OnScreen(item, body.TrueRadiusPx))
                        (big, bigR) = (item, body.TrueRadiusPx);
                    AddOccluder(id, item, body.TrueRadiusPx);
                }
                else if (_camera.IsPointBehindCamera(item.WorldPosition_m))
                {
                    continue;
                }
                _depthOrder.Add((_camera.ViewDepth(item.WorldPosition_m), KindOrder(item), item));
            }
            _depthOrder.Sort((a, b) => a.depth != b.depth ? a.depth.CompareTo(b.depth) : a.kind.CompareTo(b.kind));

            // Lines in the plane behind the biggest sphere are above its centre when looking down (cos(tilt) > 0),
            // and below its centre when looking upward from below the orbital plane (cos(tilt) < 0); the other way round with the
            // map tipped the other way (a negative tilt, Camera.SteerOverGround), and again when rolled past sideways (Camera.Roll).
            double cosTilt = _camera.TiltScaleY;
            bool split = big != null && bigR >= MapLod.BodyDiscMinPx && Math.Abs(cosTilt) >= 1e-4;
            bool behindIsUpper = cosTilt >= 0 == _camera.TiltRad >= 0 == Math.Cos(_camera.Roll) >= 0;
            var bigAt = split ? _camera.SphereOnScreen(big!.WorldPosition_m).Centre : default;
            double behindTop = behindIsUpper ? bigAt.Y - bigR : bigAt.Y;
            var behind = split ? ClipBox(bigAt.X - bigR, behindTop, 2 * bigR, bigR) : default;
            s_PerfMarkDrawMoveIcons.Begin();
            if (split && behind.W > 0 && behind.H > 0)
            {
                SDL.SetRenderClipRect(renderer, behind);
                DrawShipLines();
                SDL.SetRenderClipRect(renderer, IntPtr.Zero);
            }
            s_PerfMarkDrawMoveIcons.End();

            s_PerfMarkDrawEntity.Begin();
            bool linesDone = false;
            foreach (var (_, _, icon) in _depthOrder)
            {
                icon.Draw(renderer, _camera);
                if (split && ReferenceEquals(icon, big))
                {
                    DrawLinesOutside(bigAt.X, bigAt.Y, bigR, behindIsUpper);
                    linesDone = true;
                }
            }
            if (!linesDone)
                DrawShipLines();
            s_PerfMarkDrawEntity.End();
        }

        void AddOccluder(int id, Icon icon, double radiusPx)
        {
            if (radiusPx < OccluderMinPx || !OnScreen(icon, radiusPx))
                return;
            var at = _camera.SphereOnScreen(icon.WorldPosition_m).Centre;
            _occluders.Add((at.X, at.Y, radiusPx, _camera.ViewDepth(icon.WorldPosition_m), id));
        }

        bool OnScreen(Icon icon, double r)
        {
            var v = _camera.ViewPortSize;
            // In double: ViewScreenPos saturates at int range, which put a far star's huge disc on screen at close zoom.
            var p = _camera.SphereOnScreen(icon.WorldPosition_m).Centre;
            return p.X + r >= 0 && p.Y + r >= 0 && p.X - r <= v.X && p.Y - r <= v.Y;
        }

        // A screen rectangle cut to the window (a little past it), so huge spheres do not overflow ints.
        SDL.Rect ClipBox(double x, double y, double w, double h)
        {
            var v = _camera.ViewPortSize;
            double x0 = Math.Clamp(x, -2, v.X + 2), y0 = Math.Clamp(y, -2, v.Y + 2);
            double x1 = Math.Clamp(x + w, -2, v.X + 2), y1 = Math.Clamp(y + h, -2, v.Y + 2);
            return new SDL.Rect { X = (int)Math.Floor(x0), Y = (int)Math.Floor(y0), W = (int)Math.Ceiling(x1 - x0), H = (int)Math.Ceiling(y1 - y0) };
        }

        // The ship lines outside the box over the big sphere's occluded half: four rectangles round it.
        void DrawLinesOutside(double cx, double cy, double r, bool behindIsUpper)
        {
            var renderer = _window.Renderer;
            var v = _camera.ViewPortSize;
            double far = 4 * Math.Max(v.X, v.Y) + 10;
            double boxTop = behindIsUpper ? cy - r : cy;
            double boxBottom = behindIsUpper ? cy : cy + r;
            Span<SDL.Rect> rects = stackalloc SDL.Rect[]
            {
                ClipBox(-far, -far, 2 * far + v.X, boxTop + far),
                ClipBox(-far, boxBottom, 2 * far + v.X, far + v.Y - boxBottom),
                ClipBox(-far, boxTop, cx - r + far, r),
                ClipBox(cx + r, boxTop, far + v.X - cx - r, r),
            };
            foreach (var rect in rects)
            {
                if (rect.W <= 0 || rect.H <= 0)
                    continue;
                SDL.SetRenderClipRect(renderer, rect);
                DrawShipLines();
            }
            SDL.SetRenderClipRect(renderer, IntPtr.Zero);
        }

        void DrawIcons(IEnumerable<IDrawData> icons)
        {
            foreach (var item in icons)
                item.Draw(_window.Renderer, _camera);
        }

        public override bool GetActive()
        {
            return true;
        }

        public override void OnSystemTickChange(DateTime newDate)
        {
            _state.PrimarySystemDateTime = newDate;
        }
    }
}
