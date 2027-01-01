using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Feedback;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Input;
using Pulsar4X.Orbital;
using SDL3;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Pulsar4X.Client
{
    public delegate void EntityClickedEventHandler(EntityState entityState, MouseButtons mouseButton);

    public delegate void FactionChangedEventHandler(GlobalUIState uIState);
    public delegate void StarSystemChangedEventHandler(GlobalUIState uIState);
    public delegate void StarSystemAddedEventHandler(GlobalUIState uiState, string systemId);

    public class GlobalUIState
    {
        public event FactionChangedEventHandler? OnFactionChanged;
        public event StarSystemChangedEventHandler? OnStarSystemChanged;
        public event StarSystemAddedEventHandler? OnStarSystemAdded;

        public bool debugnewgame = false;

        /// <summary>Set when the server reports that a processor threw and the clock stopped.
        /// The main window shows it and clears it when the player dismisses the dialog.</summary>
        internal string? SimulationFaultReport { get; set; }
        //internal PulsarGuiWindow distanceRulerWindow { get; set; }
        internal static readonly Dictionary<Type, string> NamesForMenus = new() {
            {typeof(ZoomToThisBlankMenuHelper), "Zoom to this"},
            {typeof(PinCameraBlankMenuHelper), "Pin camera"},
            {typeof(WarpOrderWindow), "Warp to a new orbit"},
            {typeof(ChangeCurrentOrbitWindow), "Burn now..."},
            {typeof(FireControlBlankMenuHelper), "Fire Control" },
            {typeof(RenameWindow), "Rename"},
            {typeof(CreateTransferWindow), "Cargo"},
            {typeof(GotoSystemBlankMenuHelper), "Go to system"},
            {typeof(SelectPrimaryBlankMenuHelper), "Select as primary"},
            {typeof(NavWindow), "Burn planner..."},
            {typeof(OrdersListWindow), "Orders"}
        };
        internal bool IsGameLoaded => GameClient != null;

        /// <summary>
        /// The API client for the current faction: the UI's only window into game state, read
        /// synchronously through <see cref="IGameClient.Galaxy"/>. Bound by the composition root
        /// via <see cref="OnGameClientBound"/>.
        /// </summary>
        internal IGameClient? GameClient { get; private set; }

        /// <summary>The id of the faction this session is bound to, from the connect handshake.</summary>
        internal int FactionId => GameClient?.Session.FactionId ?? -1;

        /// <summary>Static facts about the connected game (name, movement-rule settings), from the
        /// connect handshake.</summary>
        internal GameInfo? GameInfo { get; private set; }

        /// <summary>
        /// Development tools registered by the composition root. Engine-backed debug/SM windows
        /// live in the host executable, not this UI library; the library's surfaces (settings
        /// list, toolbar, main menu, hotkeys) render whatever was registered without knowing the
        /// tools themselves.
        /// </summary>
        internal readonly List<DevToolRegistration> DevTools = new();

        public void RegisterDevTool(DevToolRegistration tool) => DevTools.Add(tool);

        public void ToggleDevTool(string key) => DevTools.FirstOrDefault(t => t.Key == key)?.Toggle();

        /// <summary>Raised after a game is created or loaded; host dev tooling hooks game events here.</summary>
        public event Action? OnGameLoaded;
        internal void RaiseGameLoaded() => OnGameLoaded?.Invoke();

        /// <summary>The game-lifecycle seam, implemented and assigned by the composition root.
        /// The new/load/save menus drive game creation through it; the UI library never builds
        /// an engine <c>Game</c> itself.</summary>
        public IGameLifecycle? Lifecycle { get; set; }

        /// <summary>The scenario-creator seam, implemented and assigned by the composition root.</summary>
        public IScenarioStore? Scenarios { get; set; }

        /// <summary>The UI half of bringing a game on screen, after <see cref="Lifecycle"/> has
        /// bound the faction and built the client: select the system, point the camera, open the
        /// default windows.</summary>
        internal void ActivateGameUI(GameActivation activation)
        {
            Rendering.MapDisplayClock.Shared.Reset();
            // The last game's colony patches and their baked grounds (and those textures) are let go.
            Rendering.ColonyGroundPatchCache.Shared.Clear();
            Rendering.ColonyGroundTextures.Shared.Clear();
            SetActiveSystem(activation.SystemId);
            if (activation.CameraPositionM is { } cameraPos)
                Camera.CenterOnPosition(cameraPos.X, cameraPos.Y, cameraPos.Z);
            if (activation.CameraZoom is { } zoom)
                Camera.ZoomLevel = zoom;

            // The first asking takes the longest: now, behind the loading picture, and not when the first planet is zoomed to.
            if (GameClient != null)
                GroundForcesSource.Get(GameClient);

            RaiseGameLoaded();
            TimeControl.GetInstance().SetActive(false);
            StatusStrip.GetInstance().SetActive();
            FunctionBar.GetInstance().SetActive();
            ToolBarWindow.GetInstance().SetActive();
            Navigator.GetInstance().SetActive();
            // Draws itself when a newly entered system waits to be named.
            SystemNamingWindow.GetInstance();
            // Multiplayer: the Space Master consent prompt and log (draws nothing in a local game).
            Interface.Menus.SmConsentWindow.GetInstance();
        }

        internal bool ShowMetrixWindow;
        internal bool ShowImgDbg;
        internal bool ShowDemoWindow;
        internal IntPtr SDLRendererPtr { get; private set; }
        internal GalacticMapRender? GalacticMap;
        internal DateTime LastGameUpdateTime = new();
        internal DateTime SelectedSystemTime => GameClient?.Galaxy.GetSystem(SelectedStarSystemId)?.DateTime ?? default;
        internal DateTime SelectedSysLastUpdateTime = new();
        internal string SelectedStarSystemId { get; private set; }
        internal SystemMapRendering? SelectedSysMapRender => GalacticMap == null ? null : GalacticMap.SelectedSysMapRender;
        internal DateTime PrimarySystemDateTime;
        internal EntityContextMenu? ContextMenu { get; set; }
        private int? _mapContextMenuEntityId;
        private bool _openMapContextMenu;
        internal Camera Camera;
        /// <summary>Camera follow 1222: rides the map camera on a drop pod, launch or cargo shuttle (the map's follow bar, Escape).</summary>
        internal readonly Rendering.TrafficFollowController TrafficFollow = new();
        internal SDL3Window ViewPort { get; private set; }

        internal WindowManager WindowManager { get; init; } = new();

        [Obsolete("Use WindowManager.AllWindows instead", DiagnosticId = "P4X0001")]
        internal List<UpdateWindowState> UpdateableWindows => WindowManager.AllWindows;
        
        [Obsolete("Use WindowManager.UniqueWindows instead", DiagnosticId = "P4X0001")]
        internal Dictionary<Type, UniquePulsarGuiWindow> LoadedWindows => WindowManager.UniqueWindows;
        
        [Obsolete("Use WindowManager.NamedWindows instead", DiagnosticId = "P4X0001")]
        internal Dictionary<string, NamedPulsarGuiWindow> LoadedNonUniqueWindows => WindowManager.NamedWindows;

        internal UniquePulsarGuiWindow? ActiveWindow { get; set; }
        internal List<List<UserOrbitSettings>> UserOrbitSettingsMtx = new();
        internal Dictionary<UserOrbitSettings.OrbitBodyType, float> DrawNameZoomLvl = new();
        internal Dictionary<string, IntPtr> SDLImageDictionary = new();
        internal Dictionary<string, int> GLImageDictionary = new();
        public event EntityClickedEventHandler? EntityClickedEvent;
        internal EntityState? LastClickedEntity = null;
        internal EntityState? PrimaryEntity { get; private set; }
        //internal SpaceMasterVM SpaceMasterVM;
        internal bool SMenabled = false;
        /// <summary>False when no audio device could be opened: the game is silent (Settings, Audio says so).</summary>
        internal bool AudioDeviceOpen { get; set; }
        /// <summary>The live lazy galaxy for the SM galaxy browser, set by the host. Read-only.</summary>
        internal ISmGalaxySource? SmGalaxySource { get; set; }
        private string _previousSystemIdBeforeSM = "";

        internal Stack<IHotKeyHandler> HotKeys { get; private set; } = new();

        // Maneuver node panel for orbit-click placement
        internal ManeuverNodePanel? ManeuverNodePanel { get; set; }
        private ManuverLinesComplete? _orbitClickManuverLines;

        // Click-vs-drag detection
        private float _mouseDownX;
        private float _mouseDownY;
        private const float DragThreshold = 5f;
        // Right button (map-zoom item 1): a drag turns the 3D view; a click (no drag) opens the object menu.
        bool _rightDown, _rightDragging;
        float _rightDownX, _rightDownY, _rightLastX, _rightLastY;

        // Maneuver node dragging
        private bool _isDraggingNode = false;

        // Game Settings
        internal GameSettings GameSettings { get; set; }

        // Per-system camera positions, restored when the player returns to a system.
        private readonly Dictionary<string, CameraState> _savedCameraStates = new();

        internal GlobalUIState(SDL3Window viewport)
        {
            ViewPort = viewport;
            UniquePulsarGuiWindow._uiState = this;
            var windowPtr = viewport.Window;

            SDLRendererPtr = SDL.CreateRenderer(windowPtr, "pulsar4x");

            // Load game settings
            GameSettings = GameSettings.Load();
            Interface.Widgets.PowerRingStyleState.SyncFrom(GameSettings);

            DrawNameZoomLvl.Add(UserOrbitSettings.OrbitBodyType.Star, 2f);
            DrawNameZoomLvl.Add(UserOrbitSettings.OrbitBodyType.Planet, 32f);
            DrawNameZoomLvl.Add(UserOrbitSettings.OrbitBodyType.DwarfPlanet, 64f);
            DrawNameZoomLvl.Add(UserOrbitSettings.OrbitBodyType.Moon, 96f);
            DrawNameZoomLvl.Add(UserOrbitSettings.OrbitBodyType.Asteroid, 96f);
            DrawNameZoomLvl.Add(UserOrbitSettings.OrbitBodyType.Comet, 96f);
            DrawNameZoomLvl.Add(UserOrbitSettings.OrbitBodyType.Colony, 32f);
            DrawNameZoomLvl.Add(UserOrbitSettings.OrbitBodyType.Ship, 64f);
            DrawNameZoomLvl.Add(UserOrbitSettings.OrbitBodyType.Unknown, 16f);

            for (int i = 0; i < Utils.EnumEntries<UserOrbitSettings.OrbitBodyType>(); i++)
            {
                UserOrbitSettingsMtx.Add(new List<UserOrbitSettings>());
                for (int j = 0; j < Utils.EnumEntries<UserOrbitSettings.OrbitTrajectoryType>(); j++)
                {
                    UserOrbitSettingsMtx[i].Add(new UserOrbitSettings());
                }
            }
            UserOrbitSettings.ApplyMissingIconSizes(UserOrbitSettingsMtx);

            // Stars: yellowish, ~120 degree tail
            foreach (var settings in UserOrbitSettingsMtx[(int)UserOrbitSettings.OrbitBodyType.Star])
            {
                settings.Red = 255;
                settings.Grn = 220;
                settings.Blu = 80;
                settings.EllipseSweepRadians = 2.09f; // ~120 degrees
            }

            // Planets/dwarf planets/moons: ~90 degree tail
            foreach (int bodyIdx in new[] {
                (int)UserOrbitSettings.OrbitBodyType.Planet,
                (int)UserOrbitSettings.OrbitBodyType.DwarfPlanet,
                (int)UserOrbitSettings.OrbitBodyType.Moon })
            {
                foreach (var settings in UserOrbitSettingsMtx[bodyIdx])
                {
                    settings.EllipseSweepRadians = 1.57f; // ~90 degrees
                }
            }

            // Asteroids: subtle dark gray, half-orbit trail at 25% opacity.
            // The other half stays undrawn (ghost alpha 0) so a field does not fill the map.
            foreach (var settings in UserOrbitSettingsMtx[(int)UserOrbitSettings.OrbitBodyType.Asteroid])
            {
                settings.Red = 55;
                settings.Grn = 55;
                settings.Blu = 55;
                settings.MaxAlpha = 64; // 25% of 255
                settings.GhostOrbitAlpha = 0;
                settings.EllipseSweepRadians = MathF.PI; // 180 degrees
            }

            // Ships: short tail, ghost orbit enabled
            foreach (var settings in UserOrbitSettingsMtx[(int)UserOrbitSettings.OrbitBodyType.Ship])
            {
                settings.EllipseSweepRadians = 0.26f; // ~15 degrees
                settings.GhostOrbitAlpha = 20;
            }

            // Comets: white-ish, very short tail
            foreach (var settings in UserOrbitSettingsMtx[(int)UserOrbitSettings.OrbitBodyType.Comet])
            {
                settings.Red = 200;
                settings.Grn = 210;
                settings.Blu = 220;
                settings.MaxAlpha = 160;
                settings.EllipseSweepRadians = 0.26f; // ~15 degrees
            }

            HotKeys.Push(HotKeyFactory.CreateDefault());

            Camera = new Camera(viewport);

            MainMenuItems.GetInstance().SetActive();

            SelectedStarSystemId = "";

            // Need to pre load all textures
            this.Img_Cancel();
            this.Img_Cargo();
            this.Img_DesComponent();
            this.Img_DesignOrdnance();
            this.Img_DesignMissile();
            this.Img_DesignShip();
            this.Img_Discord();
            this.Img_Down();
            this.Img_Firecon();
            this.Img_GalaxyMap();
            this.Img_Industry();
            this.Img_Logo();
            this.Img_MainMenuLogo();
            this.Img_OneStep();
            this.Img_Pause();
            this.Img_Pin();
            this.Img_ZoomToThis();
            this.Img_Play();
            this.Img_Power();
            this.Img_Rename();
            this.Img_Repeat();
            this.Img_Research();
            this.Img_Ruler();
            this.Img_Select();
            this.Img_FleetShips();
            this.Img_Commanders();
            this.Img_Factions();
            this.Img_Tree();
            this.Img_Up();

            var mainWin = (PulsarMainWindow)ViewPort;
            mainWin.MouseButtonDownOccured += (object? sender, SDL.Event e) =>
            {
                if (e.Button.Button == 3 && !mainWin.PlatformBackend.WantsMouseCapture())
                {
                    _rightDown = true;
                    _rightDragging = false;
                    _rightDownX = _rightLastX = e.Motion.X;
                    _rightDownY = _rightLastY = e.Motion.Y;
                    Camera.RightDragTurned = false;
                }
                if (e.Button.Button == 1)
                {
                    _mouseDownX = e.Motion.X;
                    _mouseDownY = e.Motion.Y;

                    // Check if mouse is near a node marker — start dragging instead of panning
                    if (IsMouseNearNodeMarker((int)e.Motion.X, (int)e.Motion.Y))
                    {
                        _isDraggingNode = true;
                    }
                    else
                    {
                        Camera.IsGrabbingMap = true;
                        Camera.MouseFrameIncrementX = e.Motion.X;
                        Camera.MouseFrameIncrementY = e.Motion.Y;
                    }
                }
            };
            mainWin.MouseButtonUpOccured += (object? sender, SDL.Event e) =>
            {
                if (e.Button.Button == 3)
                {
                    // The map's object menu opens on the release only when this was a click, not a turn of the view.
                    Camera.LastRightWasDrag = _rightDragging && Camera.RightDragTurned;
                    _rightDown = false;
                    _rightDragging = false;
                }
                if (e.Button.Button == 1)
                {
                    Camera.IsGrabbingMap = false;
                    bool wasDraggingNode = _isDraggingNode;
                    _isDraggingNode = false;

                    // Check if this was a drag (not a click)
                    float dx = e.Motion.X - _mouseDownX;
                    float dy = e.Motion.Y - _mouseDownY;
                    bool wasDrag = (dx * dx + dy * dy) > DragThreshold * DragThreshold;

                    if (wasDraggingNode)
                    {
                        // Node drag completed — final position was set in MouseMove
                        return;
                    }

                    if (!wasDrag)
                    {
                        // Try orbit-line click first for maneuver node placement
                        TryOrbitClick((int)e.Motion.X, (int)e.Motion.Y);
                    }
                }
            };
            mainWin.MouseWheelOccured += (object? sender, SDL.Event e) =>
            {
                if (e.Wheel.Y > 0)
                    Camera.ZoomIn((int)e.Wheel.MouseX, (int)e.Wheel.MouseY);
                else if (e.Wheel.Y < 0)
                    Camera.ZoomOut((int)e.Wheel.MouseX, (int)e.Wheel.MouseY);
            };
            mainWin.MouseMoveOccured += (object? sender, SDL.Event e) =>
            {
                if (_rightDown)
                {
                    float rx = e.Motion.X - _rightDownX, ry = e.Motion.Y - _rightDownY;
                    if (!_rightDragging && rx * rx + ry * ry > DragThreshold * DragThreshold)
                        _rightDragging = true;
                    if (_rightDragging && Camera.Orbit(e.Motion.X - _rightLastX, e.Motion.Y - _rightLastY))
                        Camera.RightDragTurned = true;
                    if (_rightDragging)
                    {
                        _rightLastX = e.Motion.X;
                        _rightLastY = e.Motion.Y;
                    }
                }
                if (_isDraggingNode)
                {
                    // Reposition the node along the orbit as the mouse moves
                    DragNodeToScreenPos((int)e.Motion.X, (int)e.Motion.Y);
                }
                else if (Camera.IsGrabbingMap)
                {
                    Camera.WorldOffset_m(
                            (int)(Camera.MouseFrameIncrementX - e.Motion.X),
                            (int)(Camera.MouseFrameIncrementY - e.Motion.Y));
                    Camera.MouseFrameIncrementX = e.Motion.X;
                    Camera.MouseFrameIncrementY = e.Motion.Y;
                }
            };
        }

        [Obsolete("Use WindowManager directly", DiagnosticId = "P4X0001")]
        internal NamedPulsarGuiWindow? GetNamedWindow(string name) => WindowManager.GetNamedWindow(name);
        [Obsolete("Use WindowManager directly", DiagnosticId = "P4X0001")]
        internal bool TryGetNamedWindow(string name, [NotNullWhen(true)] out NamedPulsarGuiWindow? window) => WindowManager.TryGetNamedWindow(name, out window);
        [Obsolete("Use WindowManager directly", DiagnosticId = "P4X0001")]
        internal bool TryGetNamedWindow<T>(string name, [NotNullWhen(true)] out T? window) where T : NamedPulsarGuiWindow => WindowManager.TryGetNamedWindow(name, out window);

        /// <summary>
        /// Gets a unique window of type T. Only one instance of a unique window can exist at a time. 
        /// </summary>
        /// <typeparam name="T">The type of window.</typeparam>
        /// <returns>The unique window instance, or <see langword="null"/> if no instance exists.</returns>
        [Obsolete("Use WindowManager directly", DiagnosticId = "P4X0001")]
        internal T? GetUniqueWindow<T>() where T : UniquePulsarGuiWindow => WindowManager.GetUniqueWindow<T>();
        [Obsolete("Use WindowManager directly", DiagnosticId = "P4X0001")]
        internal bool TryGetUniqueWindow<T>([NotNullWhen(true)]out T? window) where T : UniquePulsarGuiWindow => WindowManager.TryGetUniqueWindow<T>(out window);
        [Obsolete("Use WindowManager directly", DiagnosticId = "P4X0001")]
        internal T AddNamedWindow<T>(string name, T window) where T : NamedPulsarGuiWindow => WindowManager.AddNamedWindow(name, window);
        [Obsolete("Use WindowManager directly", DiagnosticId = "P4X0001")]
        internal T AddUniqueWindow<T>(T window) where T : UniquePulsarGuiWindow => WindowManager.AddUniqueWindow(window);

        /// <summary>
        /// Clears all cached UI state to prepare for a new game.
        /// This must be called before setting up a new game to prevent stale
        /// references from the previous game
        /// </summary>
        internal void ClearGameState()
        {
            GameClient?.DisconnectAsync();
            GameClient = null;
            GameInfo = null;
            WindowManager.UnloadAllWindows();
            _savedCameraStates.Clear();
            TrafficFollow.Release();
            LastClickedEntity = null;
            PrimaryEntity = null;
            SelectedStarSystemId = "";
            ContextMenu = null;
            _mapContextMenuEntityId = null;
            _openMapContextMenu = false;
            ActiveWindow = null;
            SMenabled = false;
        }

        /// <summary>
        /// Called every frame, after <see cref="IGameClient.Update"/> has applied the server's
        /// updates to the galaxy model.
        /// </summary>
        internal void Update()
        {
            // Apply any server updates received since last frame as one atomic batch on this (UI)
            // thread, before any window reads the galaxy model this frame.
            GameClient?.Update();

            //update and refresh state for GameDateTimechange
            if (GameClient is not null)
            {
                //update and refresh state for SystemDateTimechage
                var curTime = SelectedSystemTime;
                if (curTime != SelectedSysLastUpdateTime)
                {
                    foreach (var item in WindowManager.GetActiveWindows())
                    {
                        item.OnSystemTickChange(curTime);
                    }

                    SelectedSysLastUpdateTime = curTime;
                }
            }

            GalacticMap?.Update();
        }

        /// <summary>
        /// Binds the UI to a connected game client. Called by the composition root whenever it
        /// builds or rebinds the session (new game, load, game-master toggle); everything the UI
        /// reads flows from this client's galaxy model from here on.
        /// </summary>
        internal void OnGameClientBound(IGameClient gameClient, GameInfo? gameInfo)
        {
            // A rebind may reuse the same client (reconnected to another faction) — only a
            // different instance means there's an old connection to tear down.
            if (!ReferenceEquals(FeedbackWindowCommands.Unwrap(GameClient), gameClient))
            {
                if (GameClient != null)
                {
                    FeedbackWindowCommands.Unwrap(GameClient).EventReceived -= OnGameEvent;
                    GameClient.DisconnectAsync();
                }

                GameClient = FeedbackWindowCommands.Wrap(gameClient);
                gameClient.EventReceived += OnGameEvent;
            }

            GameInfo = gameInfo;

            OnFactionChanged?.Invoke(this);
        }

        private void OnGameEvent(GameEventEnvelope envelope)
        {
            if (envelope.Type == GameEventType.SystemRevealed && envelope.SystemId is { } systemId)
                OnStarSystemAdded?.Invoke(this, systemId);
            if (envelope.Type == GameEventType.SimulationFaulted && !string.IsNullOrEmpty(envelope.FaultReport))
                SimulationFaultReport = envelope.FaultReport;
        }

        internal void SetActiveSystem(string activeSysID, bool refresh = false)
        {
            if (!activeSysID.Equals(SelectedStarSystemId) || refresh)
            {
                if (!string.IsNullOrEmpty(SelectedStarSystemId))
                    _savedCameraStates[SelectedStarSystemId] = Camera.SaveState();

                SelectedStarSystemId = activeSysID;
                Camera.ForgetView();

                // Tell the server we're watching this system so the engine prioritises it.
                GameClient?.SetSystemFocusAsync(activeSysID);

                var system = GameClient?.Galaxy.GetSystem(activeSysID);
                if (system != null)
                    PrimarySystemDateTime = system.DateTime;
                LastClickedEntity = null;
                PrimaryEntity = null;

                if (_savedCameraStates.TryGetValue(activeSysID, out var savedCamera))
                {
                    Camera.RestoreState(savedCamera, activeSysID, this);
                }
                else
                {
                    // First visit: center on the primary star at default zoom
                    Camera.Unpin();
                    Camera.ZoomLevel = 200;
                    var star = system?.Entities.FirstOrDefault(e => e.Kind == BodyKind.Star);
                    if (star != null)
                    {
                        var starPos = new SnapshotPosition(this, activeSysID, star.Id).AbsolutePosition;
                        Camera.CenterOnPosition(starPos.X, starPos.Y, starPos.Z);
                    }
                    else
                    {
                        Camera.CenterOnPosition(0, 0, 0);
                    }
                }

                OnStarSystemChanged?.Invoke(this);
            }

        }

        internal void ToggleGameMaster()
        {
            if (Lifecycle == null) return;

            if (!SMenabled)
            {
                // Remember where the player was so we can come back on toggle-off.
                _previousSystemIdBeforeSM = SelectedStarSystemId;
                SMenabled = true;
                Lifecycle.SetGameMasterMode(true);
                if (!string.IsNullOrEmpty(SelectedStarSystemId))
                    SetActiveSystem(SelectedStarSystemId, refresh: true);
            }
            else
            {
                SMenabled = false;
                Lifecycle.SetGameMasterMode(false);

                if (!string.IsNullOrEmpty(_previousSystemIdBeforeSM)
                    && GameClient?.Galaxy.GetSystem(_previousSystemIdBeforeSM) != null)
                {
                    SetActiveSystem(_previousSystemIdBeforeSM, refresh: true);
                }
                else if (GameClient?.Galaxy.KnownSystems.FirstOrDefault() is { } firstKnown)
                {
                    SetActiveSystem(firstKnown.SystemId, refresh: true);
                }
            }
        }

        /// <summary>
        /// Attempts to place a maneuver node where the user clicked on a ship's orbit line.
        /// Returns true if the click was consumed (a node was placed), false to fall through
        /// to normal entity selection.
        /// </summary>
        private bool TryOrbitClick(int screenX, int screenY)
        {
            // Only works when a ship with thrust capability is selected
            if (PrimaryEntity?.StarSystemId is not { } primarySystemId)
                return false;

            var primary = GameClient?.Galaxy.GetSystem(primarySystemId)?.GetEntity(PrimaryEntity.Id);
            if (primary == null || !primary.HasView<ThrustView>() || !primary.HasView<OrbitView>())
                return false;

            // Check if user clicked on the existing editing node marker (to re-select it)
            if (_orbitClickManuverLines != null && _orbitClickManuverLines.EditingNodeScreenPositions.Length > 0)
            {
                for (int i = 0; i < _orbitClickManuverLines.EditingNodeScreenPositions.Length; i++)
                {
                    var np = _orbitClickManuverLines.EditingNodeScreenPositions[i];
                    float dx = screenX - np.X;
                    float dy = screenY - np.Y;
                    if (dx * dx + dy * dy < 15 * 15)
                    {
                        // Re-open panel for this existing node
                        if (ManeuverNodePanel == null || !ManeuverNodePanel.IsActive)
                        {
                            ManeuverNodePanel = new ManeuverNodePanel(
                                this,
                                PrimaryEntity.Id,
                                primarySystemId,
                                _orbitClickManuverLines,
                                _orbitClickManuverLines.EditingNodes[i]);
                        }
                        return true;
                    }
                }
            }

            // If the panel is already open, clicking elsewhere on the orbit moves the node
            if (ManeuverNodePanel != null && ManeuverNodePanel.IsActive)
            {
                var orbitIconForMove = SelectedSysMapRender?.GetOrbitIcon(PrimaryEntity.Id);
                if (orbitIconForMove == null)
                    return true; // consume click anyway

                var mousePtForMove = new SDL.Point() { X = screenX, Y = screenY };
                var (segIdx, ta) = orbitIconForMove.HitTest(mousePtForMove);
                if (segIdx >= 0)
                {
                    // Clicked on orbit: reposition the node
                    var nodeDateTime = TrueAnomalyToDateTime(ta);
                    if (nodeDateTime.HasValue)
                        ManeuverNodePanel.RepositionNode(nodeDateTime.Value);
                    return true;
                }
                // Clicked off the orbit: close the panel
                ManeuverNodePanel.ClosePanel();
                return false; // let MapClicked handle it
            }

            // Get the orbit icon for the selected entity
            var orbitIcon = SelectedSysMapRender?.GetOrbitIcon(PrimaryEntity.Id);
            if (orbitIcon == null)
                return false;

            // Hit test the orbit line
            var mousePoint = new SDL.Point() { X = screenX, Y = screenY };
            var (segmentIndex, trueAnomaly) = orbitIcon.HitTest(mousePoint);
            if (segmentIndex < 0)
                return false;

            // Calculate the DateTime at this orbit position
            var nodeTime = TrueAnomalyToDateTime(trueAnomaly);
            if (!nodeTime.HasValue)
                return false;

            // Clean up any previous maneuver lines
            CleanupManeuverNode();

            // Create maneuver lines and node
            var system = GameClient?.Galaxy.GetSystem(primarySystemId);
            if (system == null || primary.GetSoiParent(system) is not { } soiParent)
                return false;

            _orbitClickManuverLines = new ManuverLinesComplete();
            _orbitClickManuverLines.RootSequence.ParentPosition = new SnapshotPosition(this, primarySystemId, soiParent.Id);
            _orbitClickManuverLines.AddNewEditNode(this, primarySystemId, PrimaryEntity.Id, nodeTime.Value);

            // Add to render extras
            if (SelectedSysMapRender != null)
            {
                if (!SelectedSysMapRender.SelectedEntityExtras.Contains(_orbitClickManuverLines))
                    SelectedSysMapRender.SelectedEntityExtras.Add(_orbitClickManuverLines);
            }

            // Create and show the panel
            ManeuverNodePanel = new ManeuverNodePanel(
                this,
                PrimaryEntity.Id,
                primarySystemId,
                _orbitClickManuverLines,
                _orbitClickManuverLines.EditingNodes[0]);

            return true;
        }

        /// <summary>
        /// Converts a true anomaly on the primary entity's orbit to a future DateTime.
        /// Uses Kepler's equation (true anomaly → eccentric anomaly → mean anomaly)
        /// for correct results on eccentric orbits.
        /// </summary>
        private DateTime? TrueAnomalyToDateTime(double trueAnomaly)
        {
            if (PrimaryEntity?.StarSystemId is not { } systemId)
                return null;

            var orbit = GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(PrimaryEntity.Id)?.GetView<OrbitView>();
            if (orbit == null || orbit.OrbitalPeriodSeconds <= 0)
                return null;

            var period = orbit.OrbitalPeriodSeconds;
            var eccentricity = orbit.Eccentricity;
            var currentTime = PrimarySystemDateTime;

            // Mean anomaly progresses linearly with time from the elements' epoch
            var currentM = Angle.NormaliseRadiansPositive(
                orbit.MeanAnomalyAtEpochRad + orbit.MeanMotionRadPerSec * (currentTime - orbit.Epoch).TotalSeconds);

            // Convert the target true anomaly to a mean anomaly via eccentric anomaly (Kepler's equation)
            var targetE = OrbitalMath.GetEccentricAnomalyFromTrueAnomaly(trueAnomaly, eccentricity);
            var targetM = targetE - eccentricity * Math.Sin(targetE);

            var meanAnomalyDiff = targetM - currentM;
            if (meanAnomalyDiff < 0) meanAnomalyDiff += Math.PI * 2;

            var timeFraction = meanAnomalyDiff / (Math.PI * 2);
            var nodeDateTime = currentTime + TimeSpan.FromSeconds(period * timeFraction);

            if (nodeDateTime <= currentTime)
                nodeDateTime += TimeSpan.FromSeconds(period);

            return nodeDateTime;
        }

        /// <summary>
        /// Checks if a screen position is near an editing node marker.
        /// Used to decide whether to start a node drag or a map pan.
        /// </summary>
        private bool IsMouseNearNodeMarker(int screenX, int screenY)
        {
            if (_orbitClickManuverLines == null)
                return false;

            for (int i = 0; i < _orbitClickManuverLines.EditingNodeScreenPositions.Length; i++)
            {
                var np = _orbitClickManuverLines.EditingNodeScreenPositions[i];
                float dx = screenX - np.X;
                float dy = screenY - np.Y;
                if (dx * dx + dy * dy < 15 * 15)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Repositions the editing node to the closest point on the orbit to the given screen position.
        /// Called during mouse drag.
        /// </summary>
        private void DragNodeToScreenPos(int screenX, int screenY)
        {
            if (PrimaryEntity == null || ManeuverNodePanel == null || !ManeuverNodePanel.IsActive)
                return;

            var orbitIcon = SelectedSysMapRender?.GetOrbitIcon(PrimaryEntity.Id);
            if (orbitIcon == null)
                return;

            var mousePoint = new SDL.Point() { X = screenX, Y = screenY };
            var (segmentIndex, trueAnomaly) = orbitIcon.HitTest(mousePoint, 50f); // wider threshold during drag
            if (segmentIndex < 0)
                return;

            var nodeDateTime = TrueAnomalyToDateTime(trueAnomaly);
            if (nodeDateTime.HasValue)
                ManeuverNodePanel.RepositionNode(nodeDateTime.Value);
        }

        /// <summary>
        /// Removes previous maneuver node visuals from the render list.
        /// </summary>
        private void CleanupManeuverNode()
        {
            if (_orbitClickManuverLines != null && SelectedSysMapRender != null)
            {
                SelectedSysMapRender.SelectedEntityExtras.Remove(_orbitClickManuverLines);
            }
            ManeuverNodePanel = null;
            _orbitClickManuverLines = null;
        }

        /// <summary>
        /// Opens a ManeuverNodePanel for editing an existing queued thrust maneuver
        /// (<see cref="OrderSnapshot.IsEditableManeuver"/>). Sets up the maneuver lines, node, and
        /// panel with the order's values.
        /// </summary>
        internal void OpenManeuverPanelForOrder(int entityId, string systemId, OrderSnapshot order)
        {
            if (!order.IsEditableManeuver
                || order.ManeuverNodeTime is not { } nodeTime
                || order.ManeuverDeltaVMps is not { } deltaV)
                return;

            // Need an orbit to place the node on
            var system = GameClient?.Galaxy.GetSystem(systemId);
            var entity = system?.GetEntity(entityId);
            if (system == null || entity == null || !entity.HasView<OrbitView>())
                return;
            if (entity.GetSoiParent(system) is not { } soiParent)
                return;

            // Clean up any previous maneuver node UI
            CleanupManeuverNode();

            // Create maneuver lines and node at the order's burn center time
            _orbitClickManuverLines = new ManuverLinesComplete();
            _orbitClickManuverLines.RootSequence.ParentPosition = new SnapshotPosition(this, systemId, soiParent.Id);
            _orbitClickManuverLines.AddNewEditNode(this, systemId, entityId, nodeTime);

            // Set the node's delta-v from the order (X=radial, Y=prograde)
            var node = _orbitClickManuverLines.EditingNodes[0];
            float prograde = (float)deltaV.Y;
            float radial = (float)deltaV.X;
            if (prograde != 0 || radial != 0)
            {
                node.SetNode(prograde, radial, 0, nodeTime);
            }

            // Add to render extras
            if (SelectedSysMapRender != null)
            {
                if (!SelectedSysMapRender.SelectedEntityExtras.Contains(_orbitClickManuverLines))
                    SelectedSysMapRender.SelectedEntityExtras.Add(_orbitClickManuverLines);
            }

            // Create panel in edit mode
            ManeuverNodePanel = new ManeuverNodePanel(
                this,
                entityId,
                systemId,
                _orbitClickManuverLines,
                node,
                order.OrderId);
        }

        /// <summary>
        /// Called during the ImGui render pass to display the active ManeuverNodePanel.
        /// </summary>
        internal void DisplayManeuverNodePanel()
        {
            if (ManeuverNodePanel != null)
            {
                if (ManeuverNodePanel.IsActive)
                {
                    ManeuverNodePanel.Display();
                    _orbitClickManuverLines?.DrawApsisLabels();
                    _orbitClickManuverLines?.DrawEncounterLabels();
                }
                else
                {
                    CleanupManeuverNode();
                }
            }
        }

        internal void EntitySelectedAsPrimary(int entityGuid, string starSys)
        {
            var snapshot = GameClient?.Galaxy.GetSystem(starSys)?.GetEntity(entityGuid);
            if (snapshot == null) return;

            PrimaryEntity = new EntityState(snapshot, starSys);
            ActiveWindow?.EntitySelectedAsPrimary(PrimaryEntity);
        }

        /// <summary>
        /// Open the map entity context menu (rename / pin / primary) on the next ImGui frame.
        /// Used for both nametag and body-disc right clicks; OpenPopup must run during ImGui.
        /// </summary>
        internal void RequestMapContextMenu(int entityId)
        {
            ContextMenu = new EntityContextMenu(this, entityId);
            _mapContextMenuEntityId = entityId;
            _openMapContextMenu = true;
        }

        internal void DisplayMapContextMenu()
        {
            if (_mapContextMenuEntityId is not int id)
                return;
            string name = "MapEntityContext##" + id;
            if (_openMapContextMenu)
            {
                ImGui.OpenPopup(name);
                _openMapContextMenu = false;
            }
            if (ImGui.BeginPopup(name))
            {
                ContextMenu?.Display();
                ImGui.EndPopup();
            }
            else
            {
                _mapContextMenuEntityId = null;
                ContextMenu = null;
            }
        }

        internal void EntityClicked(int entityGuid, string starSys, MouseButtons button)
        {
            if (SelectedSysMapRender == null) throw new NullReferenceException("SelectedSysMapRender is null");

            var snapshot = GameClient?.Galaxy.GetSystem(starSys)?.GetEntity(entityGuid);
            if (snapshot == null) return;

            var entityState = new EntityState(snapshot, starSys);
            LastClickedEntity = entityState;

            ActiveWindow?.EntityClicked(entityState, button);

            SelectedSysMapRender.SelectedEntityExtras = new List<IDrawData>();

            if (ActiveWindow == null || ActiveWindow.GetActive() == false || ActiveWindow.ClickedEntityIsPrimary)
                PrimaryEntity = LastClickedEntity;

            EntityClickedEvent?.Invoke(LastClickedEntity, button);

            if (button == MouseButtons.Primary)
            {
                WindowManager.ActivateEntityCard(new EntityCardEntity(entityGuid, starSys));
            }
        }

        internal void EntityClicked(EntityState entityState, MouseButtons button)
        {
            if (entityState.StarSystemId == null) throw new NullReferenceException("StarSystemId is null");
            EntityClicked(entityState.Id, entityState.StarSystemId, button);
        }
    }

}
