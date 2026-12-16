using System;
using System.Numerics;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// One hit of a replay as the X-ray camera sees it, in the engine model's metres: <see cref="Hit"/> numbers it through a combined
    /// replay (1 for a single record), <see cref="Min"/> to <see cref="Max"/> holds its shots' events (the model's centre when it has
    /// none), and <see cref="Direction"/> is the way its first round came in (zero when unknown).
    /// </summary>
    public readonly record struct XRayHitFocus(int Hit, Vector3 Min, Vector3 Max, Vector3 Direction)
    {
        public Vector3 Centre => (Min + Max) * 0.5f;
    }

    /// <summary>Where the X-ray model sits and how big it is (its longest size, metres); a different model rescales the camera.</summary>
    public readonly record struct XRayModelFrame(Vector3 Centre, float Size);

    /// <summary>The X-ray camera's state: what it looks at, from which angles, and how far.</summary>
    public readonly record struct XRayPose(Vector3 Target, float Yaw, float Pitch, float Distance)
    {
        public static XRayPose Of(XRayCamera c) => new(c.Target, c.Yaw, c.Pitch, c.Distance);

        public void ApplyTo(XRayCamera c)
        {
            c.Target = Target;
            c.Yaw = Yaw;
            c.Pitch = Pitch;
            c.Distance = Distance;
        }

        /// <summary><paramref name="u"/> (0..1) of the way from <paramref name="a"/> to <paramref name="b"/>: yaw the short way round, distance evenly in log.</summary>
        public static XRayPose Lerp(XRayPose a, XRayPose b, float u)
        {
            float yaw = a.Yaw + ReplayCameraMath.WrapPi(b.Yaw - a.Yaw) * u;
            float distance = MathF.Exp(MathF.Log(MathF.Max(a.Distance, 1e-3f)) * (1 - u) + MathF.Log(MathF.Max(b.Distance, 1e-3f)) * u);
            return new XRayPose(Vector3.Lerp(a.Target, b.Target, u), yaw, a.Pitch + (b.Pitch - a.Pitch) * u, distance);
        }
    }

    public static class ReplayCameraMath
    {
        /// <summary>An angle in radians brought into -pi..pi.</summary>
        public static float WrapPi(float a)
        {
            a %= 2 * MathF.PI;
            if (a > MathF.PI)
                a -= 2 * MathF.PI;
            else if (a < -MathF.PI)
                a += 2 * MathF.PI;
            return a;
        }

        /// <summary>The eased share (0..1) of a move of <paramref name="durationS"/> after <paramref name="elapsedS"/>; 1 for a cut (0 s).</summary>
        public static double Progress(double elapsedS, double durationS)
            => durationS > 0 && double.IsFinite(durationS) ? ReplayView.Ease(elapsedS / durationS) : 1;
    }

    /// <summary>
    /// The X-ray camera across the hits of a replay (and the segments of a combined replay), in the chosen
    /// <see cref="ReplayCameraMode"/>. Call <see cref="Update"/> once a drawn frame, after the player's own camera moves; it changes the
    /// camera only when the hit, the mode or the model changes, then glides there (eased) over the transition seconds.
    /// <list type="bullet">
    /// <item>Free: the camera stays. On another model (a later segment's) it keeps its angles, and its distance and offset from the
    /// model's centre scale with the model's size, so the picture is the same.</item>
    /// <item>Follow target: the camera's target moves to each new hit, keeping the player's angles, zoom and offset from the hit (a
    /// pan while a hit plays is kept for the next). Choosing the mode centres on the hit.</item>
    /// <item>Auto-frame: each new hit is framed from a quarter view (45 degrees off the ship's axis) as square to its first round's
    /// line as can be, on the side it came from, close enough to fill the view.</item>
    /// </list>
    /// Pure (no ImGui), so the screen and the video export drive it alike, each with its own instance.
    /// </summary>
    public sealed class XRayCameraDirector
    {
        /// <summary>An auto-framed hit spans at least this share of the model's size.</summary>
        public const float MinFrameShare = 0.3f;
        /// <summary>The auto-frame pitch, degrees.</summary>
        public const float FramePitchDeg = 25f;

        int? _hit;
        ReplayCameraMode? _mode;
        XRayModelFrame? _model;
        Vector3 _anchor, _offset;
        bool _adopt;
        XRayPose _from, _to;
        double _elapsed, _duration;
        bool _moving;

        /// <summary>A camera move between hits is under way.</summary>
        public bool Moving => _moving;

        /// <summary>Another replay was opened: forget the last one's hit and offset.</summary>
        public void Reset()
        {
            _hit = null;
            _mode = null;
            _model = null;
            _offset = Vector3.Zero;
            _adopt = false;
            _moving = false;
        }

        /// <summary>The player framed or reset the camera: take it as it is for the hit shown, without moving.</summary>
        public void Adopt()
        {
            _adopt = true;
            _moving = false;
        }

        /// <summary>The player moved the camera: a move under way stops where it is.</summary>
        public void UserMoved() => _moving = false;

        /// <summary>
        /// Moves <paramref name="camera"/> on by <paramref name="dt"/> real seconds of a move under way, and starts a move when the
        /// shown hit, the mode or the model changed. <paramref name="transitionS"/> 0 cuts.
        /// </summary>
        public void Update(XRayCamera camera, ReplayCameraMode mode, double transitionS, double dt, XRayHitFocus hit, XRayModelFrame model)
        {
            if (_moving)
            {
                _elapsed += Math.Max(dt, 0);
                float u = (float)ReplayCameraMath.Progress(_elapsed, _duration);
                XRayPose.Lerp(_from, _to, u).ApplyTo(camera);
                if (u >= 1)
                    _moving = false;
            }
            if (_adopt || _hit == null && mode == ReplayCameraMode.Free)
            {
                _adopt = false;
                Remember(hit, mode, model, camera.Target);
                return;
            }
            bool modelChanged = _model is { } was && (was.Centre != model.Centre || was.Size != model.Size);
            if (_hit == hit.Hit && _mode == mode && !modelChanged)
            {
                if (!_moving)
                    _offset = camera.Target - _anchor; // a pan by the player is kept for the next hit
                return;
            }

            var from = XRayPose.Of(camera);
            var at = _moving ? _to : from;
            float ratio = modelChanged && _model!.Value.Size > 0 ? model.Size / _model.Value.Size : 1;
            XRayPose to;
            switch (mode)
            {
                case ReplayCameraMode.FollowTarget:
                    var offset = _mode == ReplayCameraMode.FollowTarget ? _offset * ratio : Vector3.Zero;
                    to = at with { Target = hit.Centre + offset, Distance = at.Distance * ratio };
                    break;
                case ReplayCameraMode.AutoFrame:
                    to = Frame(hit, model, at, camera.FovDeg);
                    break;
                default:
                    to = modelChanged ? at with { Target = model.Centre + (at.Target - _model!.Value.Centre) * ratio, Distance = at.Distance * ratio } : at;
                    break;
            }
            Remember(hit, mode, model, to.Target);
            if (transitionS > 0 && double.IsFinite(transitionS) && from != to)
            {
                _from = from;
                _to = to;
                _elapsed = 0;
                _duration = transitionS;
                _moving = true;
            }
            else
            {
                to.ApplyTo(camera);
                _moving = false;
            }
        }

        void Remember(XRayHitFocus hit, ReplayCameraMode mode, XRayModelFrame model, Vector3 target)
        {
            _hit = hit.Hit;
            _mode = mode;
            _model = model;
            _anchor = hit.Centre;
            _offset = target - hit.Centre;
        }

        /// <summary>
        /// The pose that frames <paramref name="hit"/>: its centre, at <see cref="FramePitchDeg"/>, far enough that its events (at
        /// least <see cref="MinFrameShare"/> of the model) fill the view, from one of the four quarter views (yaw 45, 135, 225 or 315
        /// degrees: never straight down the ship's length nor straight at its side): the one most square to the round's line, then on
        /// the side it came from, then nearest the camera's yaw now. Without a direction the yaw stays.
        /// </summary>
        public static XRayPose Frame(XRayHitFocus hit, XRayModelFrame model, XRayPose now, float fovDeg)
        {
            float span = MathF.Max((hit.Max - hit.Min).Length(), MathF.Max(model.Size * MinFrameShare, 2f));
            float distance = span * 0.5f / MathF.Tan(Math.Clamp(fovDeg, 10f, 120f) * MathF.PI / 360f) * 1.4f;
            float yaw = now.Yaw;
            var flat = new Vector2(hit.Direction.X, hit.Direction.Y);
            if (flat.Length() > 1e-6f)
            {
                // The eye sits at (cos yaw, sin yaw) from the target.
                flat = Vector2.Normalize(flat);
                float best = float.MinValue;
                for (int q = 0; q < 4; q++)
                {
                    float candidate = (45f + 90f * q) * MathF.PI / 180f;
                    var eye = new Vector2(MathF.Cos(candidate), MathF.Sin(candidate));
                    float square = MathF.Abs(eye.X * flat.Y - eye.Y * flat.X);
                    float incoming = -Vector2.Dot(eye, flat);
                    float turn = MathF.Abs(ReplayCameraMath.WrapPi(candidate - now.Yaw));
                    float score = square + 0.25f * incoming - 0.01f * turn;
                    if (score > best)
                    {
                        best = score;
                        yaw = now.Yaw + ReplayCameraMath.WrapPi(candidate - now.Yaw);
                    }
                }
            }
            return new XRayPose(hit.Centre, yaw, FramePitchDeg * MathF.PI / 180f, distance);
        }
    }

    /// <summary>One hit of a replay as the plan canvas sees it: its number through a combined replay, and its area (ship metres) when known.</summary>
    public readonly record struct PlanHitFocus(int Hit, Rect2d? Area)
    {
        public Vec2d Centre => Area?.Center ?? Vec2d.Zero;
    }

    /// <summary>
    /// The plan (and grid) canvas's camera across the hits of a replay, as <see cref="XRayCameraDirector"/> is for the X-ray. Free leaves
    /// the canvas's own view mode alone (its zoom is relative to the whole-ship fit, so a scene of another size keeps the same
    /// picture). Follow target and Auto-frame take the view over when the hit or the mode changes: <see cref="Update"/> then returns
    /// the view to show (the window keeps it as its manual view), else null.
    /// </summary>
    public sealed class PlanCameraDirector
    {
        int? _hit;
        ReplayCameraMode? _mode;
        Vec2d _anchor, _offset;
        bool _adopt;
        ReplayView _from, _to;
        double _elapsed, _duration;
        bool _moving;

        public bool Moving => _moving;

        public void Reset()
        {
            _hit = null;
            _mode = null;
            _offset = Vec2d.Zero;
            _adopt = false;
            _moving = false;
        }

        /// <summary>The player picked a view (whole ship, impact, follow) or reset it: keep it for the hit shown.</summary>
        public void Adopt()
        {
            _adopt = true;
            _moving = false;
        }

        /// <summary>The player zoomed or panned: a move under way stops where it is.</summary>
        public void UserMoved() => _moving = false;

        /// <summary>
        /// The view to show this frame when the director has taken it over (a move under way, or a new hit in Follow target or
        /// Auto-frame), else null. <paramref name="shown"/> is the view drawn last.
        /// </summary>
        public ReplayView? Update(ReplayView shown, ReplayCanvas canvas, ReplayCameraMode mode, double transitionS, double dt, PlanHitFocus hit)
        {
            ReplayView? result = null;
            if (_moving)
            {
                _elapsed += Math.Max(dt, 0);
                double u = ReplayCameraMath.Progress(_elapsed, _duration);
                result = Lerp(_from, _to, u);
                if (u >= 1)
                    _moving = false;
            }
            var now = result ?? shown;
            if (_adopt || _hit == null && mode == ReplayCameraMode.Free)
            {
                _adopt = false;
                Remember(hit, mode, now);
                return result;
            }
            if (_hit == hit.Hit && _mode == mode)
            {
                if (!_moving)
                    _offset = new Vec2d(now.FocusX - _anchor.X, now.FocusY - _anchor.Y);
                return result;
            }

            var at = _moving ? _to : now;
            ReplayView to;
            switch (mode)
            {
                case ReplayCameraMode.FollowTarget:
                    var offset = _mode == ReplayCameraMode.FollowTarget ? _offset : Vec2d.Zero;
                    to = new ReplayView(at.Zoom, hit.Centre.X + offset.X, hit.Centre.Y + offset.Y);
                    break;
                case ReplayCameraMode.AutoFrame:
                    to = hit.Area is { } area ? ReplayView.Frame(canvas, area) : ReplayView.Whole;
                    break;
                default:
                    Remember(hit, mode, now);
                    _moving = false;
                    return result;
            }
            Remember(hit, mode, to);
            if (transitionS > 0 && double.IsFinite(transitionS) && now != to)
            {
                _from = now;
                _to = to;
                _elapsed = 0;
                _duration = transitionS;
                _moving = true;
                return now;
            }
            _moving = false;
            return to;
        }

        void Remember(PlanHitFocus hit, ReplayCameraMode mode, ReplayView view)
        {
            _hit = hit.Hit;
            _mode = mode;
            _anchor = hit.Centre;
            _offset = new Vec2d(view.FocusX - hit.Centre.X, view.FocusY - hit.Centre.Y);
        }

        /// <summary><paramref name="u"/> of the way between two views: zoom evenly in log, focus in a straight line.</summary>
        public static ReplayView Lerp(ReplayView a, ReplayView b, double u)
        {
            a = a.Sanitized();
            b = b.Sanitized();
            double zoom = Math.Exp(Math.Log(a.Zoom) * (1 - u) + Math.Log(b.Zoom) * u);
            return new ReplayView(zoom, a.FocusX + (b.FocusX - a.FocusX) * u, a.FocusY + (b.FocusY - a.FocusY) * u);
        }
    }
}
