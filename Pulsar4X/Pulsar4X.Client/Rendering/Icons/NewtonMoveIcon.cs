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
    public class NewtonMoveIcon : Icon, IUpdateUserSettings, IKepler
    {
        IPosition? _parentPosDB;
        IPosition? _myPosDB;
        double _sgp;
        double _soiRadiusM;
        Vector3 _currentVector_ms;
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

        //missiles only: a heading line along the parent-relative velocity, one second of travel long (world metres, y flipped)
        private readonly bool _isMissile;
        private Orbital.Vector2[] _headingLinePoints = new Vector2[2];
        private SDL.Point[] _drawHeadingLinePoints = new SDL.Point[2];
        /// <summary>How far ahead the missile heading line reaches, seconds of travel at the current velocity.</summary>
        internal const double HeadingLineSeconds = 1.0;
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
        private bool _hasManeuverDv;
        private bool _isHyperbolic;
        private bool _isRetrograde;

        /// <summary>The trajectory points, parent relative (m). Read by tests.</summary>
        internal Orbital.Vector2[] Points => _points;

        /// <summary>Snapshot constructor: trajectory from the NewtonMoveView's elements, positions
        /// read through the replicated galaxy. The map rebuilds this icon when the entity's
        /// snapshot changes (movers are re-pushed every tick), so it never re-reads engine state.</summary>
        internal NewtonMoveIcon(Pulsar4X.Api.NewtonMoveView newton, IPosition myPosition, IPosition parentPosition,
            UserOrbitSettings.OrbitBodyType bodyType, List<List<UserOrbitSettings>> settings, bool isMissile = false) : base(parentPosition)
        {
            _isMissile = isMissile;
            BodyType = bodyType;
            TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Hyperbolic;
            _parentPosDB = parentPosition;
            _positionDB = parentPosition;
            _myPosDB = myPosition;
            _userOrbitSettingsMtx = settings;
            _sgp = newton.Trajectory.StandardGravParameter;
            _soiRadiusM = newton.SoiRadiusM;
            _currentVector_ms = new Vector3(newton.CurrentVectorMps.X, newton.CurrentVectorMps.Y, newton.CurrentVectorMps.Z);
            _ke = newton.Trajectory.ToKeplerElements();

            var deltaV = new Vector3(newton.ManeuverDeltaVMps.X, newton.ManeuverDeltaVMps.Y, newton.ManeuverDeltaVMps.Z);
            _hasManeuverDv = deltaV.Length() > 0;
            SetThrustLine(deltaV, newton.ThrustNewtons);
            SetHeadingLine();

            UpdateUserSettings();
            CreatePointArray();
            if (deltaV.Length() > 0)
                TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.NewtonionThrust;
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

            // the point array is rebuilt with a new length when the trajectory changes between ellipse and hyperbola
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

        void SetThrustLine(Vector3 deltaV, double thrustNewtons)
        {
            if (deltaV.Length() > 0 && double.IsFinite(deltaV.Length()) && double.IsFinite(thrustNewtons))
            {
                var len = 0.1 * thrustNewtons;
                var line = Vector3.Normalise(deltaV) * len;

                _thrustLinePoints[0] = Vector2.Zero;
                _thrustLinePoints[1] = new Vector2 (line.X, -line.Y);
            }
            else
            {
                _thrustLinePoints[1] = Vector2.Zero;
            }
        }

        /// <summary>
        /// Missiles: from the missile along its parent-relative velocity, as far as it travels in
        /// <see cref="HeadingLineSeconds"/>. Nothing when it is not moving (or the velocity is not finite).
        /// </summary>
        void SetHeadingLine()
        {
            _headingLinePoints[0] = Vector2.Zero;
            _headingLinePoints[1] = Vector2.Zero;
            if (!_isMissile)
                return;
            var v = _currentVector_ms;
            if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || v.Length() <= 0)
                return;
            _headingLinePoints[1] = new Vector2(v.X * HeadingLineSeconds, -v.Y * HeadingLineSeconds);
        }

        /// <summary>The heading line's end, parent relative metres with y un-flipped (zero when not drawn). Read by tests.</summary>
        internal Vector3 HeadingLineEnd_m => new Vector3(_headingLinePoints[1].X, -_headingLinePoints[1].Y, 0);

        /// <summary>The thrust line's end, parent relative metres with y un-flipped (zero when not drawn). Read by tests.</summary>
        internal Vector3 ThrustLineEnd_m => new Vector3(_thrustLinePoints[1].X, -_thrustLinePoints[1].Y, 0);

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

            if(_hasManeuverDv)
                TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.NewtonionThrust;
            SetTrueAnomalyIndex();
        }

        private void CreateHyperbolicPoints()
        {
            // An open arc, SOI -> periapsis -> SOI, every slot filled (same construction as NewtonSimpleIcon).
            // The old build filled only the drawn arc of a full-ellipse sized array; the empty slots were (0,0),
            // the parent's centre, and the trail walked into them: long spikes from every missile to Ceres.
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
            // As the hyperbola: AoP + LoAN is only right for a prograde orbit; a missile flung back round Ceres is retrograde.
            double _lop = OrbitalMath.GetLongditudeOfPeriapsis(_ke.Inclination, _ke.AoP, _ke.LoAN);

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
            // Same walk as NewtonSimpleIcon: an open arc, never wrapped.
            var foo = camera.ViewCoordinateV2_m(WorldPosition_m);
            var trns = Matrix.IDTranslate(foo.X, foo.Y);
            var scAU = Matrix.IDScale(6.6859E-12, 6.6859E-12);
            var mtrx = scAU * matrix * trns;
            var spos = camera.ViewCoordinateV2_m(_myPosDB!.AbsolutePosition);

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
                FrameUpdateHyperbola(matrix, camera);
            else
                FrameUpdateEllipse(camera);

            var scAU = Matrix.IDScale(6.6859E-12, 6.6859E-12);
            var scZm = camera.GetZoomMatrixFlippedY();
            var foo2 = camera.ViewCoordinate_m(_myPosDB.AbsolutePosition);
            var trns2 = Matrix.IDTranslate(foo2.X, foo2.Y);
            var mtrx2 = scAU * scZm *  trns2;
            for (int i = 0; i < 2; i++)
            {
                _drawThrustLinePoints[i] = mtrx2.TransformToSDL_Point(_thrustLinePoints[i].X, _thrustLinePoints[i].Y);
                _drawHeadingLinePoints[i] = mtrx2.TransformToSDL_Point(_headingLinePoints[i].X, _headingLinePoints[i].Y);
            }
        }

        void FrameUpdateEllipse(Camera camera)
        {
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
            _drawPoints[0] = new SDL.Point(){ X = (int)spos.X, Y = (int)spos.Y};
            // Points are built counter-clockwise. Walk opposite the ship's motion
            // (sign of r × v) so the fade trails behind, matching OrbitEllipseIcon.
            var rel = _myPosDB.RelativePosition;
            bool increasing = OrbitTrailOrder.WalkIncreasingIndex(rel.X, rel.Y, _currentVector_ms.X, _currentVector_ms.Y);
            //we should have one less segment than points.
            //we should have more Points than _drawPoints. (Points is a full ellipse, we normaly only draw an arc)
            for (int i = 1; i < _numberOfDrawnPoints; i++)
            {
                index = OrbitTrailOrder.StepIndex(index, _numberOfEllipsePoints, increasing);
                _drawPoints[i] = mtrx.TransformToSDL_Point(_points[index].X, -_points[index].Y);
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

            //missiles: the heading line, cyan, where it will be in one second if it keeps its velocity.
            if (_isMissile)
            {
                SDL.SetRenderDrawColor(rendererPtr, 60, 220, 230, 255);
                DrawPrimitive.RenderLineClipped(rendererPtr, camera, _drawHeadingLinePoints[0].X, _drawHeadingLinePoints[0].Y, _drawHeadingLinePoints[1].X, _drawHeadingLinePoints[1].Y);
            }
        }


        IPosition IKepler.PositionDB => _myPosDB;

        IPosition IKepler.ParentPosDB => _parentPosDB;

        double IKepler.SemiMaj => _ke.SemiMajorAxis;

        double IKepler.SemiMin => _ke.SemiMinorAxis;

        double IKepler.LoP_radians => OrbitalMath.GetLongditudeOfPeriapsis(_ke.Inclination, _ke.AoP, _ke.LoAN);

        double IKepler.Eccentricity => _ke.Eccentricity;

        double IKepler.LinearEccent => _ke.LinearEccentricity;
    }

    /// <summary>
    /// I think this version was just an attempt to re-write another verson that would be more versitile needing less versions to draw the orbit lines?
    /// </summary>
    public class KeIcon : Icon, IUpdateUserSettings
    {
        int _numberOfPoints;
        //internal float a;
        //protected float b;
        protected Orbital.Vector2[] _points = new Vector2[0]; //we calculate points around the ellipse and add them here. when we draw them we translate all the points.
        protected SDL.Point[] _drawPoints = new SDL.Point[0];

        //user adjustable variables:
        internal UserOrbitSettings.OrbitBodyType BodyType = UserOrbitSettings.OrbitBodyType.Unknown;
        internal UserOrbitSettings.OrbitTrajectoryType TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Unknown;
        protected List<List<UserOrbitSettings>> _userOrbitSettingsMtx;
        protected UserOrbitSettings _userSettings { get { return _userOrbitSettingsMtx[(int)BodyType][(int)TrajectoryType]; } }

        //change after user makes adjustments:
        protected byte _numberOfArcSegments = 255; //how many segments in a complete 360 degree ellipse. this is set in UserOrbitSettings, localy adjusted because the whole point array needs re-creating when it changes.
        protected int _numberOfDrawSegments; //this is now many segments get drawn in the ellipse, ie if the _ellipseSweepAngle or _numberOfArcSegments are less, less will be drawn.
        protected float _segmentArcSweepRadians; //how large each segment in the drawn portion of the ellipse.
        protected float _alphaChangeAmount;
        private KeplerElements _ke;
        private StateVectors _sv;
        private double _parentSOI_m = 0;
        private GlobalUIState _uiState;
        private double _e;
        private int _taIndex;

        public KeIcon(KeplerElements ke, StateVectors sv, Vector3 parentPos, double parentSoiM, GlobalUIState uiState) : base(parentPos)
        {
            _ke = ke;
            _sv = sv;
            _e = _ke.Eccentricity;
            _userOrbitSettingsMtx = uiState.UserOrbitSettingsMtx;
            _uiState = uiState;
            _parentSOI_m = parentSoiM;
            TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Elliptical;
            if (_e > 1)
                TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Hyperbolic;
            UpdateUserSettings();
            CreatePointArray();
            //DebugShowCenter = true;

        }


        public void UpdateUserSettings()
        {
            //if this is the case, we need to rebuild the whole set of points.
            if (_userSettings.NumberOfArcSegments != _numberOfArcSegments)
            {
                _numberOfArcSegments = _userSettings.NumberOfArcSegments;
                _segmentArcSweepRadians = (float)(Math.PI * 2.0 / _numberOfArcSegments);
                _numberOfDrawSegments = (int)Math.Max(1, (_userSettings.EllipseSweepRadians / _segmentArcSweepRadians));
                _alphaChangeAmount = ((float)_userSettings.MaxAlpha - _userSettings.MinAlpha) / _numberOfDrawSegments;
                _numberOfPoints = _numberOfDrawSegments + 1;
                CreatePointArray();
            }
            _segmentArcSweepRadians = (float)(Math.PI * 2.0 / _numberOfArcSegments);
            _numberOfDrawSegments = (int)Math.Max(1, (_userSettings.EllipseSweepRadians / _segmentArcSweepRadians));
            _alphaChangeAmount = ((float)_userSettings.MaxAlpha - _userSettings.MinAlpha) / _numberOfDrawSegments;
            _numberOfPoints = _numberOfDrawSegments + 1;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="absoluteParenPos">in meters</param>
        /// <param name="parentSoi"></param>
        public void UpdateParent(Vector3 absoluteParenPos, double parentSoi)
        {
            _worldPosition_m = absoluteParenPos;
            _parentSOI_m = parentSoi;
        }

        public void ForceUpdate(KeplerElements ke, StateVectors sv)
        {
            if(ke.StandardGravParameter == 0)
                throw new Exception("kepler elements are malformed");
            _ke = ke;
            _sv = sv;
            _e = ke.Eccentricity;
            if (_e >= 1)
                TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Hyperbolic;
            else
                TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Elliptical;

            CreatePointArray();
            SetTrueAnomalyIndex();
        }

        void SetTrueAnomalyIndex()
        {
            Orbital.Vector2 pos = new Vector2(_sv.Position.X, _sv.Position.Y);
            double minDist = (pos - _points[_taIndex]).Length();

            for (int i =0; i < _points.Length; i++)
            {
                double dist = (pos - _points[i]).Length();
                if (dist < minDist)
                {
                    minDist = dist;
                    _taIndex = i;
                }
            }
        }

        public override void OnPhysicsUpdate()
        {
            if (_e != _ke.Eccentricity)//check if the eccentricity has changed.
            {
                _e = _ke.Eccentricity;
                if (_e >= 1)
                    TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Hyperbolic;
                else
                    TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Elliptical;

                CreatePointArray();
            }
        }

        private void CreatePointArray()
        {
            if(_ke.Eccentricity < 1)
            {
                TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Elliptical;
                CreateEllipsePoints();
            }
            else
            {
                TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Hyperbolic;
                CreateHyperbolicPoints();
            }
        }

        private void CreateHyperbolicPoints()
        {
            double e = _ke.Eccentricity;
            double r = _sv.Position.Length();
            double v = _sv.Velocity.Length();
            double a = _ke.SemiMajorAxis;    //semiMajor Axis
            double b = _ke.SemiMinorAxis;     //semiMinor Axis

            double a1 = 1 / (2 / r - Math.Pow(v, 2) / _ke.StandardGravParameter);    //semiMajor Axis
            double b1 = -a * Math.Sqrt(Math.Pow(e, 2) - 1);     //semiMinor Axis
            Vector3 eccentVector = OrbitalMath.EccentricityVector(
                _ke.StandardGravParameter,
                _sv.Position,
                new Vector3(_sv.Velocity.X, _sv.Velocity.Y, 0));
            double e1 = eccentVector.Length();

            double linierEccentricity = e * a;

            //longditudeOfPeriapsis;
            double _lop = _ke.AoP + _ke.LoAN;

            double p = EllipseMath.SemiLatusRectum(a, e);
            double angleToSOIPoint = Math.Abs(EllipseMath.TrueAnomalyAtRadus(_parentSOI_m, p, e));
            double p1 = EllipseMath.SemiLatusRectum(a1, e1);
            double ang1 = Math.Abs(EllipseMath.TrueAnomalyAtRadus(_parentSOI_m, p1, e1));

            //the angle used in the calculation is not from the focal point, but from the center( x=a y=0)
            //angleToSOIPoint however is from the focal point so we need to translate from that frame of reference to one from the center.

            double y = Math.Abs(Math.Sin(angleToSOIPoint) * _parentSOI_m);
            double x = Math.Abs(Math.Cos(angleToSOIPoint) * _parentSOI_m);
            double x2 = linierEccentricity + x;
            double thetaMax = Math.Atan2(y, x2);

            //make it an odd number of points
            if (_numberOfPoints % 2 == 0)
                _numberOfPoints += 1;
            int ctrIndex = _numberOfPoints / 2;

            double dtheta = thetaMax / (ctrIndex - 1);
            double fooA = Math.Cosh(dtheta);
            double fooB = (a / b) * Math.Sinh(dtheta);
            double fooC = (b / a) * Math.Sinh(dtheta);
            double xn = a;
            double yn = 0;

            //first create a list of points for one side of the raw hyperbol
            var points = new Orbital.Vector2[ctrIndex + 1];
            points[0] = new Orbital.Vector2() { X = -xn, Y = yn }; //periapsis
            for (int i = 1; i < ctrIndex + 1; i++)
            {
                var lastx = xn;
                var lasty = yn;
                xn = fooA * lastx + fooB * lasty;
                yn = fooC * lastx + fooA * lasty;
                points[i] = new Orbital.Vector2() { X = -xn, Y = yn };
            }


            //now translate and rotate it into place, and mirror.
            var mtxtr = Matrix.IDTranslate(linierEccentricity, 0);
            var mtxrt = Matrix.IDRotate(_lop);
            var mtx = mtxtr * mtxrt;
            var mtxmr =  Matrix.IDMirror(true, false) * mtx;

            _points = new Orbital.Vector2[_numberOfPoints];
            _points[ctrIndex] = mtx.TransformToVector2(points[0]); //periapsis

            int j = ctrIndex + 1;
            int k = ctrIndex - 1;
            for (int i = 1; i < ctrIndex + 1; i++)
            {
                _points[j] = mtx.TransformToVector2(points[i]);
                _points[k] = mtxmr.TransformToVector2(points[i]);
                j++;
                k--;
            }

        }

        private void CreateEllipsePoints()
        {

            double a = _ke.SemiMajorAxis;
            double b = _ke.SemiMinorAxis;
            double linierEccentricity = _ke.Eccentricity * a;
            double _lop = _ke.AoP + _ke.LoAN;

            double dTheta = 2 * Math.PI / _numberOfPoints; // _userSettings.EllipseSweepRadians / (_numberOfPoints - 1);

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

            _points = new Orbital.Vector2[_numberOfPoints];

            for (int i = 0; i < _numberOfPoints; i++)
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

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            //resize from m to au because zoom is au
            //resize for zoom
            //translate to position

            ViewScreenPos = camera.ViewCoordinate_m(WorldPosition_m);
            var mir = Matrix.IDMirror(true, false);
            var scAU = Matrix.IDScale(6.6859E-12, 6.6859E-12);
            var scZm = camera.GetZoomMatrixFlippedY();
            var trns = Matrix.IDTranslate(ViewScreenPos.X, ViewScreenPos.Y);

            var mtrx = mir * scAU * scZm *  trns;
            _drawPoints = new SDL.Point[_numberOfPoints + 1];

            int shapeCount = Shapes.Count;
            DrawShapes = new Shape[shapeCount];
            if (DebugShowCenter)
            {
                DrawShapes = new Shape[shapeCount+1];
                var mtxb = Matrix.IDTranslate(ViewScreenPos.X, ViewScreenPos.Y);
                DrawShapes[0] = CreatePrimitiveShapes.CenterWidget(trns);
            }

            _drawPoints[0] = mtrx.TransformToSDL_Point(_sv.Position.X, _sv.Position.Y);
            if(TrajectoryType == UserOrbitSettings.OrbitTrajectoryType.Elliptical)
            {
                //we do this so we can start drawing from the position of the entity,
                //and fade the line using alpha in the colour (when draw)
                int index = _taIndex;
                for (int i = 1; i < _numberOfPoints + 1; i++)
                {
                    if (index < _numberOfPoints - 1)

                        index++;
                    else
                        index = 0;
                   _drawPoints[i] = mtrx.TransformToSDL_Point(_points[index].X, _points[index].Y);
                }
            }
            else
            {
                _drawPoints = mtrx.TransformToSDL_Point(_points);
            }
        }

        public override void Draw(IntPtr rendererPtr, Camera camera)
        {
            //now we draw a line between each of the points in the translatedPoints[] array.
            if (_drawPoints.Length < _numberOfDrawSegments - 1)
                return;
            float alpha = _userSettings.MaxAlpha;
            for (int i = 0; i < _numberOfDrawSegments - 1; i++)
            {
                SDL.SetRenderDrawColor(rendererPtr, _userSettings.Red, _userSettings.Grn, _userSettings.Blu, (byte)alpha);//we cast the alpha here to stop rounding errors creeping up.
                DrawPrimitive.RenderLineClipped(rendererPtr, camera, _drawPoints[i].X, _drawPoints[i].Y, _drawPoints[i + 1].X, _drawPoints[i + 1].Y);
                alpha -= _alphaChangeAmount;
            }
            base.Draw(rendererPtr, camera);
        }


    }


}