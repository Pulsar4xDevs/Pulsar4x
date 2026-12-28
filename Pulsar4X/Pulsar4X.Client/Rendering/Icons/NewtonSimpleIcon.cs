using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The key parts of this are taken from the paper
    /// "Drawing ellipses, hyperbolas or parabolas with a
    ///  fixed number of points and maximum inscribed area"
    /// by L.R. Smith
    /// </summary>
    public class NewtonSimpleIcon : Icon, IUpdateUserSettings, IKepler
    {
        IPosition _parentPosDB;
        IPosition _myPosDB;
        double _sgp;
        double _soiRadiusM;
        DateTime _stateTime;
        //_taIndex is the point closest to the orbiting object, it's used to
        int _taIndex;
        Orbital.Vector2 _lastTaRelPos;
        bool _hasTaRelPos;
        internal int SyncedTaIndex => _taIndex;
        //_numberOfEllipsePoints is the total number of points around the ellipse, unadjusted for the percentage of the ellipse actualy drawn.
        private int _numberOfEllipsePoints;
        //_numberOfPoints is the number of points drawn in the ellipse. (UserOrbitSettings)
        int _numberOfDrawnPoints;
        //internal float a;
        //protected float b;
        //Points is the world coordinate points of an ellipse or hyperbola.
        //eccentricity, focal offset, and longitude of the periapsis are calculated when populating this array.
        protected Orbital.Vector2[] _points = new Vector2[0];
        //_drawpoints is the translated resized screen/pixel location of the above ellipse points.
        //the above Points are adjusted for camera position and zoom levels when populating this array, as these values can change between frames.
        //[0] is the position of the orbiting object and subsequent positions trail behind the velocity and drawn with decreasing alpha.
        protected SDL.Point[] _drawPoints = new SDL.Point[0];

        //for drawing the direction of thrust when newton thrusting (world coordinates)
        private Orbital.Vector2[] _thrustLinePoints = new Vector2[2];
        //above adjusted for camera position and zoom.
        protected SDL.Point[] _drawThrustLinePoints = new SDL.Point[2];
        //PointD[] _debugPoints;
        SDL.Point[] _debugDrawPoints = new SDL.Point[0];

        //user adjustable variables:
        internal UserOrbitSettings.OrbitBodyType BodyType = UserOrbitSettings.OrbitBodyType.Unknown;
        internal UserOrbitSettings.OrbitTrajectoryType TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Unknown;
        protected List<List<UserOrbitSettings>> _userOrbitSettingsMtx = new();
        protected UserOrbitSettings _userSettings { get { return _userOrbitSettingsMtx[(int)BodyType][(int)TrajectoryType]; } }

        //change after user makes adjustments:
        protected byte _numberOfArcSegments = 255; //how many segments in a complete 360 degree ellipse. this is set in UserOrbitSettings, localy adjusted because the whole point array needs re-creating when it changes.
        protected int _numberOfDrawSegments; //this is now many segments get drawn in the ellipse, ie if the _ellipseSweepAngle or _numberOfArcSegments are less, less will be drawn.
        protected float _segmentArcSweepRadians; //how large each segment in the drawn portion of the ellipse.
        protected float _alphaChangeAmount;

        private double _dv = 0;
        private KeplerElements _ke;
        private bool _isHyperbolic;
        private bool _isRetrograde;


        /// <summary>Snapshot constructor: trajectory from the view's elements, positions read
        /// through the replicated galaxy; the map rebuilds the icon when the snapshot changes.</summary>
        internal NewtonSimpleIcon(Pulsar4X.Api.NewtonSimpleMoveView newton, IPosition myPosition, IPosition parentPosition,
            UserOrbitSettings.OrbitBodyType bodyType, List<List<UserOrbitSettings>> settings, DateTime atTime) : base(parentPosition)
        {
            BodyType = bodyType;
            TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Hyperbolic;
            _parentPosDB = parentPosition;
            _positionDB = parentPosition;
            _myPosDB = myPosition;
            _userOrbitSettingsMtx = settings;
            _sgp = newton.CurrentTrajectory.StandardGravParameter;
            _soiRadiusM = newton.SoiRadiusM;
            _stateTime = atTime;
            _ke = newton.CurrentTrajectory.ToKeplerElements();
            UpdateUserSettings();
            CreatePointArray();
        }
        public void UpdateUserSettings()
        {
            //if this is the case, we need to rebuild the whole set of points.
            if (_userSettings.NumberOfArcSegments != _numberOfArcSegments)
            {
                _numberOfArcSegments = _userSettings.NumberOfArcSegments;
                _numberOfEllipsePoints = _numberOfArcSegments;
                _segmentArcSweepRadians = (float)(Math.PI * 2.0 / _numberOfArcSegments);
                _numberOfDrawSegments = (int)Math.Max(1, (_userSettings.EllipseSweepRadians / _segmentArcSweepRadians));
                _alphaChangeAmount = ((float)_userSettings.MaxAlpha - _userSettings.MinAlpha) / _numberOfDrawSegments;
                _numberOfDrawnPoints = _numberOfDrawSegments + 1;//one extra for the object position
                CreatePointArray();
            }
            else
            {
                _segmentArcSweepRadians = (float)(Math.PI * 2.0 / _numberOfArcSegments);
                _numberOfDrawSegments = (int)Math.Max(1, (_userSettings.EllipseSweepRadians / _segmentArcSweepRadians));
                _alphaChangeAmount = ((float)_userSettings.MaxAlpha - _userSettings.MinAlpha) / _numberOfDrawSegments;
                _numberOfDrawnPoints = _numberOfDrawSegments + 1; //one extra for the object position
            }

            _drawPoints = new SDL.Point[_numberOfDrawnPoints];
        }

        /// <summary>
        /// This is used to find which point in the Points array is closest to the object
        /// we then start drawing from that point and change the alpha
        /// </summary>
        void SetTrueAnomalyIndex()
        {
            if(_myPosDB == null)
                throw new NullReferenceException();
            if(_points.Length == 0)
                return;

            var rel = _myPosDB.RelativePosition;
            if (_hasTaRelPos && rel.X == _lastTaRelPos.X && rel.Y == _lastTaRelPos.Y)
                return;
            _hasTaRelPos = true;
            _lastTaRelPos = new Vector2(rel.X, rel.Y);

            // the point array is rebuilt with a new length when the user changes NumberOfArcSegments
            _taIndex = Math.Clamp(_taIndex, 0, _points.Length - 1);

            double dx = rel.X - _points[_taIndex].X;
            double dy = rel.Y - _points[_taIndex].Y;
            double minDistSq = dx * dx + dy * dy;

            for (int i = 0; i < _points.Length; i++)
            {
                dx = rel.X - _points[i].X;
                dy = rel.Y - _points[i].Y;
                double distSq = dx * dx + dy * dy;
                if (distSq < minDistSq)
                {
                    minDistSq = distSq;
                    _taIndex = i;
                }
            }
        }
        public override void OnPhysicsUpdate()
        {
            //snapshot-backed icons get rebuilt on change; just keep the trail on the ship.
            SetTrueAnomalyIndex();
        }

        internal void CreatePointArray()
        {
            _hasTaRelPos = false;
            _isHyperbolic = _ke.Eccentricity >= 1;
            if (!_isHyperbolic)
            {
                TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Elliptical;
                CreateEllipsePoints();
            }
            else
            {
                TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Hyperbolic;
                CreateHyperbolicPoints();
            }

            SetTrueAnomalyIndex();
        }

        private void CreateHyperbolicPoints()
        {
            double a = _ke.SemiMajorAxis;
            double e = _ke.Eccentricity;
            double lop = OrbitalMath.GetLongditudeOfPeriapsis(_ke.Inclination, _ke.AoP, _ke.LoAN);
            double soi = _soiRadiusM;
            if (!(soi > 0) || double.IsInfinity(soi) || double.IsNaN(soi))
                soi = Math.Abs(a) * (e + 1) * 8;

            double p = EllipseMath.SemiLatusRectum(a, e);
            double angleToSoi = EllipseMath.TrueAnomalyAtRadus(soi, p, e);
            if (!double.IsFinite(angleToSoi) || angleToSoi == 0)
                angleToSoi = Math.Acos(Math.Clamp(-1.0 / e, -1, 1));

            _points = CreatePrimitiveShapes.HyperbolicPoints(a, e, lop, angleToSoi, _numberOfArcSegments + 1);
            _numberOfEllipsePoints = _points.Length;

            var inclination = Angle.NormaliseRadiansPositive(_ke.Inclination);
            _isRetrograde = inclination > 0.5 * Math.PI && inclination < 1.5 * Math.PI;
        }

        /// <summary>
        /// Create an array of points for a full ellipse with the correct eccentricity, lop, and focal point offset
        /// ie the focal point should be the "center" or 0,0
        /// </summary>
        private void CreateEllipsePoints()
        {
            if(_points is null || _points.Length != _numberOfEllipsePoints)
                _points = new Orbital.Vector2[_numberOfEllipsePoints];
            if (_drawPoints.Length != _numberOfDrawnPoints)
                _drawPoints = new SDL.Point[_numberOfDrawnPoints];
            double a = _ke.SemiMajorAxis;
            double b = _ke.SemiMinorAxis;
            double linierEccentricity = _ke.Eccentricity * a;
            double _lop = _ke.AoP + _ke.LoAN;

            double dTheta = Math.PI * 2 / (_numberOfEllipsePoints - 1);
            double ct = Math.Cos(_lop);
            double st = Math.Sin(_lop);
            double cdp = Math.Cos(dTheta);
            double sdp = Math.Sin(dTheta);
            double fooA = cdp + sdp * st * ct * (a / b - b / a);
            double fooB = -sdp * ((b * st) * (b * st) + ((a * ct) * (a * ct))) / (a * b);
            double fooC = sdp * ((b * ct) * (b * ct) + ((a * st) * (a * st))) / (a * b);
            double fooD = cdp + sdp * st * ct * (b / a - a / b);
            fooD -= (fooC * fooB) / fooA;
            fooC = fooC / fooA;

            double x = a * ct;
            double y = a * st;

            //we want the focal point of the ellipse to be at the 'center'
            //linier ecccentricity is the offset ie the distance between focal and center.
            //we have to rotate the offset since we're already rotating the ellipse above.
            double xc = Math.Cos(_lop) * -linierEccentricity;
            double yc = Math.Sin(_lop) * -linierEccentricity;

            for (int i = 0; i < _numberOfEllipsePoints; i++)
            {
                _points[i] = new Orbital.Vector2()
                {
                    X = xc + x,
                    Y = yc + y,
                };
                x = fooA * x + fooB * y;
                y = fooC * x + fooD * y;
            }
        }

        void FrameUpdateHyperbola(Matrix matrix, Camera camera)
        {
            // Same construction as OrbitHyperbolicIcon2: open arc SOI → periapsis → SOI, no wrap.
            var foo = camera.ViewCoordinateV2_m(WorldPosition_m);
            var trns = Matrix.IDTranslate(foo.X, foo.Y);
            var scAU = Matrix.IDScale(6.6859E-12, 6.6859E-12);
            var mtrx = scAU * matrix * trns;
            var spos = camera.ViewCoordinateV2_m(_myPosDB.AbsolutePosition);

            int remaining = _isRetrograde
                ? Math.Max(0, _taIndex)
                : Math.Max(0, _points.Length - _taIndex - 1);
            if (_drawPoints.Length != remaining + 1)
                _drawPoints = new SDL.Point[remaining + 1];
            _numberOfDrawSegments = Math.Max(1, _drawPoints.Length - 1);
            _alphaChangeAmount = ((float)_userSettings.MaxAlpha - _userSettings.MinAlpha) / _numberOfDrawSegments;

            _drawPoints[0] = new SDL.Point() { X = (int)spos.X, Y = (int)spos.Y };
            int i2 = 1;
            if (_isRetrograde)
            {
                for (int i = _taIndex - 1; i >= 0 && i2 < _drawPoints.Length; i--)
                {
                    _drawPoints[i2] = mtrx.TransformToSDL_Point(_points[i].X, _points[i].Y);
                    i2++;
                }
            }
            else
            {
                for (int i = _taIndex + 1; i < _points.Length && i2 < _drawPoints.Length; i++)
                {
                    _drawPoints[i2] = mtrx.TransformToSDL_Point(_points[i].X, _points[i].Y);
                    i2++;
                }
            }
        }

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            if(_myPosDB == null)
                throw new NullReferenceException();

            SetTrueAnomalyIndex();
            if (_isHyperbolic)
            {
                FrameUpdateHyperbola(matrix, camera);
                return;
            }

            //resize from m to au because zoom is au
            //resize for zoom
            //translate to position
            var foo = camera.ViewCoordinate_m(WorldPosition_m);
            var trns = Matrix.IDTranslate(foo.X, foo.Y);
            var scAU = Matrix.IDScale(6.6859E-12, 6.6859E-12);
            var scZm = camera.GetZoomMatrixFlippedY();
            var mtrx = scAU * scZm *  trns;

            int index = _taIndex;
            var spos = camera.ViewCoordinateV2_m(_myPosDB.AbsolutePosition);

            //_drawPoints[0] = mtrx.TransformToSDL_Point(_bodyrelativePos.X, _bodyrelativePos.Y);
            // [0] is the position of the object.
            _drawPoints[0] = new SDL.Point(){ X = (int)spos.X, Y = (int)spos.Y };
            bool perspective = camera.TiltRad > 0 && camera.MapPerspectiveBlend > 0;
            var origin = WorldPosition_m;
            // Walk decreasing true-anomaly (same as OrbitEllipseIcon) so alpha fades
            // behind the ship, not ahead of it.
            for (int i = 1; i < _numberOfDrawnPoints; i++)
            {
                if (index > 0)
                    index--;
                else
                    index = _numberOfEllipsePoints - 1;
                _drawPoints[i] = perspective
                    ? camera.ViewCoordinate_m(new Vector2(origin.X + _points[index].X, origin.Y + _points[index].Y))
                    : mtrx.TransformToSDL_Point(_points[index].X, -_points[index].Y);
            }

            /*
            for (int i = 0; i < _numberOfDrawSegments; i++)
            {
                _drawPoints[i] = mtrx.TransformToSDL_Point(Points[i].X, Points[i].Y);
            }*/

            var foo2 = camera.ViewCoordinate_m(_myPosDB.AbsolutePosition);
            var trns2 = Matrix.IDTranslate(foo2.X, foo2.Y);
            var mtrx2 = scAU * scZm *  trns2;
            for (int i = 0; i < 2; i++)
            {
                _drawThrustLinePoints[i] = mtrx2.TransformToSDL_Point(_thrustLinePoints[i].X, _thrustLinePoints[i].Y);
            }
        }

        public override void Draw(IntPtr rendererPtr, Camera camera)
        {
            //now we draw a line between each of the points in the translatedPoints[] array.
            if (_drawPoints.Length < _numberOfDrawSegments - 1)
                return;//why was this? maybe prevent a race condition or something?
            float alpha = _userSettings.MaxAlpha;
            for (int i = 0; i < _drawPoints.Length - 1; i++)
            {
                SDL.SetRenderDrawColor(rendererPtr, _userSettings.Red, _userSettings.Grn, _userSettings.Blu, (byte)alpha);//we cast the alpha here to stop rounding errors creeping up.
                DrawPrimitive.RenderLineClipped(rendererPtr, camera, _drawPoints[i].X, _drawPoints[i].Y, _drawPoints[i + 1].X, _drawPoints[i + 1].Y);
                alpha -= _alphaChangeAmount;
            }
            byte r = 100;
            byte g = 50;
            byte b = 200;
            byte a = 255;

            //now draw the thrust line.
            SDL.SetRenderDrawColor(rendererPtr, r, g, b, a);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, _drawThrustLinePoints[0].X, _drawThrustLinePoints[0].Y, _drawThrustLinePoints[1].X, _drawThrustLinePoints[1].Y);
        }


        IPosition IKepler.PositionDB => _myPosDB;

        IPosition IKepler.ParentPosDB => _parentPosDB;

        double IKepler.SemiMaj => _ke.SemiMajorAxis;

        double IKepler.SemiMin => _ke.SemiMinorAxis;

        double IKepler.LoP_radians => OrbitalMath.GetLongditudeOfPeriapsis(_ke.Inclination, _ke.AoP, _ke.LoAN);

        double IKepler.Eccentricity => _ke.Eccentricity;

        double IKepler.LinearEccent => _ke.LinearEccentricity;
    }


}