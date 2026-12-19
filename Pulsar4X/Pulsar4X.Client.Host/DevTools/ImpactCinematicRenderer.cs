using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The impact cinematic's camera, in the impact frame (+X east, +Y north, +Z up from the impact point; the body's centre at
    /// (0, 0, -R)), in doubles: the view runs from a whole planet down to a few hundred metres. With <see cref="Follow"/> it takes the
    /// cinematic's follow camera each frame; a drag or the wheel turns that off and moves it freely from where it was.
    /// </summary>
    public sealed class CinematicView
    {
        public Vec3d Target;
        public double DistanceM = 1e7, YawDeg, PitchDeg = 60;
        public bool Follow = true;
        /// <summary>How the follow camera looks at the impact (isometric by default; top-down is the first version's camera).</summary>
        public CinematicCameraStyle Style = CinematicCameraStyle.Isometric;

        Vec3d _eye, _fwd, _right, _up;
        double _focal, _near;
        Vector2 _centre;

        public Vec3d Eye => _eye;
        /// <summary>Screen pixels per metre at depth 1 m (focal length in pixels).</summary>
        public double Focal => _focal;

        public void Set(CinematicCamera c)
        {
            Target = c.Target;
            DistanceM = c.DistanceM;
            YawDeg = c.YawDeg;
            PitchDeg = c.PitchDeg;
        }

        public CinematicView Copy() => new() { Target = Target, DistanceM = DistanceM, YawDeg = YawDeg, PitchDeg = PitchDeg, Follow = Follow, Style = Style };

        public void Update(Vector2 origin, Vector2 size)
        {
            double p = PitchDeg * Math.PI / 180, y = YawDeg * Math.PI / 180;
            var dir = new Vec3d(Math.Cos(p) * Math.Sin(y), Math.Cos(p) * Math.Cos(y), Math.Sin(p));
            _eye = Target + dir * DistanceM;
            _fwd = -dir;
            var hint = PitchDeg > 89.9 ? new Vec3d(-Math.Sin(y), -Math.Cos(y), 0) : new Vec3d(0, 0, 1);
            _right = Cross(_fwd, hint).Normalized();
            _up = Cross(_right, _fwd);
            _focal = Math.Max(size.Y, 1) / 2 / Math.Tan(ImpactCinematic.FovDeg / 2 * Math.PI / 180);
            _near = Math.Max(0.5, DistanceM * 1e-4);
            _centre = origin + size / 2;
        }

        /// <summary>Impact frame to screen; false when the point is behind the camera.</summary>
        public bool Project(Vec3d p, out Vector2 screen, out double depth)
        {
            var d = p - _eye;
            depth = d.Dot(_fwd);
            if (depth < _near)
            {
                screen = default;
                return false;
            }
            screen = new Vector2((float)(_centre.X + _focal * d.Dot(_right) / depth), (float)(_centre.Y - _focal * d.Dot(_up) / depth));
            return true;
        }

        public void Orbit(float dx, float dy)
        {
            YawDeg -= dx * 0.3;
            PitchDeg = Math.Clamp(PitchDeg + dy * 0.3, 3, 89.95);
        }

        /// <summary>Zoom on a log scale, between 50 m and a hundred body radii.</summary>
        public void Zoom(float wheel, double radiusM) => DistanceM = Math.Clamp(DistanceM * Math.Pow(0.85, wheel), 50, 100 * radiusM);

        /// <summary>Moves the target across the view, by the pixels dragged at the target's depth.</summary>
        public void Pan(float dx, float dy)
        {
            double m = DistanceM / Math.Max(_focal, 1);
            Target = Target - _right * (dx * m) + _up * (dy * m);
        }

        public static Vec3d Cross(Vec3d a, Vec3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    }

    /// <summary>
    /// Draws an <see cref="ImpactCinematic"/> into an ImGui draw list (on screen or into an export frame), Google Earth style: a shaded
    /// globe whose mesh is rings round the impact point, spaced on a log scale (fine where the camera looks closely, coarse far off,
    /// so one mesh of a few thousand vertices serves the planet and the crater alike), coloured per vertex (land and sea from a
    /// fixed noise, lit by a fixed sun) and tinted per frame by the crater, ejecta blanket, heat and veil; the fronts as rings drawn on
    /// the sphere; the ejecta curtain as a translucent cone; the rock, the flash and the fireball; the colonies' buildings or markers
    /// in their state at the shown moment; and the clock. Everything is on the CPU into the draw list, like the X-ray.
    /// </summary>
    public sealed class ImpactCinematicRenderer
    {
        const int Segments = 64;
        const double RingRatio = 1.17;
        /// <summary>The crater's depth and rim height are drawn this many times their size, so the bowl and the lip read from the tilted camera (cosmetic).</summary>
        public const double Relief = 2;

        ImpactCinematic? _for;
        double[] _ringS = Array.Empty<double>();
        Vec3d[] _pos = Array.Empty<Vec3d>();
        Vec3d[] _nrm = Array.Empty<Vec3d>();
        Vec3d[] _cur = Array.Empty<Vec3d>();
        Vector3[] _albedo = Array.Empty<Vector3>();
        float[] _shade = Array.Empty<float>();
        Vector2[] _scr = Array.Empty<Vector2>();
        bool[] _ok = Array.Empty<bool>();
        Vector3[] _col = Array.Empty<Vector3>();
        Vec3d _sun;
        List<(string Colony, double DistanceM, double BearingDeg, double SpanM, CinematicSite[] Cells)> _colonies = new();
        readonly List<(Vector2 A, Vector2 B, Vector2 C, double Depth, uint CA, uint CB, uint CC)> _tris = new();

        static readonly Vector3 Ocean = new(0.06f, 0.18f, 0.38f), Shallow = new(0.10f, 0.32f, 0.50f), Lowland = new(0.30f, 0.42f, 0.22f),
            Upland = new(0.48f, 0.42f, 0.30f), Bare = new(0.50f, 0.47f, 0.43f), CraterFloor = new(0.20f, 0.16f, 0.13f), Rim = new(0.62f, 0.55f, 0.46f),
            Ejecta = new(0.66f, 0.56f, 0.42f), Char = new(0.10f, 0.07f, 0.05f), Heat = new(1.0f, 0.55f, 0.18f), VeilCol = new(0.33f, 0.29f, 0.25f);

        /// <summary>Colours of the fronts, for the rings and the legend.</summary>
        public static readonly Vector4 BlastCol = new(0.85f, 0.93f, 1f, 1f), HeatCol = new(1f, 0.6f, 0.2f, 1f), EjectaCol = new(0.95f, 0.8f, 0.55f, 1f),
            SeismicCol = new(0.85f, 0.7f, 0.35f, 1f), IntactCol = new(0.35f, 0.85f, 0.45f, 1f), DamagedCol = new(1f, 0.72f, 0.2f, 1f), DestroyedCol = new(0.95f, 0.22f, 0.15f, 1f);

        static uint Rgba(Vector3 c, float a) => ImGui.ColorConvertFloat4ToU32(new Vector4(Math.Clamp(c.X, 0, 1), Math.Clamp(c.Y, 0, 1), Math.Clamp(c.Z, 0, 1), Math.Clamp(a, 0, 1)));
        static uint Rgba(Vector4 c, float a) => Rgba(new Vector3(c.X, c.Y, c.Z), c.W * a);

        /// <summary>Builds the globe mesh and the colony groups for <paramref name="c"/> (once per cinematic).</summary>
        void Prepare(ImpactCinematic c)
        {
            if (ReferenceEquals(_for, c))
                return;
            _for = c;
            double r = c.BodyRadiusM, sMin = Math.Max(c.CloseM / 60, 5), sMax = 0.995 * Math.PI * r;
            int rings = Math.Max(8, (int)Math.Ceiling(Math.Log(sMax / sMin) / Math.Log(RingRatio)));
            _ringS = new double[rings + 2];
            for (int k = 1; k <= rings; k++)
                _ringS[k] = sMin * Math.Pow(sMax / sMin, (k - 1.0) / (rings - 1));
            _ringS[rings + 1] = Math.PI * r;
            int n = 2 + rings * Segments;
            _pos = new Vec3d[n];
            _nrm = new Vec3d[n];
            _cur = new Vec3d[n];
            _albedo = new Vector3[n];
            _shade = new float[n];
            _scr = new Vector2[n];
            _ok = new bool[n];
            _col = new Vector3[n];
            // The sun stands 50° up, off to the side the rock comes from: the impact point is lit, with a soft terminator far off.
            double sb = (c.FromBearingDeg + 60) * Math.PI / 180, se = 50 * Math.PI / 180;
            _sun = new Vec3d(Math.Cos(se) * Math.Sin(sb), Math.Cos(se) * Math.Cos(sb), Math.Sin(se));
            var centre = new Vec3d(0, 0, -r);
            var noise = new Noise(c.BodyName);
            double threshold = noise.Quantile(c.WaterShare);
            var surface = c.Surface;
            var patch = c.Patch;
            for (int i = 0; i < n; i++)
            {
                var (s, b) = RingPoint(i, rings);
                var p = c.SurfacePoint(s, b);
                _pos[i] = p;
                var up = (p - centre).Normalized();
                _nrm[i] = up;
                // Finer ground detail where the camera comes close.
                double detail = 0;
                foreach (double l in new[] { c.CloseM / 14, c.CloseM / 4, c.CloseM * 1.5 })
                    detail += 0.035 * Math.Sin(p.X / l + 1.3) * Math.Sin(p.Y / (1.37 * l) + 0.4) + 0.02 * Math.Sin((p.X + p.Y) / (0.71 * l));
                Vector3 a;
                if (surface != null && patch != null)
                {
                    // The body's own surface, the one the map draws: the cinematic's east, north, up at the impact point turned
                    // into the body's frame.
                    var u = patch.East * up.X + patch.North * up.Y + patch.Up * up.Z;
                    var sample = surface.SampleAt(u.X, u.Y, u.Z);
                    var (r8, g8, b8) = surface.Colour(sample);
                    float k = sample.Kind == Pulsar4X.Api.Surfaces.SurfaceKind.Ocean ? 1 : (float)Math.Clamp(1 + 2.5 * detail, 0.75, 1.25);
                    _albedo[i] = new Vector3(r8, g8, b8) * (k / 255f);
                    _shade[i] = (float)(0.42 + 0.58 * Math.Max(0, up.Dot(_sun)));
                    continue;
                }
                // Continents from the noise.
                double h = noise.At(up) + detail;
                double land = h - threshold;
                if (c.WaterShare > 0 && land < 0)
                    a = Vector3.Lerp(Ocean, Shallow, (float)Math.Clamp(1 + land / 0.15, 0, 1));
                else if (c.WaterShare > 0)
                    a = Vector3.Lerp(Lowland, Upland, (float)Math.Clamp(land / 0.35, 0, 1));
                else
                    a = Bare * (float)(0.8 + 0.4 * Math.Clamp(0.5 + h, 0, 1));
                _albedo[i] = a;
                _shade[i] = (float)(0.42 + 0.58 * Math.Max(0, up.Dot(_sun)));
            }

            // Colonies: where each stands (the middle of its cells, along the surface) and how far its cells spread.
            _colonies = c.Sites.GroupBy(s => s.Colony).Select(g =>
            {
                var ups = g.Select(s => c.SurfacePoint(s.DistanceM, s.BearingDeg) - centre).ToList();
                var mid = ups.Aggregate(new Vec3d(0, 0, 0), (a, b) => a + b).Normalized();
                double d = Math.Acos(Math.Clamp(mid.Z, -1, 1)) * r;
                double bearing = Math.Atan2(mid.X, mid.Y) * 180 / Math.PI;
                var at = c.SurfacePoint(d, bearing);
                double span = g.Zip(ups).Max(x => (x.Second + centre - at).Length + Math.Max(x.First.HalfEastM, x.First.HalfNorthM)) + 1;
                return (g.Key, d, bearing, span, g.OrderBy(s => s.DistanceM).ToArray());
            }).ToList();
        }

        (double S, double BearingDeg) RingPoint(int i, int rings)
        {
            if (i == 0)
                return (0, 0);
            if (i == 1 + rings * Segments)
                return (_ringS[^1], 0);
            int k = (i - 1) / Segments + 1, j = (i - 1) % Segments;
            return (_ringS[k], 360.0 * j / Segments);
        }

        /// <summary>Paints the cinematic <paramref name="c"/> at <paramref name="playS"/> seconds into its playback.</summary>
        public void Paint(ImDrawListPtr dl, Vector2 origin, Vector2 size, ImpactCinematic c, CinematicView cam, double playS, bool help)
        {
            Prepare(c);
            double t = c.RealAt(playS);
            cam.Update(origin, size);
            dl.PushClipRect(origin, origin + size, true);
            var centre = new Vec3d(0, 0, -c.BodyRadiusM);
            var eye = cam.Eye;
            double altitude = (eye - centre).Length - c.BodyRadiusM;

            // ---- sky or space.
            float sky = c.HasAir ? (float)Math.Clamp(1 - Math.Log10(Math.Max(altitude, 1) / 20_000) / 1.2, 0, 1) : 0;
            var spaceTop = new Vector3(0.01f, 0.015f, 0.04f);
            var top = Vector3.Lerp(spaceTop, new Vector3(0.22f, 0.40f, 0.70f), sky);
            var bottom = Vector3.Lerp(new Vector3(0.03f, 0.04f, 0.08f), new Vector3(0.55f, 0.70f, 0.90f), sky);
            if (c.Veil != null && t > c.Phases.First(p => p.Name.StartsWith("Dust")).RealStartS)
            {
                float dim = (float)(c.VeilOpacity * Math.Clamp((t - c.Phases.First(p => p.Name.StartsWith("Dust")).RealStartS) / (c.VeilCoverS * 0.5), 0, 1));
                top = Vector3.Lerp(top, spaceTop, dim);
                bottom = Vector3.Lerp(bottom, new Vector3(0.12f, 0.10f, 0.08f), dim * sky);
            }
            dl.AddRectFilledMultiColor(origin, origin + size, Rgba(top, 1), Rgba(top, 1), Rgba(bottom, 1), Rgba(bottom, 1));
            if (sky < 0.5f)
            {
                var rng = new Random(7);
                for (int i = 0; i < 160; i++)
                {
                    var at = origin + new Vector2((float)rng.NextDouble() * size.X, (float)rng.NextDouble() * size.Y);
                    dl.AddCircleFilled(at, rng.NextDouble() < 0.1 ? 1.4f : 0.8f, Rgba(new Vector3(0.9f, 0.9f, 1f), (1 - 2 * sky) * (0.35f + 0.5f * (float)rng.NextDouble())));
                }
            }

            // ---- the globe, per-vertex colours with this moment's tints.
            int rings = _ringS.Length - 2;
            double crater = c.CraterRadiusAt(t), rim = crater * 1.15;
            double landed = Math.Min(c.EjectaFrontAt(t), 1.6 * c.EjectaFadeRadiusM);
            double heatFront = c.ThermalFrontAt(t), glow = c.ThermalGlowAt(t);
            double sincePulse = Math.Max(0, t - c.ThermalPulseS);
            float charAmount = t > 0 ? (float)(0.55 * (1 - Math.Exp(-sincePulse / (20 * c.ThermalPulseS + 1)))) : 0;
            double veilFront = c.VeilFrontAt(t);
            var dust = c.Phases.FirstOrDefault(p => p.Name.StartsWith("Dust"));
            float veilAmount = dust == null ? 0 : (float)(c.VeilOpacity * Math.Clamp((t - dust.RealStartS) / Math.Max(dust.RealEndS - dust.RealStartS, 1e-9) * 3, 0, 1));
            // The crater's bowl and raised rim: the mesh is lifted by the ground's height there, and shaded by its slope.
            double reliefOut = crater > 0 ? 6 * crater : 0;
            for (int i = 0; i < _pos.Length; i++)
            {
                var (s, bearing) = RingPoint(i, rings);
                var a = _albedo[i];
                float sh = _shade[i];
                _cur[i] = _pos[i];
                if (s < reliefOut)
                {
                    _cur[i] = _pos[i] + _nrm[i] * (Relief * c.GroundHeightAt(t, s));
                    double b = bearing * Math.PI / 180, phi = s / c.BodyRadiusM, slope = Relief * c.GroundSlopeAt(t, s);
                    var radial = new Vec3d(Math.Cos(phi) * Math.Sin(b), Math.Cos(phi) * Math.Cos(b), -Math.Sin(phi));
                    var n = (_nrm[i] - radial * slope).Normalized();
                    sh = (float)(0.3 + 0.7 * Math.Max(0, n.Dot(_sun)));
                }
                if (t > 0)
                {
                    if (s > crater && s < landed && c.EjectaFadeRadiusM > 0)
                    {
                        double share = 1 - Math.Log(s / Math.Max(c.FinalRadiusM, 1)) / Math.Log(Math.Max(1.6 * c.EjectaFadeRadiusM / Math.Max(c.FinalRadiusM, 1), 1.01));
                        a = Vector3.Lerp(a, Ejecta, (float)(0.85 * Math.Clamp(share, 0, 1)));
                    }
                    if (s < c.FireRadiusM)
                        a = Vector3.Lerp(a, Char, charAmount * (float)Math.Clamp(1.3 - s / c.FireRadiusM, 0, 1));
                    if (s < crater)
                        a = CraterFloor;
                    else if (s < rim)
                        a = Rim;
                }
                var col = a * sh;
                if (glow > 0.01 && s < heatFront)
                    col += Heat * (float)(glow * 0.22 * (1 - s / heatFront) * (1 - s / heatFront));
                if (veilAmount > 0 && s < veilFront)
                    col = Vector3.Lerp(col, VeilCol * (0.55f + 0.45f * _shade[i]), veilAmount * (float)Math.Clamp((veilFront - s) / (0.08 * veilFront + 1), 0, 1));
                _col[i] = col;
                _ok[i] = cam.Project(_cur[i], out _scr[i], out _);
            }
            var white = ImGui.GetFontTexUvWhitePixel();
            void Tri(int i0, int i1, int i2)
            {
                if (!_ok[i0] || !_ok[i1] || !_ok[i2])
                    return;
                // Back faces (the far side, beyond the horizon, and the crater wall turned away) are dropped, by the triangle's own normal
                // turned outwards. On a convex body the rest never overlap; in the crater, drawing the rings from the impact point out puts
                // the near rim over the bowl behind it.
                var p0 = _cur[i0];
                var mid = (p0 + _cur[i1] + _cur[i2]) * (1.0 / 3);
                var nrm = CinematicView.Cross(_cur[i1] - p0, _cur[i2] - p0);
                if (nrm.Dot(mid - centre) < 0)
                    nrm = nrm * -1;
                if (nrm.Dot(eye - mid) <= 0)
                    return;
                var s0 = _scr[i0];
                var s1 = _scr[i1];
                var s2 = _scr[i2];
                var crossZ = (s1.X - s0.X) * (s2.Y - s0.Y) - (s1.Y - s0.Y) * (s2.X - s0.X);
                if (Math.Abs(crossZ) < 1e-3f)
                    return;
                dl.PrimReserve(3, 3);
                dl.PrimVtx(s0, white, Rgba(_col[i0], 1));
                dl.PrimVtx(s1, white, Rgba(_col[i1], 1));
                dl.PrimVtx(s2, white, Rgba(_col[i2], 1));
            }
            for (int j = 0; j < Segments; j++)
                Tri(0, 1 + j, 1 + (j + 1) % Segments);
            for (int k = 1; k < rings; k++)
                for (int j = 0; j < Segments; j++)
                {
                    int a0 = 1 + (k - 1) * Segments + j, a1 = 1 + (k - 1) * Segments + (j + 1) % Segments;
                    int b0 = a0 + Segments, b1 = a1 + Segments;
                    Tri(a0, b0, b1);
                    Tri(a0, b1, a1);
                }
            int last = _pos.Length - 1;
            for (int j = 0; j < Segments; j++)
                Tri(1 + (rings - 1) * Segments + j, last, 1 + (rings - 1) * Segments + (j + 1) % Segments);

            // ---- the air's glow round the limb.
            if (c.HasAir)
                Limb(dl, cam, centre, c.BodyRadiusM, sky);

            // ---- fronts on the ground.
            if (t > 0)
            {
                if (crater > 0)
                    Ring(dl, cam, c, crater, Rgba(Rim * 1.15f, 0.9f), 2f, null, Relief * c.RimHeightAt(t));
                if (glow > 0.03)
                    Ring(dl, cam, c, heatFront, Rgba(HeatCol, (float)glow), 2f, "heat");
                double seismic = c.SeismicFrontAt(t);
                if (seismic < c.SeismicFadeRadiusM && seismic > crater)
                    Ring(dl, cam, c, seismic, Rgba(SeismicCol, 0.55f), 1.2f, "shaking");
                double ejectaFront = c.EjectaFrontAt(t);
                if (ejectaFront > crater && ejectaFront < c.EjectaFadeRadiusM)
                    Ring(dl, cam, c, ejectaFront, Rgba(EjectaCol, 0.85f), 1.6f, "ejecta landing");
                if (c.HasAir)
                {
                    double blast = c.BlastFrontAt(t);
                    double p = c.OverpressureAt(blast);
                    double w = DamageSim3D.Core.Planet.ImpactEffectConstants.WindowsShatterPa;
                    float alpha = p >= w ? (float)Math.Clamp(0.35 + 0.65 * Math.Log10(p / w) / 2, 0.35, 1)
                        : (float)Math.Clamp(0.35 * (1 - (blast - c.BlastFadeRadiusM) / (0.3 * c.BlastFadeRadiusM + 1)), 0, 0.35);
                    if (alpha > 0.01 && c.AirBurst)
                        BurstShell(dl, cam, c, c.SlantBlastFrontAt(t), alpha);
                    else if (alpha > 0.01 && blast > crater)
                        BlastShell(dl, cam, c, blast, alpha);
                    if (alpha > 0.01 && blast > crater)
                        Ring(dl, cam, c, blast, Rgba(BlastCol, alpha), 2.5f, p >= 1e6 ? FormattableString.Invariant($"air blast {p / 1e6:0.#} MPa") : FormattableString.Invariant($"air blast {p / 1000:0.#} kPa"));
                }
                if (veilAmount > 0 && veilFront < Math.PI * c.BodyRadiusM * 0.99)
                    Ring(dl, cam, c, veilFront, Rgba(VeilCol * 1.6f, veilAmount), 1.5f, "dust and soot");
            }
            else
            {
                // Where it will land.
                Ring(dl, cam, c, Math.Max(c.FinalRadiusM, c.CloseM / 25), Rgba(HeatCol, 0.6f), 1.2f, null);
            }

            // ---- colonies.
            DrawColonies(dl, cam, c, t, playS, centre, eye);

            // ---- the plume, the ejecta curtain, the fireball, the rock, the flash.
            _tris.Clear();
            Plume(cam, c, t, playS);
            Curtain(cam, c, t);
            FlushTris(dl);
            double fireball = c.FireballGlowAt(t);
            // An air burst lights the sky round it: a wide glow that fades with the heat pulse (cosmetic).
            if (t > 0 && c.AirBurst && c.ThermalGlowAt(t) > 0.02 && cam.Project(c.EndPoint, out var bp, out double bd))
            {
                double g = c.ThermalGlowAt(t);
                float halo = (float)(cam.Focal * Math.Max(2 * c.FireballRadiusM, 0.3 * c.BurstAltitudeM) / bd);
                dl.AddCircleFilled(bp, halo, Rgba(new Vector3(1f, 0.7f, 0.4f), (float)(0.14 * g)), 48);
                dl.AddCircleFilled(bp, halo * 0.45f, Rgba(new Vector3(1f, 0.88f, 0.65f), (float)(0.3 * g)), 48);
            }
            if (t > 0 && fireball > 0.02)
            {
                // A glowing ball over the impact point, dimmer than the heat it gives off; past its peak it fades, shrinks and rises into
                // the plume.
                double rf = c.FireballRadiusAt(t) * (0.55 + 0.45 * fireball);
                // On the ground it sits on the impact point; an air burst's hangs at the burst's height, rising a little as it fades.
                double up = c.AirBurst ? c.BurstAltitudeM + 0.5 * (1 - fireball) * rf : (1.5 - fireball) * rf;
                if (cam.Project(c.SurfacePoint(0, 0, up), out var fs, out double fd))
                {
                    float pr = (float)Math.Max(2, cam.Focal * rf / fd), f = (float)(fireball * fireball);
                    dl.AddCircleFilled(fs, pr * 1.3f, Rgba(Heat, 0.12f * f), 48);
                    dl.AddCircleFilled(fs, pr, Rgba(new Vector3(1f, 0.78f, 0.40f), 0.5f * f), 48);
                    dl.AddCircleFilled(fs, pr * 0.5f, Rgba(new Vector3(1f, 0.96f, 0.85f), 0.75f * f), 32);
                }
            }
            if (t < 0)
                Rock(dl, cam, c, t, playS);
            if (t >= 0)
            {
                double flash = Math.Exp(-t / (0.12 * c.ThermalPulseS));
                if (flash > 0.01)
                    dl.AddRectFilled(origin, origin + size, Rgba(new Vector3(1f, 0.97f, 0.9f), (float)(0.55 * flash)));
            }

            Hud(dl, origin, size, c, cam, t, playS, help);
            dl.PopClipRect();
        }

        /// <summary>A thin bright band round the planet's silhouette (the air seen edge on).</summary>
        static void Limb(ImDrawListPtr dl, CinematicView cam, Vec3d centre, double radius, float sky)
        {
            var toEye = cam.Eye - centre;
            double dist = toEye.Length;
            if (dist <= radius * 1.0005 || sky > 0.6f)
                return;
            var axis = toEye * (1 / dist);
            var u = CinematicView.Cross(axis, Math.Abs(axis.Z) < 0.9 ? new Vec3d(0, 0, 1) : new Vec3d(1, 0, 0)).Normalized();
            var v = CinematicView.Cross(axis, u);
            double along = radius * radius / dist, rr = radius * Math.Sqrt(1 - (radius / dist) * (radius / dist));
            var pts = new List<Vector2>();
            for (int i = 0; i <= 96; i++)
            {
                double a = 2 * Math.PI * i / 96;
                var p = centre + axis * along + u * (rr * Math.Cos(a)) + v * (rr * Math.Sin(a));
                if (cam.Project(p, out var s, out _))
                    pts.Add(s);
            }
            for (int i = 1; i < pts.Count; i++)
            {
                dl.AddLine(pts[i - 1], pts[i], Rgba(new Vector3(0.45f, 0.7f, 1f), 0.25f * (1 - sky)), 7f);
                dl.AddLine(pts[i - 1], pts[i], Rgba(new Vector3(0.6f, 0.82f, 1f), 0.6f * (1 - sky)), 2f);
            }
        }

        /// <summary>A circle on the ground <paramref name="radiusM"/> from the impact point, the part facing the camera, with an optional label.</summary>
        static void Ring(ImDrawListPtr dl, CinematicView cam, ImpactCinematic c, double radiusM, uint col, float width, string? label, double heightM = 0)
        {
            if (!(radiusM > 0))
                return;
            var centre = new Vec3d(0, 0, -c.BodyRadiusM);
            const int n = 128;
            Vector2 prev = default, best = default;
            bool prevOk = false, any = false;
            double lift = Math.Min(radiusM * 0.002, 2000) + heightM;
            for (int i = 0; i <= n; i++)
            {
                var p = c.SurfacePoint(radiusM, 360.0 * i / n, lift);
                bool projected = cam.Project(p, out var s, out _);
                bool ok = projected && (p - centre).Dot(cam.Eye - p) > 0;
                if (ok && prevOk)
                    dl.AddLine(prev, s, col, width);
                if (ok && (!any || s.X > best.X))
                {
                    best = s;
                    any = true;
                }
                prev = s;
                prevOk = ok;
            }
            if (label != null && any)
            {
                var size = ImGui.CalcTextSize(label);
                dl.AddText(best + new Vector2(5, -size.Y / 2 + 1), Rgba(Vector3.Zero, 0.8f), label);
                dl.AddText(best + new Vector2(4, -size.Y / 2), col | 0xFF000000u, label);
            }
        }

        /// <summary>
        /// The ejecta curtain: an inverted cone standing on the ring where ejecta lands now and leaning outwards at the 45° launch angle, up
        /// to a quarter of that ring's radius, fading towards its top; it thins out once the landing ejecta is under 10 cm (falls back).
        /// </summary>
        void Curtain(CinematicView cam, ImpactCinematic c, double t)
        {
            if (t <= 0)
                return;
            double inner = c.CraterRadiusAt(t), outer = Math.Max(c.EjectaFrontAt(t), inner * 1.05);
            double fade = outer <= c.EjectaFadeRadiusM ? 1 : Math.Clamp(1 - (outer - c.EjectaFadeRadiusM) / c.EjectaFadeRadiusM, 0, 1);
            float alpha = (float)(0.7 * fade * Math.Clamp(t / (0.2 * c.CraterFormS), 0, 1));
            if (alpha < 0.02 || inner <= 0)
                return;
            double baseH = Relief * c.GroundHeightAt(t, outer), top = 0.25 * outer;
            double lean = Math.Tan((90 - ImpactCinematic.EjectaLaunchDeg) * Math.PI / 180);
            const int n = 48;
            void Band(double h0, double h1, float a0, float a1)
            {
                for (int i = 0; i < n; i++)
                {
                    double b0 = 360.0 * i / n, b1 = 360.0 * (i + 1) / n;
                    double r0 = outer + h0 * lean, r1 = outer + h1 * lean;
                    if (!cam.Project(c.SurfacePoint(r0, b0, baseH + h0), out var s00, out double d00) || !cam.Project(c.SurfacePoint(r0, b1, baseH + h0), out var s01, out double d01)
                        || !cam.Project(c.SurfacePoint(r1, b0, baseH + h1), out var s10, out double d10) || !cam.Project(c.SurfacePoint(r1, b1, baseH + h1), out var s11, out double d11))
                        continue;
                    double bm = (b0 + b1) / 2 * Math.PI / 180;
                    double lit = 0.6 + 0.45 * (Math.Sin(bm) * _sun.X + Math.Cos(bm) * _sun.Y);
                    var tone = Ejecta * 1.1f * (float)Math.Clamp(lit, 0.45, 1.1);
                    uint c0 = Rgba(tone, a0), c1 = Rgba(tone, a1);
                    double depth = (d00 + d01 + d10 + d11) / 4;
                    _tris.Add((s00, s10, s11, depth, c0, c1, c1));
                    _tris.Add((s00, s11, s01, depth, c0, c1, c0));
                }
            }
            Band(0, 0.35 * top, alpha, 0.7f * alpha);
            Band(0.35 * top, top, 0.7f * alpha, 0);
        }

        /// <summary>The triangles gathered in <see cref="_tris"/>, far to near, each corner its own colour.</summary>
        void FlushTris(ImDrawListPtr dl)
        {
            var white = ImGui.GetFontTexUvWhitePixel();
            foreach (var tri in _tris.OrderByDescending(x => x.Depth))
            {
                dl.PrimReserve(3, 3);
                dl.PrimVtx(tri.A, white, tri.CA);
                dl.PrimVtx(tri.B, white, tri.CB);
                dl.PrimVtx(tri.C, white, tri.CC);
            }
        }

        /// <summary>
        /// The air blast's shock in the air: a hemisphere round the impact point while it is small, then a wall standing on the blast ring,
        /// translucent and fading upwards. The wall is as high as two fireball radii or 4% of its radius, whichever is more, but never over
        /// 10 km plus 6% of its radius (the lower air; cosmetic height).
        /// </summary>
        void BlastShell(ImDrawListPtr dl, CinematicView cam, ImpactCinematic c, double radiusM, float alpha)
        {
            var centre = new Vec3d(0, 0, -c.BodyRadiusM);
            double cap = Math.Min(radiusM, Math.Min(0.06 * radiusM + 10_000, Math.Max(2 * c.FireballRadiusM, 0.04 * radiusM))), top = Math.Asin(Math.Clamp(cap / radiusM, 0, 1));
            const int n = 64, levels = 4;
            var white = ImGui.GetFontTexUvWhitePixel();
            for (int k = 0; k < levels; k++)
            {
                double e0 = top * k / levels, e1 = top * (k + 1) / levels;
                float a0 = 0.28f * alpha * (1 - (float)k / levels), a1 = 0.28f * alpha * (1 - (float)(k + 1) / levels);
                uint c0 = Rgba(BlastCol, a0 / BlastCol.W), c1 = Rgba(BlastCol, a1 / BlastCol.W);
                for (int i = 0; i < n; i++)
                {
                    double b0 = 360.0 * i / n, b1 = 360.0 * (i + 1) / n;
                    var g = c.SurfacePoint(radiusM, (b0 + b1) / 2);
                    if ((g - centre).Dot(cam.Eye - g) <= 0)
                        continue;
                    if (!cam.Project(c.SurfacePoint(radiusM * Math.Cos(e0), b0, radiusM * Math.Sin(e0)), out var s00, out _)
                        || !cam.Project(c.SurfacePoint(radiusM * Math.Cos(e0), b1, radiusM * Math.Sin(e0)), out var s01, out _)
                        || !cam.Project(c.SurfacePoint(radiusM * Math.Cos(e1), b0, radiusM * Math.Sin(e1)), out var s10, out _)
                        || !cam.Project(c.SurfacePoint(radiusM * Math.Cos(e1), b1, radiusM * Math.Sin(e1)), out var s11, out _))
                        continue;
                    dl.PrimReserve(6, 6);
                    dl.PrimVtx(s00, white, c0);
                    dl.PrimVtx(s10, white, c1);
                    dl.PrimVtx(s11, white, c1);
                    dl.PrimVtx(s00, white, c0);
                    dl.PrimVtx(s11, white, c1);
                    dl.PrimVtx(s01, white, c0);
                }
            }
        }

        /// <summary>
        /// An air burst's shock: a translucent sphere round the burst point, <paramref name="slantM"/> in radius, cut off by the ground
        /// once it has come down to it (the ground ring is drawn with the other fronts), fading upwards.
        /// </summary>
        void BurstShell(ImDrawListPtr dl, CinematicView cam, ImpactCinematic c, double slantM, float alpha)
        {
            if (!(slantM > 0))
                return;
            double h = c.BurstAltitudeM;
            // Faint, and gone once it has spread to three times the burst's height: past that the ring on the ground says it.
            alpha *= (float)Math.Clamp(1.5 - slantM / (2 * h), 0, 1) * 0.6f;
            if (alpha < 0.01f)
                return;
            double low = slantM > h ? -Math.Asin(h / slantM) : -Math.PI / 2;
            const int n = 48, levels = 8;
            var white = ImGui.GetFontTexUvWhitePixel();
            Vec3d At(double e, double b) => c.SurfacePoint(slantM * Math.Cos(e), b, h + slantM * Math.Sin(e));
            for (int k = 0; k < levels; k++)
            {
                double e0 = low + (Math.PI / 2 - low) * k / levels, e1 = low + (Math.PI / 2 - low) * (k + 1) / levels;
                float a0 = 0.22f * alpha * (1 - 0.8f * k / levels), a1 = 0.22f * alpha * (1 - 0.8f * (k + 1) / levels);
                uint c0 = Rgba(BlastCol, a0 / BlastCol.W), c1 = Rgba(BlastCol, a1 / BlastCol.W);
                for (int i = 0; i < n; i++)
                {
                    double b0 = 360.0 * i / n, b1 = 360.0 * (i + 1) / n;
                    var mid = At((e0 + e1) / 2, (b0 + b1) / 2);
                    var outward = mid - new Vec3d(0, 0, h);
                    // Only the shell's side facing the camera, so the far side does not double it.
                    if (outward.Dot(cam.Eye - mid) <= 0)
                        continue;
                    if (!cam.Project(At(e0, b0), out var s00, out _) || !cam.Project(At(e0, b1), out var s01, out _)
                        || !cam.Project(At(e1, b0), out var s10, out _) || !cam.Project(At(e1, b1), out var s11, out _))
                        continue;
                    dl.PrimReserve(6, 6);
                    dl.PrimVtx(s00, white, c0);
                    dl.PrimVtx(s10, white, c1);
                    dl.PrimVtx(s11, white, c1);
                    dl.PrimVtx(s00, white, c0);
                    dl.PrimVtx(s11, white, c1);
                    dl.PrimVtx(s01, white, c0);
                }
            }
        }

        /// <summary>
        /// The plume of vapour and dust rising over the crater to <see cref="ImpactCinematic.PlumeHeightAt"/>: a funnel widening as it
        /// rises, glowing at its foot while the fireball shines, fading towards its top, and thinning out through the crater's opening
        /// (cosmetic). Its triangles go into <see cref="_tris"/> with the curtain's, so the two are sorted together.
        /// </summary>
        void Plume(CinematicView cam, ImpactCinematic c, double t, double playS)
        {
            if (t <= 0)
                return;
            var crater = c.Phases[2];
            var fronts = c.Phases.First(p => p.Name.StartsWith("Blast"));
            double span = crater.PlayEndS - crater.PlayStartS + 0.25 * (fronts.PlayEndS - fronts.PlayStartS);
            double thin = 1 - Smooth(Math.Clamp((playS - crater.PlayStartS) / Math.Max(span, 1e-9), 0, 1));
            float alpha = (float)(0.6 * thin * Math.Clamp(t / c.ThermalPulseS - 0.3, 0, 1));
            if (alpha < 0.02)
                return;
            // Over an air burst the cloud rises from the burst point (cosmetic).
            double h = c.PlumeHeightAt(t), foot = c.AirBurst ? 0.5 * c.FireballRadiusM : Math.Max(0.6 * c.CraterRadiusAt(t), 0.2 * c.FireballRadiusM);
            double baseH = c.AirBurst ? c.BurstAltitudeM : 0;
            double hot = Math.Max(c.FireballGlowAt(t), 0.5 * c.ThermalGlowAt(t));
            var dust = Vector3.Lerp(new Vector3(0.36f, 0.32f, 0.28f), new Vector3(1f, 0.55f, 0.22f), (float)(0.8 * hot));
            var high = new Vector3(0.42f, 0.38f, 0.34f);
            double[] at = { 0, 0.3, 0.65, 1 };
            float[] a = { alpha, 0.85f * alpha, 0.5f * alpha, 0 };
            Vector3[] tone = { dust, Vector3.Lerp(dust, high, 0.5f), high, high };
            const int n = 32;
            for (int k = 0; k + 1 < at.Length; k++)
            {
                double h0 = at[k] * h, h1 = at[k + 1] * h, r0 = foot + 0.5 * h0, r1 = foot + 0.5 * h1;
                for (int i = 0; i < n; i++)
                {
                    double b0 = 360.0 * i / n, b1 = 360.0 * (i + 1) / n;
                    if (!cam.Project(c.SurfacePoint(r0, b0, baseH + h0), out var s00, out double d00) || !cam.Project(c.SurfacePoint(r0, b1, baseH + h0), out var s01, out double d01)
                        || !cam.Project(c.SurfacePoint(r1, b0, baseH + h1), out var s10, out double d10) || !cam.Project(c.SurfacePoint(r1, b1, baseH + h1), out var s11, out double d11))
                        continue;
                    double bm = (b0 + b1) / 2 * Math.PI / 180;
                    float lit = (float)Math.Clamp(0.7 + 0.45 * (Math.Sin(bm) * _sun.X + Math.Cos(bm) * _sun.Y), 0.35, 1.15);
                    uint c0 = Rgba(tone[k] * lit, a[k]), c1 = Rgba(tone[k + 1] * lit, a[k + 1]);
                    double depth = (d00 + d01 + d10 + d11) / 4;
                    _tris.Add((s00, s10, s11, depth, c0, c1, c1));
                    _tris.Add((s00, s11, s01, depth, c0, c1, c0));
                }
            }
        }

        static double Smooth(double u) => u * u * (3 - 2 * u);

        /// <summary>A fixed pseudo-random number in [0, 1) for <paramref name="n"/> (the same every frame and every run).</summary>
        static double Hash(long n)
        {
            double x = Math.Sin(n * 12.9898 + 78.233) * 43758.5453;
            return x - Math.Floor(x);
        }

        /// <summary>
        /// The rock coming in. Above the air: a grey body and its path. In the air its look follows the modelled heating
        /// (<see cref="AtmosphericEntry.GlowOf"/> of ½ Λ ρ v³): a glowing plasma sheath round it, a bow shock ahead of it, sparks of
        /// ablated rock shed behind it, a hot wake along the path it has flown that cools over a few seconds, and a grey smoke train left
        /// in the air. Once the ram pressure has broken it, the pieces spread sideways as the modelled pancake, each with its own glow,
        /// in one glowing cloud; a ring flashes out where it broke.
        /// </summary>
        void Rock(ImDrawListPtr dl, CinematicView cam, ImpactCinematic c, double t, double playS)
        {
            if (c.IsBeam)
            {
                Beam(dl, cam, c, t);
                return;
            }
            var rock = c.RockAt(t);
            double height = rock.Z;
            var entry = c.EntryAt(t);
            double glow = entry is { } now ? AtmosphericEntry.GlowOf(now.HeatFluxWm2) : 0;
            // Broken by the ram pressure; the pieces are drawn apart only once they have spread (a big rock cracks but has no time to).
            bool cracked = entry?.Broken == true;
            bool broken = cracked && entry!.Value.DiameterM > 1.15 * c.RockDiameterM;
            if (!cam.Project(rock, out var rs, out double depth))
                return;
            // Its path to where the fall ends, faint.
            if (cam.Project(c.EndPoint, out var hit, out _))
                for (int i = 0; i < 30; i += 2)
                    dl.AddLine(Vector2.Lerp(rs, hit, i / 30f), Vector2.Lerp(rs, hit, (i + 1) / 30f), Rgba(new Vector3(1f, 0.6f, 0.3f), 0.25f), 1f);
            double radius = c.RockDiameterM / 2;
            float pr = (float)Math.Max(3, cam.Focal * radius / depth);
            // Which way it moves on screen (towards the end point), for the shock and the spray.
            Vector2 move = Vector2.Zero;
            if (cam.Project(rock - c.PathDirection * Math.Max(radius * 4, 1), out var ahead, out _))
                move = ahead - rs;
            float moveLen = move.Length();
            var m = moveLen > 1e-3f ? move / moveLen : new Vector2(0, 1);
            var n = new Vector2(-m.Y, m.X);

            if (c.Entry != null && t >= c.Entry.Samples[0].TimeS)
            {
                // The wake: the path flown through the air, hot where it has just passed, cooling over seconds, then a grey train.
                double top = c.Entry.Samples[0].TimeS;
                const int steps = 60;
                Vector2 prev = default;
                bool prevOk = false;
                for (int i = 0; i <= steps; i++)
                {
                    double tp = top + (t - top) * i / steps;
                    double age = t - tp;
                    var at = c.EntryAt(tp);
                    if (at == null || !cam.Project(c.RockAt(tp), out var sp, out double dp))
                    {
                        prevOk = false;
                        continue;
                    }
                    if (prevOk)
                    {
                        double g = AtmosphericEntry.GlowOf(at.Value.HeatFluxWm2);
                        double hot = g * Math.Exp(-age / 1.5);
                        double train = g * (1 - Math.Exp(-age / 0.8)) * Math.Exp(-age / 60);
                        double wide = at.Value.DiameterM * (1.5 + 2 * Math.Min(age, 3));
                        float wpx = (float)Math.Max(1.5, cam.Focal * wide / dp);
                        if (train > 0.02)
                            dl.AddLine(prev, sp, Rgba(new Vector3(0.62f, 0.58f, 0.54f), (float)(0.35 * train)), Math.Min(wpx * 2.5f, 40f));
                        if (hot > 0.02)
                        {
                            dl.AddLine(prev, sp, Rgba(new Vector3(1f, 0.42f, 0.12f), (float)(0.35 * hot)), Math.Min(wpx * 2.2f + 4, 48f));
                            dl.AddLine(prev, sp, Rgba(new Vector3(1f, 0.85f, 0.55f), (float)(0.85 * hot)), Math.Min(wpx * 0.8f + 1.5f, 18f));
                        }
                    }
                    prev = sp;
                    prevOk = true;
                }

                // Sparks: bits ablated off the front, shed on a fixed clock so they stay put from frame to frame, drifting out sideways
                // as they fall behind and cool from yellow to red.
                const double life = 0.6, every = life / 64;
                long first = (long)Math.Floor((t - life) / every), last = (long)Math.Floor(t / every);
                for (long id = first; id <= last; id++)
                {
                    double te = id * every, age = t - te;
                    if (age < 0 || age > life || te < top)
                        continue;
                    var at = c.EntryAt(te);
                    if (at == null)
                        continue;
                    double g = AtmosphericEntry.GlowOf(at.Value.HeatFluxWm2);
                    if (Hash(id) > g)
                        continue;
                    double side = (Hash(id * 7 + 1) - 0.5) * 2, lift = (Hash(id * 13 + 5) - 0.5) * 2;
                    double spread = at.Value.DiameterM * (0.6 + 6 * age / life);
                    var origin = c.RockAt(te);
                    var perp = VectorPerp(c.PathDirection);
                    var p = origin + perp.A * (side * spread) + perp.B * (lift * spread);
                    if (!cam.Project(p, out var sp, out _))
                        continue;
                    float k = (float)(age / life);
                    var col = Vector3.Lerp(new Vector3(1f, 0.95f, 0.6f), new Vector3(0.9f, 0.25f, 0.05f), k);
                    dl.AddCircleFilled(sp, 1.2f + 1.3f * (1 - k), Rgba(col, (float)(0.9 * (1 - k) * Math.Min(1, 0.5 + g))), 6);
                }
            }

            if (broken && entry is { } e && c.Entry != null)
            {
                // The pancake: the pieces spread across the path to the modelled width, in one glowing cloud.
                double width = e.DiameterM / 2;
                var perp = VectorPerp(c.PathDirection);
                float cloud = (float)Math.Max(pr, cam.Focal * width * 1.4 / depth);
                dl.AddCircleFilled(rs, cloud * 1.5f, Rgba(new Vector3(1f, 0.45f, 0.15f), (float)(0.18 * glow)), 32);
                dl.AddCircleFilled(rs, cloud, Rgba(new Vector3(1f, 0.75f, 0.4f), (float)(0.3 * glow)), 32);
                const int pieces = 11;
                double piece = radius * 0.45;
                for (int i = 0; i < pieces; i++)
                {
                    double a = 2 * Math.PI * Hash(i * 31 + 3), r = width * Math.Sqrt(Hash(i * 17 + 11));
                    var p = rock + perp.A * (r * Math.Cos(a)) + perp.B * (r * Math.Sin(a)) + c.PathDirection * (width * 0.3 * (Hash(i * 5 + 2) - 0.5));
                    if (!cam.Project(p, out var sp, out double dp))
                        continue;
                    float fr = (float)Math.Max(1.5, cam.Focal * piece * (0.5 + Hash(i * 3 + 7)) / dp);
                    dl.AddCircleFilled(sp, fr * (2f + 2.5f * (float)glow), Rgba(new Vector3(1f, 0.6f, 0.25f), (float)(0.35 * glow)), 12);
                    dl.AddCircleFilled(sp, fr * 1.3f, Rgba(new Vector3(1f, 0.92f, 0.75f), (float)(0.9 * glow)), 12);
                    dl.AddCircleFilled(sp, fr, Rgba(new Vector3(0.45f, 0.38f, 0.33f), 1f - 0.6f * (float)glow), 8);
                }
            }
            else
            {
                // The plasma sheath: the glowing air and vapour wrapped round the front, drawn out behind it.
                if (glow > 0.01)
                {
                    for (int i = 3; i >= 1; i--)
                    {
                        var at = rs - m * (pr * 0.9f * i);
                        dl.AddCircleFilled(at, pr * (1.1f + 0.5f * i) * (1 + (float)glow), Rgba(new Vector3(1f, 0.5f, 0.18f), (float)(0.16 * glow)), 24);
                    }
                    dl.AddCircleFilled(rs, pr * (1.6f + 2.4f * (float)glow), Rgba(new Vector3(1f, 0.62f, 0.28f), (float)(0.3 * glow)), 32);
                    dl.AddCircleFilled(rs, pr * (1.15f + 0.6f * (float)glow), Rgba(new Vector3(1f, 0.9f, 0.7f), (float)(0.6 * glow)), 32);
                }
                dl.AddCircleFilled(rs, pr, Rgba(Vector3.Lerp(new Vector3(0.55f, 0.50f, 0.45f), new Vector3(1f, 0.95f, 0.85f), (float)(0.85 * glow)), 1f), 24);
                dl.AddCircle(rs, pr, Rgba(new Vector3(0.85f, 0.8f, 0.7f), 1f - (float)glow), 24, 1f);
            }

            // The bow shock: a bright, thin parabola standing ahead of it, its arms swept back.
            if (glow > 0.05)
            {
                float body = broken && entry is { } b ? (float)Math.Max(pr, cam.Focal * b.DiameterM / 2 / depth) : pr;
                float stand = body * 1.35f, arm = body * (2.2f + 2.5f * (float)glow);
                float seen = Math.Clamp(moveLen / Math.Max(body * 4, 1), 0.15f, 1f);
                var apex = rs + m * stand * seen;
                var pts = new Vector2[17];
                for (int i = 0; i < pts.Length; i++)
                {
                    float u = (i / (float)(pts.Length - 1) - 0.5f) * 2;
                    pts[i] = apex + n * (u * arm) - m * (u * u * arm * 1.1f * seen);
                }
                for (int i = 1; i < pts.Length; i++)
                {
                    float edge = 1 - Math.Abs((i - 0.5f) / (pts.Length - 1) - 0.5f) * 2;
                    dl.AddLine(pts[i - 1], pts[i], Rgba(new Vector3(0.75f, 0.85f, 1f), (float)(0.25 * glow) * edge), 5f);
                    dl.AddLine(pts[i - 1], pts[i], Rgba(new Vector3(0.95f, 0.97f, 1f), (float)(0.75 * glow) * edge), 1.6f);
                }
            }

            // Where it broke up: a ring flashing out for a moment.
            if (c.Entry is { BrokeUp: true } en && t >= en.BreakupTimeS && cam.Project(c.RockAt(en.BreakupTimeS), out var bs, out _))
            {
                double since = playS - c.PlayAt(en.BreakupTimeS);
                if (since >= 0 && since < 0.7)
                    dl.AddCircle(bs, pr * 2 + 60 * (float)since, Rgba(new Vector3(1f, 0.9f, 0.6f), (float)(1 - since / 0.7)), 32, 2f);
            }

            string size = c.RockDiameterM >= 1000 ? FormattableString.Invariant($"{c.RockDiameterM / 1000:0.#} km")
                : c.RockDiameterM < 10 ? FormattableString.Invariant($"{c.RockDiameterM:0.##} m") : FormattableString.Invariant($"{c.RockDiameterM:0} m");
            string up = height >= 1e5 ? FormattableString.Invariant($"{height / 1000:N0} km up") : FormattableString.Invariant($"{height / 1000:0.0} km up");
            double speed = entry?.SpeedMs ?? c.SpeedMs;
            string noun = c.Noun;
            string label = FormattableString.Invariant($"{size} {noun}, {speed / 1000:0.#} km/s, {c.AngleDeg:0}°, {up}") + (broken ? ", broken up" : cracked ? ", fractured" : "");
            dl.AddText(rs + new Vector2(pr + 8, -7), Rgba(new Vector3(1f, 0.9f, 0.75f), 0.95f), label);
        }

        /// <summary>How long a beam pulse shines on the ground, real seconds (the strike's pulses are 1 s).</summary>
        const double BeamPulseS = 1;

        /// <summary>
        /// A beam pulse coming down its line at the speed of light: its head runs down from where the view starts, then the whole
        /// column shines for the pulse and fades; a glowing spot where it meets the ground.
        /// </summary>
        void Beam(ImDrawListPtr dl, CinematicView cam, ImpactCinematic c, double t)
        {
            if (t > BeamPulseS + 0.5)
                return;
            var top = c.RockAt(c.StartRealS);
            var head = t < 0 ? c.RockAt(t) : c.EndPoint;
            if (!cam.Project(top, out var ts, out _) || !cam.Project(head, out var hs, out _))
                return;
            float fade = t <= BeamPulseS ? 1f : (float)Math.Max(0, 1 - (t - BeamPulseS) / 0.5);
            var colour = new Vector3(0.55f, 0.85f, 1f);
            dl.AddLine(ts, hs, Rgba(colour, 0.18f * fade), 16f);
            dl.AddLine(ts, hs, Rgba(colour, 0.45f * fade), 6f);
            dl.AddLine(ts, hs, Rgba(new Vector3(0.95f, 0.98f, 1f), 0.95f * fade), 2f);
            if (t >= 0)
            {
                dl.AddCircleFilled(hs, 14f * fade + 4, Rgba(new Vector3(1f, 0.95f, 0.8f), 0.6f * fade), 24);
                dl.AddCircleFilled(hs, 6f, Rgba(new Vector3(1f, 1f, 1f), 0.9f * fade), 16);
            }
            string label = FormattableString.Invariant($"beam, {c.AngleDeg:0}° above the horizon");
            dl.AddText(Vector2.Lerp(ts, hs, 0.35f) + new Vector2(12, -7), Rgba(new Vector3(0.8f, 0.92f, 1f), 0.95f * fade), label);
        }

        /// <summary>Two unit vectors square to <paramref name="d"/> and to each other.</summary>
        static (Vec3d A, Vec3d B) VectorPerp(Vec3d d)
        {
            var a = CinematicView.Cross(d, Math.Abs(d.Z) < 0.9 ? new Vec3d(0, 0, 1) : new Vec3d(1, 0, 0)).Normalized();
            return (a, CinematicView.Cross(d, a));
        }

        static Vector4 StateCol(CinematicSiteState s) => s switch
        {
            CinematicSiteState.Destroyed => DestroyedCol,
            CinematicSiteState.Damaged => DamagedCol,
            _ => IntactCol,
        };

        void DrawColonies(ImDrawListPtr dl, CinematicView cam, ImpactCinematic c, double t, double playS, Vec3d centre, Vec3d eye)
        {
            foreach (var (colony, distance, bearing, span, cells) in _colonies)
            {
                var at = c.SurfacePoint(distance, bearing);
                bool facing = (at - centre).Dot(eye - at) > 0;
                if (!facing || !cam.Project(at, out var sp, out double depth))
                    continue;
                double px = cam.Focal * span / depth;
                if (px > 25)
                    Buildings(dl, cam, c, t, playS, cells);
                int count = cells.Sum(s => s.Count), destroyed = cells.Sum(s => s.DestroyedBy(t));
                var state = destroyed > 0 ? CinematicSiteState.Destroyed : cells.Any(s => s.StateAt(t) != CinematicSiteState.Intact) ? CinematicSiteState.Damaged : CinematicSiteState.Intact;
                // A ring pulses out from the marker for a moment when its state changes.
                double change = cells.SelectMany(s => new[] { s.DamagedAtS, s.DestroyedAtS }).Where(x => double.IsFinite(x) && x <= t).Select(c.PlayAt).DefaultIfEmpty(double.NegativeInfinity).Max();
                double since = playS - change;
                if (since >= 0 && since < 0.8)
                    dl.AddCircle(sp, (float)(8 + 40 * since), Rgba(StateCol(state), (float)(1 - since / 0.8)), 32, 2f);
                if (px <= 25)
                {
                    dl.AddCircleFilled(sp, 6f, Rgba(StateCol(state), 1f), 16);
                    dl.AddCircle(sp, 6f, Rgba(Vector3.Zero, 0.9f), 16, 1.5f);
                }
                string text = state == CinematicSiteState.Intact ? $"{colony}: intact"
                    : destroyed > 0 ? $"{colony}: {destroyed} of {count} destroyed"
                    : $"{colony}: damaged";
                var labelAt = sp + new Vector2(9, -8);
                dl.AddText(labelAt + new Vector2(1, 1), Rgba(Vector3.Zero, 0.9f), text);
                dl.AddText(labelAt, Rgba(StateCol(state), 1f), text);
            }
        }

        /// <summary>Each cell as a box on the ground, coloured by its state now; destroyed ones slumped to a third of their height.</summary>
        void Buildings(ImDrawListPtr dl, CinematicView cam, ImpactCinematic c, double t, double playS, CinematicSite[] cells)
        {
            _tris.Clear();
            Span<Vec3d> corner = stackalloc Vec3d[8];
            Span<Vector2> sc = stackalloc Vector2[8];
            Span<double> sd = stackalloc double[8];
            foreach (var s in cells)
            {
                var state = s.StateAt(t);
                var col = StateCol(state);
                var tone = state == CinematicSiteState.Intact ? new Vector3(0.70f, 0.74f, 0.78f) : new Vector3(col.X, col.Y, col.Z) * 0.8f;
                double h = s.HeightM * (state == CinematicSiteState.Destroyed ? 0.3 : 1);
                var foot = c.SurfacePoint(s.DistanceM, s.BearingDeg, Relief * c.GroundHeightAt(t, s.DistanceM));
                bool all = true;
                for (int k = 0; k < 8; k++)
                {
                    corner[k] = foot + new Vec3d((k & 1) == 0 ? -s.HalfEastM : s.HalfEastM, (k & 2) == 0 ? -s.HalfNorthM : s.HalfNorthM, (k & 4) == 0 ? 0 : h);
                    all &= cam.Project(corner[k], out sc[k], out sd[k]);
                }
                if (!all)
                    continue;
                void Face(int i0, int i1, int i2, int i3, Vec3d n, Span<Vec3d> cr, Span<Vector2> s2, Span<double> d2)
                {
                    var mid = (cr[i0] + cr[i2]) * 0.5;
                    if (n.Dot(cam.Eye - mid) <= 0)
                        return;
                    float lit = (float)(0.55 + 0.45 * Math.Max(0, n.Dot(_sun)));
                    uint u = Rgba(tone * lit, 1f);
                    double d = (d2[i0] + d2[i1] + d2[i2] + d2[i3]) / 4;
                    _tris.Add((s2[i0], s2[i1], s2[i2], d, u, u, u));
                    _tris.Add((s2[i0], s2[i2], s2[i3], d, u, u, u));
                }
                Face(4, 5, 7, 6, new Vec3d(0, 0, 1), corner, sc, sd);
                Face(0, 1, 5, 4, new Vec3d(0, -1, 0), corner, sc, sd);
                Face(2, 6, 7, 3, new Vec3d(0, 1, 0), corner, sc, sd);
                Face(0, 4, 6, 2, new Vec3d(-1, 0, 0), corner, sc, sd);
                Face(1, 3, 7, 5, new Vec3d(1, 0, 0), corner, sc, sd);
            }
            FlushTris(dl);
        }

        static void Hud(ImDrawListPtr dl, Vector2 origin, Vector2 size, ImpactCinematic c, CinematicView cam, double t, double playS, bool help)
        {
            var font = ImGui.GetFont();
            float fs = ImGui.GetFontSize();
            var phase = c.PhaseAt(playS);
            uint text = Rgba(new Vector3(0.92f, 0.92f, 0.92f), 1), dim = Rgba(new Vector3(0.7f, 0.7f, 0.7f), 1), shadow = Rgba(Vector3.Zero, 0.85f);
            void Text(Vector2 at, uint col, string s, float scale = 1)
            {
                dl.AddText(font, fs * scale, at + new Vector2(1, 1), shadow, s);
                dl.AddText(font, fs * scale, at, col, s);
            }
            var p = origin + new Vector2(8, 6);
            Text(p, text, c.Title);
            Text(p + new Vector2(0, fs + 4), dim, cam.Follow ? $"{phase.Name}   |   {(cam.Style == CinematicCameraStyle.Isometric ? "isometric" : "top-down")} camera" : phase.Name);
            // The clock: real time from the impact, large, and the playback beside it.
            string clock = ImpactCinematic.ClockText(t);
            Text(p + new Vector2(0, 2 * fs + 12), Rgba(new Vector3(1f, 0.95f, 0.8f), 1), clock, 2f);
            double rate = c.RealRateAt(playS);
            string rateText = rate <= 0 ? "held" : rate < 1 ? FormattableString.Invariant($"slowed {1 / rate:0.#}x") : FormattableString.Invariant($"1 s = {ImpactCinematic.ClockText(rate)[2..]} real");
            Text(p + new Vector2(0, 4 * fs + 18), dim, FormattableString.Invariant($"real time   |   playback {playS:0.0} / {c.TotalS:0.0} s   |   {rateText}"));
            // The fall through the air: the modelled state now, or how it ended.
            string? fall = null;
            if (c.EntryAt(t) is { } e)
                fall = FormattableString.Invariant($"In the air: {e.AltitudeM / 1000:0.0} km up, {e.SpeedMs / 1000:0.00} km/s, ram {Pa(e.RamPressurePa)} against {Pa(c.Entry!.Rock.StrengthPa)} strength, heating {e.HeatFluxWm2:0.#e0} W/m², {e.MassKg / c.Entry.EntryMassKg:P0} of its mass")
                    + (e.Broken ? FormattableString.Invariant($", broken, spread {e.DiameterM:N0} m") : "");
            else if (t >= 0 && c.AirBurst)
                fall = FormattableString.Invariant($"Air burst {c.BurstAltitudeM / 1000:0.0} km up: {Tnt(c.EnergyMt)} released in the air, no crater");
            // A round's damage was resolved at its speed into the air; a missile's at the speed it landed at (strike-3).
            else if (t >= 0 && c.Entry != null && c.Scale == CinematicScale.Local && c.Noun != "missile")
                fall = FormattableString.Invariant($"The air would slow it to {c.Entry.EndSpeedMs / 1000:0.00} km/s ({c.Entry.EndMassKg / c.Entry.EntryMassKg:P0} of its mass); the strike's damage used {c.SpeedMs / 1000:0.0} km/s ({Tnt(c.EnergyMt)})");
            else if (t >= 0 && c.Entry != null)
                fall = FormattableString.Invariant($"Landed at {c.Entry.EndSpeedMs / 1000:0.00} km/s with {c.Entry.EndMassKg / c.Entry.EntryMassKg:P1} of its mass ({Tnt(c.EnergyMt)})");
            if (fall != null)
                Text(p + new Vector2(0, 5 * fs + 22), Rgba(new Vector3(1f, 0.8f, 0.55f), 1), fall);

            // Legend.
            var l = origin + new Vector2(8, size.Y - 7 * (fs + 3) - 8);
            void Key(Vector4 col, string s)
            {
                dl.AddLine(l + new Vector2(0, fs / 2), l + new Vector2(18, fs / 2), Rgba(col, 1), 2.5f);
                Text(l + new Vector2(24, 0), dim, s);
                l.Y += fs + 3;
            }
            if (c.HasAir)
                Key(BlastCol, "air blast front (drawn while windows still break)");
            Key(HeatCol, "heat: the fireball's light on the ground");
            if (!c.AirBurst)
                Key(EjectaCol, "ejecta landing (until under 10 cm)");
            Key(SeismicCol, "seismic waves (to Mercalli VII)");
            var m = l + new Vector2(5, fs / 2);
            foreach (var (col, s) in new[] { (IntactCol, "intact"), (DamagedCol, "damaged"), (DestroyedCol, "destroyed") })
            {
                dl.AddCircleFilled(m, 5, Rgba(col, 1), 12);
                Text(m + new Vector2(9, -fs / 2), dim, s);
                m.X += ImGui.CalcTextSize(s).X + 28;
            }
            l.Y += fs + 3;
            Text(l, dim, help
                ? "drag: pan   right drag: orbit   wheel: zoom (any of these turns the follow camera off)"
                : "Damage from DamageSim3D's closed-form model, unchanged; front timing worked out from it (see colony-impact.md 4.1).");

            // A scale bar for the distance at the target.
            double mPerPx = cam.DistanceM / Math.Max(cam.Focal, 1);
            double want = mPerPx * 120, nice = Math.Pow(10, Math.Floor(Math.Log10(want)));
            if (want / nice >= 5)
                nice *= 5;
            else if (want / nice >= 2)
                nice *= 2;
            float bar = (float)(nice / mPerPx);
            var b0 = origin + new Vector2(size.X - bar - 16, 14);
            dl.AddLine(b0, b0 + new Vector2(bar, 0), text, 2f);
            dl.AddLine(b0 - new Vector2(0, 4), b0 + new Vector2(0, 4), text, 2f);
            dl.AddLine(b0 + new Vector2(bar, -4), b0 + new Vector2(bar, 4), text, 2f);
            string label = nice >= 1000 ? FormattableString.Invariant($"{nice / 1000:N0} km") : FormattableString.Invariant($"{nice:0} m");
            Text(b0 + new Vector2(bar / 2 - ImGui.CalcTextSize(label).X / 2, 6), text, label);
            if (!cam.Follow)
                Text(b0 + new Vector2(bar - ImGui.CalcTextSize("free camera").X, fs + 10), Rgba(new Vector3(1f, 0.8f, 0.4f), 1), "free camera");
            if (c.Veil != null && phase.Name.StartsWith("Dust"))
                Text(origin + new Vector2(size.X - 470, size.Y - fs - 10), dim, FormattableString.Invariant(
                    $"Veil: {c.Veil.DustKg:0.#e0} kg dust, {c.Veil.SootKg:0.#e0} kg soot, optical depth {c.Veil.OpticalDepth:0.#}"));
        }

        /// <summary>An energy as TNT: "8,087,269 Mt", "6.47 Mt", "52 kt", "124 t TNT".</summary>
        static string Tnt(double mt) => mt >= 1000 ? FormattableString.Invariant($"{mt:N0} Mt") : mt >= 0.1 ? FormattableString.Invariant($"{mt:0.##} Mt") : mt >= 1e-4 ? FormattableString.Invariant($"{mt * 1000:0.#} kt")
            : mt >= 1e-6 ? FormattableString.Invariant($"{mt * 1e6:0.#} t TNT") : FormattableString.Invariant($"{mt * 1e9:0.#} kg TNT");

        static string Pa(double pa) => pa >= 1e6 ? FormattableString.Invariant($"{pa / 1e6:0.##} MPa") : FormattableString.Invariant($"{pa / 1000:0.#} kPa");

        /// <summary>A smooth, fixed pattern on the sphere for land and sea: a few sine waves along fixed directions (no random numbers per frame).</summary>
        sealed class Noise
        {
            readonly (Vec3d Dir, double Freq, double Phase, double Amp)[] _waves;

            public Noise(string name)
            {
                var rng = new Random(name.Aggregate(17, (h, ch) => h * 31 + ch));
                _waves = new (Vec3d, double, double, double)[24];
                for (int i = 0; i < _waves.Length; i++)
                {
                    var d = new Vec3d(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1).Normalized();
                    double f = 1.5 * Math.Pow(2, i / 6.0);
                    _waves[i] = (d, f, rng.NextDouble() * 2 * Math.PI, 1 / f);
                }
            }

            public double At(Vec3d up)
            {
                double v = 0;
                foreach (var w in _waves)
                    v += w.Amp * Math.Sin(w.Freq * up.Dot(w.Dir) * Math.PI + w.Phase);
                return v / 3;
            }

            /// <summary>The value below which <paramref name="share"/> of the sphere lies (Fibonacci points).</summary>
            public double Quantile(double share)
            {
                const int n = 2000;
                var values = new double[n];
                double golden = Math.PI * (3 - Math.Sqrt(5));
                for (int i = 0; i < n; i++)
                {
                    double z = 1 - 2 * (i + 0.5) / n, r = Math.Sqrt(1 - z * z);
                    values[i] = At(new Vec3d(r * Math.Cos(golden * i), r * Math.Sin(golden * i), z));
                }
                Array.Sort(values);
                return values[Math.Clamp((int)(share * n), 0, n - 1)];
            }
        }
    }
}
