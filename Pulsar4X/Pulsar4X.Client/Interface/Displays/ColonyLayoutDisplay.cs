using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Draws a colony's site in 3D, view only, in the Layout tab. The host implements it on its lifecycle (it has the engine and the
    /// 3D renderer); without it the tab has no 3D view.
    /// </summary>
    public interface IColonySite3DView
    {
        /// <summary>The colony's installations in 3D, <paramref name="size"/> pixels, with the view's own buttons above it.</summary>
        void DisplayColonySite3D(int colonyId, Vector2 size);
    }

    /// <summary>
    /// The colony window's Layout tab, two views (three with a host's <see cref="IColonySite3DView"/>). Plan: the colony's installations on their surface strip, top-down with north
    /// up; each lot is a grid of copies of its facility drawn with the facility's shape zones in its kind's colour. Far out,
    /// cells and then whole lots are drawn as plain rectangles, so a colony with many installations stays cheap. Side: the
    /// colony side-on, looking north, every lot's columns in one street on regolith and bedrock, each drawn with its facility's
    /// side elevation, pits dug into the ground (the scene a strike from orbit is resolved on). In both, the wheel zooms about
    /// the mouse, dragging pans, Fit shows everything; hover a facility for its name and stats and the zone under the mouse.
    /// </summary>
    public sealed class ColonyLayoutDisplay
    {
        static readonly Vector4 Ground = new(0.10f, 0.09f, 0.08f, 1f);
        static readonly Vector4 Sky = new(0.06f, 0.07f, 0.10f, 1f);
        static readonly Vector4 RegolithColour = new(0.36f, 0.29f, 0.22f, 1f);
        static readonly Vector4 RockColour = new(0.24f, 0.22f, 0.21f, 1f);

        int _colonyId = -1;
        bool _fit = true;
        bool _side;
        bool _fitSide = true;
        bool _show3D;
        ColonyLayoutCamera _camera;
        ColonyLayoutCamera _sideCamera;

        // Prefab drop pods 1219: the newest drop-pod landing seen per colony, and the salvo being shown.
        readonly System.Collections.Generic.Dictionary<int, int> _seenLanding = new();
        DropPodLandingAnimation? _drop;
        int _dropColonyId = -1;
        string _dropCaption = "";

        /// <summary>How long ago (game time) a landing may be and still play when the colony is first shown.</summary>
        static readonly TimeSpan RecentLanding = TimeSpan.FromHours(6);

        /// <param name="view3D">The host's 3D view of the site; null: no 3D button.</param>
        /// <param name="landings">Prefab drop pods 1219: the colony's recent drop-pod landings; a new one plays in the side view.</param>
        public void Display(int colonyId, ColonyLayoutView view, IColonySite3DView? view3D, DropPodLandingsView? landings = null)
        {
            if (colonyId != _colonyId)
            {
                _colonyId = colonyId;
                _fit = true;
                _fitSide = true;
            }
            UpdateDropPods(colonyId, landings);
            bool dropping = _drop != null && _dropColonyId == colonyId && _drop.Running(ImGui.GetTime());
            int installed = view.Lots.Sum(l => l.Count);
            if (view.Lots.Count == 0 && !dropping)
            {
                ImGui.TextColored(Styles.DescriptiveColor, "No installations.");
                ReplayButton(colonyId, landings, sameLine: true);
                return;
            }
            if (view.Lots.Count == 0)
            {
                // A bare colony with drop pods coming down: the empty ground, side on.
                PlainText.Colored(DropPodCaptionColour, _dropCaption);
                DisplaySide(view, EmptySide);
                return;
            }
            if (ImGui.RadioButton("Plan", !_side && !_show3D))
                (_side, _show3D) = (false, false);
            ImGui.SameLine();
            if (view.Side != null && ImGui.RadioButton("Side", _side && !_show3D))
                (_side, _show3D) = (true, false);
            if (view.Side == null)
                _side = false;
            if (view3D != null)
            {
                ImGui.SameLine();
                if (ImGui.RadioButton("3D", _show3D))
                    _show3D = true;
            }
            else
                _show3D = false;
            ImGui.SameLine();
            if (_show3D)
            {
                ImGui.TextUnformatted($"{installed:N0} installations of {view.Lots.Count} designs");
                var room = ImGui.GetContentRegionAvail();
                view3D!.DisplayColonySite3D(colonyId, new Vector2(Math.Max(100f, room.X), Math.Max(120f, room.Y - ImGui.GetFrameHeightWithSpacing() - 2f)));
                return;
            }
            if (_side)
                ImGui.TextUnformatted($"{installed:N0} installations of {view.Lots.Count} designs in a street {ColonyLayoutMath.Metres(view.Side!.LengthM)} long, looking north");
            else
                ImGui.TextUnformatted($"{installed:N0} installations of {view.Lots.Count} designs on a strip {ColonyLayoutMath.Metres(view.LengthM)} x {ColonyLayoutMath.Metres(view.WidthM)}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Fit"))
            {
                if (_side)
                    _fitSide = true;
                else
                    _fit = true;
            }
            ReplayButton(colonyId, landings, sameLine: true);
            ImGui.SameLine();
            ImGui.TextColored(Styles.DescriptiveColor, "(wheel: zoom, drag: pan, hover: details)");
            if (_side && dropping)
                PlainText.Colored(DropPodCaptionColour, _dropCaption);
            if (_side)
            {
                DisplaySide(view, view.Side!);
                return;
            }

            var avail = ImGui.GetContentRegionAvail();
            var size = new Vector2(Math.Max(100f, avail.X), Math.Max(120f, avail.Y - 2f));
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##colony-layout-canvas", size);
            bool hovered = ImGui.IsItemHovered();
            float cx = origin.X + size.X / 2, cy = origin.Y + size.Y / 2;

            var saved = view.Saved;
            if (_fit)
            {
                _camera = saved != null && saved.Plots.Count > 0 ? FitSaved(saved, size.X, size.Y) : ColonyLayoutMath.Fit(view, size.X, size.Y);
                _fit = false;
            }
            var io = ImGui.GetIO();
            if (hovered && io.MouseWheel != 0)
            {
                var (wx, wy) = _camera.ToWorld(io.MousePos.X, io.MousePos.Y, cx, cy);
                _camera = ColonyLayoutMath.ZoomAbout(_camera, Math.Pow(1.2, io.MouseWheel), wx, wy);
            }
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                var d = io.MouseDelta;
                _camera = _camera with { CentreX = _camera.CentreX - d.X / _camera.PxPerM, CentreY = _camera.CentreY + d.Y / _camera.PxPerM };
            }

            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + size, true);
            draw.AddRectFilled(origin, origin + size, U32(Ground));
            DrawGrid(draw, origin, size, cx, cy, _camera);

            // The saved layout, at its saved positions and angles; the strip below is only for a colony without one.
            if (saved != null)
            {
                DrawSaved(draw, view, saved, cx, cy);
                ScaleBar(draw, origin, size, _camera, "N ^");
                draw.PopClipRect();
                if (hovered)
                {
                    var (wx, wy) = _camera.ToWorld(io.MousePos.X, io.MousePos.Y, cx, cy);
                    if (ColonyLayoutMath.SavedPlotAt(saved, wx, wy) is { } plot)
                        PlainText.Tooltip(ColonyLayoutMath.SavedTooltip(view, plot));
                }
                return;
            }

            var strip0 = _camera.ToScreen(-view.LengthM / 2, view.WidthM / 2, cx, cy);
            var strip1 = _camera.ToScreen(view.LengthM / 2, -view.WidthM / 2, cx, cy);
            draw.AddRect(strip0, strip1, U32(new Vector4(1, 1, 1, 0.25f)));

            if (view.River is { } river)
                draw.AddRectFilled(_camera.ToScreen(river.MinX, river.MaxY, cx, cy), _camera.ToScreen(river.MaxX, river.MinY, cx, cy), U32(new Vector4(0.22f, 0.42f, 0.58f, 1)));
            foreach (var road in view.Roads ?? Array.Empty<ColonyRoadView>())
                draw.AddRectFilled(_camera.ToScreen(road.MinX, road.MaxY, cx, cy), _camera.ToScreen(road.MaxX, road.MinY, cx, cy),
                    U32(road.Bridge ? new Vector4(0.80f, 0.78f, 0.72f, 1) : new Vector4(0.42f, 0.40f, 0.36f, 1)));

            foreach (var lot in view.Lots)
                DrawLot(draw, lot, origin, size, cx, cy);

            ScaleBar(draw, origin, size, _camera, "N ^");
            draw.PopClipRect();

            if (hovered)
            {
                var (wx, wy) = _camera.ToWorld(io.MousePos.X, io.MousePos.Y, cx, cy);
                if (ColonyLayoutMath.HitTest(view, wx, wy) is { } hit)
                    PlainText.Tooltip(ColonyLayoutMath.Tooltip(hit));
            }
        }

        /// <summary>The camera on the saved layout's built and reserved ground, which is about the colony's site, not the origin of the strip.</summary>
        static ColonyLayoutCamera FitSaved(ColonySavedLayoutView saved, double canvasW, double canvasH)
        {
            var points = saved.Plots.SelectMany(ColonyLayoutMath.Corners).Concat(saved.Outlines.SelectMany(o => o.Polygon)).ToList();
            double minX = points.Min(p => p.X), maxX = points.Max(p => p.X), minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
            double ppm = ColonyLayoutMath.FitFraction * Math.Min(Math.Max(canvasW, 1) / Math.Max(maxX - minX, 1), Math.Max(canvasH, 1) / Math.Max(maxY - minY, 1));
            return new ColonyLayoutCamera((minX + maxX) / 2, (minY + maxY) / 2, ppm);
        }

        /// <summary>
        /// The saved layout: rivers, faint reserved outlines (complexes, growth corridors, approach zones), curved roads with straight
        /// pale-stone bridges, the one shared runway (drawn once a Spaceport or Airfield of its complex is built), reserved member slots as
        /// faint outlines, built plots turned at their saved angles, and the launch pads with their stored downrange headings.
        /// </summary>
        void DrawSaved(ImDrawListPtr draw, ColonyLayoutView view, ColonySavedLayoutView saved, float cx, float cy)
        {
            Vector2[] Screen(IEnumerable<ColonyPointView> points) => points.Select(p => _camera.ToScreen(p.X, p.Y, cx, cy)).ToArray();
            float px = (float)_camera.PxPerM;
            foreach (var river in saved.Rivers)
            {
                var line = Screen(river.Centre);
                var colour = river.Kind == "Lava" ? new Vector4(0.85f, 0.35f, 0.12f, 1) : river.Kind == "Frozen" ? new Vector4(0.80f, 0.88f, 0.94f, 1) : new Vector4(0.24f, 0.47f, 0.80f, 1);
                if (line.Length > 1)
                    draw.AddPolyline(ref line[0], line.Length, U32(colour), ImDrawFlags.None, Math.Max(2f, (float)(2 * river.HalfWidthM) * px));
            }
            foreach (var outline in saved.Outlines)
            {
                var poly = Screen(outline.Polygon);
                if (poly.Length < 3)
                    continue;
                if (outline.Kind == "Graded")
                {
                    // A pad graded flat by earthworks: pale levelled ground inside a brown cut-and-fill embankment.
                    draw.AddConvexPolyFilled(ref poly[0], poly.Length, U32(new Vector4(0.80f, 0.75f, 0.59f, 0.45f)));
                    draw.AddPolyline(ref poly[0], poly.Length, U32(new Vector4(0.51f, 0.37f, 0.22f, 0.85f)), ImDrawFlags.Closed, 3f);
                    continue;
                }
                var colour = outline.Kind switch
                {
                    "Corridor" => new Vector4(0.98f, 0.86f, 0.47f, 0.45f),
                    "Approach" => new Vector4(0.94f, 0.43f, 0.43f, 0.45f),
                    "LaunchCorridor" => new Vector4(0.94f, 0.63f, 0.90f, 0.45f),
                    _ => new Vector4(1, 1, 1, 0.45f),
                };
                draw.AddPolyline(ref poly[0], poly.Length, U32(colour), ImDrawFlags.Closed, 1.5f);
            }
            foreach (var road in saved.Roads.OrderBy(r => r.Kind == "Regional" ? 0 : 1))
            {
                var line = Screen(road.Points);
                if (line.Length > 1)
                    draw.AddPolyline(ref line[0], line.Length, U32(road.Kind == "Regional" ? new Vector4(0.37f, 0.37f, 0.39f, 1) : new Vector4(0.47f, 0.47f, 0.49f, 1)),
                        ImDrawFlags.None, Math.Max(2f, (float)road.WidthM * px));
                foreach (var bridge in road.Bridges)
                    draw.AddLine(_camera.ToScreen(bridge.From.X, bridge.From.Y, cx, cy), _camera.ToScreen(bridge.To.X, bridge.To.Y, cx, cy),
                        U32(new Vector4(0.88f, 0.84f, 0.75f, 1)), Math.Max(3f, (float)road.WidthM * px + 2f));
            }
            var designs = view.Lots.GroupBy(l => l.DesignId).ToDictionary(g => g.Key, g => g.First());
            foreach (var plot in saved.Plots.OrderBy(p => p.Role == "runway" ? 0 : 1))
            {
                var envelope = Screen(ColonyLayoutMath.Corners(plot));
                if (plot.Role == "runway")
                {
                    bool drawn = ColonyLayoutMath.RunwayDrawn(saved, plot);
                    draw.AddConvexPolyFilled(ref envelope[0], envelope.Length, U32(new Vector4(0.24f, 0.24f, 0.26f, drawn ? 1 : 0.25f)));
                    continue;
                }
                if (plot.Status != "Built" || plot.FootprintCentre == null)
                {
                    draw.AddPolyline(ref envelope[0], envelope.Length, U32(new Vector4(1, 1, 1, 0.35f)), ImDrawFlags.Closed, 1f);
                    continue;
                }
                var kind = ColonyLayoutMath.KindColour(plot.DesignId != null && designs.TryGetValue(plot.DesignId, out var lot) ? lot.Kind : plot.Role);
                var footprint = Screen(ColonyLayoutMath.FootprintCorners(plot));
                draw.AddConvexPolyFilled(ref footprint[0], footprint.Length, U32(kind with { W = 0.8f }));
                draw.AddPolyline(ref footprint[0], footprint.Length, U32(new Vector4(0, 0, 0, 0.8f)), ImDrawFlags.Closed, 1f);
            }
            foreach (var pad in saved.LaunchPads)
            {
                var at = _camera.ToScreen(pad.Position.X, pad.Position.Y, cx, cy);
                draw.AddCircleFilled(at, 3f, U32(new Vector4(0.95f, 0.95f, 0.95f, 1)));
                var to = at + new Vector2((float)Math.Cos(pad.DownrangeRad), -(float)Math.Sin(pad.DownrangeRad)) * 14f;
                draw.AddLine(at, to, U32(new Vector4(0.95f, 0.95f, 0.95f, 0.7f)), 1.5f);
            }
        }

        void DisplaySide(ColonyLayoutView view, ColonySideView side)
        {
            var avail = ImGui.GetContentRegionAvail();
            var size = new Vector2(Math.Max(100f, avail.X), Math.Max(120f, avail.Y - 2f));
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##colony-side-canvas", size);
            bool hovered = ImGui.IsItemHovered();
            float cx = origin.X + size.X / 2, cy = origin.Y + size.Y / 2;

            bool dropping = _drop != null && _dropColonyId == _colonyId && _drop.Running(ImGui.GetTime());
            if (_fitSide)
            {
                _sideCamera = dropping ? FitSideWithDrop(side, _drop!, size.X, size.Y) : ColonyLayoutMath.FitSide(side, size.X, size.Y);
                _fitSide = false;
            }
            var io = ImGui.GetIO();
            if (hovered && io.MouseWheel != 0)
            {
                var (wx, wy) = _sideCamera.ToWorld(io.MousePos.X, io.MousePos.Y, cx, cy);
                _sideCamera = ColonyLayoutMath.ZoomAbout(_sideCamera, Math.Pow(1.2, io.MouseWheel), wx, wy);
            }
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                var d = io.MouseDelta;
                _sideCamera = _sideCamera with { CentreX = _sideCamera.CentreX - d.X / _sideCamera.PxPerM, CentreY = _sideCamera.CentreY + d.Y / _sideCamera.PxPerM };
            }

            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + size, true);
            draw.AddRectFilled(origin, origin + size, U32(Sky));
            // The ground across the whole canvas: regolith over bedrock.
            float surface = _sideCamera.ToScreen(0, 0, cx, cy).Y;
            float regolithBottom = _sideCamera.ToScreen(0, -side.RegolithM, cx, cy).Y;
            float groundBottom = _sideCamera.ToScreen(0, -side.GroundDepthM, cx, cy).Y;
            draw.AddRectFilled(new Vector2(origin.X, surface), new Vector2(origin.X + size.X, regolithBottom), U32(RegolithColour));
            draw.AddRectFilled(new Vector2(origin.X, regolithBottom), new Vector2(origin.X + size.X, groundBottom), U32(RockColour));
            DrawGrid(draw, origin, size, cx, cy, _sideCamera);
            draw.AddLine(new Vector2(origin.X, surface), new Vector2(origin.X + size.X, surface), U32(new Vector4(0.8f, 0.7f, 0.55f, 0.8f)));

            foreach (var lot in side.Lots)
            {
                if (lot.Lot >= 0 && lot.Lot < view.Lots.Count)
                    DrawSideLot(draw, view.Lots[lot.Lot], lot, origin, size, cx, cy);
            }

            if (dropping)
            {
                // The salvo comes down beside the street, east of it, from the top of the view.
                double topM = _sideCamera.ToWorld(0, origin.Y, cx, cy).Y;
                _drop!.Draw(draw, _sideCamera, cx, cy, DropZoneX(side, _drop), Math.Max(topM, 10), ImGui.GetTime());
            }

            ScaleBar(draw, origin, size, _sideCamera, "looking north, up ^");
            draw.PopClipRect();

            if (hovered)
            {
                var (wx, wy) = _sideCamera.ToWorld(io.MousePos.X, io.MousePos.Y, cx, cy);
                if (ColonyLayoutMath.HitTestSide(view, wx, wy) is { } hit)
                    PlainText.Tooltip(ColonyLayoutMath.Tooltip(hit));
            }
        }

        static readonly Vector4 DropPodCaptionColour = new(1.0f, 0.62f, 0.25f, 1f);

        /// <summary>The ground of a colony with nothing on it yet, side on: 120 m of regolith on bedrock.</summary>
        static readonly ColonySideView EmptySide = new(120, 20, 0, 2, 20, Array.Empty<ColonySideLotView>());

        /// <summary>Dev autotest: replays the newest drop-pod landing of the colony shown next frame.</summary>
        public static bool AutotestReplay;

        /// <summary>Where the salvo's landing zone is centred: on the empty ground of a bare colony, else just east of the street.</summary>
        static double DropZoneX(ColonySideView side, DropPodLandingAnimation drop)
            => side.Lots.Count == 0 ? 0 : side.LengthM / 2 + DropPodLandingAnimation.PodWidthM * 4 + drop.ZoneWidthM / 2;

        /// <summary>The side camera fitted to the street, its landing zone and some sky for the pods to come down through.</summary>
        static ColonyLayoutCamera FitSideWithDrop(ColonySideView side, DropPodLandingAnimation drop, double canvasW, double canvasH)
        {
            double zone = DropZoneX(side, drop);
            double minX = Math.Min(-side.LengthM / 2, zone - drop.ZoneWidthM / 2 - 6);
            double maxX = Math.Max(side.LengthM / 2, zone + drop.ZoneWidthM / 2 + 6);
            double top = Math.Max(side.TopM, 12) * 2.2, bottom = Math.Min(side.GroundDepthM, 15);
            double w = Math.Max(maxX - minX, 1), h = Math.Max(top + bottom, 1);
            double ppm = ColonyLayoutMath.FitFraction * Math.Min(Math.Max(canvasW, 1) / w, Math.Max(canvasH, 1) / h);
            return new ColonyLayoutCamera((minX + maxX) / 2, (top - bottom) / 2, ppm);
        }

        /// <summary>Starts the salvo of every landing on <paramref name="colonyId"/> not seen yet (on a first look, those of the last few game hours).</summary>
        void UpdateDropPods(int colonyId, DropPodLandingsView? landings)
        {
            if (landings == null || landings.Landings.Count == 0)
                return;
            int newest = landings.Landings.Max(l => l.Seq);
            if (AutotestReplay)
            {
                AutotestReplay = false;
                _seenLanding[colonyId] = newest - 1;
            }
            if (!_seenLanding.TryGetValue(colonyId, out int seen))
                seen = landings.Landings.Where(l => landings.Now - l.At <= RecentLanding).Select(l => l.Seq - 1).DefaultIfEmpty(newest).Min();
            var fresh = landings.Landings.Where(l => l.Seq > seen).ToList();
            _seenLanding[colonyId] = Math.Max(seen, newest);
            if (fresh.Count > 0)
                StartDrop(colonyId, fresh);
        }

        void StartDrop(int colonyId, System.Collections.Generic.IReadOnlyList<DropPodLandingView> fresh)
        {
            var last = fresh[^1];
            var names = fresh.Select(l => l.People ? l.Name + " colonists" : l.Name).Distinct().ToList();
            string title = names.Count == 1 ? names[0] : string.Join(", ", names);
            long units = fresh.Sum(l => l.Units);
            int pods = (int)Math.Min(int.MaxValue, fresh.Sum(l => (long)l.Pods));
            bool deployed = fresh.Any(l => l.Deployed);
            _drop = new DropPodLandingAnimation(title, pods, last.Atmosphere, deployed, ImGui.GetTime());
            _dropColonyId = colonyId;
            _dropCaption = DropPodLandingAnimation.Caption(title, units, pods, last.Atmosphere,
                    deployed, packed: fresh.Any(l => !l.Deployed && !l.People && !l.Cargo), people: fresh.Any(l => l.People),
                    cargo: fresh.Any(l => l.Cargo))
                + (pods > DropPodLandingAnimation.MaxDrawn ? $" (showing {DropPodLandingAnimation.MaxDrawn})" : "");
            (_side, _show3D, _fitSide) = (true, false, true);
        }

        /// <summary>A small button that plays the colony's newest drop-pod landing again.</summary>
        void ReplayButton(int colonyId, DropPodLandingsView? landings, bool sameLine)
        {
            if (landings == null || landings.Landings.Count == 0)
                return;
            if (sameLine)
                ImGui.SameLine();
            if (ImGui.SmallButton("Replay drop pods"))
                StartDrop(colonyId, new[] { landings.Landings.OrderBy(l => l.Seq).Last() });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Play the last drop pod landing on this colony again, side on.");
        }

        void DrawSideLot(ImDrawListPtr draw, ColonyLotView lot, ColonySideLotView side, Vector2 origin, Vector2 size, float cx, float cy)
        {
            var a = _sideCamera.ToScreen(side.MinX, side.TopM, cx, cy);
            var b = _sideCamera.ToScreen(side.MaxX, 0, cx, cy);
            if (b.X < origin.X || a.X > origin.X + size.X)
                return; // off the canvas
            var kind = ColonyLayoutMath.KindColour(lot.Kind);
            foreach (var cell in side.Cells)
            {
                // The column's digs first, in the sky's colour, then its pieces over them.
                foreach (var dig in side.Cuts)
                {
                    var d0 = _sideCamera.ToScreen(cell.CentreX + dig.MinX, dig.MaxY, cx, cy);
                    var d1 = _sideCamera.ToScreen(cell.CentreX + dig.MaxX, dig.MinY, cx, cy);
                    draw.AddRectFilled(d0, Vector2.Max(d1, d0 + Vector2.One), U32(Sky));
                }
                foreach (var piece in side.Pieces)
                {
                    var rgb = piece.Zone >= 0 && piece.Zone < lot.Zones.Count ? ColonyLayoutMath.ZoneColour(lot.Zones[piece.Zone], piece.Zone, kind) : kind;
                    DrawPiece(draw, piece, rgb, cell.CentreX, cx, cy);
                }
            }

            string label = ColonyLayoutMath.LotLabel(lot);
            var textSize = ImGui.CalcTextSize(label);
            if (textSize.X + 4f <= b.X - a.X)
            {
                var at = new Vector2(a.X + 2f, a.Y - textSize.Y - 2f);
                if (at.Y < origin.Y)
                    at.Y = origin.Y + 1f;
                draw.AddText(at + new Vector2(1, 1), U32(new Vector4(0, 0, 0, 0.9f)), label);
                draw.AddText(at, U32(new Vector4(1, 1, 1, 0.95f)), label);
            }
        }

        void DrawPiece(ImDrawListPtr draw, ColonyPieceView piece, Vector4 rgb, double cellX, float cx, float cy)
        {
            var min = _sideCamera.ToScreen(cellX + piece.MinX, piece.MaxY, cx, cy);
            var max = _sideCamera.ToScreen(cellX + piece.MaxX, piece.MinY, cx, cy);
            max = Vector2.Max(max, min + Vector2.One);
            uint fill = U32(rgb with { W = 0.9f });
            uint edge = U32(new Vector4(rgb.X * 0.4f, rgb.Y * 0.4f, rgb.Z * 0.4f, 0.9f));
            if (piece.Shell)
            {
                float wall = Math.Min(Math.Max((float)(piece.WallM * _sideCamera.PxPerM), 1f), Math.Min(max.X - min.X, max.Y - min.Y) / 2);
                draw.AddRectFilled(min, max, U32(rgb with { W = 0.18f }));
                draw.AddRectFilled(min, new Vector2(max.X, min.Y + wall), fill);
                draw.AddRectFilled(new Vector2(min.X, max.Y - wall), max, fill);
                draw.AddRectFilled(new Vector2(min.X, min.Y + wall), new Vector2(min.X + wall, max.Y - wall), fill);
                draw.AddRectFilled(new Vector2(max.X - wall, min.Y + wall), new Vector2(max.X, max.Y - wall), fill);
                draw.AddRect(min, max, edge);
                return;
            }
            draw.AddRectFilled(min, max, fill);
            if (max.X - min.X >= 4f && max.Y - min.Y >= 4f)
                draw.AddRect(min, max, edge);
        }

        void DrawLot(ImDrawListPtr draw, ColonyLotView lot, Vector2 origin, Vector2 size, float cx, float cy)
        {
            var a = _camera.ToScreen(lot.MinX, lot.MinY + lot.WidthM, cx, cy);
            var b = _camera.ToScreen(lot.MinX + lot.LengthM, lot.MinY, cx, cy);
            if (b.X < origin.X || a.X > origin.X + size.X || b.Y < origin.Y || a.Y > origin.Y + size.Y)
                return; // off the canvas
            var kind = ColonyLayoutMath.KindColour(lot.Kind);
            float cellPx = (float)(Math.Min(lot.CellLengthM, lot.CellWidthM) * _camera.PxPerM);
            draw.AddRectFilled(a, b, U32(kind with { W = cellPx < ColonyLayoutMath.CellDetailPx ? 0.7f : 0.10f }));
            draw.AddRect(a, b, U32(kind with { W = 0.6f }));

            if (cellPx >= ColonyLayoutMath.CellDetailPx)
            {
                foreach (var cell in lot.Cells)
                {
                    if (cellPx < ColonyLayoutMath.ZoneDetailPx)
                    {
                        var c0 = _camera.ToScreen(cell.CentreX - lot.CellLengthM / 2, cell.CentreY + lot.CellWidthM / 2, cx, cy);
                        var c1 = _camera.ToScreen(cell.CentreX + lot.CellLengthM / 2, cell.CentreY - lot.CellWidthM / 2, cx, cy);
                        draw.AddRectFilled(c0, c1, U32(kind with { W = 0.8f }));
                        continue;
                    }
                    for (int i = 0; i < lot.Zones.Count; i++)
                        DrawZone(draw, lot.Zones[i], ColonyLayoutMath.ZoneColour(lot.Zones[i], i, kind), cell.CentreX, cell.CentreY, cx, cy);
                }
            }

            string label = ColonyLayoutMath.LotLabel(lot);
            var textSize = ImGui.CalcTextSize(label);
            if (textSize.X + 4f <= b.X - a.X && textSize.Y + 2f <= b.Y - a.Y)
            {
                var at = new Vector2(a.X + 2f, a.Y - textSize.Y - 1f);
                if (at.Y < origin.Y)
                    at.Y = a.Y + 1f;
                draw.AddText(at + new Vector2(1, 1), U32(new Vector4(0, 0, 0, 0.9f)), label);
                draw.AddText(at, U32(new Vector4(1, 1, 1, 0.95f)), label);
            }
        }

        void DrawZone(ImDrawListPtr draw, ColonyZoneView zone, Vector4 rgb, double cellX, double cellY, float cx, float cy)
        {
            var min = _camera.ToScreen(cellX + zone.MinX, cellY + zone.MaxY, cx, cy);
            var max = _camera.ToScreen(cellX + zone.MaxX, cellY + zone.MinY, cx, cy);
            uint fill = U32(rgb with { W = 0.85f });
            uint edge = U32(new Vector4(rgb.X * 0.4f, rgb.Y * 0.4f, rgb.Z * 0.4f, 0.9f));
            switch (zone.Op)
            {
                case "disc":
                case "bell":
                {
                    var c = (min + max) / 2;
                    var r = (max - min) / 2;
                    int segments = (int)Math.Clamp(Math.Max(r.X, r.Y) * 1.2f, 10f, 64f);
                    for (int pass = 0; pass < 2; pass++)
                    {
                        for (int i = 0; i < segments; i++)
                        {
                            double angle = i * Math.PI * 2 / segments;
                            draw.PathLineTo(c + new Vector2(r.X * (float)Math.Cos(angle), r.Y * (float)Math.Sin(angle)));
                        }
                        if (pass == 0)
                            draw.PathFillConvex(fill);
                        else
                            draw.PathStroke(edge, ImDrawFlags.Closed, 1f);
                    }
                    break;
                }
                case "shell":
                {
                    float rim = Math.Min(Math.Max((float)(zone.RimM * _camera.PxPerM), 1f), Math.Min(max.X - min.X, max.Y - min.Y) / 2);
                    draw.AddRectFilled(min, new Vector2(max.X, min.Y + rim), fill);
                    draw.AddRectFilled(new Vector2(min.X, max.Y - rim), max, fill);
                    draw.AddRectFilled(new Vector2(min.X, min.Y + rim), new Vector2(min.X + rim, max.Y - rim), fill);
                    draw.AddRectFilled(new Vector2(max.X - rim, min.Y + rim), new Vector2(max.X, max.Y - rim), fill);
                    draw.AddRect(min, max, edge);
                    break;
                }
                default:
                    draw.AddRectFilled(min, max, fill);
                    draw.AddRect(min, max, edge);
                    break;
            }
        }

        static void DrawGrid(ImDrawListPtr draw, Vector2 origin, Vector2 size, float cx, float cy, ColonyLayoutCamera camera)
        {
            double step = ColonyLayoutMath.GridStepM(camera.PxPerM);
            uint colour = U32(new Vector4(1, 1, 1, 0.05f));
            var (x0, y1) = camera.ToWorld(origin.X, origin.Y, cx, cy);
            var (x1, y0) = camera.ToWorld(origin.X + size.X, origin.Y + size.Y, cx, cy);
            for (double x = Math.Floor(x0 / step) * step; x <= x1; x += step)
            {
                float px = camera.ToScreen(x, 0, cx, cy).X;
                draw.AddLine(new Vector2(px, origin.Y), new Vector2(px, origin.Y + size.Y), colour);
            }
            for (double y = Math.Floor(y0 / step) * step; y <= y1; y += step)
            {
                float py = camera.ToScreen(0, y, cx, cy).Y;
                draw.AddLine(new Vector2(origin.X, py), new Vector2(origin.X + size.X, py), colour);
            }
        }

        static void ScaleBar(ImDrawListPtr draw, Vector2 origin, Vector2 size, ColonyLayoutCamera camera, string compass)
        {
            double m = ColonyLayoutMath.GridStepM(camera.PxPerM, 60);
            float px = (float)(m * camera.PxPerM);
            var a = origin + new Vector2(8f, size.Y - 10f);
            uint colour = U32(new Vector4(0.85f, 0.85f, 0.85f, 0.9f));
            draw.AddLine(a, a + new Vector2(px, 0), colour, 2f);
            draw.AddLine(a + new Vector2(0, -4f), a + new Vector2(0, 2f), colour, 1f);
            draw.AddLine(a + new Vector2(px, -4f), a + new Vector2(px, 2f), colour, 1f);
            draw.AddText(a + new Vector2(px + 4f, -8f), colour, ColonyLayoutMath.Metres(m));
            draw.AddText(origin + new Vector2(6, 4), U32(new Vector4(0.85f, 0.85f, 0.85f, 1)), compass);
        }

        static uint U32(Vector4 c) => ImGui.GetColorU32(c);
    }
}
