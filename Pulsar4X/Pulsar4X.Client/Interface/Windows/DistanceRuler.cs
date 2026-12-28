using System;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;
using SDL3;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Client
{
    class DistanceRuler : UniquePulsarGuiWindow<DistanceRuler>
    {
        //measuring variables
        //measuring booleans
        private bool _measuring = false;
        private bool _firstClickDone = false;
        //~measuring booleans
        private Orbital.Vector3 _firstClick;
        private float _mouseDownX;
        private float _mouseDownY;
        private bool _mouseDownForMeasure;
        //~measuring variables

        /// <summary>Same threshold as map pan: a longer left-drag is a pan, not a measure click.</summary>
        internal const float ClickDragThreshold = 5f;

        internal static bool IsClickNotDrag(float dx, float dy, float threshold = ClickDragThreshold)
            => (dx * dx + dy * dy) <= threshold * threshold;

        private void _stopMeasuring()
        {
            _measuring = false;
            _firstClickDone = false;
            _mouseDownForMeasure = false;
        }


        private DistanceRuler() {
            //_flags = ImGuiWindowFlags.NoCollapse;

            var mainWin = (PulsarMainWindow)_uiState.ViewPort;
            mainWin.MouseButtonDownOccured += (object? sender, SDL.Event e) => {
                if (e.Button.Button == 1 && _measuring)
                {
                    _mouseDownX = e.Motion.X;
                    _mouseDownY = e.Motion.Y;
                    _mouseDownForMeasure = true;
                }
            };
            mainWin.MouseButtonUpOccured += (object? sender, SDL.Event e) => {
                if (_uiState.WindowManager.UniqueWindows.ContainsKey(typeof(DistanceRuler)) &&
                        e.Button.Button == 1 &&
                        _measuring &&
                        _mouseDownForMeasure)
                {
                    _mouseDownForMeasure = false;
                    float dx = e.Motion.X - _mouseDownX;
                    float dy = e.Motion.Y - _mouseDownY;
                    // A left-drag pan must not place or finish a measure point.
                    if (!IsClickNotDrag(dx, dy))
                        return;

                    if (!_firstClickDone)
                    {
                        _firstClick = _uiState.Camera.MouseWorldCoordinate_m();
                        _firstClickDone = true;
                    }
                    else
                    {
                        _stopMeasuring();
                    }
                }
            };
        }

        internal static DistanceRuler GetInstance() {
            if(_uiState.WindowManager.TryGetUniqueWindow<DistanceRuler>(out var window))
            {
                return window;
            }

            return _uiState.WindowManager.AddUniqueWindow(new DistanceRuler());
        }

        internal override void Display()
        {
            if (!IsActive)
            {
                _stopMeasuring();
                return;
            }

            using (var w = Window.Scope("Map Scale", ref IsActive, _flags))
            {
                if (w.Visible)
                {
                    //displays the size in meters of the current screen area account for zoom and window dimensions
                    var windowCornerInWorldCoordinate = _uiState.Camera.WorldCoordinate_m(
                            _uiState.ViewPort.Size.Width,
                            _uiState.ViewPort.Size.Height);

                    ImGui.Text("Current screen is:");
                    ImGui.TextUnformatted(Stringify.Distance(((windowCornerInWorldCoordinate.X - _uiState.Camera.CameraWorldPosition.X)*2))+" wide.");
                    ImGui.TextUnformatted(Stringify.Distance((-(windowCornerInWorldCoordinate.Y - _uiState.Camera.CameraWorldPosition.Y)*2))+" tall.");
                    //ImGui.Text((_uiState.Camera.WorldCoordinate_m((int)_uiState.Camera.ViewPortSize.X, (int)_uiState.Camera.ViewPortSize.Y).X - _uiState.Camera.CameraWorldPosition_m.X).ToString());
                    var mpp = _uiState.Camera.WorldDistance_m(1);
                    /* I can't math. why can't I math?
                    var lightMetersPerS = 299792458;
                    var lightsecondsPerMeter = 3.33564e-9;
                    var lspp = lightsecondsPerMeter * mpp;
                    var ppls = mpp / 299792458;
                    ImGui.TextUnformatted("Meters Per Pixel: " + mpp);
                    ImGui.TextUnformatted("Light Seconds Per Pixel: " + lspp);
                    ImGui.TextUnformatted("Pixels Per Light Second: " + ppls);
                    */
                    //the measure button, when clicked class starts listening for first mouse click to start measuring stick, wherever the mouse goes after that is the other end of the measuring stick.
                    if (ImGui.Button("Measure"))
                    {
                        _measuring = true;
                    }
                    //if the first click hasnt been done but the Measure button has been clicked, then display tooltip indicating you are measuring.
                    if (_measuring && !_firstClickDone)
                    {
                        ImGui.SetTooltip("measuring...");
                    }
                    //if the first click has already been done, then start showing distance and draw line between first click and the latest mouse position
                    else if (_firstClickDone)
                    {
                        Orbital.Vector3 lastMousePos = _uiState.Camera.MouseWorldCoordinate_m();
                        var firstView = _uiState.Camera.ViewCoordinate_m(_firstClick);
                        System.Numerics.Vector2 lastMousePosInViewCoord = ImGui.GetMousePos();

                        SDL.SetRenderDrawColor(_uiState.SDLRendererPtr, 255,255,255,255);
                        SDL.RenderLine(_uiState.SDLRendererPtr, firstView.X, firstView.Y, lastMousePosInViewCoord.X, lastMousePosInViewCoord.Y);
                        double metricDistance = Math.Sqrt(Math.Pow(_firstClick.X - lastMousePos.X, 2) + Math.Pow(_firstClick.Y - lastMousePos.Y, 2));
                        string tooltipString = Stringify.Distance(metricDistance);
                        PlainText.Tooltip(tooltipString);
                    }
            
                }
            }

        }
    }
}
