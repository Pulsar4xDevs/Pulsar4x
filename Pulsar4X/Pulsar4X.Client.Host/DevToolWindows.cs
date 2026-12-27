using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Windows;
using Pulsar4X.Client.ModFileEditing;

namespace Pulsar4X.Client.Host;

/// <summary>
/// Wires the engine-backed development tooling (debug/SM windows, which live in this host
/// executable) into the UI library's dev-tool registry. The library renders the toggles; only the
/// host knows the windows.
/// </summary>
public static class DevToolWindows
{
    /// <summary>The Design panel's Ground Units, Ground Kit and Ground Groups tabs.</summary>
    internal static void RegisterGroundDesigners(GlobalUIState state)
    {
        state.RegisterDevTool(new DevToolRegistration(
            DesignTabs.GroundUnit, "Design a new ground unit",
            () => GroundUnitDesignWindow.GetInstance().ToggleActive(),
            () => GroundUnitDesignWindow.GetInstance().GetActive(),
            DevToolPlacement.DesignPanel)
        {
            OpenDesign = id => GroundUnitDesignWindow.GetInstance().Open(id),
            DrawDesigner = () => GroundUnitDesignWindow.GetInstance().DrawEmbedded(),
        });

        state.RegisterDevTool(new DevToolRegistration(
            DesignTabs.GroundKit, "Design new ground parts",
            () => GroundKitDesignWindow.GetInstance().ToggleActive(),
            () => GroundKitDesignWindow.GetInstance().GetActive(),
            DevToolPlacement.DesignPanel)
        {
            OpenDesign = id => GroundKitDesignWindow.GetInstance().Open(id),
            DrawDesigner = () => GroundKitDesignWindow.GetInstance().DrawEmbedded(),
        });

        // The builder of the Ground Forces panel.
        state.RegisterDevTool(new DevToolRegistration(
            DesignTabs.GroundGroup, "Put a ground group together",
            () => GroundForcesWindow.GetInstance().ToggleActive(),
            () => GroundForcesWindow.GetInstance().GetActive(),
            DevToolPlacement.DesignPanel)
        {
            OpenDesign = id => GroundForcesWindow.GetInstance().EditGroup(id),
            ResumeDesign = () => GroundForcesWindow.GetInstance().ResumeBuilder(),
            DrawDesigner = () => GroundForcesWindow.GetInstance().DrawBuilder(),
        });
    }

    public static void Register(GlobalUIState state)
    {
        state.RegisterDevTool(new DevToolRegistration(
            "debug-window", "Show Pulsar Debug Window",
            () => DebugWindow.GetInstance().ToggleActive(),
            () => DebugWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "data-viewer", "Show DataViewer Window",
            () => DataViewerWindow.GetInstance().ToggleActive(),
            () => DataViewerWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "orbit-debug", "Show Orbit Debug Lines",
            () => OrbitalDebugWindow.GetInstance().ToggleActive(),
            () => OrbitalDebugWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList)
        {
            // Only offered when the clicked entity has a trajectory to debug.
            IsAvailable = () =>
            {
                var clicked = state.LastClickedEntity;
                if (clicked?.StarSystemId is not { } systemId)
                    return false;
                var snapshot = state.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(clicked.Id);
                return snapshot != null && (snapshot.HasView<OrbitView>() || snapshot.HasView<NewtonMoveView>());
            },
        });

        state.RegisterDevTool(new DevToolRegistration(
            "sensor-draw", "Show Sensor Draw",
            () => SensorDraw.GetInstance().ToggleActive(),
            () => SensorDraw.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "damage-replay", "Show Hit Replay Viewer",
            () => DamageReplayWindow.GetInstance().ToggleActive(),
            () => DamageReplayWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));
        // A hit line in a ship's log opens the viewer on that hit.
        ShipLogDisplay.OpenHitReplay = DamageReplayWindow.OpenAt;
        // And so does a hit of a ground battle's log, in 3D.
        GroundBattleWindow.OpenHit3D = DamageReplayWindow.OpenIn3D;
        // The ground unit designer shows what the damage engine shoots at.
        GroundUnitDesigner.Picture = new GroundDesignViewer();

        state.RegisterDevTool(new DevToolRegistration(
            "component-shape-editor", "Show Component Shape Editor",
            () => ComponentShapeEditorWindow.GetInstance().ToggleActive(),
            () => ComponentShapeEditorWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "debug-gui", "Show Pulsar GUI Debug Window",
            () => DebugGUIWindow.GetInstance().ToggleActive(),
            () => DebugGUIWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "comms-preview", "Show Comms Preview (officer messages)",
            () => CommsPreviewWindow.GetInstance().ToggleActive(),
            () => CommsPreviewWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "faction-ai", "Show AI Factions (brain decisions, read-only)",
            () => FactionAiWindow.GetInstance().ToggleActive(),
            () => FactionAiWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "portrait-builder", "Show Portrait Builder",
            () => PortraitBuilderWindow.GetInstance().ToggleActive(),
            () => PortraitBuilderWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "tech-tree-visualiser", "Show Tech Tree Visualiser",
            () => TechTreeVisualizerWindow.GetInstance().ToggleActive(),
            () => TechTreeVisualizerWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "industry-map", "Show Industry Map",
            () => IndustryMapWindow.GetInstance().ToggleActive(),
            () => IndustryMapWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "performance-window", "Show Pulsar Performance Window",
            () => PerformanceWindow.GetInstance().ToggleActive(),
            () => PerformanceWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "blueprints-window", "Show Blueprints Window",
            () => BlueprintsWindow.GetInstance().ToggleActive(),
            () => BlueprintsWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "component-design", "Design a new component or facility",
            () => ComponentDesignWindow.GetInstance().ToggleActive(),
            () => ComponentDesignWindow.GetInstance().GetActive(),
            DevToolPlacement.Toolbar)
        {
            ToolbarIcon = () => state.Img_DesComponent(),
            Order = 100,
            OpenDesign = id => ComponentDesignWindow.GetInstance().Open(id, false),
            DrawDesigner = () => ComponentDesignWindow.GetInstance().DrawEmbedded(false),
        });

        // The same designer on the colony facilities' templates, with its own draft (the Design panel's Facilities tab).
        state.RegisterDevTool(new DevToolRegistration(
            DesignTabs.Facility, "Design a new facility",
            () => ComponentDesignWindow.GetInstance().ToggleActive(),
            () => ComponentDesignWindow.GetInstance().GetActive(),
            DevToolPlacement.DesignPanel)
        {
            OpenDesign = id => ComponentDesignWindow.GetInstance().Open(id, true),
            DrawDesigner = () => ComponentDesignWindow.GetInstance().DrawEmbedded(true),
        });

        state.RegisterDevTool(new DevToolRegistration(
            "ship-design", "Design a new Ship",
            () => ShipDesignWindow.GetInstance().ToggleActive(),
            () => ShipDesignWindow.GetInstance().GetActive(),
            DevToolPlacement.Toolbar)
        {
            ToolbarIcon = () => state.Img_DesignShip(),
            Order = 110,
            OpenDesign = id => ShipDesignWindow.GetInstance().Open(id, station: false),
            ResumeDesign = () => ShipDesignWindow.GetInstance().Resume(station: false),
            DrawDesigner = () => ShipDesignWindow.GetInstance().DrawEmbedded(station: false),
        });

        // The same designer on stations only, with its own draft (the Design panel's Stations tab).
        state.RegisterDevTool(new DevToolRegistration(
            DesignTabs.Station, "Design a new station",
            () => ShipDesignWindow.GetInstance().ToggleActive(),
            () => ShipDesignWindow.GetInstance().GetActive(),
            DevToolPlacement.DesignPanel)
        {
            OpenDesign = id => ShipDesignWindow.GetInstance().Open(id, station: true),
            ResumeDesign = () => ShipDesignWindow.GetInstance().Resume(station: true),
            DrawDesigner = () => ShipDesignWindow.GetInstance().DrawEmbedded(station: true),
        });

        state.RegisterDevTool(new DevToolRegistration(
            "missile-design", "Design a new Missile",
            () => MissileDesignWindow.GetInstance().ToggleActive(),
            () => MissileDesignWindow.GetInstance().GetActive(),
            DevToolPlacement.Toolbar)
        {
            ToolbarIcon = () => state.Img_DesignMissile(),
            Order = 120,
            OpenDesign = id => MissileDesignWindow.GetInstance().Open(id),
            DrawDesigner = () => MissileDesignWindow.GetInstance().DrawEmbedded(),
        });

        RegisterGroundDesigners(state);

        state.RegisterDevTool(new DevToolRegistration(
            "components-window", "Show Components Window",
            () => ComponentsWindow.GetInstance().ToggleActive(),
            () => ComponentsWindow.GetInstance().GetActive(),
            DevToolPlacement.SettingsList));

        state.RegisterDevTool(new DevToolRegistration(
            "mod-editor", "Editor",
            () => ModFileEditor.GetInstance().ToggleActive(),
            () => ModFileEditor.GetInstance().GetActive(),
            DevToolPlacement.MainMenu));

        state.RegisterDevTool(new DevToolRegistration(
            "sm-window", "Space Master: entities and unlocks",
            () => SMWindow.GetInstance().ToggleActive(),
            () => SMWindow.GetInstance().GetActive(),
            DevToolPlacement.SMToolbar));

        state.RegisterDevTool(new DevToolRegistration(
            "ground-war", "Send a test army against your colony (Ground Forces)",
            () => GroundForcesWindow.GetInstance().Open(GameLifecycle.Instance is { Game: { } game, PlayerFaction: { } player } ? TestGroundWar.Start(game, player) : "No game is running."),
            () => false,
            DevToolPlacement.SMToolbar));

        state.RegisterDevTool(new DevToolRegistration(
            GroundForcesWindow.FreeArmiesTool, "Free armies: they cost nothing and are ready at once (Ground Forces)",
            () =>
            {
                if (GameLifecycle.Instance?.Game is { } game)
                    game.Settings.FreeArmies = !game.Settings.FreeArmies;
            },
            () => GameLifecycle.Instance?.Game?.Settings.FreeArmies == true,
            DevToolPlacement.SMToolbar));

        state.RegisterDevTool(new DevToolRegistration(
            "sm-mode", "SM Mode",
            () =>
            {
                var panel = SMWindow.GetInstance();
                state.ActiveWindow = panel;
                panel.SetActive();
                state.ToggleGameMaster();
            },
            () => SMWindow.GetInstance().GetActive(),
            DevToolPlacement.MainMenu));

        // The SM galaxy browser reads the live lazy galaxy through this (read-only; previews run detached).
        state.SmGalaxySource = new EngineSmGalaxySource(() => GameLifecycle.Instance?.Game);

        // The debug window tracks engine game events; rehook whenever a game is created or loaded.
        state.OnGameLoaded += () => DebugWindow.GetInstance().SetGameEvents();
    }
}
