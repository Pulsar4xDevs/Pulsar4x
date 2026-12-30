using System;
using Pulsar4X.Orbital;
using SDL3;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client
{




    /// <summary>
    /// Orbit draw data.
    /// How this works:
    /// First, we set up all the static non changing variables from the entites datablobs.
    /// On Setup we create a list of points for the full ellipse, as if it was orbiting around 0,0 world coordinates. (focalPoint).
    /// this list is stored in world coordinates since view coordinates will change freqently with zoom, pan etc.
    /// we also store the orbitAngle (Longitude of the periapsis, which should be the Argument of Periapsis + Longdidtude of the Accending Node, in 2d orbits we just add these together and use the LoP)
    /// On Update we calculate the angle from the center of the ellipse to the orbiting entity. TODO: (this *should* only be called when the game updates, but is currently called each frame)
    /// On Draw we translate the points to correct for the position in world view, and for the viewscreen and camera positions as well as zoom.
    /// We then find the index in the Point Array (created in Setup) that will be where the orbiting entity is, using the angle from the center of the ellipse to the orbiting entity.
    /// Using this index we create a tempory array of only the points which will be in the drawn portion of the ellipse (UserOrbitSettings.EllipseSweepRadians) which start from where the entity should be.
    /// We start drawing segments from where the planet will be, and decrease the alpha channel for each segment.
    /// On ajustments to settings from the user, we re-calculate needed info for that. (if the number of segments change, we have to recreate the point indiex so we run setup in that case)
    /// </summary>
    public class OrbitEllipseIcon : OrbitIconBase
    {
        Matrix _screen = new Matrix();
        Vector2 _bodyScreen;
        bool _hasScreen;
        bool _hasSyncedPosition;
        internal Vector2 SyncedBodyAbsolutePos_m => _bodyAbsolutePos;
        internal int SyncedBodyIndex => _index;

        internal OrbitEllipseIcon(Pulsar4X.Api.OrbitView orbit, IPosition bodyPosition, IPosition parentPosition,
            UserOrbitSettings.OrbitBodyType bodyType, List<List<UserOrbitSettings>> settings)
            : base(orbit, bodyPosition, parentPosition, bodyType, settings)
        {
            TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Elliptical;

            UpdateUserSettings();
            CreatePointArray();
            OnPhysicsUpdate();
        }

        protected override void CreatePointArray()
        {
            _hasSyncedPosition = false;
            _points = new Vector2[_numberOfArcSegments + 1];

            // Use the same position formula as OrbitalMath.GetPosition() so the rendered
            // orbit matches actual body positions. The old code used a simplified 2D
            // rotation by LoP which ignored inclination, causing orbit arcs to be offset
            // from body positions in generated systems with significant inclinations.
            double loAN = _loAN;
            double aoP = _aoPRad;
            double incl = _inclination;
            double e = _eccentricity;
            double a = SemiMaj;
            double semiLatusRectum = a * (1.0 - (double)e * e);

            double cosLoAN = Math.Cos(loAN);
            double sinLoAN = Math.Sin(loAN);
            double cosIncl = Math.Cos(incl);

            for (int i = 0; i < _numberOfArcSegments + 1; i++)
            {
                double trueAnomaly = i * _segmentArcSweepRadians;
                double r = semiLatusRectum / (1.0 + e * Math.Cos(trueAnomaly));

                double angleFromLoAN = trueAnomaly + aoP;
                double cosAngle = Math.Cos(angleFromLoAN);
                double sinAngle = Math.Sin(angleFromLoAN);

                // Full 3D rotation matching OrbitalMath.GetPosition(), projected to 2D
                double x = (cosLoAN * cosAngle - sinLoAN * sinAngle * cosIncl) * r;
                double y = (sinLoAN * cosAngle + cosLoAN * sinAngle * cosIncl) * r;

                _points[i] = new Vector2() { X = x, Y = y };
            }
        }





        /*
         * this gets the index by attempting to find the angle between the body and the center of the ellipse. possibly faster, but math is hard.
         * TODO: try doing this using EccentricAnomaly.
        public override void OnPhysicsUpdate()
        {

            //adjust so moons get the right positions
            Vector4 pos = _bodyPositionDB.AbsolutePosition;// - ParentPositionDB.AbsolutePosition;
            PointD pointD = new PointD() { x = pos.X, y = pos.Y };


            //adjust for focal point
            pos.X += _focalDistance;

            //rotate to the LonditudeOfPeriapsis.
            double x2 = (pos.X * Math.Cos(-_orbitAngleRadians)) - (pos.Y * Math.Sin(-_orbitAngleRadians));
            double y2 = (pos.X * Math.Sin(-_orbitAngleRadians)) + (pos.Y * Math.Cos(-_orbitAngleRadians));

            _ellipseStartArcAngleRadians = (float)(Math.Atan2(y2, x2));  //Atan2 returns a value between -180 and 180;

            //PointD pnt = Points.OrderBy(p => CalcDistance(p, new PointD() {x = pos.X, y = pos.Y })).First();

            //get the indexPosition in the point array we want to start drawing from: this should be the segment where the planet is.
            double unAdjustedIndex = (_ellipseStartArcAngleRadians / _segmentArcSweepRadians);
            while (unAdjustedIndex < 0)
            {
                unAdjustedIndex += (2 * Math.PI);
            }
            _index = (int)unAdjustedIndex;

        }
*/

        void SyncBodyPosition()
        {
            if (_points == null || _points.Length == 0)
                return;

            Vector3 pos = BodyPositionDB.RelativePosition;
            var apos = BodyPositionDB.AbsolutePosition;
            if (_hasSyncedPosition
                && pos.X == _bodyrelativePos.X && pos.Y == _bodyrelativePos.Y
                && apos.X == _bodyAbsolutePos.X && apos.Y == _bodyAbsolutePos.Y)
                return;

            _hasSyncedPosition = true;
            _bodyrelativePos = new Vector2() { X = pos.X, Y = pos.Y };
            _bodyAbsolutePos = new Vector2(apos.X, apos.Y);

            // Find the point on the ellipse closest to the body so the trail starts at the body.
            int count = _points.Length;
            _index = Math.Clamp(_index, 0, count - 1);
            double dx = pos.X - _points[_index].X;
            double dy = pos.Y - _points[_index].Y;
            double minDistSq = dx * dx + dy * dy;

            for (int i = 0; i < count; i++)
            {
                dx = pos.X - _points[i].X;
                dy = pos.Y - _points[i].Y;
                double distSq = dx * dx + dy * dy;
                if (distSq < minDistSq)
                {
                    minDistSq = distSq;
                    _index = i;
                }
            }
        }

        public override void OnPhysicsUpdate()
        {
            SyncBodyPosition();
        }

        // Screen-space extent of the orbit this frame, for culling and level of detail.
        double _screenRadius;
        bool _onScreen;
        bool _fullPointsValid;

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            SyncBodyPosition();
            //resize for zoom
            //translate to position

            var foo = camera.ViewCoordinateV2_m(WorldPosition_m); //camera position and zoom

            var trns = Matrix.IDTranslate(foo.X, foo.Y);
            var scAU = Matrix.IDScale(6.6859E-12, 6.6859E-12);
            var mtrx =  scAU * matrix * trns; //scale to au, scale for camera zoom, and move to camera position and zoom

            _screen = mtrx;
            _bodyScreen = camera.ViewCoordinateV2_m(_bodyAbsolutePos);
            _hasScreen = true;
            _fullPointsValid = false;

            // Every point of the ellipse is between periapsis and apoapsis distance from the focus.
            // Skip the orbit when that ring misses the viewport: wholly off to one side, or passing
            // around a zoomed-in view. Also skip orbits smaller than a pixel.
            var focus = mtrx.TransformD(0, 0);
            // The true scale (the view's azimuth turn would shorten a unit X step under a tilt).
            double pixelsPerMetre = camera.ZoomLevel * 6.6859E-12;
            double e = Math.Abs(_eccentricity);
            _screenRadius = SemiMaj * (1.0 + e) * pixelsPerMetre;
            // Under a camera tilt the ring is squashed in Y (abs handles >90° upward pitch) and perspective-projected.
            double outerWorldR = SemiMaj * (1.0 + e);
            if (camera.TiltRad > 0 && camera.MapPerspectiveBlend > 0)
            {
                double eye = camera.EyeDistance_m();
                double zFocus = camera.ViewDepth(WorldPosition_m);
                double near = eye * (1 - Camera.NearPlaneFraction);
                // Entire orbit is behind the near plane only if even its furthest-from-eye edge is past near.
                bool allBehind = camera.MapPerspectiveBlend * (zFocus - outerWorldR * Math.Sin(camera.TiltRad)) >= near;
                double maxScale = eye > 0 && double.IsFinite(eye)
                    ? eye / Math.Max(eye - camera.MapPerspectiveBlend * (zFocus + outerWorldR * Math.Sin(camera.TiltRad)), eye * Camera.NearPlaneFraction)
                    : 1.0;
                _screenRadius = outerWorldR * pixelsPerMetre * maxScale;
                _onScreen = !allBehind && double.IsFinite(_screenRadius) && _screenRadius >= 1.0;
            }
            else
            {
                double innerRadius = SemiMaj * Math.Max(0.0, 1.0 - e) * pixelsPerMetre * Math.Abs(camera.TiltScaleY);
                var view = camera.ViewPortSize;
                _onScreen = double.IsFinite(_screenRadius)
                    && _screenRadius >= 1.0
                    && RingTouchesRect(focus.X, focus.Y, innerRadius, _screenRadius, view.X, view.Y);
            }
        }

        /// <summary>
        /// True when the annulus inner..outer around (cx, cy) overlaps the rect [0,w] x [0,h],
        /// with a small margin so a line straddling the edge is still drawn.
        /// </summary>
        static bool RingTouchesRect(double cx, double cy, double inner, double outer, double w, double h)
        {
            const double margin = 2;
            double left = -margin, top = -margin, right = w + margin, bottom = h + margin;

            // Nearest point of the rect to the centre.
            double nx = Math.Clamp(cx, left, right) - cx;
            double ny = Math.Clamp(cy, top, bottom) - cy;
            double nearest = Math.Sqrt(nx * nx + ny * ny);
            if (nearest > outer)
                return false;

            // Farthest corner of the rect from the centre.
            double fx = Math.Max(Math.Abs(left - cx), Math.Abs(right - cx));
            double fy = Math.Max(Math.Abs(top - cy), Math.Abs(bottom - cy));
            double farthest = Math.Sqrt(fx * fx + fy * fy);
            return farthest >= inner;
        }

        public override void UpdateUserSettings()
        {
            base.UpdateUserSettings(); // may rebuild the point arrays
            _fullPointsValid = false;
        }

        protected override void EnsureFullOrbitScreenPoints()
        {
            if (_fullPointsValid || !_hasScreen || _points == null)
                return;
            _fullPointsValid = true;

            for (int i = 0; i < _numberOfArcSegments + 1 && i < _fullOrbitDrawPoints.Length && i < _points.Length; i++)
                _fullOrbitDrawPoints[i] = _screen.TransformToSDL_Point(_points[i].X, _points[i].Y);

            // Pin the ghost orbit point at the body's index to the actual body screen position
            // so the ghost and tail meet at the same spot on large orbits
            if (_index < _fullOrbitDrawPoints.Length)
                _fullOrbitDrawPoints[_index] = new SDL.Point(){ X = (int)_bodyScreen.X, Y = (int)_bodyScreen.Y };
        }

        /// <summary>
        /// How many points to step at a time. A chord across angle t on a circle of radius R bows
        /// R(1 - cos(t/2)) away from the arc, so we only need enough segments to keep that under
        /// <see cref="MaxChordErrorPixels"/>; small or distant orbits get far fewer points.
        /// </summary>
        int LodStride()
        {
            int segments = Math.Max(1, (int)_numberOfArcSegments);
            if (_screenRadius <= MaxChordErrorPixels)
                return Math.Max(1, segments / MinLodSegments);
            double maxStep = 2 * Math.Acos(1 - MaxChordErrorPixels / _screenRadius);
            int needed = (int)Math.Ceiling(2 * Math.PI / maxStep);
            needed = Math.Max(needed, MinLodSegments);
            if (needed >= segments)
                return 1;
            return Math.Max(1, segments / needed);
        }

        /// <summary>Largest gap, in pixels, allowed between a drawn chord and the true orbit.</summary>
        const double MaxChordErrorPixels = 0.3;
        /// <summary>Fewest segments a level-of-detail orbit is drawn with.</summary>
        const int MinLodSegments = 12;

        public override void Draw(IntPtr rendererPtr, Camera camera)
        {
            if (!_hasScreen || !_onScreen || _points == null || _points.Length < 2)
                return;

            int stride = LodStride();
            int count = Math.Min(_numberOfArcSegments, _points.Length - 1);

            // Draw faded full orbit ghost underneath, as one batched polyline. Screen positions
            // stay double so a segment that crosses the window keeps its slope instead of saturating.
            bool perspective = camera.TiltRad > 0 && camera.MapPerspectiveBlend > 0;
            var origin = WorldPosition_m;

            byte ghostAlpha = _userSettings.GhostOrbitAlpha;
            if (ghostAlpha > 0)
            {
                SDL.SetRenderDrawColor(rendererPtr, _userSettings.Red, _userSettings.Grn, _userSettings.Blu, ghostAlpha);
                PolylineBatch.Begin(rendererPtr, camera);
                int i = 0;
                if (perspective)
                {
                    var wa = OrbitWorldPoint(origin, 0);
                    Vector2? knownA = null;
                    while (i < count)
                    {
                        int next = Math.Min(i + stride, count);
                        if (i < _index && next > _index)
                            next = _index;
                        var wb = OrbitWorldPoint(origin, next);
                        bool shown = camera.TryProjectSegment_m(wa, wb, knownA, out var sa, out var sb, out bool wholeB);
                        if (shown)
                            PolylineBatch.Add(sa.X, sa.Y, sb.X, sb.Y);
                        knownA = shown && wholeB ? sb : null;
                        wa = wb;
                        i = next;
                    }
                }
                else
                {
                    var a = OrbitScreenPoint(0);
                    while (i < count)
                    {
                        // Always land on the body's point so the ghost and tail meet there.
                        int next = Math.Min(i + stride, count);
                        if (i < _index && next > _index)
                            next = _index;
                        var b = OrbitScreenPoint(next);
                        PolylineBatch.Add(a.X, a.Y, b.X, b.Y);
                        a = b;
                        i = next;
                    }
                }
                PolylineBatch.Flush();
            }

            // Draw the bright tail on top, walking back from the body the same way as before.
            if (_numberOfDrawSegments < 2)
                return;

            // Consecutive segments whose alpha rounds to the same byte share one draw call.
            PolylineBatch.Begin(rendererPtr, camera);
            float alpha = _userSettings.MaxAlpha;
            int currentAlpha = -1, setAlpha = -1;
            var settings = _userSettings;
            int index = _index;
            var tail = _bodyScreen;
            var tailWorld = _bodyAbsolutePos;
            Vector2? tailKnown = null;
            for (int i = 1; i < _numberOfDrawSegments; i += stride)
            {
                int steps = Math.Min(stride, _numberOfDrawSegments - i);
                for (int s = 0; s < steps; s++)
                {
                    if (index > 0)
                        index--;
                    else
                        index = _numberOfArcSegments - 1;
                }

                if (index < 0 || index >= _points.Length)
                    break;

                byte segmentAlpha = (byte)alpha;
                if (segmentAlpha != currentAlpha)
                {
                    PolylineBatch.Flush();
                    currentAlpha = segmentAlpha;
                }

                if (perspective)
                {
                    var nextWorld = new Vector2(origin.X + _points[index].X, origin.Y + _points[index].Y);
                    bool shown = camera.TryProjectSegment_m(tailWorld, nextWorld, tailKnown, out var sa, out var sb, out bool wholeB);
                    if (shown)
                        PolylineBatch.Add(sa.X, sa.Y, sb.X, sb.Y);
                    tailKnown = shown && wholeB ? sb : null;
                    tailWorld = nextWorld;
                }
                else
                {
                    var next = _screen.TransformD(_points[index].X, _points[index].Y);
                    PolylineBatch.Add(tail.X, tail.Y, next.X, next.Y);
                    tail = next;
                }
                // The colour only once a segment of it is on screen.
                if (setAlpha != currentAlpha && !PolylineBatch.Empty)
                {
                    SDL.SetRenderDrawColor(rendererPtr, settings.Red, settings.Grn, settings.Blu, segmentAlpha);
                    setAlpha = currentAlpha;
                }
                alpha -= _alphaChangeAmount * steps;
            }
            PolylineBatch.Flush();
            // The renderer is left with the last segment's colour, as before.
            if (setAlpha != currentAlpha)
                SDL.SetRenderDrawColor(rendererPtr, settings.Red, settings.Grn, settings.Blu, (byte)currentAlpha);
        }

        Vector2 OrbitScreenPoint(int i)
        {
            if (i == _index)
                return _bodyScreen;
            return _screen.TransformD(_points[i].X, _points[i].Y);
        }

        Vector2 OrbitWorldPoint(Vector3 origin, int i)
        {
            if (i == _index)
                return _bodyAbsolutePos;
            return new Vector2(origin.X + _points[i].X, origin.Y + _points[i].Y);
        }
    }


}
