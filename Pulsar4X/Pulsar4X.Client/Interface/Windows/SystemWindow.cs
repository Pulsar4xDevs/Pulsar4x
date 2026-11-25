using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
// Engine using: Stringify formatting helpers only.

namespace Pulsar4X.Client;
public class SystemWindow : UniquePulsarGuiWindow<SystemWindow>
{
    private const string SystemViewPreferencesKey = "system-viewer";

    // Transfer-window cache: filled on open, origin change, or Refresh — never every frame.
    bool _wasOpen;
    int? _requestedOriginId;
    string? _cachedSystemId;
    int? _cachedOriginRequest;
    TransferWindowTable? _cachedTable;
    DateTime _systemDate;

    internal static SystemWindow GetInstance() {
        if(_uiState.TryGetUniqueWindow<SystemWindow>(out var window))
        {
            return window;
        }

        return _uiState.AddUniqueWindow(new SystemWindow());
    }

    //displays selected entity info
    internal override void Display()
    {
        bool justOpened = IsActive && !_wasOpen;
        _wasOpen = IsActive;
        if(!IsActive) return;

        ImGui.SetNextWindowSize(new Vector2(1350, 750), ImGuiCond.FirstUseEver);
        using (var w = Window.Scope("System Viewer", ref IsActive, _flags))
        {
            if (w.Visible)
            {
                var system = _uiState.GameClient?.Galaxy.GetSystem(_uiState.SelectedStarSystemId);
                if (system != null)
                {
                    _systemDate = system.DateTime;
                    ImGui.Text("View Options: ");
                    ImGui.SameLine();
                    SystemViewPreferences.GetInstance().DisplayCombo(SystemViewPreferencesKey, selectedIndex => {});

                    // The celestial bodies, their orbital hierarchy, and the faction's colonies keyed by
                    // the body they sit on — rebuilt each frame from the (faction-filtered) snapshot.
                    var bodies = system.Entities
                        .Where(e => e.HasView<StarView>() || e.HasView<BodyView>())
                        .ToDictionary(e => e.Id);

                    var children = new Dictionary<int, List<EntitySnapshot>>();
                    foreach (var body in bodies.Values)
                    {
                        if (ParentIdOf(body) is { } parentId && parentId != body.Id && bodies.ContainsKey(parentId))
                        {
                            if (!children.TryGetValue(parentId, out var list))
                            {
                                list = new List<EntitySnapshot>();
                                children[parentId] = list;
                            }
                            list.Add(body);
                        }
                    }

                    var coloniesByBody = system.Entities
                        .Where(e => e.Kind == BodyKind.Colony)
                        .Select(e => (Colony: e, PlanetId: e.GetView<ColonyView>()?.PlanetEntityId))
                        .Where(c => c.PlanetId != null)
                        .GroupBy(c => c.PlanetId!.Value)
                        .ToDictionary(g => g.Key, g => g.Select(c => c.Colony).ToList());

                    var stars = bodies.Values
                        .Where(e => e.HasView<StarView>())
                        .OrderBy(DistanceFromRoot)
                        .ToList();

                    _requestedOriginId = TransferWindowUi.CoerceOrigin(_requestedOriginId, bodies.Keys);
                    DrawTransferOriginBar(bodies);
                    bool refresh = false;
                    ImGui.SameLine();
                    if (ImGui.Button("Refresh"))
                        refresh = true;

                    if (TransferWindowUi.ShouldRefetch(
                            _cachedSystemId, _cachedOriginRequest, _cachedTable != null,
                            system.SystemId, _requestedOriginId,
                            justOpened, refresh)
                        && _uiState.GameClient != null)
                    {
                        _cachedTable = _uiState.GameClient.PreviewTransferWindows(system.SystemId, _requestedOriginId);
                        _cachedSystemId = system.SystemId;
                        _cachedOriginRequest = _requestedOriginId;
                    }

                    if(ImGui.BeginTable("DesignStatsTables", 10, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                    {
                        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.None, 0.14f);
                        ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.None, 0.12f);
                        ImGui.TableSetupColumn("Colony", ImGuiTableColumnFlags.None, 0.09f);
                        ImGui.TableSetupColumn("GeoSurvey", ImGuiTableColumnFlags.None, 0.09f);
                        ImGui.TableSetupColumn("Window", ImGuiTableColumnFlags.None, 0.12f);
                        ImGui.TableSetupColumn("Gravity", ImGuiTableColumnFlags.None, 0.09f);
                        ImGui.TableSetupColumn("Temperature", ImGuiTableColumnFlags.None, 0.09f);
                        ImGui.TableSetupColumn("Atm Pressure", ImGuiTableColumnFlags.None, 0.09f);
                        ImGui.TableSetupColumn("Oxygen", ImGuiTableColumnFlags.None, 0.09f);
                        ImGui.TableSetupColumn("Minerals", ImGuiTableColumnFlags.None, 0.08f);
                        ImGui.TableHeadersRow();

                        foreach (var star in stars)
                        {
                            TreeGen(star, children, coloniesByBody);
                        }

                        ImGui.EndTable();
                    }
                }
        
            }
        }
    }

    void DrawTransferOriginBar(Dictionary<int, EntitySnapshot> bodies)
    {
        ImGui.SameLine();
        ImGui.Text("Origin:");
        ImGui.SameLine();
        string preview = _requestedOriginId is { } selected && bodies.TryGetValue(selected, out var chosen)
            ? (chosen.GetView<NameView>()?.Name ?? ("body " + selected))
            : TransferWindowUi.DefaultOriginLabel;
        if (ImGui.BeginCombo("##transfer-origin", preview))
        {
            if (ImGui.Selectable(TransferWindowUi.DefaultOriginLabel, _requestedOriginId == null))
                _requestedOriginId = null;
            foreach (var body in bodies.Values.OrderBy(b => b.GetView<NameView>()?.Name ?? ""))
            {
                var geo = body.GetView<GeoSurveyView>();
                bool unsurveyed = geo != null && !geo.IsSurveyComplete;
                string name = body.GetView<NameView>()?.Name ?? ("body " + body.Id);
                if (unsurveyed)
                {
                    ImGui.BeginDisabled();
                    ImGui.Selectable(name, false);
                    ImGui.EndDisabled();
                    continue;
                }
                if (ImGui.Selectable(name, _requestedOriginId == body.Id))
                    _requestedOriginId = body.Id;
            }
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        ImGui.Text("Using: " + TransferWindowUi.OriginCaption(_cachedTable, id =>
            bodies.TryGetValue(id, out var origin) ? origin.GetView<NameView>()?.Name : null));
        if (_cachedTable != null && !string.IsNullOrEmpty(_cachedTable.Reason) && _cachedTable.OriginId > 0
            && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(_cachedTable.Reason);
        }
    }

    private static int? ParentIdOf(EntitySnapshot body)
        => body.GetView<OrbitView>()?.ParentId ?? body.GetView<PositionView>()?.ParentId;

    private static double DistanceFromRoot(EntitySnapshot body)
    {
        var position = body.GetView<PositionView>()?.AbsolutePosition ?? new Vec3(0, 0, 0);
        return position.X * position.X + position.Y * position.Y + position.Z * position.Z;
    }

    // Within a level, order inner -> outer by orbital distance, falling back to name.
    private static IEnumerable<EntitySnapshot> SortBodies(IEnumerable<EntitySnapshot> bodies)
        => bodies.OrderBy(b => b.GetView<OrbitView>()?.SemiMajorAxisKm ?? double.MaxValue)
                 .ThenBy(b => b.GetView<NameView>()?.Name ?? "");

    void TreeGen(EntitySnapshot currentBody, Dictionary<int, List<EntitySnapshot>> children,
        Dictionary<int, List<EntitySnapshot>> coloniesByBody, int depth = 0)
    {
        if(SystemViewPreferences.GetInstance().ShouldDisplay(SystemViewPreferencesKey, UserOrbitSettings.FromBodyKind(currentBody.Kind)))
            PrintEntity(currentBody, coloniesByBody, depth);

        if (children.TryGetValue(currentBody.Id, out var childList))
        {
            foreach (var child in SortBodies(childList))
            {
                TreeGen(child, children, coloniesByBody, depth + 1);
            }
        }
    }

    private void PrintEntity(EntitySnapshot entity, Dictionary<int, List<EntitySnapshot>> coloniesByBody, int depth = 0)
    {
        var bodyType = entity.HasView<StarView>() ? "Star" : entity.GetView<BodyView>()?.BodyType ?? "";

        var geoSurvey = entity.GetView<GeoSurveyView>();
        bool isSurveyComplete = geoSurvey?.IsSurveyComplete ?? false;
        bool unsurveyed = geoSurvey != null && !isSurveyComplete;

        ImGui.TableNextColumn();
        if(depth > 0) ImGui.Indent(16 * depth);
        if (unsurveyed)
            ImGui.TextDisabled(entity.GetView<NameView>()?.Name ?? "Unknown");
        else
            ImGui.Text(entity.GetView<NameView>()?.Name ?? "Unknown");
        if(depth > 0) ImGui.Unindent(16 * depth);
        ImGui.TableNextColumn();
        ImGui.Text(bodyType);
        ImGui.TableNextColumn();

        if(coloniesByBody.TryGetValue(entity.Id, out var colonies))
        {
            foreach (var colony in colonies)
            {
                var colonyName = colony.GetView<NameView>()?.Name ?? "Colony";
                if(ImGui.SmallButton(colonyName + "###" + colony.Id))
                {
                    if (colony.Relation == OwnerRelation.Owned)
                    {
                        ColonyManagementWindow.GetInstance().SetActive(true);
                        ColonyManagementWindow.GetInstance().SelectColony(colony.Id, _uiState.SelectedStarSystemId);
                    }
                    else
                    {
                        _uiState.WindowManager.ActivateEntityCard(
                            new EntityCardEntity(colony.Id, _uiState.SelectedStarSystemId));
                    }
                }
            }
        }
        else
        {
            if(isSurveyComplete && entity.HasView<ColonizableView>())
            {
                if(ImGui.SmallButton("Colonize") && _uiState.GameClient != null)
                {
                    _uiState.GameClient.SubmitCommandAsync(
                        new CreateColonyCommand(_uiState.GameClient.Session.FactionId, entity.Id));
                }
            }
            else
            {
                ImGui.Text("");
            }
        }
        ImGui.TableNextColumn();
        if(geoSurvey != null)
        {
            if(geoSurvey.HasSurveyStarted)
            {
                if(isSurveyComplete)
                {
                    ImGui.Text("Complete");
                }
                else
                {
                    ImGui.Text(geoSurvey.PercentComplete.ToString("#.##") + "%%");
                }
            }
            else
            {
                ImGui.Text("Surveyable");
            }
        }
        else
        {
            ImGui.Text("");
        }

        ImGui.TableNextColumn();
        var estimate = TransferWindowUi.RowFor(_cachedTable, entity.Id);
        bool hideWindow = TransferWindowUi.IsUnsurveyed(estimate);
        string windowText = TransferWindowUi.FormatCell(estimate, _cachedTable?.AsOf, _systemDate);
        if (hideWindow)
            ImGui.TextDisabled(windowText);
        else
            ImGui.Text(windowText);
        string tip = TransferWindowUi.Tooltip(estimate);
        if (!string.IsNullOrEmpty(tip) && ImGui.IsItemHovered())
            ImGui.SetTooltip(tip);

        if(isSurveyComplete)
        {
            var body = entity.GetView<BodyView>();
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Velocity(body?.GravityMetresPerSec2 ?? 0));
            ImGui.TableNextColumn();
            ImGui.Text((body?.SurfaceTemperatureC ?? 0).ToString("#.#") + " C");

            if(entity.GetView<AtmosphereView>() is { } atmosphere)
            {
                ImGui.TableNextColumn();
                ImGui.Text(Stringify.Quantity(atmosphere.PressureAtm));
                ImGui.TableNextColumn();
                var oxygen = atmosphere.Composition.FirstOrDefault(g => g.Id == "oxygen");
                if(oxygen != null)
                {
                    ImGui.Text(oxygen.PartialPressureAtm > 0.001 ? oxygen.PartialPressureAtm.ToString("0.0#") : "trace");
                }
                else
                {
                    ImGui.Text("No");
                }
            }
            else
            {
                ImGui.TableNextColumn();
                ImGui.TableNextColumn();
            }

            if(entity.HasView<MineralDepositsView>())
            {
                ImGui.TableNextColumn();
                ImGui.Text("Yes");
            }
            else
            {
                ImGui.TableNextRow();
            }
        }
        else
        {
            ImGui.TableNextRow();
        }
    }
}
