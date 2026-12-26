using System;
using System.Collections.Generic;
using Pulsar4X.Input;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client
{

    public interface IDrawData
    {
        void OnFrameUpdate(Matrix matrix, Camera camera);
        void OnPhysicsUpdate();
        void Draw(IntPtr rendererPtr, Camera camera);
        //Shape[] GetDrawData();
    }

    public interface IUpdateUserSettings
    {
        void UpdateUserSettings();
    }

    /// <summary>
    /// A Collection of Shapes which will make up an icon.
    /// </summary>
    public class Icon : IDrawData
    {
        internal bool DebugShowCenter = false;

        protected IPosition _positionDB = null!;
        protected Orbital.Vector3 _worldPosition_m { get; set; }
        public Orbital.Vector3 WorldPosition_AU
        {
            get { return Distance.MToAU(WorldPosition_m); }
        }
        public Orbital.Vector3 WorldPosition_m
        {
            get
            {
                if (positionByDB)
                    return _positionDB.AbsolutePosition + _worldPosition_m;
                else
                    return _worldPosition_m;
            }
            set
            {
                _worldPosition_m = value;
            }
        }
        /// <summary>
        /// If this is true, WorldPosition will be the sum of the PositionDB and any value given to WorldPosition
        /// </summary>
        protected bool positionByDB;
        public SDL.Point ViewScreenPos;
        public List<Shape> Shapes = new List<Shape>(); //these could change with entity changes.
        public Shape[] DrawShapes = null!;
        //public bool ShapesScaleWithZoom = false; //this possibly could change if you're zoomed in enough? normaly though, false for entity icons, true for orbit rings
        public float Scale = 1;
        public float Heading = 0;
        public bool InMeters = false;
        public Icon(IPosition positionDB)
        {
            _positionDB = positionDB;
            positionByDB = true;
        }
        public Icon(Vector3 position_m)
        {
            _worldPosition_m = position_m;
            positionByDB = false;
        }

        protected GlobalUIState? _state = null;
        public void AttachState(GlobalUIState state)
        {
            _state = state;
        }

        public void ResetPositionDB(IPosition positionDB)
        {
            _positionDB = positionDB;
            positionByDB = true;
        }

        public virtual void OnPhysicsUpdate()
        {

        }

        /// <summary>Where the icon's middle is on screen: its place on the map's plane; a star's or body's is its sphere's.</summary>
        protected virtual Vector2 ScreenAt(Camera camera) => camera.ViewCoordinateV2_m(WorldPosition_m);

        public virtual void OnFrameUpdate(Matrix matrix, Camera camera)
        {


            ViewScreenPos = camera.ViewCoordinate_m(WorldPosition_m);
            var pos = ScreenAt(camera);
            var mirrorMtx = Matrix.IDMirror(true, false);
            var scaleMtx = Matrix.IDScale(Scale, Scale);
            var posMtx = Matrix.IDTranslate(pos.X, pos.Y);
            Matrix mtx = mirrorMtx * scaleMtx * posMtx;

            int shapeCount = Shapes.Count;
            int dsi = DebugShowCenter ? 3 : 0;
            // Reuse last frame's arrays when the shape layout is unchanged: this runs for every
            // icon every frame, and fresh arrays each time were a steady source of GC churn.
            if (DrawShapes == null || DrawShapes.Length != shapeCount + dsi)
                DrawShapes = new Shape[shapeCount + dsi];

            if (DebugShowCenter)
            {
                var mtxb = Matrix.IDTranslate(ViewScreenPos.X, ViewScreenPos.Y);
                DrawShapes[0] = CreatePrimitiveShapes.CenterWidget(mtxb);

                var abspos = camera.ViewCoordinateV2_m(_positionDB.AbsolutePosition);
                Shape absCtr = new Shape();
                absCtr.Points = CreatePrimitiveShapes.Crosshair();
                byte r = 150;
                byte g = 50;
                byte b = 200;
                byte a = 255;
                SDL.Color colour = new SDL.Color() { R = r, G = g, B = b, A = a };
                absCtr.Color = colour;
                DrawShapes[1] = absCtr;

                var ralpos = camera.ViewCoordinateV2_m(_positionDB.RelativePosition + _worldPosition_m);
                Shape ralCtr = new Shape();
                ralCtr.Points = CreatePrimitiveShapes.Crosshair();
                 r = 200;
                 g = 50;
                 b = 150;
                 a = 255;
                colour = new SDL.Color() { R = r, G = g, B = b, A = a };
                ralCtr.Color = colour;
                DrawShapes[1] = ralCtr;

            }

            for (int i = 0; i < shapeCount; i++)
            {
                var shape = Shapes[i];
                var manipulatedShape = DrawShapes[i + dsi];
                if (manipulatedShape == null || ReferenceEquals(manipulatedShape, shape)
                    || manipulatedShape.Points == null || manipulatedShape.Points.Length != shape.Points.Length)
                {
                    manipulatedShape = new Shape { Points = new Orbital.Vector2[shape.Points.Length] };
                    DrawShapes[i + dsi] = manipulatedShape;
                }
                var src = shape.Points;
                var dst = manipulatedShape.Points;
                for (int p = 0; p < src.Length; p++)
                    dst[p] = mtx.TransformToVector2(src[p]);
                manipulatedShape.Color = shape.Color;
            }
        }

        public virtual Shape[] GetDrawData() => Shapes.ToArray();

        public virtual void Draw(IntPtr rendererPtr, Camera camera)
        {
            if (DrawShapes == null)
                return;

            foreach (var shape in DrawShapes)
            {
                SDL.SetRenderDrawColor(rendererPtr, shape.Color.R, shape.Color.G, shape.Color.B, shape.Color.A);

                PolylineBatch.Begin(rendererPtr, camera);
                for (int i = 0; i < shape.Points.Length - 1; i++)
                {
                    PolylineBatch.Add(
                        shape.Points[i].X, shape.Points[i].Y,
                        shape.Points[i + 1].X, shape.Points[i + 1].Y);
                }
                PolylineBatch.Flush();
            }

        }

    }


    public class SimpleCircle : IDrawData
    {
        Shape _shape;
        Shape _drawShape = null!;
        protected IPosition _positionDB;
        protected Vector3 _worldPosition;
        public SDL.Point ViewScreenPos;

        bool positionByDB;

        public Vector3 WorldPosition
        {
            get { if (positionByDB) return _positionDB.AbsolutePosition + _worldPosition; else return _worldPosition; }
            set { _worldPosition = value; }
        }

        public SimpleCircle(IPosition positionDB, double radius, SDL.Color colour)
        {
            _positionDB = positionDB;
            positionByDB = true;
            _shape = new Shape()
            {
                Points = CreatePrimitiveShapes.Circle(0, 0, radius, 128),
                Color = colour,
            };
        }

        public Shape[] GetDrawData()
        {
            return new Shape[] { _drawShape };
        }

        public void Draw(IntPtr rendererPtr, Camera camera)
        {
            SDL.SetRenderDrawColor(rendererPtr, _drawShape.Color.R, _drawShape.Color.G, _drawShape.Color.B, _drawShape.Color.A);

            for (int i = 0; i < _shape.Points.Length - 1; i++)
            {
                DrawPrimitive.RenderLineClipped(rendererPtr, camera,
                    _drawShape.Points[i].X, _drawShape.Points[i].Y,
                    _drawShape.Points[i + 1].X, _drawShape.Points[i + 1].Y);
            }
        }

        public void OnFrameUpdate(Matrix matrix, Camera camera)
        {


            ViewScreenPos = camera.ViewCoordinate_m(WorldPosition);
            var vsp = new Vector2
            {
                X = ViewScreenPos.X,
                Y = ViewScreenPos.Y
            };
            Orbital.Vector2[] drawPoints = new Orbital.Vector2[_shape.Points.Length];

            for (int i2 = 0; i2 < _shape.Points.Length; i2++)
            {
                var translatedPoint = matrix.TransformD(_shape.Points[i2].X, _shape.Points[i2].Y);
                int x = (int)(vsp.X + translatedPoint.X);
                int y = (int)(vsp.Y + translatedPoint.Y);
                drawPoints[i2] = new Orbital.Vector2() { X = x, Y = y };
            }
            _drawShape = new Shape() { Points = drawPoints, Color = _shape.Color };
        }

        public void OnPhysicsUpdate()
        {

        }
    }

    public class SimpleLine : IDrawData
    {
        Shape _shape;
        Shape _drawShape = null!;
        protected IPosition _positionDB;
        protected Orbital.Vector3 _worldPosition;
        public SDL.Point ViewScreenPos;

        bool positionByDB;

        public Orbital.Vector3 WorldPosition
        {
            get { if (positionByDB) return _positionDB.AbsolutePosition + _worldPosition; else return _worldPosition; }
            set { _worldPosition = value; }
        }

        public SimpleLine(IPosition positionDB, Orbital.Vector2 toPoint, SDL.Color colour)
        {
            _positionDB = positionDB;
            positionByDB = true;
            Orbital.Vector2 p0 = new Orbital.Vector2() { X = 0, Y = 0 };

            _shape = new Shape()
            {
                Points = new Orbital.Vector2[] {p0, toPoint },
                Color = colour,
            };
        }

        public Shape[] GetDrawData()
        {
            return new Shape[] { _drawShape };
        }

        public void Draw(IntPtr rendererPtr, Camera camera)
        {
            SDL.SetRenderDrawColor(rendererPtr, _drawShape.Color.R, _drawShape.Color.G, _drawShape.Color.B, _drawShape.Color.A);

            for (int i = 0; i < _shape.Points.Length - 1; i++)
            {
                DrawPrimitive.RenderLineClipped(rendererPtr, camera,
                    _drawShape.Points[i].X, _drawShape.Points[i].Y,
                    _drawShape.Points[i + 1].X, _drawShape.Points[i + 1].Y);
            }
        }

        public void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            ViewScreenPos = camera.ViewCoordinate_m(WorldPosition);
            var vsp = new Orbital.Vector2()
            {
                X = ViewScreenPos.X,
                Y = ViewScreenPos.Y
            };
            Orbital.Vector2[] drawPoints = new Orbital.Vector2[_shape.Points.Length];

            for (int i2 = 0; i2 < _shape.Points.Length; i2++)
            {
                var translatedPoint = matrix.TransformD(_shape.Points[i2].X, _shape.Points[i2].Y);
                int x = (int)(vsp.X + translatedPoint.X);
                int y = (int)(vsp.Y + translatedPoint.Y);
                drawPoints[i2] = new Orbital.Vector2() { X = x, Y = y };
            }
            _drawShape = new Shape() { Points = drawPoints, Color = _shape.Color };
        }

        public void OnPhysicsUpdate()
        {

        }
    }
}
