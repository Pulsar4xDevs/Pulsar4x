using System;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Input;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client;

/// <summary>
/// A discovered jump point on the map. Zoomed out, a small swirl of a fixed size: violet in a broken ring for a natural one, cyan in
/// a closed steel ring with four lugs for a stabilized one. From <see cref="MapLod.JumpPointModelMinPx"/> of radius on screen the 3D
/// rift (<see cref="JumpPointRift"/>) fades in over it.
/// </summary>
class JumpPointIcon : Icon, IInteractable
{
    /// <summary>How near the middle a click counts, at least, pixels.</summary>
    public const double MinClickPx = 14;
    /// <summary>From this radius on screen (the camera nearly on it, at the zoom cap) nothing is drawn: single precision would show.</summary>
    public const double MaxRadiusPx = 4e6;

    const int ArmSteps = 18, RingSegments = 48;
    static readonly int[] ArmIndices = StripIndices(ArmSteps), RingIndices = StripIndices(RingSegments);

    readonly int _entityId;
    readonly string _systemId;
    readonly Func<double> _seconds;
    readonly MapLight? _light;
    readonly SDL.Vertex[] _arm = new SDL.Vertex[4 * (ArmSteps + 1)];
    readonly SDL.Vertex[] _ring = new SDL.Vertex[4 * (RingSegments + 1)];
    readonly SDL.Vertex[] _lug = new SDL.Vertex[4];
    static readonly int[] LugIndices = { 0, 1, 2, 0, 2, 3 };
    readonly SDL.Vertex[] _disc = new SDL.Vertex[LitDisc.Segments + 1];
    JumpPointRift? _rift;
    Vector2 _centre;
    double _riftPx;
    bool _behindCamera;

    public bool IsStabilized { get; }
    public byte Priority => 100;

    /// <summary>How far the 3D rift has faded in over the flat icon, as of the last frame.</summary>
    public double Blend3D => MapLod.JumpPointBlend(_riftPx);

    /// <param name="seconds">How long the swirl has turned (<see cref="JumpPointClock"/>).</param>
    public JumpPointIcon(EntitySnapshot entity, string systemId, IPosition position, Func<double> seconds, MapLight? light = null) : base(position)
    {
        _entityId = entity.Id;
        _systemId = systemId;
        _seconds = seconds;
        _light = light;
        IsStabilized = entity.GetView<JumpPointView>()?.IsStabilized ?? false;
    }

    protected override Vector2 ScreenAt(Camera camera) => _centre;

    public override void OnFrameUpdate(Matrix matrix, Camera camera)
    {
        (_centre, double scale) = camera.SphereOnScreen(WorldPosition_m);
        _riftPx = Distance.MToAU(MapLod.JumpPointRadiusM) * camera.ZoomLevel * scale;
        _behindCamera = camera.IsPointBehindCamera(WorldPosition_m);
        base.OnFrameUpdate(matrix, camera);
    }

    public bool Contains(System.Drawing.PointF point)
    {
        if (_behindCamera)
            return false;
        double dx = _centre.X - point.X, dy = _centre.Y - point.Y;
        return Math.Sqrt(dx * dx + dy * dy) <= Math.Max(MinClickPx, _riftPx);
    }

    public bool OnPointerUp(SDL.Event sevent)
    {
        if (_state == null)
            return false;
        if (sevent.Button.Button == 1)
            _state.EntityClicked(_entityId, _systemId, MouseButtons.Primary);
        else if (sevent.Button.Button == 3)
        {
            _state.EntityClicked(_entityId, _systemId, MouseButtons.Alt);
            _state.RequestMapContextMenu(_entityId);
        }
        return true;
    }

    public override void Draw(IntPtr rendererPtr, Camera camera)
    {
        // In double, before anything is made single: far off screen at a close zoom the centre is past what a float or an int holds.
        double reach = 1.6 * JumpPointLook.IconRadius(_riftPx);
        if (_behindCamera || !(_riftPx < MaxRadiusPx) || !camera.IsOnScreen((float)(_centre.X - reach), (float)(_centre.Y - reach), (float)(2 * reach), (float)(2 * reach), 0))
            return;
        double blend = Blend3D, seconds = _seconds();
        SDL.GetRenderDrawBlendMode(rendererPtr, out var old);
        SDL.SetRenderDrawBlendMode(rendererPtr, SDL.BlendMode.Blend);
        if (blend < 1)
            DrawFlat(rendererPtr, JumpPointLook.IconRadius(_riftPx), camera.TiltScaleY, (float)(1 - blend), seconds);
        if (blend > 0)
        {
            _rift ??= new JumpPointRift();
            _rift.Draw(rendererPtr, IsStabilized, _centre.X, _centre.Y, _riftPx, camera.TiltRad, camera.Azimuth,
                _light?.DirectionFrom(WorldPosition_m) ?? (0, 0), blend, seconds);
        }
        SDL.SetRenderDrawBlendMode(rendererPtr, old);
    }

    // The swirl's two arms round a bright middle, on a dark disc so that orbit lines behind do not muddle it, in its ring.
    void DrawFlat(IntPtr renderer, double radius, double squash, float alpha, double seconds)
    {
        var look = JumpPointLook.For(IsStabilized);
        double unit = radius / JumpPointLook.IconMinPx;
        Disc(1.05 * radius, 0.03f, 0.03f, 0.08f, 0.8f * alpha, 0.8f * alpha);
        double turn = 0.35 * seconds;
        for (int arm = 0; arm < 2; arm++)
        {
            for (int i = 0; i <= ArmSteps; i++)
            {
                double u = (double)i / ArmSteps;
                double a = turn + Math.PI * arm - 4.0 * u, r = radius * (0.26 + 0.70 * u);
                float t = (float)u;
                Across(_arm, i, a, r, unit * (1.2 - 0.8 * u), unit * 0.8, look.Inner.r + (look.Rim.r - look.Inner.r) * t,
                    look.Inner.g + (look.Rim.g - look.Inner.g) * t, look.Inner.b + (look.Rim.b - look.Inner.b) * t, alpha * (1 - 0.6f * t * t));
            }
            SDL.RenderGeometry(renderer, IntPtr.Zero, _arm, _arm.Length, ArmIndices, ArmIndices.Length);
        }
        Disc(0.5 * radius, look.Inner.r, look.Inner.g, look.Inner.b, alpha, 0);
        Disc(0.2 * radius, 1, 1, 1, alpha, alpha);

        for (int i = 0; i <= RingSegments; i++)
        {
            double a = 2 * Math.PI * i / RingSegments;
            if (IsStabilized)
                Across(_ring, i, a, 1.32 * radius, 0.9 * unit, 0.6 * unit, 0.78f, 0.82f, 0.88f, alpha);
            else
                // Three faint arcs that turn slowly the other way.
                Across(_ring, i, a - 0.5 * turn, 1.25 * radius, 0.4 * unit, 0.6 * unit, look.Outer.r + 0.2f, look.Outer.g + 0.2f, 1,
                    alpha * 0.8f * (float)Math.Clamp(1.2 * Math.Cos(3 * a) + 0.3, 0, 1));
        }
        SDL.RenderGeometry(renderer, IntPtr.Zero, _ring, _ring.Length, RingIndices, RingIndices.Length);
        if (!IsStabilized)
            return;
        for (int i = 0; i < 4; i++)
        {
            double c = Math.Cos(Math.PI / 4 + i * Math.PI / 2), s = Math.Sin(Math.PI / 4 + i * Math.PI / 2);
            var amber = new SDL.FColor { R = 1f, G = 0.74f, B = 0.28f, A = alpha };
            for (int k = 0; k < 4; k++)
            {
                double r = 1.32 * radius + (k < 2 ? -2.0 : 2.6) * unit, w = (k is 1 or 2 ? 1.7 : -1.7) * unit;
                _lug[k] = Vertex(r * c - w * s, r * s + w * c, amber);
            }
            SDL.RenderGeometry(renderer, IntPtr.Zero, _lug, 4, LugIndices, LugIndices.Length);
        }

        // One step of a curved stroke at angle a, radius r: half as wide as given with a soft edge past it.
        void Across(SDL.Vertex[] strip, int step, double a, double r, double half, double soft, float cr, float cg, float cb, float ca)
        {
            double c = Math.Cos(a), s = Math.Sin(a);
            var full = new SDL.FColor { R = cr, G = cg, B = cb, A = ca };
            var clear = full with { A = 0 };
            strip[4 * step] = Vertex((r - half - soft) * c, (r - half - soft) * s, clear);
            strip[4 * step + 1] = Vertex((r - half) * c, (r - half) * s, full);
            strip[4 * step + 2] = Vertex((r + half) * c, (r + half) * s, full);
            strip[4 * step + 3] = Vertex((r + half + soft) * c, (r + half + soft) * s, clear);
        }

        void Disc(double r, float cr, float cg, float cb, float middle, float edge)
        {
            var colour = new SDL.FColor { R = cr, G = cg, B = cb, A = middle };
            _disc[0] = Vertex(0, 0, colour);
            for (int i = 0; i < LitDisc.Segments; i++)
                _disc[i + 1] = Vertex(r * Math.Cos(2 * Math.PI * i / LitDisc.Segments), r * Math.Sin(2 * Math.PI * i / LitDisc.Segments), colour with { A = edge });
            SDL.RenderGeometry(renderer, IntPtr.Zero, _disc, _disc.Length, LitDisc.Indices, LitDisc.Indices.Length);
        }

        // Under a tilt the icon lies down with the map as the rift it turns into does.
        SDL.Vertex Vertex(double x, double y, SDL.FColor colour)
            => new() { Position = new SDL.FPoint { X = (float)(_centre.X + x), Y = (float)(_centre.Y - y * squash) }, Color = colour };
    }

    // Three quads a step between the four corners of a stroke.
    static int[] StripIndices(int steps)
    {
        var indices = new int[18 * steps];
        int n = 0;
        for (int i = 0; i < steps; i++)
            for (int k = 0; k < 3; k++)
            {
                int a = 4 * i + k, b = a + 4;
                foreach (int v in new[] { a, a + 1, b, b, a + 1, b + 1 })
                    indices[n++] = v;
            }
        return indices;
    }
}
