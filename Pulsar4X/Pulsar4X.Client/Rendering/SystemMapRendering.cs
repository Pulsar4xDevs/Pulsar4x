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

        HashSet<EntityLabel> _allLabels = new ();
        HashSet<EntityLabel> _visibleLabels = new ();

        // The last snapshot reference each entity's icons were built from. Snapshots are immutable,
        // so a reference change means the entity changed and its icons need rebuilding. This is
        // sync bookkeeping only — nothing reads game data from it.
        Dictionary<int, EntitySnapshot> _iconedSnapshots = new ();
        readonly HashSet<int> _syncSeen = new ();
        IClientSystem? _syncedSystem;
        int _syncedVersion;

        DateTime _lastPhysicsTime;

        // Per-body-type minimum camera zoom for the label to render. Lower-tier
        // bodies (moons, ships, asteroids, comets) only show labels once you've
        // zoomed in enough that they aren't just visual clutter. Stars, planets,
        // dwarf planets and colonies are always shown (subject to view prefs).
        static readonly Dictionary<UserOrbitSettings.OrbitBodyType, float> _minZoomForLabel = new ()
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
        IOrderedEnumerable<IGrouping<byte, InteractableState>> _interactableGrouped;

        internal List<IDrawData> SelectedEntityExtras = new List<IDrawData>();
        MissileInterceptOverlay? _missileInterceptOverlay;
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

            foreach (var item in TestDrawIconData.GetTestIcons())
            {
                _testIcons.TryAdd(-1, item);
            }

            var mainWin = (PulsarMainWindow)window;
            mainWin.MouseButtonDownOccured += (object sender, SDL.Event e) => {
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
            mainWin.MouseButtonUpOccured += (object sender, SDL.Event e) => {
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
                            j.IsPressed = false;
                            if (item.OnPointerUp(e))
                                return;
                        }
                    }
                }
            };
            mainWin.MouseMoveOccured += (object sender, SDL.Event e) => {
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
                (object sender, Orbital.Vector3 pos) => _updateLabels = true;

            _camera.ZoomOccured +=
                (object sender, float zoom) => _updateLabels = true;

            SystemViewPreferences.GetInstance().ViewUpdateOccured +=
                (object sender, SystemViewPreferences.View view) => _updateLabels = true;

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
                    new[] { new InteractableState(l) });
            _entityIcons.TryAdd(entity.Id, icon);
            _allLabels.Add(l);
        }

        /// <summary>The entity's nose heading on the map (thrust direction, else velocity), read from the replicated galaxy clock.</summary>
        Func<double?> HeadingSource(EntitySnapshot entity)
            => () => _state.GameClient?.Galaxy.Time.GameDateTime is { } now ? MapHeading.Of(entity, now) : null;

        void AddIconable(EntitySnapshot entity)
        {
            if (_systemId == null || !SystemMapIcons.CanIcon(entity))
                return;
            var position = new SnapshotPosition(_state, _systemId, entity.Id);
            var bodyType = UserOrbitSettings.FromBodyKind(entity.Kind);
            var massVolume = entity.GetView<MassVolumeView>();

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
                _light.AddStar(entity.Id, position);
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
                AddEntityIcon(entity, new ShipIcon(position, outline, TrueScaleOutline.Tint(entity.Relation), HeadingSource(entity),
                    shipView.ExternalParts, shipView.ArmorBreaches,
                    outline == null ? null : () => ShipModelCache.Shared.TryGet(_state.GameClient, shipId, outline), _light));
            }

            if (entity.HasView<ProjectileView>() && entity.HasView<PositionView>())
            {
                var projectile = entity.GetView<ProjectileView>()!;
                var (bodyLength, bodyDiameter) = TrueScaleOutline.MissileDimensions(
                    projectile.BodyLengthM, projectile.BodyRadiusM, entity.GetView<MassVolumeView>()?.MassKg ?? 0);
                AddEntityIcon(entity, new ProjectileIcon(position, underThrust: entity.HasView<NewtonMoveView>(),
                    bodyLength, bodyDiameter, TrueScaleOutline.Tint(entity.Relation), HeadingSource(entity),
                    projectile.BodyOutlineM as double[] ?? projectile.BodyOutlineM?.ToArray(), projectile.SectionSeamsM, projectile.ExternalParts));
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
                    RemoveIconable(entity.Id);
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
                    changed = true;
                }
            }

            if (changed)
                _updateLabels = true;
        }

        /// <summary>True while this system is the one drawn; only then do its icons follow the camera.</summary>
        bool _isDisplayed;

        internal void Update(bool frameUpdate = true)
        {
            _isDisplayed = frameUpdate;
            if (_systemId == null) return;

            SyncIcons();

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
            var matrix = _camera.GetZoomMatrix();
            foreach (var (_, item) in UIWidgets)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var (_, item) in _orbitRings)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var (_, item) in _moveIcons)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var (_, item) in _entityIcons)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var (_, item) in _bodyIcons)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var item in SelectedEntityExtras)
                item.OnFrameUpdate(matrix, _camera);

            foreach (var item in _allLabels)
                item.OnFrameUpdate(matrix, _camera);

            if (_updateLabels)
            {
                _updateLabels = false;

                var prefs = SystemViewPreferences.GetInstance();
                var zoom = _camera.ZoomLevel;

                var shownLabels = new HashSet<int>();
                var lbl = _allLabels
                    .Where(x => prefs.ShouldDisplay("map", x.BodyType)
                        && zoom >= _minZoomForLabel[x.BodyType]);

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
                    foreach (var state in states)
                    {
                        bool isLabel = state.Item is EntityLabel;
                        state.IsDisabled = !SystemMapIcons.InteractableEnabled(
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

            // Everything on the map lies in one plane and the view is orthographic (tilted or not), so the order is by kind:
            // the bodies' orbit rings and the stars, then the bodies, then ships, missiles and beams with their orbit and move
            // lines on top. A ship over a planet's disc, and its low orbit, show in front of the planet; a planet's own ring,
            // which runs through its centre, stays under its disc.
            s_PerfMarkDrawOrbit.Begin();
            foreach (var (id, item) in _orbitRings)
                if (_bodyIcons.ContainsKey(id))
                    item.Draw(_window.Renderer, _camera);
            s_PerfMarkDrawOrbit.End();

            s_PerfMarkDrawBody.Begin();
            foreach (var item in _entityIcons.Values)
                if (item is StarIcon)
                    item.Draw(_window.Renderer, _camera);
            DrawIcons(_bodyIcons.Values);
            s_PerfMarkDrawBody.End();

            s_PerfMarkDrawMoveIcons.Begin();
            foreach (var (id, item) in _orbitRings)
                if (!_bodyIcons.ContainsKey(id))
                    item.Draw(_window.Renderer, _camera);
            DrawIcons(_moveIcons.Values);
            s_PerfMarkDrawMoveIcons.End();

            s_PerfMarkDrawEntity.Begin();
            foreach (var item in _entityIcons.Values)
                if (item is not StarIcon)
                    item.Draw(_window.Renderer, _camera);
            s_PerfMarkDrawEntity.End();

            // Selected missile: faint intercept overlay (predicted intercept point, ghost of the target,
            // target-relative velocity). Draws nothing unless the primary entity is a guided missile.
            if (_systemId != null)
            {
                if (_missileInterceptOverlay == null || _missileInterceptOverlay.SystemId != _systemId)
                    _missileInterceptOverlay = new MissileInterceptOverlay(_state, _systemId);
                _missileInterceptOverlay.OnFrameUpdate(_camera.GetZoomMatrix(), _camera);
                _missileInterceptOverlay.Draw(_window.Renderer, _camera);
            }

            s_PerfMarkDrawExtra.Begin();
            DrawIcons(SelectedEntityExtras);
            s_PerfMarkDrawExtra.End();

            s_PerfMarkDrawLabels.Begin();
            foreach (var i in _visibleLabels)
                i.Draw(_window.Renderer, _camera);
            s_PerfMarkDrawLabels.End();

            s_DrawUpdatePerfMark.End();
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
