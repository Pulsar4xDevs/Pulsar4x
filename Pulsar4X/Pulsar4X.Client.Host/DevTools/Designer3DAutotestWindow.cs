using System.Diagnostics;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Developer-only: one 3D model filling most of the screen in the designers' <see cref="Model3DView"/>, or a design's plan in
    /// the ship designer's <see cref="ShipLayoutEditor"/>, for the designer-3d autotest's screenshots (<see cref="DevAutotest.Designer3DFlag"/>).
    /// Not opened otherwise.
    /// </summary>
    public sealed class Designer3DAutotestWindow : UniquePulsarGuiWindow<Designer3DAutotestWindow>
    {
        ReplayModel3D? _model;
        string _caption = "";
        bool _reframe;
        ShipDesign? _plan;
        ModDataStore? _planData;
        FactionInfoDB? _planFaction;
        readonly ShipLayoutEditor _editor = new();

        internal Model3DView View { get; } = new();

        /// <summary>The ship designer's layout editor the plan is shown in (<see cref="ShowPlan"/>).</summary>
        internal ShipLayoutEditor Editor => _editor;

        /// <summary>Time spent in the view's Display (building and queuing the frame's triangles), summed, and the frames counted.</summary>
        internal double DisplayMs { get; set; }
        internal int DisplayFrames { get; set; }

        internal static Designer3DAutotestWindow GetInstance()
            => _uiState.WindowManager.TryGetUniqueWindow<Designer3DAutotestWindow>(out var window) ? window : _uiState.WindowManager.AddUniqueWindow(new Designer3DAutotestWindow());

        /// <summary>Shows <paramref name="model"/>, framed afresh.</summary>
        internal void Show(ReplayModel3D model, string caption)
        {
            _model = model;
            _caption = caption;
            _reframe = true;
            _plan = null;
        }

        /// <summary>Shows <paramref name="design"/>'s plan in the ship designer's layout editor.</summary>
        internal void ShowPlan(ShipDesign design, ModDataStore data, FactionInfoDB faction)
        {
            _plan = design;
            _planData = data;
            _planFaction = faction;
        }

        internal override void Display()
        {
            if (!IsActive || _model == null && _plan == null)
                return;
            var viewport = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(viewport.WorkPos + new Vector2(30, 30));
            ImGui.SetNextWindowSize(viewport.WorkSize - new Vector2(60, 60));
            if (ImGui.Begin("Designer 3D (autotest)###designer-3d-autotest", ref IsActive, ImGuiWindowFlags.NoCollapse))
            {
                var avail = ImGui.GetContentRegionAvail();
                if (_plan != null)
                {
                    _editor.Display(_plan, _planData, avail, _planFaction);
                    ImGui.End();
                    return;
                }
                long start = Stopwatch.GetTimestamp();
                View.Display("designer-3d-autotest", _model!, new Vector2(avail.X, avail.Y), _caption, _reframe);
                DisplayMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                DisplayFrames++;
                _reframe = false;
            }
            ImGui.End();
        }
    }
}
