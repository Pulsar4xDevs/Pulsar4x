using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>A colony's 3D site, wide over the map. Opened from the detail pane's Layout section.</summary>
    public class ColonyLayoutWindow : UniquePulsarGuiWindow<ColonyLayoutWindow>
    {
        internal const string Title = "Colony Layout";

        int _colonyId = -1;
        string? _systemId;
        readonly ColonyLayoutDisplay _layoutDisplay = new();

        private ColonyLayoutWindow() { }

        internal static ColonyLayoutWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<ColonyLayoutWindow>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new ColonyLayoutWindow());
        }

        internal void Open(int colonyId, string systemId)
        {
            _colonyId = colonyId;
            _systemId = systemId;
            SetActive(true);
        }

        internal override void Display()
        {
            if (!IsActive) return;
            var colony = _systemId == null ? null : _uiState.GameClient?.Galaxy?.GetSystem(_systemId)?.GetEntity(_colonyId);
            if (colony?.GetView<ColonyLayoutView>() is not { } layout)
            {
                IsActive = false;
                return;
            }

            using (var w = Window.Scope(Title, ref IsActive))
            {
                if (!w.Visible) return;
                ImGui.TextUnformatted(colony.GetView<NameView>()?.Name ?? "Colony");
                _layoutDisplay.Display(colony.Id, layout, _uiState.Lifecycle as IColonySite3DView, colony.GetView<DropPodLandingsView>());
            }
        }
    }
}
