using System;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Damage;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using SDL3;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Ship Designer's 3D Preview: the design as the system map draws it close up (its model, textures and livery,
    /// <see cref="ShipModelRenderer"/>), painted into a texture of its own and shown as one image. Right drag turns it, left drag
    /// pans, the wheel zooms, a double-click puts it back, as in <see cref="Model3DView"/>.
    /// </summary>
    public sealed class ShipLiveryPreview : IDisposable
    {
        const double StartHeading = 0.32, StartTilt = 40 * Math.PI / 180;

        readonly ShipModelRenderer _ship = new();
        IntPtr _texture;
        int _width, _height;
        double _heading = StartHeading, _tilt = StartTilt, _zoom = 1;
        Vector2 _pan;
        // What the texture shows; a still view is not painted again.
        PaintKey? _painted;

        readonly record struct PaintKey(ShipMapModel Model, ShipLivery Livery, (byte, byte, byte) Armour, double Heading, double Tilt, double Zoom, Vector2 Pan, int Width, int Height);

        public void Display(ShipDesign design, ModDataStore? data, ShipLivery livery, Vector2 size)
        {
            var canvas = new Vector2(MathF.Max(40, MathF.Floor(size.X)), MathF.Max(40, MathF.Floor(size.Y)));
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##ship-livery-preview", canvas, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
            var io = ImGui.GetIO();
            if (ImGui.IsItemActive())
            {
                if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
                {
                    _heading -= 0.008 * io.MouseDelta.X;
                    _tilt = Math.Clamp(_tilt - 0.008 * io.MouseDelta.Y, -Math.PI / 2, Math.PI / 2);
                }
                else
                    _pan += io.MouseDelta;
            }
            if (ImGui.IsItemHovered())
            {
                if (io.MouseWheel != 0)
                {
                    ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
                    double zoom = Math.Clamp(_zoom * Math.Pow(1.15, io.MouseWheel), 0.4, 20);
                    _pan *= (float)(zoom / _zoom);
                    _zoom = zoom;
                }
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    (_heading, _tilt, _zoom, _pan) = (StartHeading, StartTilt, 1, Vector2.Zero);
            }

            var draw = ImGui.GetWindowDrawList();
            var model = design.Layout is { Slots.Count: > 0 } && data != null ? ShipMapModels.Of(design, data) : null;
            var ink = ImGui.GetColorU32(ImGuiCol.TextDisabled);
            if (model == null)
            {
                draw.AddText(origin + new Vector2(6, 4), ink, "Add components to see the ship.");
                return;
            }
            var key = new PaintKey(model, livery, ShipMapModels.HullColourOf(design), _heading, _tilt, _zoom, _pan, (int)canvas.X, (int)canvas.Y);
            bool textured = ShipTextureAtlas.Shared.Ready;
            if (key != _painted && Paint(SDL3Window.MainRenderer, key, textured))
                // Without its textures yet: painted again next frame.
                _painted = textured ? key : null;
            if (_texture != IntPtr.Zero)
                draw.AddImage(_texture.ToTextureRef(), origin, origin + canvas);
            draw.AddText(origin + new Vector2(6, 4), ink, textured ? "right drag: turn   drag: pan   wheel: zoom   double-click: reset" : "Painting the textures...");
        }

        bool Paint(IntPtr renderer, PaintKey key, bool textured)
        {
            if (renderer == IntPtr.Zero)
                return false;
            if (_texture == IntPtr.Zero || _width != key.Width || _height != key.Height)
            {
                Dispose();
                _texture = SDL.CreateTexture(renderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Target, key.Width, key.Height);
                if (_texture == IntPtr.Zero)
                    return false;
                SdlTextureTracker.TrackCreate(_texture, "ShipLiveryPreview", key.Width, key.Height);
                SDL.SetTextureBlendMode(_texture, SDL.BlendMode.None);
                (_width, _height) = (key.Width, key.Height);
            }
            // The target and the draw colour are the main loop's, so they are put back.
            var previous = SDL.GetRenderTarget(renderer);
            SDL.GetRenderDrawColor(renderer, out byte r, out byte g, out byte b, out byte a);
            if (!SDL.SetRenderTarget(renderer, _texture))
                return false;
            try
            {
                SDL.SetRenderDrawColor(renderer, 9, 11, 16, 255);
                SDL.RenderClear(renderer);
                Draw(renderer, _ship, key.Model, key.Livery, key.Armour, key.Heading, key.Tilt, key.Zoom, key.Pan, key.Width, key.Height, textured);
            }
            finally
            {
                SDL.SetRenderTarget(renderer, previous);
                SDL.SetRenderDrawColor(renderer, r, g, b, a);
            }
            return true;
        }

        /// <summary>Draws the ship in the middle of a <paramref name="width"/> x <paramref name="height"/> picture, as the map draws one of your own.</summary>
        internal static void Draw(IntPtr renderer, ShipModelRenderer ship, ShipMapModel model, ShipLivery livery, (byte r, byte g, byte b) armour,
            double heading, double tilt, double zoom, Vector2 pan, int width, int height, bool textured)
        {
            var points = model.Fine.Points;
            double min = double.MaxValue, max = double.MinValue, beam = 1;
            for (int i = 0; i < points.Length; i += 3)
            {
                min = Math.Min(min, points[i]);
                max = Math.Max(max, points[i]);
                beam = Math.Max(beam, 2 * Math.Abs(points[i + 1]));
            }
            // A station's arms reach out wider than half its length: it is fitted by them.
            double ppm = zoom * Math.Min(Math.Min(0.88 * width, 2.0 * height) / Math.Max(1, max - min), height / beam), middle = (min + max) / 2 * ppm;
            var mesh = RefuelHose.WithNodes(model.Fine, model.DockingPoints);
            // Lit from ahead and to starboard.
            double l = Math.Sqrt(0.35 * 0.35 + 0.9 * 0.9);
            ship.Build(mesh, heading, ppm, width / 2.0 + pan.X - middle * Math.Cos(heading), height / 2.0 + pan.Y + middle * Math.Sin(heading) * Math.Cos(tilt),
                tilt, 0.35 / l, -0.9 / l, armour, TrueScaleOutline.Tint(OwnerRelation.Owned), 1,
                skin: textured ? ShipSkin.For(mesh) : null, livery: livery);
            ship.Draw(renderer);
        }

        public void Dispose()
        {
            if (_texture == IntPtr.Zero)
                return;
            SdlTextureTracker.TrackDestroy(_texture);
            SDL.DestroyTexture(_texture);
            _texture = IntPtr.Zero;
        }
    }
}
