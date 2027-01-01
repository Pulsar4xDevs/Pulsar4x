using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;
using SDL3;

namespace Pulsar4X.Client
{
    /// <summary>
    /// SM: a system map of a previewed (unbuilt) star in its own window, drawn like the main screen's system map. The
    /// main screen keeps showing the live game. The map is drawn from the preview's plain data only (see
    /// <see cref="SmPreviewMapView"/>), so opening, panning, zooming and closing it cannot change the real game.
    /// Closing the window drops the data, the image and the texture.
    /// </summary>
    public class SmSystemPreviewMapWindow : UniquePulsarGuiWindow<SmSystemPreviewMapWindow>
    {
        SmPreviewMapView? _view;
        IntPtr _texture;
        bool _showLabels = true;
        string? _error;
        // Set when the map shows a hosted game's SM snapshot (from the host console): it is not tied to the in-process SM mode,
        // and its heading says what it is instead of "a generated star".
        bool _standalone;
        string? _heading;

        private SmSystemPreviewMapWindow() { }

        internal static SmSystemPreviewMapWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<SmSystemPreviewMapWindow>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new SmSystemPreviewMapWindow());
        }

        /// <summary>Shows <paramref name="preview"/>, replacing whatever was shown.</summary>
        internal void Show(SmSystemPreview preview, string? heading = null, bool standalone = false)
        {
            Close();
            _error = null;
            _standalone = standalone;
            _heading = heading;
            try
            {
                _view = new SmPreviewMapView(preview, _uiState.UserOrbitSettingsMtx);
            }
            catch (Exception e)
            {
                _error = e.Message;
            }
            SetActive(true);
        }

        internal bool IsShowing(int starId) => IsActive && _view?.Preview.StarId == starId;

        internal override void Display()
        {
            if (!IsActive || (!_standalone && !_uiState.SMenabled))
            {
                if (_view != null || _texture != IntPtr.Zero) Close();
                IsActive = false;
                return;
            }

            ImGui.SetNextWindowSize(new Vector2(760, 620), ImGuiCond.FirstUseEver);
            string title = "Preview map: " + (_view?.Preview.Name ?? "-") + "###sm-preview-map";
            using (var w = Window.Scope(title, ref IsActive, _flags))
            {
                if (w.Visible)
                    DisplayMap();
            }
            if (!IsActive)
                Close();
        }

        void DisplayMap()
        {
            if (_error != null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                ImGui.TextUnformatted(_error);
                ImGui.PopStyleColor();
                return;
            }
            var view = _view;
            if (view == null)
            {
                ImGui.TextUnformatted("No preview to show.");
                return;
            }

            var preview = view.Preview;
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(_heading ?? ("Star " + preview.StarId.ToString(CultureInfo.InvariantCulture) + " as it would be generated on "
                + preview.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ". Throwaway: not part of the game, never saved."));
            ImGui.PopStyleColor();
            if (ImGui.Button("Fit"))
                view.Fit();
            ImGui.SameLine();
            ImGui.Checkbox("Labels", ref _showLabels);
            ImGui.SameLine();
            ImGui.TextUnformatted("Zoom " + view.Camera.ZoomLevel.ToString("0.##", CultureInfo.InvariantCulture) + " px/AU");
            ImGui.SameLine();
            ImGui.TextDisabled("(drag to pan, wheel to zoom)");

            var size = ImGui.GetContentRegionAvail();
            int width = Math.Max(16, (int)size.X), height = Math.Max(16, (int)size.Y);
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##sm-preview-map-canvas", new Vector2(width, height));
            bool hovered = ImGui.IsItemHovered();
            var io = ImGui.GetIO();
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                view.Camera.WorldOffset_m(-io.MouseDelta.X, -io.MouseDelta.Y);
            if (hovered && Math.Abs(io.MouseWheel) > 0.01f)
            {
                int mx = (int)(io.MousePos.X - origin.X), my = (int)(io.MousePos.Y - origin.Y);
                if (io.MouseWheel > 0) view.Camera.ZoomIn(mx, my);
                else view.Camera.ZoomOut(mx, my);
            }

            try
            {
                if (view.Render(width, height) || _texture == IntPtr.Zero)
                    Upload(view);
            }
            catch (Exception e)
            {
                _error = e.Message;
                return;
            }
            if (_texture == IntPtr.Zero)
                return;

            var draw = ImGui.GetWindowDrawList();
            draw.AddImage(_texture.ToTextureRef(), origin, origin + new Vector2(width, height));
            draw.PushClipRect(origin, origin + new Vector2(width, height), true);
            if (_showLabels)
            {
                uint colour = ImGui.GetColorU32(ImGuiCol.Text);
                foreach (var (id, x, y) in view.ScreenPoints())
                {
                    if (!view.InView(x, y)) continue;
                    draw.AddText(origin + new Vector2((float)x + 8, (float)y - 6), colour, view.Entity(id).Name);
                }
            }
            draw.PopClipRect();

            if (hovered)
            {
                double mx = io.MousePos.X - origin.X, my = io.MousePos.Y - origin.Y;
                if (SmPreviewMapModel.Nearest(view.ScreenPoints(), mx, my, 12) is int id)
                    PlainText.Tooltip(SmPreviewMapModel.Describe(view.Entity(id)));
            }
        }

        // The view draws into its own surface; the window turns that into a texture on the main renderer to show it.
        void Upload(SmPreviewMapView view)
        {
            if (view.Surface == IntPtr.Zero) return;
            ReleaseTexture();
            _texture = SDL.CreateTextureFromSurface(_uiState.ViewPort.Renderer, view.Surface);
            Rendering.SdlTextureTracker.TrackCreate(_texture, "SmPreviewMap");
            if (_texture == IntPtr.Zero)
                _error = "Could not show the preview map: " + SDL.GetError();
        }

        void ReleaseTexture()
        {
            if (_texture != IntPtr.Zero) { Rendering.SdlTextureTracker.TrackDestroy(_texture); SDL.DestroyTexture(_texture); }
            _texture = IntPtr.Zero;
        }

        /// <summary>Drops the preview data, the image and the texture.</summary>
        void Close()
        {
            ReleaseTexture();
            _view?.Dispose();
            _view = null;
        }
    }
}
