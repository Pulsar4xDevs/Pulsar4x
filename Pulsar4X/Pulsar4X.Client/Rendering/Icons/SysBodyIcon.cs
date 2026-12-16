using System;
using Pulsar4X.Api;
using Pulsar4X.Orbital;
using SDL3;
using Pulsar4X.Input;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Client
{
    class SysBodyIcon : Icon, IPointerHandler, IShape, IInteractable
    {
        BodyKind _bodyType;
        double _bodyRadiusAU;
        float _viewRadius;
        Random _rng;
        int _entityId;
        string _sysId;
        readonly MapLight? _light;
        // The body's unlit colour (BodyColour), and the lit disc's vertices, reused each frame.
        readonly (byte r, byte g, byte b) _colour;
        readonly SDL.Vertex[] _discVertices = new SDL.Vertex[LitDisc.Segments + 1];

        public byte Priority { get { return 100; } }

        public SysBodyIcon(EntitySnapshot entity, string systemId, IPosition position, double bodyRadiusAU, MapLight? light = null)
            : base(position)
        {
            _bodyType = entity.Kind;
            _light = light;
            _colour = BodyColour.For(entity.Kind, entity.GetView<BodyView>(), entity.GetView<AtmosphereView>());
            _bodyRadiusAU = bodyRadiusAU;
            _entityId = entity.Id;
            _sysId = systemId;
            _rng = new Random(_entityId); //use entity id as a seed for psudoRandomness.

            BuildShape();
        }

        void BuildShape()
        {
            switch (_bodyType)
            {
                case BodyKind.Asteroid:
                    Asteroid();
                    break;
                case BodyKind.Planet:
                    Terestrial();
                    break;
                default:
                    Unknown();
                    break;
            }

        }

        public bool OnPointerUp(SDL.Event sevent)
        {
            if (_state == null)
                return false;
            var state = _state!;

            if (sevent.Button.Button == 1)
                state.EntityClicked(_entityId, _sysId, MouseButtons.Primary);
            else if (sevent.Button.Button == 3)
            {
                state.EntityClicked(_entityId, _sysId, MouseButtons.Alt);
                state.RequestMapContextMenu(_entityId);
            }
            return true;
        }

        public bool Contains(System.Drawing.PointF point)
        {
            System.Numerics.Vector2 v = new(ViewScreenPos.X, ViewScreenPos.Y);
            return System.Numerics.Vector2.Distance(v, point.ToVector2()) <= Scale * 100;
        }

        void Terestrial()
        {
            short segments = 32;
            var points = CreatePrimitiveShapes.Circle(0, 0, 100, segments);


            SDL.Color colour = new SDL.Color() { R = _colour.r, G = _colour.g, B = _colour.b, A = 255 };
            Shapes.Add(new Shape() { Color = colour, Points = points });
        }

        void Asteroid()
        {
            double vertDiameter = _rng.Next(50, 100);
            double horDiameter = _rng.Next(50, 100);
            int segments = _rng.Next(8, 32);
            int jagMax = _rng.Next(5, 8);
            int jagMin = _rng.Next(4, jagMax);

            var points = CreatePrimitiveShapes.CreateArc(0, 0, horDiameter, vertDiameter, 0, Math.PI * 2, segments);
            AsteroidShape.JagTowardCenterAndClose(points, segments, () => _rng.Next(jagMin, jagMax));
            SDL.Color colour = new SDL.Color() { R = _colour.r, G = _colour.g, B = _colour.b, A = 255 };
            Shapes.Add(new Shape() { Color = colour, Points = points });
        }

        void Unknown()
        {

            short segments = 24;
            var points = CreatePrimitiveShapes.Circle(0, 0, 100, segments);
            SDL.Color colour = new SDL.Color() { R = _colour.r, G = _colour.g, B = _colour.b, A = 255 };
            Shapes.Add(new Shape() { Color = colour, Points = points });
        }


        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            _viewRadius = camera.ViewDistance(_bodyRadiusAU);
            var bodyType = UserOrbitSettings.FromBodyKind(_bodyType);
            float minPixels = _state == null
                ? UserOrbitSettings.DefaultIconMinPixels(bodyType)
                : UserOrbitSettings.IconMinPixelsFor(_state.UserOrbitSettingsMtx, bodyType);
            Scale = Math.Max(_viewRadius, minPixels) * 0.01f;
            base.OnFrameUpdate(matrix, camera);
        }

        /// <summary>Below this drawn radius a body is a flat dot; at and above it, lit toward its star.</summary>
        public const double MinLitRadiusPx = 3;
        /// <summary>Above this drawn radius the disc's fan would sit far outside the window: the rows inside it are filled instead.</summary>
        public const double HugeRadiusPx = 20000;

        /// <summary>The unit screen direction toward the nearest star ((0, 0) with none). Screen Y runs down.</summary>
        (double x, double y) LightOnScreen()
        {
            if (_light == null)
                return (0, 0);
            var (x, y) = _light.DirectionFrom(WorldPosition_m);
            return (x, -y);
        }

        /// <summary>Scratch rows for the filled disc. UI thread only.</summary>
        static SDL.FRect[] s_rowRects = new SDL.FRect[256];

        public override void Draw(IntPtr rendererPtr, Camera camera)
        {
            if (DrawShapes == null || DrawShapes.Length == 0)
                return;

            // Draw filled circle for non-asteroid body types
            if (_bodyType != BodyKind.Asteroid)
            {
                var shape = DrawShapes[0];
                if (shape.Points != null && shape.Points.Length > 2)
                {
                    // True pixel radius. A planet at the zoom cap is millions of pixels across: past HugeRadiusPx the
                    // fill walks only the rows inside the window in one lit colour, and the circle equation stays in double
                    // (an int square overflows past 46340px). Below it, a lit disc (LitDisc) toward the star.
                    double radius = Scale * 100.0;
                    double cx = ViewScreenPos.X;
                    double cy = ViewScreenPos.Y;
                    int viewW = (int)camera.ViewPortSize.X;
                    int viewH = (int)camera.ViewPortSize.Y;

                    if (radius <= 0
                        || cx + radius < 0 || cy + radius < 0
                        || cx - radius > viewW || cy - radius > viewH)
                        return;

                    var (lx, ly) = LightOnScreen();
                    if (radius < HugeRadiusPx)
                    {
                        // A dot under MinLitRadiusPx is not worth shading: flat, in the day side's colour.
                        if (radius < MinLitRadiusPx)
                            (lx, ly) = (0, 0);
                        LitDisc.Fill(_discVertices, cx, cy, radius, lx, ly, _colour);
                        SDL.RenderGeometry(rendererPtr, IntPtr.Zero, _discVertices, _discVertices.Length, LitDisc.Indices, LitDisc.Indices.Length);
                        return;
                    }

                    int y0 = (int)Math.Max(0, Math.Ceiling(cy - radius));
                    int y1 = (int)Math.Min(viewH, Math.Floor(cy + radius));
                    if (y0 > y1)
                        return;

                    // The shade of the surface under the middle of the window.
                    double mx = Math.Clamp((viewW * 0.5 - cx) / radius, -1, 1);
                    double my = Math.Clamp((viewH * 0.5 - cy) / radius, -1, 1);
                    float k = LitDisc.Brightness(mx, my, lx, ly);
                    SDL.SetRenderDrawColor(rendererPtr, (byte)(_colour.r * k), (byte)(_colour.g * k), (byte)(_colour.b * k), 255);

                    // One 1px-tall rect per row (the same pixels a horizontal line from xStart to
                    // xEnd covers), handed to SDL in a single call rather than a call per row.
                    int rows = y1 - y0 + 1;
                    if (s_rowRects.Length < rows)
                        s_rowRects = new SDL.FRect[Math.Max(rows, s_rowRects.Length * 2)];
                    int count = 0;
                    for (int y = y0; y <= y1; y++)
                    {
                        double dy = y - cy;
                        double spanSq = radius * radius - dy * dy;
                        if (spanSq < 0)
                            continue;

                        double xSpan = Math.Sqrt(spanSq);
                        int xStart = (int)Math.Max(0, Math.Ceiling(cx - xSpan));
                        int xEnd = (int)Math.Min(viewW, Math.Floor(cx + xSpan));
                        if (xStart <= xEnd)
                            s_rowRects[count++] = new SDL.FRect { X = xStart, Y = y, W = xEnd - xStart + 1, H = 1 };
                    }
                    if (count > 0)
                        SDL.RenderFillRects(rendererPtr, s_rowRects, count);
                }
                return; // skip outline for filled bodies
            }

            // Filled irregular polygon, then the outline on top. Closing the path
            // (see AsteroidShape) keeps the start and end of the ring together.
            var asteroid = DrawShapes[0];
            if (asteroid.Points != null && asteroid.Points.Length > 2)
            {
                int viewW = (int)camera.ViewPortSize.X;
                int viewH = (int)camera.ViewPortSize.Y;
                SDL.SetRenderDrawColor(rendererPtr, asteroid.Color.R, asteroid.Color.G, asteroid.Color.B, asteroid.Color.A);
                DrawPrimitive.FillPolygon(rendererPtr, asteroid.Points, viewW, viewH);
            }
            base.Draw(rendererPtr, camera);
        }
    }
}

