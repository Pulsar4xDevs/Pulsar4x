using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Damage;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// A view-only 3D view of a model (the X-ray renderer of the Hit Replay, <see cref="XRayRenderer"/>): left drag orbits, right or
    /// middle drag pans, the wheel zooms, a double-click frames the model again. Nothing in it can be moved. Used by the ship
    /// designer, the component designer and the colony layout screen, each with its own instance (its own camera).
    /// </summary>
    public sealed class Model3DView
    {
        readonly XRayRenderer _xray = new();
        readonly XRayRaster _raster = new();
        static readonly uint Background = XRayRenderer.Rgba(0.04f, 0.05f, 0.07f, 1);
        readonly XRayCamera _camera = new();
        readonly XRayOptions _options = new() { HullColour = XRayHullColour.Plain, HullAlpha = 0.18f, ModuleAlpha = 1, ShowCallouts = false };
        ReplayModel3D? _framed;
        DamageReplay? _replay;
        ReplayModel3D? _replayModel;
        // What the last frame's triangles were built for: the same model, camera, canvas and options draw the same triangles again.
        BuildKey? _built;

        readonly record struct BuildKey(ReplayModel3D Model, Vector3 Target, float Yaw, float Pitch, float Distance, float Fov,
            Vector2 Origin, Vector2 Canvas, float HullAlpha, float ModuleAlpha, bool Wire, float EngineThrottle, double ShuttleTime,
            bool Clearance, string? Selected);

        /// <summary>The camera, for a caller that wants to set a view (screenshots, tests).</summary>
        public XRayCamera Camera => _camera;

        /// <summary>Hull transparency, 0..1.</summary>
        public float HullAlpha
        {
            get => _options.HullAlpha;
            set => _options.HullAlpha = value;
        }

        /// <summary>Plumes job: a preview of the engines firing (the "Burn" box and its throttle), share of full thrust; 0 off.
        /// Shown only for a model with engine nozzles (<see cref="EngineNozzles"/>).</summary>
        public float EngineThrottle
        {
            get => _burn ? _burnThrottle : 0f;
            set
            {
                _burn = value > 0;
                if (value > 0)
                    _burnThrottle = Math.Clamp(value, 0.01f, 1f);
            }
        }

        bool _burn;
        float _burnThrottle = 1f;
        ReplayModel3D? _nozzleModel;
        bool _hasNozzles;

        /// <summary>
        /// Shuttle job: the shown design's shuttlebays (<see cref="Pulsar4X.Storage.CargoShuttles.BaysOf"/>), set by the ship designer;
        /// with any, the "Shuttles" box previews its cargo shuttles flying out of the bay and back, as the map draws them during a
        /// cargo transfer.
        /// </summary>
        public IReadOnlyList<ShuttleBay> ShuttleBays { get; set; } = Array.Empty<ShuttleBay>();

        /// <summary>
        /// The shown design's cargo hatches and refuelling nodes (<see cref="Pulsar4X.Storage.CargoShuttles.DockingPointsOf"/>), set by
        /// the ship designer. A ship with these and no shuttlebay has the "Shuttles" box too: it previews a Spaceport's shuttles
        /// visiting them, as the map draws them. With neither: no box.
        /// </summary>
        public IReadOnlyList<DockingPoint> DockingPoints { get; set; } = Array.Empty<DockingPoint>();

        /// <summary>True when the design has something a cargo shuttle flies from or to, so the "Shuttles" box is shown.</summary>
        public bool HasShuttlePreview => ShuttleBays.Count > 0 || DockingPoints.Count > 0;

        /// <summary>
        /// Adds the shuttles the preview shows at <paramref name="time"/> (seconds) to <paramref name="b"/>: the ship's own out of its
        /// bays, or, without a bay, a Spaceport's, one to each cargo hatch and refuelling node up to four. Returns how many were added.
        /// </summary>
        internal int AddShuttles(ModelMeshBuilder b, double time)
        {
            int added = 0;
            foreach (var bay in ShuttleBays)
            {
                // ADA-341: as many as the map flies from this bay (its own shuttles), not the old rate-and-volume count.
                int count = CargoShuttle.CountFor(bay, bay.RateKgS);
                double progress = CargoShuttle.Looping(time, PreviewRoundTripS, count);
                added += CargoShuttle.AddFleet(b, bay, progress, count, 1, CargoShuttle.Target(bay, bay.X, bay.Y, 0), false);
            }
            if (ShuttleBays.Count == 0 && DockingPoints.Count > 0)
            {
                bool tanks = DockingPoints.Any(p => p.Fuel), hatches = DockingPoints.Any(p => !p.Fuel);
                int count = Math.Min(4, DockingPoints.Count);
                // The planet is far off to starboard, as below a ship in orbit.
                added += CargoShuttle.AddVisitors(b, DockingPoints, tanks, CargoShuttle.Looping(time, PreviewRoundTripS, count), count, 1,
                    0, -PreviewPlanetM, 0, 0, fuelAlongside: tanks && hatches);
            }
            return added;
        }

        /// <summary>How far off a visiting shuttle comes from in the preview, metres: near enough to be seen most of the way.</summary>
        const double PreviewPlanetM = 150;

        /// <summary>Shuttle job: the "Shuttles" preview is on.</summary>
        public bool ShowShuttles
        {
            get => _shuttles;
            set => _shuttles = value;
        }

        /// <summary>Shuttle job: the preview's clock (seconds) when set, for a still picture (screenshots); else ImGui's time.</summary>
        public double? ShuttleClock { get; set; }

        /// <summary>The preview's round trip, seconds of real time.</summary>
        public const double PreviewRoundTripS = 10;

        bool _shuttles;

        /// <summary>ADA-341: the shuttle docking zones to show as see-through boxes (set by the ship designer, with its "Bay zones" box).</summary>
        public IReadOnlyList<ClearanceZone> ClearanceZones { get; set; } = Array.Empty<ClearanceZone>();

        /// <summary>
        /// Set by the ship designer: a left click selects the part under the pointer (empty space clears it) and the selected part is
        /// highlighted. Null: the view only shows the model.
        /// </summary>
        public Model3DSelection? Selection { get; set; }

        /// <summary>The selected part's colour: the plan's selection colour.</summary>
        internal static readonly Vector3 SelectedColour = new(1f, 0.85f, 0.3f);

        readonly Model3DClick _click = new();
        readonly Model3DPicking _picking = new();
        (BuildKey Key, Vector2 Mouse)? _hoverKey;
        string? _hover;

        /// <summary>The hint under the caption.</summary>
        internal string Hint => Selection != null
            ? "click: select   drag: pan   right drag: orbit   wheel: zoom   double-click: frame"
            : "View only. drag: pan   right drag: orbit   wheel: zoom   double-click: frame";

        /// <summary>The hull's wire (the "Wire" box).</summary>
        public bool ShowWire
        {
            get => _options.ShowHullWire;
            set => _options.ShowHullWire = value;
        }

        /// <summary>
        /// Draws the toolbar (views and hull transparency) and the canvas, <paramref name="size"/> pixels in all. A new model keeps the
        /// camera's angle and distance unless <paramref name="reframe"/> (a different thing is shown).
        /// </summary>
        public void Display(string id, ReplayModel3D model, Vector2 size, string caption, bool reframe = false)
        {
            if (_framed == null || reframe)
            {
                _camera.Frame(model);
                _framed = model;
            }
            if (!ReferenceEquals(_replayModel, model))
            {
                _replayModel = model;
                _replay = DesignModel3D.ReplayOf(model);
            }

            if (ImGui.SmallButton("Front##" + id))
                _camera.SetView(0f, 8f);
            ImGui.SameLine();
            if (ImGui.SmallButton("Side##" + id))
                _camera.SetView(90f, 5f);
            ImGui.SameLine();
            if (ImGui.SmallButton("Top##" + id))
                _camera.SetView(90f, 89.5f);
            ImGui.SameLine();
            if (ImGui.SmallButton("Reset##" + id))
                _camera.Frame(model);
            ImGui.SameLine();
            // A ship with no armour, or a component on its own, has no hull to see through.
            bool noHull = model.Plates.Count == 0;
            ImGui.BeginDisabled(noHull);
            ImGui.SetNextItemWidth(100);
            DotSlider.SliderFloat("##hull-alpha-" + id, ref _options.HullAlpha, 0, 1, noHull ? "no hull" : "hull %.2f");
            ImGui.SameLine();
            ImGui.Checkbox("Wire##" + id, ref _options.ShowHullWire);
            ImGui.EndDisabled();
            if (!ReferenceEquals(_nozzleModel, model))
            {
                _nozzleModel = model;
                _hasNozzles = EngineNozzles.Of(model).Count > 0;
            }
            if (_hasNozzles)
            {
                ImGui.SameLine();
                ImGui.Checkbox("Burn##" + id, ref _burn);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Preview the engine plumes, as the map draws them while the engines fire.");
                if (_burn)
                {
                    ImGui.SameLine();
                    ImGui.SetNextItemWidth(90);
                    DotSlider.SliderFloat("##burn-throttle-" + id, ref _burnThrottle, 0.01f, 1f, "thrust %.2f");
                }
            }
            _options.EngineThrottle = _hasNozzles ? EngineThrottle : 0f;
            double shuttleTime = 0;
            _options.Shuttles = null;
            var overlay = new ModelMeshBuilder();
            if (HasShuttlePreview)
            {
                ImGui.SameLine();
                ImGui.Checkbox("Shuttles##" + id, ref _shuttles);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(ShuttleBays.Count > 0 ? "Preview the cargo shuttles, as the map draws them while the ship moves cargo."
                        : "Preview a Spaceport's shuttles bringing cargo and fuel, as the map draws them. This ship has no shuttlebay of its own.");
                if (_shuttles)
                {
                    shuttleTime = ShuttleClock ?? ImGui.GetTime();
                    AddShuttles(overlay, shuttleTime);
                }
            }
            ShuttleClearance.AddBoxes(overlay, ClearanceZones);
            if (_shuttles && HasShuttlePreview || ClearanceZones.Count > 0)
                _options.Shuttles = overlay.ToMesh();

            float top = ImGui.GetFrameHeightWithSpacing();
            var canvas = new Vector2(Math.Max(40f, size.X), Math.Max(40f, size.Y - top));
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##model3d-" + id, canvas, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
            bool hovered = ImGui.IsItemHovered();
            var io = ImGui.GetIO();
            if (ImGui.IsItemActive() && io.MouseDelta != Vector2.Zero)
            {
                // Map-zoom item 1: right drag orbits, left (and middle) drag pans, as on the system map.
                if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
                    _camera.Orbit(io.MouseDelta.X, io.MouseDelta.Y);
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseDown(ImGuiMouseButton.Middle))
                    _camera.Pan(io.MouseDelta.X, io.MouseDelta.Y);
            }
            if (hovered && io.MouseWheel != 0)
            {
                ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
                _camera.Zoom(io.MouseWheel);
            }
            if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                _camera.Frame(model);

            var selection = Selection;
            if (selection != null)
            {
                if (ImGui.IsItemActivated() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    _click.Press(io.MousePos, ignore: ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left));
                if (_click.Held)
                {
                    _click.Move(io.MousePos);
                    if (ImGui.IsMouseDown(ImGuiMouseButton.Right) || ImGui.IsMouseDown(ImGuiMouseButton.Middle))
                        _click.Cancel();
                    if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    {
                        if (_click.Release(io.MousePos) && hovered)
                        {
                            _camera.Update(origin, canvas);
                            selection.Selected = _picking.PartAt(_camera, _xray, model, _options, io.MousePos, s => selection.NameOf(s) != null);
                        }
                    }
                }
                string? chosen = selection.Selected;
                _options.ModuleColour = chosen != null ? s => s == chosen ? SelectedColour : null : null;
            }

            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + canvas, true);
            // Built again only when something seen changes (a camera move, the canvas, the options, a new model); a still view
            // draws last frame's triangles.
            var key = new BuildKey(model, _camera.Target, _camera.Yaw, _camera.Pitch, _camera.Distance, _camera.FovDeg, origin, canvas,
                _options.HullAlpha, _options.ModuleAlpha, _options.ShowHullWire, _options.EngineThrottle, shuttleTime, ClearanceZones.Count > 0, selection?.Selected);
            if (_built != key)
            {
                FrameStages.Add("model3d.rebuilds", System.Diagnostics.Stopwatch.GetTimestamp());
                _camera.Update(origin, canvas);
                _xray.Build(_camera, _replay!, 0, _options);
                _raster.Paint(_xray, origin, canvas, Background);
                _built = key;
            }
            // Painted on the CPU into one opaque picture, background and all (XRayRaster); without a renderer, the background and
            // triangles go to ImGui. There, ImGui's anti-aliased fill would double their vertices and draw a seam where two meet.
            if (!_raster.Draw(draw, origin))
            {
                draw.AddRectFilled(origin, origin + canvas, Background);
                var flags = draw.Flags;
                draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
                _xray.Draw(draw);
                draw.Flags = flags;
            }
            if (selection?.Selected is { } selected)
                DrawSelected(draw, model, selected);
            draw.AddText(origin + new Vector2(6, 4), XRayRenderer.Rgba(0.8f, 0.8f, 0.8f, 1), caption);
            draw.AddText(origin + new Vector2(6, 22), XRayRenderer.Rgba(0.6f, 0.6f, 0.6f, 1), Hint);
            draw.PopClipRect();
            if (selection != null && hovered && !ImGui.IsAnyMouseDown())
            {
                var hoverKey = (key, io.MousePos);
                if (_hoverKey != hoverKey)
                {
                    _hoverKey = hoverKey;
                    _hover = _picking.PartAt(_camera, _xray, model, _options, io.MousePos, s => selection.NameOf(s) != null);
                }
                if (_hover != null && selection.NameOf(_hover) is { } name)
                    DisplayHelpers.SetTooltipUnformatted(name);
            }
        }

        /// <summary>The selected part's rims and a frame around it, over everything, so it shows where other parts hide it.</summary>
        void DrawSelected(ImDrawListPtr draw, ReplayModel3D model, string slotId)
        {
            int index = -1;
            for (int i = 0; i < model.Modules.Count; i++)
                if (model.Modules[i].SlotId == slotId)
                {
                    index = i;
                    break;
                }
            if (index < 0)
                return;
            uint colour = Rgba(SelectedColour, 1f);
            var (min, max) = _picking.BoundsOf(_xray, model, _options, index);
            Vector2 low = new(float.MaxValue), high = new(float.MinValue);
            void Take(Vector3 p)
            {
                if (_camera.Project(p, out var s, out _))
                {
                    low = Vector2.Min(low, s);
                    high = Vector2.Max(high, s);
                }
            }
            if (_xray.MeshOf(model, index, _options) is { } mesh)
            {
                foreach (var p in mesh.Points)
                    Take(p);
                uint rim = Rgba(SelectedColour, 0.7f);
                foreach (var (a, b) in mesh.Rims)
                    if (_camera.Project(mesh.Points[a], out var sa, out _) && _camera.Project(mesh.Points[b], out var sb, out _))
                        draw.AddLine(sa, sb, rim, 1.5f);
            }
            else
                for (int k = 0; k < 8; k++)
                    Take(new Vector3((k & 1) == 0 ? min.X : max.X, (k & 2) == 0 ? min.Y : max.Y, (k & 4) == 0 ? min.Z : max.Z));
            if (low.X > high.X)
                return;
            low -= new Vector2(4);
            high += new Vector2(4);
            float arm = Math.Clamp(MathF.Min(high.X - low.X, high.Y - low.Y) * 0.3f, 4f, 14f);
            foreach (var (corner, sx, sy) in new[] { (low, 1f, 1f), (new Vector2(high.X, low.Y), -1f, 1f), (new Vector2(low.X, high.Y), 1f, -1f), (high, -1f, -1f) })
            {
                draw.AddLine(corner, corner + new Vector2(arm * sx, 0), colour, 2f);
                draw.AddLine(corner, corner + new Vector2(0, arm * sy), colour, 2f);
            }
        }

        static uint Rgba(Vector3 c, float a) => XRayRenderer.Rgba(c.X, c.Y, c.Z, a);
    }
}
