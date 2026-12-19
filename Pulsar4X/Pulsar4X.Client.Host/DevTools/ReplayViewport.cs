using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>How the Hit Replay canvas picks its view. Wheel or drag always leaves it in <see cref="Manual"/>.</summary>
    public enum ReplayViewMode
    {
        /// <summary>The whole ship, centred (the original view).</summary>
        Whole,
        /// <summary>Framed on the hit area: the hull entry points, the engine's rays and the damaged cells.</summary>
        Impact,
        /// <summary>Keyframe replays only: starts on the whole ship, dives onto the hit, follows where the grid changes, and eases back out.</summary>
        Follow,
        /// <summary>The view the player set with the wheel, drag or zoom slider.</summary>
        Manual,
    }

    /// <summary>
    /// The replay canvas in pixels and the ship in metres. The whole ship fits when <see cref="FitScale"/> pixels per metre is
    /// used, with <see cref="FitFraction"/> of the canvas left to the ship so the hit arrows have room.
    /// <para><see cref="Upright"/>: the scene is a side cut with +Y up (a colony's ground section), shown as it stands, +X right and
    /// +Y up the screen. Otherwise the ship plan's half turn: +X left and +Y down.</para>
    /// </summary>
    public readonly record struct ReplayCanvas(double Width, double Height, double ShipW, double ShipH, bool Upright = false)
    {
        /// <summary>Screen pixels per metre along +X and +Y, as a sign: the half turn is (-1, +1), upright (+1, -1).</summary>
        public double SignX => Upright ? 1 : -1;
        public double SignY => Upright ? -1 : 1;

        /// <summary>The share of the canvas the whole ship takes at zoom 1.</summary>
        public const double FitFraction = 0.7;

        public double FitScale
        {
            get
            {
                double w = Math.Max(ShipW, 1e-3), h = Math.Max(ShipH, 1e-3);
                double s = Math.Min(Math.Max(Width, 1) * FitFraction / w, Math.Max(Height, 1) * FitFraction / h);
                return double.IsFinite(s) && s > 0 ? s : 1;
            }
        }

        /// <summary>The ship's box (nose at +X), centred on the origin.</summary>
        public Rect2d ShipBox => new(-Math.Max(ShipW, 1e-3) / 2, -Math.Max(ShipH, 1e-3) / 2, Math.Max(ShipW, 1e-3), Math.Max(ShipH, 1e-3));
    }

    /// <summary>
    /// Which part of the ship the canvas shows: <see cref="Zoom"/> is relative to the whole-ship fit (1 = whole ship, 2 = twice as
    /// close), and (<see cref="FocusX"/>, <see cref="FocusY"/>) is the ship-frame point (metres) at the canvas centre. The screen
    /// is the ship frame turned half a turn like the Ship Designer's plan: +X (the nose) goes left and +Y (port) goes down; an
    /// <see cref="ReplayCanvas.Upright"/> canvas shows it as it stands, +X right and +Y up.
    /// Pure and immutable: no ImGui or SDL, so every rule here is unit tested.
    /// </summary>
    public readonly record struct ReplayView(double Zoom, double FocusX, double FocusY)
    {
        public const double MinZoom = 0.25;
        public const double MaxZoom = 128;
        /// <summary>Zoom multiplier per wheel notch.</summary>
        public const double WheelStep = 1.15;
        /// <summary>The hit area, framed, keeps this share of its size free on each side.</summary>
        public const double FrameMargin = 0.2;
        /// <summary>The hit area is never framed smaller than this share of the ship's longest side.</summary>
        public const double MinFocusSpanShare = 0.08;
        /// <summary>The follow camera: default and limits of how many times closer the close-up is than the whole ship.</summary>
        public const double DefaultCloseness = 6, MinCloseness = 1.5, MaxCloseness = 40;
        /// <summary>A close-up less than this many times closer than the whole ship is not worth a camera move.</summary>
        public const double MinFollowFactor = 1.25;
        /// <summary>The follow camera zooms in over this share of the replay, holds, and zooms out over the same share at the end.</summary>
        public const double FollowInShare = 0.2, FollowOutShare = 0.2;
        /// <summary>Gaussian smoothing of the followed point, in keyframes.</summary>
        public const double FollowSmoothKeyframes = 1.5;
        /// <summary>Cells that lost more than this much integrity (or changed material) count as changed.</summary>
        public const float ChangedIntegrity = 0.02f;

        public static readonly ReplayView Whole = new(1, 0, 0);

        public static double ClampZoom(double zoom) => double.IsFinite(zoom) && zoom > 0 ? Math.Clamp(zoom, MinZoom, MaxZoom) : 1;

        /// <summary>
        /// The view a replay opens in: <see cref="ReplayViewMode.Follow"/> when it has a keyframe grid to follow (two or more
        /// keyframes), else the whole ship.
        /// </summary>
        public static ReplayViewMode DefaultMode(int keyframeCount) => keyframeCount > 1 ? ReplayViewMode.Follow : ReplayViewMode.Whole;

        public static double ClampCloseness(double k) => double.IsFinite(k) && k > 0 ? Math.Clamp(k, MinCloseness, MaxCloseness) : DefaultCloseness;

        /// <summary>This view with a valid zoom and focus (NaN or infinite values fall back to the whole ship).</summary>
        public ReplayView Sanitized()
            => new(ClampZoom(Zoom), double.IsFinite(FocusX) ? FocusX : 0, double.IsFinite(FocusY) ? FocusY : 0);

        /// <summary>Pixels per metre.</summary>
        public double Scale(ReplayCanvas c) => c.FitScale * ClampZoom(Zoom);

        /// <summary>Ship-frame metres to canvas pixels (from the canvas's top-left corner).</summary>
        public (double X, double Y) ToScreen(ReplayCanvas c, double x, double y)
        {
            double s = Scale(c);
            return (c.Width / 2 + c.SignX * (x - FocusX) * s, c.Height / 2 + c.SignY * (y - FocusY) * s);
        }

        /// <summary>Canvas pixels (from the top-left corner) to ship-frame metres; the inverse of <see cref="ToScreen"/>.</summary>
        public (double X, double Y) ToWorld(ReplayCanvas c, double sx, double sy)
        {
            double s = Scale(c);
            return (FocusX + (sx - c.Width / 2) / (c.SignX * s), FocusY + (sy - c.Height / 2) / (c.SignY * s));
        }

        /// <summary>The ship-frame rectangle the canvas shows.</summary>
        public Rect2d Visible(ReplayCanvas c)
        {
            var (x0, y0) = ToWorld(c, c.Width, 0);
            var (x1, y1) = ToWorld(c, 0, c.Height);
            return new Rect2d(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0));
        }

        /// <summary>
        /// Zooms by <paramref name="notches"/> wheel notches (positive in) keeping the point under the cursor
        /// (<paramref name="sx"/>, <paramref name="sy"/>) where it is. With <paramref name="cellM"/> (a grid cell's size in metres)
        /// the scale lands on a whole number of pixels per cell once cells are at least a pixel, so the grid stays crisp; a notch
        /// always moves at least one pixel per cell.
        /// </summary>
        public ReplayView ZoomAt(ReplayCanvas c, double sx, double sy, double notches, double? cellM = null)
        {
            var v = Sanitized();
            if (!double.IsFinite(notches) || notches == 0)
                return v;
            double fit = c.FitScale;
            double oldScale = fit * v.Zoom;
            double newZoom = ClampZoom(v.Zoom * Math.Pow(WheelStep, Math.Clamp(notches, -20, 20)));
            if (cellM is > 0 && double.IsFinite(cellM.Value))
                newZoom = ClampZoom(SnapPixelsPerCell(fit * newZoom, oldScale, cellM.Value) / fit);
            return v.ZoomKeepingPoint(c, newZoom, sx, sy);
        }

        /// <summary>This view at <paramref name="zoom"/>, with the point under the pixel (sx, sy) unmoved.</summary>
        public ReplayView ZoomKeepingPoint(ReplayCanvas c, double zoom, double sx, double sy)
        {
            var v = Sanitized();
            var (wx, wy) = v.ToWorld(c, sx, sy);
            double z = ClampZoom(zoom);
            double s = c.FitScale * z;
            return new ReplayView(z, wx - (sx - c.Width / 2) / (c.SignX * s), wy - (sy - c.Height / 2) / (c.SignY * s));
        }

        /// <summary>This view at <paramref name="zoom"/> about the canvas centre.</summary>
        public ReplayView ZoomCentred(double zoom) => new(ClampZoom(zoom), Sanitized().FocusX, Sanitized().FocusY);

        /// <summary>Drags the picture by (<paramref name="dx"/>, <paramref name="dy"/>) pixels: what was under the cursor stays under it.</summary>
        public ReplayView PanBy(ReplayCanvas c, double dx, double dy)
        {
            var v = Sanitized();
            if (!double.IsFinite(dx) || !double.IsFinite(dy))
                return v;
            double s = v.Scale(c);
            return v with { FocusX = v.FocusX - dx / (c.SignX * s), FocusY = v.FocusY - dy / (c.SignY * s) };
        }

        /// <summary>This view with its centre kept inside <paramref name="content"/>, so the picture can't be dragged away.</summary>
        public ReplayView Clamp(Rect2d content)
        {
            var v = Sanitized();
            return v with { FocusX = Math.Clamp(v.FocusX, content.X, Math.Max(content.X, content.MaxX)), FocusY = Math.Clamp(v.FocusY, content.Y, Math.Max(content.Y, content.MaxY)) };
        }

        /// <summary>
        /// Where the view may be centred: the ship's box with room for the incoming arrows, and any extra area (a keyframe grid's
        /// bounds, the hit area).
        /// </summary>
        public static Rect2d ContentBounds(ReplayCanvas c, params Rect2d?[] extra)
        {
            var ship = c.ShipBox;
            double pad = 0.35 * Math.Max(ship.Width, ship.Height);
            double x0 = ship.X - pad, y0 = ship.Y - pad, x1 = ship.MaxX + pad, y1 = ship.MaxY + pad;
            foreach (var e in extra)
            {
                if (e is not { } r || !double.IsFinite(r.X + r.Y + r.Width + r.Height))
                    continue;
                x0 = Math.Min(x0, r.X); y0 = Math.Min(y0, r.Y); x1 = Math.Max(x1, r.MaxX); y1 = Math.Max(y1, r.MaxY);
            }
            return new Rect2d(x0, y0, x1 - x0, y1 - y0);
        }

        /// <summary>
        /// The view that shows <paramref name="area"/> filling the canvas with <paramref name="margin"/> free on each side, the
        /// zoom kept inside the limits. With <paramref name="cellM"/> the scale is rounded down to a whole number of pixels per
        /// cell (once cells are a pixel or more), so the area is never cut.
        /// </summary>
        public static ReplayView Frame(ReplayCanvas c, Rect2d area, double margin = FrameMargin, double? cellM = null)
        {
            if (!double.IsFinite(area.X + area.Y + area.Width + area.Height))
                return Whole;
            double w = Math.Max(area.Width, 1e-6) * (1 + 2 * Math.Max(0, margin));
            double h = Math.Max(area.Height, 1e-6) * (1 + 2 * Math.Max(0, margin));
            double scale = Math.Min(Math.Max(c.Width, 1) / w, Math.Max(c.Height, 1) / h);
            double fit = c.FitScale;
            double zoom = ClampZoom(scale / fit);
            if (cellM is > 0 && double.IsFinite(cellM.Value))
            {
                double ppc = fit * zoom * cellM.Value;
                if (ppc >= 1)
                    zoom = ClampZoom(Math.Floor(ppc) / cellM.Value / fit);
            }
            var centre = area.Center;
            return new ReplayView(zoom, centre.X, centre.Y);
        }

        /// <summary>
        /// The scale (pixels per metre) a wheel notch lands on when cells should be a whole number of pixels: the nearest whole
        /// pixels per cell, but at least one more (zooming in) or one fewer (out) than the old scale had; unchanged while cells
        /// are smaller than a pixel.
        /// </summary>
        public static double SnapPixelsPerCell(double newScale, double oldScale, double cellM)
        {
            if (!(cellM > 0) || !double.IsFinite(newScale) || !double.IsFinite(oldScale) || newScale <= 0)
                return newScale;
            double ppcNew = newScale * cellM, ppcOld = oldScale * cellM;
            if (ppcNew < 1)
                return newScale;
            double n = Math.Round(ppcNew);
            if (ppcNew > ppcOld)
                n = Math.Max(n, Math.Floor(ppcOld + 1e-9) + 1);
            else if (ppcNew < ppcOld)
            {
                n = Math.Min(n, Math.Ceiling(ppcOld - 1e-9) - 1);
                if (n < 1)
                    return newScale;
            }
            return Math.Max(1, n) / cellM;
        }

        // ---- the hit area ----

        /// <summary>
        /// The area to show for "Impact": the box around <paramref name="points"/> (hull entry points, ray ends, ...) and
        /// <paramref name="damagedCells"/>, at least <see cref="MinFocusSpanShare"/> of the ship's longest side on each axis. Null
        /// when there is nothing to frame.
        /// </summary>
        public static Rect2d? FocusArea(ReplayCanvas c, IEnumerable<Vec2d> points, Rect2d? damagedCells)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            bool any = false;
            void add(double ax, double ay, double bx, double by)
            {
                if (!double.IsFinite(ax + ay + bx + by))
                    return;
                any = true;
                x0 = Math.Min(x0, ax); y0 = Math.Min(y0, ay); x1 = Math.Max(x1, bx); y1 = Math.Max(y1, by);
            }
            foreach (var p in points)
                add(p.X, p.Y, p.X, p.Y);
            if (damagedCells is { } d)
                add(d.X, d.Y, d.MaxX, d.MaxY);
            if (!any)
                return null;
            double minSpan = Math.Max(MinFocusSpanShare * Math.Max(c.ShipW, c.ShipH), 1e-3);
            double w = Math.Max(x1 - x0, minSpan), h = Math.Max(y1 - y0, minSpan);
            return Rect2d.FromCenter(new Vec2d((x0 + x1) / 2, (y0 + y1) / 2), w, h);
        }

        /// <summary>The rectangle of the cell at column <paramref name="col"/>, row <paramref name="row"/> (row 0 is the <see cref="Rect2d.Y"/> row).</summary>
        public static Rect2d CellRect(ReplayKeyframe k, int col, int row)
        {
            double cw = k.BoundsM.Width / k.Columns, ch = k.BoundsM.Height / k.Rows;
            return new Rect2d(k.BoundsM.X + col * cw, k.BoundsM.Y + row * ch, cw, ch);
        }

        /// <summary>A keyframe's cell size in metres (the larger of width and height); 0 when it has no cells.</summary>
        public static double CellSize(ReplayKeyframe? k)
            => k == null || k.Columns <= 0 || k.Rows <= 0 ? 0 : Math.Max(k.BoundsM.Width / k.Columns, k.BoundsM.Height / k.Rows);

        static bool Changed(ReplayKeyframe a, ReplayKeyframe b, int i)
        {
            byte ma = i < a.CellMaterial.Length ? a.CellMaterial[i] : DamageReplayGridRaster.EmptyCell;
            byte mb = i < b.CellMaterial.Length ? b.CellMaterial[i] : DamageReplayGridRaster.EmptyCell;
            return ma != mb || Math.Abs(IntegrityAt(a, i) - IntegrityAt(b, i)) > ChangedIntegrity;
        }

        static float IntegrityAt(ReplayKeyframe k, int i)
            => i < k.CellIntegrity.Length && !float.IsNaN(k.CellIntegrity[i]) ? Math.Clamp(k.CellIntegrity[i], 0f, 1f) : 1f;

        /// <summary>
        /// The box around the cells that differ from the first keyframe (another material, or integrity down by more than
        /// <see cref="ChangedIntegrity"/>) in the last keyframe; when none differ there, around those that differ in any keyframe.
        /// Null for fewer than two keyframes, a grid of another size, or no change.
        /// </summary>
        public static Rect2d? DamagedCells(IReadOnlyList<ReplayKeyframe> keyframes)
        {
            if (keyframes.Count < 2)
                return null;
            var first = keyframes[0];
            Rect2d? Over(IEnumerable<ReplayKeyframe> others)
            {
                double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
                bool any = false;
                foreach (var k in others)
                {
                    if (k.Columns != first.Columns || k.Rows != first.Rows || k.Columns <= 0 || k.Rows <= 0)
                        continue;
                    for (int row = 0; row < k.Rows; row++)
                        for (int col = 0; col < k.Columns; col++)
                        {
                            if (!Changed(first, k, row * k.Columns + col))
                                continue;
                            var r = CellRect(k, col, row);
                            any = true;
                            x0 = Math.Min(x0, r.X); y0 = Math.Min(y0, r.Y); x1 = Math.Max(x1, r.MaxX); y1 = Math.Max(y1, r.MaxY);
                        }
                }
                return any ? new Rect2d(x0, y0, x1 - x0, y1 - y0) : null;
            }
            return Over(new[] { keyframes[^1] }) ?? Over(keyframes.Skip(1));
        }

        // ---- follow ("zoom to event") ----

        /// <summary>
        /// Where the grid changes from each keyframe to the next: per keyframe, the centre of the cells that changed since the
        /// one before (weighted by how much), or null for the first keyframe and for a quiet one.
        /// </summary>
        public static Vec2d?[] ActionCentres(IReadOnlyList<ReplayKeyframe> keyframes)
        {
            var result = new Vec2d?[keyframes.Count];
            for (int n = 1; n < keyframes.Count; n++)
            {
                var a = keyframes[n - 1];
                var b = keyframes[n];
                if (a.Columns != b.Columns || a.Rows != b.Rows || b.Columns <= 0 || b.Rows <= 0)
                    continue;
                double sx = 0, sy = 0, sw = 0;
                for (int row = 0; row < b.Rows; row++)
                    for (int col = 0; col < b.Columns; col++)
                    {
                        int i = row * b.Columns + col;
                        if (!Changed(a, b, i))
                            continue;
                        byte ma = i < a.CellMaterial.Length ? a.CellMaterial[i] : DamageReplayGridRaster.EmptyCell;
                        byte mb = i < b.CellMaterial.Length ? b.CellMaterial[i] : DamageReplayGridRaster.EmptyCell;
                        double w = ma != mb ? 1 : Math.Abs(IntegrityAt(a, i) - IntegrityAt(b, i));
                        var centre = CellRect(b, col, row).Center;
                        sx += centre.X * w; sy += centre.Y * w; sw += w;
                    }
                if (sw > 0)
                    result[n] = new Vec2d(sx / sw, sy / sw);
            }
            return result;
        }

        /// <summary>
        /// The point the follow camera tracks at each keyframe: <see cref="ActionCentres"/>, quiet keyframes carrying the last
        /// known point (the first keyframes take the first known one, or <paramref name="anchor"/> when none changed), then
        /// smoothed with a Gaussian of <see cref="FollowSmoothKeyframes"/>.
        /// </summary>
        public static Vec2d[] FollowTrack(IReadOnlyList<ReplayKeyframe> keyframes, Vec2d anchor)
        {
            int n = keyframes.Count;
            if (n == 0)
                return Array.Empty<Vec2d>();
            var raw = ActionCentres(keyframes);
            var filled = new Vec2d[n];
            Vec2d? first = raw.FirstOrDefault(p => p != null);
            Vec2d last = first ?? anchor;
            for (int i = 0; i < n; i++)
            {
                if (raw[i] is { } p)
                    last = p;
                filled[i] = last;
            }
            var smooth = new Vec2d[n];
            int reach = (int)Math.Ceiling(FollowSmoothKeyframes * 3);
            for (int i = 0; i < n; i++)
            {
                double sx = 0, sy = 0, sw = 0;
                for (int j = Math.Max(0, i - reach); j <= Math.Min(n - 1, i + reach); j++)
                {
                    double d = (j - i) / FollowSmoothKeyframes;
                    double w = Math.Exp(-0.5 * d * d);
                    sx += filled[j].X * w; sy += filled[j].Y * w; sw += w;
                }
                smooth[i] = new Vec2d(sx / sw, sy / sw);
            }
            return smooth;
        }

        /// <summary>The follow camera's zoom fraction at replay progress <paramref name="u"/> (0..1): 0 whole ship, 1 close-up, eased.</summary>
        public static double FollowFraction(double u)
        {
            if (!double.IsFinite(u))
                return 0;
            u = Math.Clamp(u, 0, 1);
            double zin = Ease(u / FollowInShare);
            double zout = 1 - Ease((u - (1 - FollowOutShare)) / FollowOutShare);
            return Math.Min(zin, zout);
        }

        /// <summary>Cubic ease-in-out of a fraction clamped to 0..1.</summary>
        public static double Ease(double u)
        {
            if (!(u > 0)) return 0;
            if (u >= 1) return 1;
            return u * u * (3 - 2 * u);
        }

        /// <summary>
        /// The follow camera at fractional keyframe <paramref name="step"/> of <paramref name="track"/>, <paramref name="progress"/>
        /// (0..1) of the way through the replay's time: the size goes from the whole ship to <paramref name="closeness"/> times
        /// closer in log space (<see cref="FollowFraction"/> of the progress), and the tracked point's place in the frame goes from
        /// where it sits in the whole-ship shot to the centre, so the camera dives onto it and never loses it. Progress is by sim
        /// time, not keyframe count, so the camera moves at an even pace however unevenly the engine spaced its keyframes. A
        /// close-up less than <see cref="MinFollowFactor"/> times closer, or fewer than two keyframes, stays on the whole ship.
        /// </summary>
        public static ReplayView Follow(Vec2d[] track, double step, double progress, double closeness)
        {
            double k = Math.Min(ClampCloseness(closeness), MaxZoom);
            if (track.Length < 2 || !(k >= MinFollowFactor))
                return Whole;
            double s = Math.Clamp(double.IsFinite(step) ? step : 0, 0, track.Length - 1);
            int i = Math.Min((int)s, track.Length - 2);
            double f = s - i;
            double tx = track[i].X + (track[i + 1].X - track[i].X) * f;
            double ty = track[i].Y + (track[i + 1].Y - track[i].Y) * f;
            double z = FollowFraction(progress);
            if (!(z > 0))
                return Whole;
            double zoom = Math.Exp(Math.Log(k) * z);
            // The whole-ship shot is centred on the origin: the target sits at (t - 0) * wholeScale from the centre; at this zoom
            // it sits (1 - z) of that, in pixels.
            return new ReplayView(zoom, tx - (1 - z) * tx / zoom, ty - (1 - z) * ty / zoom);
        }

        /// <summary>
        /// Where a keyframe grid with <paramref name="bounds"/> lands on the canvas, in pixels from its top-left corner (min and
        /// max corners). With the half turn, the screen's top-left is (MaxX, Y) and its bottom-right (X, MaxY); upright, (X, MaxY) and (MaxX, Y).
        /// </summary>
        public (double X0, double Y0, double X1, double Y1) GridScreenRect(ReplayCanvas c, Rect2d bounds)
        {
            var a = ToScreen(c, bounds.MaxX, bounds.Y);
            var b = ToScreen(c, bounds.X, bounds.MaxY);
            return (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }

        // ---- scale bar ----

        /// <summary>The longest 1-2-5 length (metres) whose bar is no wider than <paramref name="maxPixels"/>; 0 when none fits.</summary>
        public static double ScaleBarMetres(double pixelsPerMetre, double maxPixels)
        {
            if (!(pixelsPerMetre > 0) || !(maxPixels > 0) || !double.IsFinite(pixelsPerMetre) || !double.IsFinite(maxPixels))
                return 0;
            double limit = maxPixels / pixelsPerMetre;
            double decade = Math.Pow(10, Math.Floor(Math.Log10(limit)));
            foreach (double m in new[] { 5.0, 2.0, 1.0 })
                if (m * decade <= limit * (1 + 1e-12))
                    return m * decade;
            return decade;
        }
    }
}
