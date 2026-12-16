using Pulsar4X.Orbital;
using SDL3;
using System;

using Point = SDL3.SDL.Point;
using Vector2 = Pulsar4X.Orbital.Vector2;

namespace Pulsar4X.Client
{
    public struct CameraState
    {
        public Orbital.Vector3 Position;
        public float ZoomLevel;
        public bool IsPinnedToEntity;
        public int PinnedEntityGuid;
    }

    public class Camera
    {
        float _mouseX = 0;
        float _mouseY = 0;

        internal bool IsGrabbingMap = false;
        internal float MouseFrameIncrementX;
        internal float MouseFrameIncrementY;

        internal bool IsPinnedToEntity { get; private set; }
        internal int PinnedEntityGuid;
        IPosition? _entityPosDB;
        internal Orbital.Vector3 _camWorldPos_m = new Orbital.Vector3();
        public Orbital.Vector3 CameraWorldPosition_AU
        {
            get
            {
                return Distance.MToAU(CameraWorldPosition);
            }

        }

        public Orbital.Vector3 CameraWorldPosition
        {
            get
            {
                if (IsPinnedToEntity && _entityPosDB != null)
                    return _camWorldPos_m + _entityPosDB.AbsolutePosition;
                else
                    return _camWorldPos_m;
            }
            set
            {
                if (IsPinnedToEntity)
                {
                    IsPinnedToEntity = false;
                }
                _camWorldPos_m = value;
            }
        }

        //public ImVec2 WorldPosition { get { return _cameraWorldPosition; } }

        public Vector2 ViewPortCenter {
            get {
                if (_viewPortSize != null)
                {
                    var v = _viewPortSize();
                    return new Orbital.Vector2(v.X * 0.5, v.Y * 0.5);
                }
                var s = _viewPort.Size;
                return new Orbital.Vector2(s.Width * 0.5f, s.Height * 0.5f);
            }
        }

        public Vector2 ViewPortSize
        {
            get {
                if (_viewPortSize != null)
                    return _viewPortSize();
                var s = _viewPort.Size;
                return new Orbital.Vector2(s.Width, s.Height);
            }
        }

        // Set for an off-screen camera (one not tied to the main window), which takes its size from here instead.
        readonly Func<Vector2>? _viewPortSize;

        public float ZoomLevel { get; set; } = 200;
        public double ZoomLevel_m { get; set; } = 1.496e11 / 200;
        public float zoomSpeed { get; set; } = 1.25f;

        public SDL3Window _viewPort;

        /// <summary>Pixels per AU at maximum zoom-in (about 20 px per metre, so a small missile's true-scale outline is legible).</summary>
        public const double MaxZoomLevel = 2.992e+12;
        /// <summary>Pixels per AU at maximum zoom-out. Prevents coordinates overflowing.</summary>
        public const double MinZoomLevel = 1e-2;

        // ----- tilt (docs/plans/map-3d.md §2.7) -----

        /// <summary>Zoom (pixels per AU) at which the camera starts to tilt: about where Earth turns from a disc into a sphere
        /// (MapLod.BodySphereMinPx). First guess, tuned by eye.</summary>
        public const double TiltStartZoom = 1e6;
        /// <summary>Zoom at which the tilt is full: Earth is several screens across, and a ship is still an icon.</summary>
        public const double TiltFullZoom = 1e8;
        /// <summary>The full tilt, degrees from straight down.</summary>
        public const double MaxTiltDegrees = 55;

        /// <summary>When false the map stays straight top-down at every zoom (the "Tilt the map when zoomed in" setting).</summary>
        public bool AutoTilt { get; set; } = true;

        /// <summary>
        /// The camera's tilt from straight down at a zoom: 0 up to <see cref="TiltStartZoom"/>, rising smoothly (a smoothstep in
        /// log zoom) to <see cref="MaxTiltDegrees"/> at <see cref="TiltFullZoom"/>, radians. A view effect only: the world stays
        /// on the z = 0 plane and nothing in the game changes.
        /// </summary>
        public static double TiltForZoom(double zoom)
        {
            if (!(zoom > TiltStartZoom))
                return 0;
            double t = Math.Clamp(Math.Log(zoom / TiltStartZoom) / Math.Log(TiltFullZoom / TiltStartZoom), 0, 1);
            return t * t * (3 - 2 * t) * MaxTiltDegrees * Math.PI / 180;
        }

        /// <summary>The tilt now, radians (0 when <see cref="AutoTilt"/> is off).</summary>
        public double TiltRad => AutoTilt ? TiltForZoom(ZoomLevel) : 0;

        public double TiltDegrees => TiltRad * 180 / Math.PI;

        /// <summary>
        /// How much the tilt shortens the map's Y on screen: cos of the tilt. The camera looks down on the z = 0 plane at an angle
        /// with no perspective, so the plane's Y shrinks by this about the window's middle and X is unchanged; a sphere stays a
        /// circle of its full radius, and an orbit ring becomes an ellipse.
        /// </summary>
        public double TiltScaleY => Math.Cos(TiltRad);

        /// <summary>
        /// Construct a new Camera class within the Graphic Control Viewport.
        /// </summary>
        public Camera(SDL3Window viewPort)
        {
            _viewPort = viewPort;

            var mainWin = (PulsarMainWindow)viewPort;
            mainWin.MouseMoveOccured += (object sender, SDL.Event e) => {
                _mouseX = e.Motion.X;
                _mouseY = e.Motion.Y;
            };

        }

        /// <summary>
        /// A camera for an off-screen view of the given size, such as a map drawn into an image inside a window. It is
        /// not tied to the main window: no window events, and <see cref="MouseWorldCoordinate_m"/> is not tracked.
        /// </summary>
        internal Camera(Func<Vector2> viewPortSize)
        {
            _viewPort = null!;
            _viewPortSize = viewPortSize;
        }

        public bool IsInViewm(Orbital.Vector3 worldPos)
        {
            if (worldPos.X > 0 && worldPos.X < this.ViewPortSize.X && worldPos.Y > 0 && worldPos.Y < this.ViewPortSize.Y)
                return true;
            else
                return false;
        }

        /// <summary>
        /// Checks if a screen position is within the viewport bounds (with optional margin).
        /// </summary>
        /// <param name="screenX">X coordinate in screen/view space</param>
        /// <param name="screenY">Y coordinate in screen/view space</param>
        /// <param name="width">Width of the element (for right/bottom edge check)</param>
        /// <param name="height">Height of the element (for right/bottom edge check)</param>
        /// <param name="margin">Extra margin around viewport to include partially visible elements</param>
        /// <returns>True if the element is at least partially visible on screen</returns>
        public bool IsOnScreen(float screenX, float screenY, float width = 0, float height = 0, float margin = 50)
        {
            // Check if the element's bounding box intersects with the viewport
            // Element is visible if:
            // - Right edge (screenX + width) is past the left viewport edge (-margin)
            // - Left edge (screenX) is before the right viewport edge (ViewPortSize.X + margin)
            // - Bottom edge (screenY + height) is past the top viewport edge (-margin)
            // - Top edge (screenY) is before the bottom viewport edge (ViewPortSize.Y + margin)
            return screenX + width > -margin &&
                   screenX < ViewPortSize.X + margin &&
                   screenY + height > -margin &&
                   screenY < ViewPortSize.Y + margin;
        }

        public void Unpin()
        {
            IsPinnedToEntity = false;
            PinnedEntityGuid = -1;
        }

        /// <summary>Pin to an entity by id, tracking its position through the replicated galaxy.</summary>
        public void PinToEntity(int entityId, string systemId, GlobalUIState state)
        {
            _entityPosDB = new SnapshotPosition(state, systemId, entityId);
            _camWorldPos_m = new Orbital.Vector3(); //zero on it.
            IsPinnedToEntity = true;
            PinnedEntityGuid = entityId;
        }

        /// <summary>Centres on an absolute world position (metres). Lets UI sourced from the API galaxy
        /// model centre the camera without an engine entity reference.</summary>
        public void CenterOnPosition(double xMetres, double yMetres, double zMetres)
        {
            _camWorldPos_m = new Vector3(xMetres, yMetres, zMetres);
        }

        /// <summary>Sets <see cref="ZoomLevel"/>, clamped to <see cref="MinZoomLevel"/> and
        /// <see cref="MaxZoomLevel"/>, and notifies listeners so map labels refresh.
        /// There is no smooth-zoom animation; this is instant, matching <see cref="ZoomIn"/> /
        /// <see cref="ZoomOut"/>.</summary>
        public void SetZoomLevel(float zoom)
        {
            if (float.IsNaN(zoom) || float.IsInfinity(zoom))
                return;
            ZoomLevel = (float)Math.Clamp((double)zoom, MinZoomLevel, MaxZoomLevel);
            ZoomOccured?.Invoke(this, ZoomLevel);
        }

        public CameraState SaveState()
        {
            return new CameraState
            {
                Position = _camWorldPos_m,
                ZoomLevel = ZoomLevel,
                IsPinnedToEntity = IsPinnedToEntity,
                PinnedEntityGuid = PinnedEntityGuid
            };
        }

        public void RestoreState(CameraState state, string systemId, GlobalUIState uiState)
        {
            _camWorldPos_m = state.Position;
            ZoomLevel = state.ZoomLevel;

            if (state.IsPinnedToEntity
                && uiState.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(state.PinnedEntityGuid) != null)
            {
                PinToEntity(state.PinnedEntityGuid, systemId, uiState);
            }
            else
            {
                Unpin();
            }
        }

        public Orbital.Vector2 ViewCoordinateV2_m(Orbital.Vector2 worldCoord_m)
        {
            //we're converting to AU here because zoom works best at AU...
            double x = (Distance.MToAU( worldCoord_m.X - CameraWorldPosition.X) * ZoomLevel + ViewPortCenter.X);
            double y = -(Distance.MToAU(worldCoord_m.Y - CameraWorldPosition.Y) * ZoomLevel * TiltScaleY - ViewPortCenter.Y);
            Orbital.Vector2 viewCoord = new Orbital.Vector2( x, y );

            return viewCoord;
        }

        public Orbital.Vector2 ViewCoordinateV2_m(Orbital.Vector3 worldCoord_m)
        {
            return ViewCoordinateV2_m((Vector2)worldCoord_m);
        }

        /// <summary>
        /// Convert a screen-space coordinate to an <see cref="int"/> without wrapping.
        /// A raw <c>(int)</c> of a value past ±2.1e9 is implementation-defined; this saturates
        /// so a body many AU off-screen at deep zoom stays off-screen instead of landing
        /// inside the window. Non-finite values become 0.
        /// </summary>
        public static int SaturateToInt(double value)
        {
            if (!double.IsFinite(value))
                return 0;
            if (value >= int.MaxValue)
                return int.MaxValue;
            if (value <= int.MinValue)
                return int.MinValue;
            return (int)value;
        }

        public Point ViewCoordinate_m(Orbital.Vector2 worldCoord_m)
        {
            Orbital.Vector2 coordinate = ViewCoordinateV2_m(worldCoord_m);
            return new Point { X = SaturateToInt(coordinate.X), Y = SaturateToInt(coordinate.Y) };
        }

        public Point ViewCoordinate_m(Orbital.Vector3 worldCoord_m)
        {
            return ViewCoordinate_m((Vector2)worldCoord_m);
        }

        public Point ViewCoordinate_AU(Orbital.Vector3 worldCoord_AU)
        {
            // Since this method uses AU anyway, might as well return it
            return ViewCoordinate_m(Distance.AuToMt(worldCoord_AU));
        }


        public Orbital.Vector2 ViewCoordinateV2_AU(Orbital.Vector2 worldCoord_AU)
        {
            // Since this method uses AU anyway, might as well return it
            return ViewCoordinateV2_m(Distance.AuToMt(worldCoord_AU));
        }

        public Orbital.Vector2 ViewCoordinateV2_AU(Orbital.Vector3 worldCoord_AU)
        {
            // Since this method  uses AU anyway, might as well return it
			return ViewCoordinateV2_m(Distance.AuToMt(worldCoord_AU));
		}

        public Orbital.Vector3 MouseWorldCoordinate_m()
        {
            return WorldCoordinate_m(_mouseX, _mouseY);
        }

        public Orbital.Vector3 MouseWorldCoordinate_AU()
        {
            return Distance.MToAU(MouseWorldCoordinate_m());
        }

        /// <summary>
        /// returns the worldCoordinate of a given View Coordinate: the point on the map's z = 0 plane under that pixel, with the
        /// camera tilt undone.
        /// </summary>
        /// <param name="viewCoordinate"></param>
        /// <returns></returns>
        public Orbital.Vector3 WorldCoordinate_m(double viewCoordinateX, double viewCoordinateY)
        {
            double x = (Distance.AuToMt(viewCoordinateX - ViewPortCenter.X) / ZoomLevel) + CameraWorldPosition.X;
            double y = -((Distance.AuToMt(viewCoordinateY - ViewPortCenter.Y) / (ZoomLevel * TiltScaleY)) - CameraWorldPosition.Y);
            return new Orbital.Vector3(x, y, 0);
        }

        /// <summary>
        /// Returns the size of an object in view-Coordinates
        /// </summary>
        /// <param name="worldSize"></param>
        /// <returns></returns>
        public Orbital.Vector2 ViewSize(Orbital.Vector2 worldSize)
        {
            Orbital.Vector2 viewSize = new Orbital.Vector2(worldSize.X * ZoomLevel, worldSize.Y * ZoomLevel);
            return viewSize;
        }

        /// <summary>
        /// Returns the Distance in view-Coordinates
        /// </summary>
        /// <param name="dist_AU"></param>
        /// <returns></returns>
        public float ViewDistance(double dist_AU)
        {
            return (float)(dist_AU * ZoomLevel);
        }

        /// <summary>
        /// Returns the Distance in World-Coordinates
        /// </summary>
        /// <param name="dist"> in Pixels</param>
        /// <returns></returns>
        public double WorldDistance_AU(float dist)
        {
            return dist / ZoomLevel;
        }

        /// <summary>
        /// Returns the Distance in World-Coordinates
        /// </summary>
        /// <param name="dist"> in Pixels</param>
        /// <returns></returns>
        public double WorldDistance_m(float dist)
        {
            return Distance.AuToMt(dist / ZoomLevel);
        }

        /// <summary>
        /// Returns the size of an object in world-Coordinates
        /// </summary>
        /// <param name="viewSize"></param>
        /// <returns></returns>
        public Orbital.Vector2 WorldSize(Orbital.Vector2 viewSize)
        {
            return new Orbital.Vector2(viewSize.X / ZoomLevel, viewSize.Y / ZoomLevel);
        }

        internal event EventHandler<float> ZoomOccured;
        internal event EventHandler<Vector3> PanOccured;

        /// <summary>
        /// Offset the position of the camare i.e. Pan in world units.
        /// <param name="xOffset">Pans the camera horizontaly relative to offset</param>
        /// <param name="yOffset">Pans the camera verticaly relative to offset</param>
        /// </summary>
        public void WorldOffset_m(double xOffset, double yOffset)
        {
            _camWorldPos_m.X += (float)(xOffset * UniversalConstants.Units.MetersPerAu / ZoomLevel);
            _camWorldPos_m.Y += (float)(-yOffset * UniversalConstants.Units.MetersPerAu / (ZoomLevel * TiltScaleY));
            PanOccured?.Invoke(this, _camWorldPos_m);
        }


        /// <summary>
        /// Zoom in and keep try to keep the given pixel under the mouse.
        /// </summary>
        /// <param name="zoomCoords">The coordinates of the panel to zoom in</param>
        public void ZoomIn(int mouseX, int mouseY)
        {
            if (ZoomLevel < MaxZoomLevel)
            {
                ZoomKeepingPixel(ZoomLevel * zoomSpeed, mouseX, mouseY);
                ZoomOccured?.Invoke(this, ZoomLevel);
            }
        }

        /// <summary>Sets the zoom and pans so the map point under (x, y) stays under it. The tilt changes with the zoom, so the
        /// pan is worked out from the point itself rather than from the zoom ratio.</summary>
        void ZoomKeepingPixel(float zoom, double x, double y)
        {
            var before = WorldCoordinate_m(x, y);
            ZoomLevel = zoom;
            var after = WorldCoordinate_m(x, y);
            _camWorldPos_m.X += before.X - after.X;
            _camWorldPos_m.Y += before.Y - after.Y;
            PanOccured?.Invoke(this, _camWorldPos_m);
        }


        /// <summary>
        /// Zoom out and keep try to keep the given pixel under the mouse.
        /// </summary>
        /// <param name="zoomCoords">The coordinates of the panel to soom out from</param>
        public void ZoomOut(int mouseX, int mouseY)
        {
            if (ZoomLevel > MinZoomLevel)
            {
                ZoomKeepingPixel(ZoomLevel / zoomSpeed, mouseX, mouseY);
                ZoomOccured?.Invoke(this, ZoomLevel);
            }
        }

        /// <summary>
        /// returns a matrix scaled to zoom. is not translated to camera position.
        /// </summary>
        /// <returns>The zoom matrix.</returns>
        public Matrix GetZoomMatrix()
        {
            var mirrorMatrix = Matrix.IDMirror(true, false);
            var scaleMtx = Matrix.IDScale(ZoomLevel, ZoomLevel * TiltScaleY);
            return mirrorMatrix * scaleMtx;
        }

        public Matrix GetPanMatrix()
        {
            double x = (0 - CameraWorldPosition_AU.X) * ZoomLevel + ViewPortCenter.X;
            double y = -((0 - CameraWorldPosition_AU.Y) * ZoomLevel * TiltScaleY - ViewPortCenter.Y);
            return Matrix.IDTranslate(x, y);
        }

        /// <summary>
        /// Thhis is used to see if the camera position or zoom has changed, is there a faster way to do it? probibly.
        /// </summary>
        /// <returns></returns>
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + _camWorldPos_m.X.GetHashCode();
                hash = hash * 23 + _camWorldPos_m.Y.GetHashCode();
                //hash = hash * 23 + _camWorldPos_m.Z.GetHashCode();
                hash = hash * 23 + ZoomLevel.GetHashCode();
                hash = hash * 23 + AutoTilt.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Cursor crosshair.
    /// Primarily made to debug a problem with getting the world coordinate of the mouse cursor.
    /// </summary>
    class CursorCrosshair : Icon
    {
        public CursorCrosshair(Orbital.Vector3 positionM) : base(positionM)
        {
            var colour = new SDL.Color() { R = 0, G = 255, B = 0, A = 255 };

            Orbital.Vector2 point0 = new Orbital.Vector2() { X = -5, Y = 0 };
            Orbital.Vector2 point1 = new Orbital.Vector2() { X = +5, Y = 0 };
            Shape shape0 = new Shape() { Points = new Orbital.Vector2[2] { point0, point1 }, Color = colour };

            Orbital.Vector2 point2 = new Orbital.Vector2() { X = 0, Y = -5 };
            Orbital.Vector2 point3 = new Orbital.Vector2() { X = 0, Y = +5 };
            Shape shape1 = new Shape() { Points = new Orbital.Vector2[2] { point2, point3 }, Color = colour };

            this.Shapes = new System.Collections.Generic.List<Shape>() { shape0, shape1 };
        }

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            WorldPosition_m = camera.MouseWorldCoordinate_m();
            base.OnFrameUpdate(matrix, camera);
        }

    }
}
