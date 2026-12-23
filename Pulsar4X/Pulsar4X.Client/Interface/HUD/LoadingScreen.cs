using System;
using System.Numerics;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Covers the screen while a game is built or read: a new game, a quickstart or a save. The slow half
    /// (<see cref="IGameLifecycle"/>'s Prepare calls) runs on a worker thread while this draws an animated pulsar; when it is
    /// done the game is brought up on the UI thread (<see cref="IGameLifecycle.Activate"/>), the cover stays through the first
    /// slow frames of the new map, then fades. Clicks do not reach the menus under it while it works.
    /// </summary>
    internal static class LoadingScreen
    {
        enum Phase { Idle, Working, Revealing }

        static Phase _phase;
        static Task<PreparedGame?>? _task;
        static string _headline = "";
        static string _detail = "";
        static string _nullMessage = "";
        static Action? _onShown;
        static Action<string>? _onFailed;
        static Func<Exception, string>? _messageFor;
        static double _startedAt;
        static double _revealAt;
        static int _activatedFrame;

        const float FadeInSeconds = 0.15f;
        const float FadeOutSeconds = 0.35f;
        /// <summary>Frames after the game comes up that stay covered: the first ones build the map and are slow.</summary>
        const int CoverFrames = 4;

        /// <summary>A game is being built or read.</summary>
        internal static bool Busy => _phase == Phase.Working;

        /// <summary>
        /// Starts building a game off the UI thread under the loading screen. <paramref name="prepare"/> runs on a worker;
        /// <paramref name="onShown"/> runs on the UI thread once the game is up; <paramref name="onFailed"/> gets a player-facing
        /// line when <paramref name="prepare"/> throws (<paramref name="messageFor"/> words it, the exception's message when
        /// null) or gives null (<paramref name="nullMessage"/>). Ignored while another load is running.
        /// </summary>
        internal static void Start(string headline, string detail, Func<PreparedGame?> prepare, Action? onShown, Action<string>? onFailed,
            string nullMessage, Func<Exception, string>? messageFor = null)
        {
            if (Busy)
                return;
            _headline = headline;
            _detail = detail;
            _nullMessage = nullMessage;
            _onShown = onShown;
            _onFailed = onFailed;
            _messageFor = messageFor;
            _startedAt = ImGui.GetTime();
            _phase = Phase.Working;
            _task = Task.Run(prepare);
        }

        /// <summary>Each frame, after every window: finishes a done load, then draws the cover over everything.</summary>
        internal static void Draw(GlobalUIState state)
        {
            if (_phase == Phase.Idle)
                return;

            double now = ImGui.GetTime();
            if (_phase == Phase.Working && _task is { IsCompleted: true })
                Finish(state);
            if (_phase == Phase.Idle)
                return;

            float alpha;
            if (_phase == Phase.Working)
            {
                alpha = Math.Clamp((float)((now - _startedAt) / FadeInSeconds), 0f, 1f);
                BlockInput();
            }
            else
            {
                if (ImGui.GetFrameCount() < _activatedFrame + CoverFrames)
                    _revealAt = now;
                alpha = 1f - Math.Clamp((float)((now - _revealAt) / FadeOutSeconds), 0f, 1f);
                if (alpha <= 0f)
                {
                    _phase = Phase.Idle;
                    return;
                }
            }

            Paint(ImGui.GetForegroundDrawList(), ImGui.GetMainViewport(), (float)(now - _startedAt), alpha);
        }

        static void Finish(GlobalUIState state)
        {
            var task = _task!;
            _task = null;
            try
            {
                var prepared = task.GetAwaiter().GetResult();
                if (prepared == null || state.Lifecycle == null)
                {
                    Fail(_nullMessage);
                    return;
                }
                var activation = state.Lifecycle.Activate(prepared);
                state.ActivateGameUI(activation);
                _onShown?.Invoke();
                _activatedFrame = ImGui.GetFrameCount();
                _revealAt = ImGui.GetTime();
                _phase = Phase.Revealing;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"{_headline}: {ex}");
                Fail(_messageFor?.Invoke(ex) ?? ex.Message);
            }
        }

        static void Fail(string message)
        {
            _phase = Phase.Idle;
            _onFailed?.Invoke(message);
        }

        /// <summary>An invisible window over the whole screen, kept in front, so clicks stop here while the game builds.</summary>
        static void BlockInput()
        {
            var vp = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(vp.Pos);
            ImGui.SetNextWindowSize(vp.Size);
            ImGui.SetNextWindowFocus();
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            ImGui.Begin("##loading-screen", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove
                | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNav);
            ImGui.End();
            ImGui.PopStyleVar();
        }

        // ---- The picture ------------------------------------------------------------------------------------------------

        static uint Col(Vector4 colour, float alpha) => Kit.U32(Kit.Alpha(colour, alpha));

        static void Paint(ImDrawListPtr dl, ImGuiViewportPtr vp, float t, float a)
        {
            var min = vp.Pos;
            var size = vp.Size;
            dl.AddRectFilled(min, min + size, Col(Kit.Canvas, a));

            Stars(dl, min, size, t, a);

            var centre = min + new Vector2(size.X * 0.5f, size.Y * 0.44f);
            float scale = Math.Clamp(MathF.Min(size.X, size.Y) / 900f, 0.6f, 1.6f);
            Pulsar(dl, centre, scale, t, a);

            // The words and a sweeping bar under the picture.
            float y = centre.Y + 170f * scale;
            CentredText(dl, _headline, Kit.HeroPx, new Vector2(centre.X, y), Col(Kit.Text, a));
            y += 36f;
            if (_detail.Length > 0)
            {
                CentredText(dl, _detail, Kit.BodyPx, new Vector2(centre.X, y), Col(Kit.Muted, a));
                y += 30f;
            }
            Sweep(dl, new Vector2(centre.X, y + 6f), t, a);
        }

        /// <summary>A fixed field of stars (the same every time), each twinkling at its own pace.</summary>
        static void Stars(ImDrawListPtr dl, Vector2 min, Vector2 size, float t, float a)
        {
            uint seed = 0x9E3779B9u;
            float Next()
            {
                seed ^= seed << 13;
                seed ^= seed >> 17;
                seed ^= seed << 5;
                return (seed & 0xFFFFFF) / (float)0x1000000;
            }
            for (int i = 0; i < 160; i++)
            {
                var p = min + new Vector2(Next() * size.X, Next() * size.Y);
                float radius = 0.6f + Next() * 1.1f;
                float speed = 0.6f + Next() * 1.8f;
                float phase = Next() * MathF.Tau;
                float glow = 0.25f + 0.45f * (0.5f + 0.5f * MathF.Sin(t * speed + phase));
                dl.AddCircleFilled(p, radius, Col(i % 7 == 0 ? Kit.Accent : Kit.Text, glow * a), 6);
            }
        }

        static void Pulsar(ImDrawListPtr dl, Vector2 c, float s, float t, float a)
        {
            // Rings sent out from the star, one every 1.4 s.
            for (int k = 0; k < 3; k++)
            {
                float f = ((t / 1.4f) + k / 3f) % 1f;
                dl.AddCircle(c, (14f + f * 120f) * s, Col(Kit.Accent, (1f - f) * 0.35f * a), 64, 1.5f);
            }

            // Two beams turning about the star: cones that fade from the star out to their tips, a wide soft one under a
            // narrow bright one.
            float turn = t * 1.7f;
            for (int side = 0; side < 2; side++)
            {
                float angle = turn + side * MathF.PI;
                var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle) * 0.55f);
                Beam(dl, c, dir, 170f * s, 0.22f, Kit.Alpha(Kit.Accent, 0.22f * a));
                Beam(dl, c, dir, 140f * s, 0.07f, Kit.Alpha(new Vector4(0.75f, 0.85f, 1f, 1f), 0.45f * a));
            }

            // Orbits, tilted to ellipses; planets behind the star are drawn before it, those in front after.
            (float Radius, float Speed, float Size, Vector4 Colour, float Phase)[] planets =
            {
                (46f, 1.25f, 3.2f, Kit.Teal, 0.4f),
                (78f, 0.8f, 4.4f, Kit.Warning, 2.1f),
                (112f, 0.5f, 3.6f, Kit.Violet, 4.0f),
            };
            const float tilt = 0.36f;
            foreach (var planet in planets)
                Ellipse(dl, c, planet.Radius * s, planet.Radius * s * tilt, Col(Kit.Line, 0.9f * a));
            foreach (var planet in planets)
                Planet(dl, c, s, tilt, planet, t, a, front: false);

            // The star: a soft glow and a bright core that breathes with the pulse.
            float breathe = 0.5f + 0.5f * MathF.Sin(t * MathF.Tau / 1.4f);
            for (int k = 6; k >= 1; k--)
                dl.AddCircleFilled(c, (8f + k * 6f) * s, Col(Kit.Accent, 0.035f * a), 48);
            dl.AddCircleFilled(c, (9f + breathe * 2f) * s, Col(new Vector4(0.80f, 0.88f, 1f, 1f), a), 32);
            dl.AddCircleFilled(c, 5f * s, Col(Vector4.One, a), 24);

            foreach (var planet in planets)
                Planet(dl, c, s, tilt, planet, t, a, front: true);
        }

        /// <summary>A cone from <paramref name="c"/> along <paramref name="dir"/>, its colour fading to nothing at the far end.</summary>
        static void Beam(ImDrawListPtr dl, Vector2 c, Vector2 dir, float length, float spread, Vector4 colour)
        {
            var normal = new Vector2(-dir.Y, dir.X);
            var tip = c + dir * length;
            var uv = ImGui.GetFontTexUvWhitePixel();
            uint inner = Kit.U32(colour);
            uint outer = Kit.U32(Kit.Alpha(colour, 0f));
            dl.PrimReserve(3, 3);
            dl.PrimVtx(c, uv, inner);
            dl.PrimVtx(tip + normal * length * spread, uv, outer);
            dl.PrimVtx(tip - normal * length * spread, uv, outer);
        }

        static void Planet(ImDrawListPtr dl, Vector2 c, float s, float tilt,
            (float Radius, float Speed, float Size, Vector4 Colour, float Phase) planet, float t, float a, bool front)
        {
            float angle = t * planet.Speed + planet.Phase;
            if (MathF.Sin(angle) > 0 != front)
                return;
            // A short trail of fading dots behind it.
            for (int k = 6; k >= 1; k--)
            {
                float back = angle - k * 0.07f;
                var tp = c + new Vector2(MathF.Cos(back) * planet.Radius, MathF.Sin(back) * planet.Radius * tilt) * s;
                dl.AddCircleFilled(tp, planet.Size * s * (1f - k * 0.1f), Col(planet.Colour, (0.28f - k * 0.04f) * a), 12);
            }
            var p = c + new Vector2(MathF.Cos(angle) * planet.Radius, MathF.Sin(angle) * planet.Radius * tilt) * s;
            dl.AddCircleFilled(p, planet.Size * s, Col(planet.Colour, a), 16);
        }

        static void Ellipse(ImDrawListPtr dl, Vector2 c, float rx, float ry, uint col)
        {
            const int segments = 72;
            for (int i = 0; i < segments; i++)
            {
                float angle = i / (float)segments * MathF.Tau;
                dl.PathLineTo(c + new Vector2(MathF.Cos(angle) * rx, MathF.Sin(angle) * ry));
            }
            dl.PathStroke(col, ImDrawFlags.Closed, 1f);
        }

        /// <summary>A thin track with a bright segment easing back and forth: busy, with no claim of how far along.</summary>
        static void Sweep(ImDrawListPtr dl, Vector2 centre, float t, float a)
        {
            const float width = 240f;
            const float segment = 70f;
            var left = new Vector2(centre.X - width * 0.5f, centre.Y);
            dl.AddRectFilled(left - new Vector2(0, 1.5f), left + new Vector2(width, 1.5f), Col(Kit.Line, a), 1.5f);
            float f = 0.5f - 0.5f * MathF.Cos(t * MathF.Tau / 1.8f);
            float x = left.X + f * (width - segment);
            dl.AddRectFilled(new Vector2(x, centre.Y - 1.5f), new Vector2(x + segment, centre.Y + 1.5f), Col(Kit.Accent, a), 1.5f);
        }

        static void CentredText(ImDrawListPtr dl, string text, float px, Vector2 centreTop, uint col)
        {
            var size = Kit.Measure(text, px);
            dl.AddText(Styles.MediumFont, px, new Vector2(centreTop.X - size.X * 0.5f, centreTop.Y), col, text);
        }
    }
}
