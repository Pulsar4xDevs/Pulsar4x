using System.Diagnostics;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Developer-only: one 3D model filling most of the screen in the designers' <see cref="Model3DView"/>, for the designer-3d
    /// autotest's screenshots (<see cref="DevAutotest.Designer3DFlag"/>). Not opened otherwise.
    /// </summary>
    public sealed class Designer3DAutotestWindow : UniquePulsarGuiWindow<Designer3DAutotestWindow>
    {
        ReplayModel3D? _model;
        string _caption = "";
        bool _reframe;

        internal Model3DView View { get; } = new();

        /// <summary>Time spent in the view's Display (building and queuing the frame's triangles), summed, and the frames counted.</summary>
        internal double DisplayMs { get; set; }
        internal int DisplayFrames { get; set; }

        internal static Designer3DAutotestWindow GetInstance()
            => _uiState.TryGetUniqueWindow<Designer3DAutotestWindow>(out var window) ? window : _uiState.AddUniqueWindow(new Designer3DAutotestWindow());

        /// <summary>Shows <paramref name="model"/>, framed afresh.</summary>
        internal void Show(ReplayModel3D model, string caption)
        {
            _model = model;
            _caption = caption;
            _reframe = true;
        }

        internal override void Display()
        {
            if (!IsActive || _model == null)
                return;
            var viewport = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(viewport.WorkPos + new Vector2(30, 30));
            ImGui.SetNextWindowSize(viewport.WorkSize - new Vector2(60, 60));
            if (ImGui.Begin("Designer 3D (autotest)###designer-3d-autotest", ref IsActive, ImGuiWindowFlags.NoCollapse))
            {
                var avail = ImGui.GetContentRegionAvail();
                long start = Stopwatch.GetTimestamp();
                View.Display("designer-3d-autotest", _model, new Vector2(avail.X, avail.Y), _caption, _reframe);
                DisplayMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                DisplayFrames++;
                _reframe = false;
            }
            ImGui.End();
        }
    }
}
