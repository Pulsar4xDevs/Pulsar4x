using System;
using System.Collections.Generic;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The armies on the planets of the system map: each at its place, turned with the ground as the colonies are, the way it has left to go
    /// along the curve of the globe, and at its end what it is about there (<see cref="ArmyMarks"/>). What is on the far side is left out. It is
    /// drawn over the map and under the windows, from the size on that a planet is drawn as a globe with its colonies, and fades where
    /// planetary traffic does, near building scale. UI thread only, inside an ImGui frame.
    /// </summary>
    internal sealed class ArmyGlobeLayer
    {
        readonly ArmyMarks _marks = new();
        readonly List<Vector3> _way = new();

        /// <summary>How strongly armies are drawn on a planet that is so big on the screen, 0 to 1.</summary>
        public static double Visibility(double radiusPx) => radiusPx >= MapLod.BodySphereMinPx ? PlanetaryTraffic.Visibility(radiusPx) : 0;

        /// <summary>Draws the armies of one planet.</summary>
        /// <param name="hidden">Whether a point on the screen is behind another planet.</param>
        /// <returns>The army the pointer is over, or null.</returns>
        public ArmyTrack? Draw(ImDrawListPtr dl, PlanetFrame frame, int bodyId, IReadOnlyList<ArmyTrack> armies, DateTime now, System.Numerics.Vector2? pointer, Func<Vector2, bool>? hidden = null)
        {
            float alpha = (float)Visibility(frame.RadiusPx);
            if (alpha <= 0)
                return null;
            Vector3 View(Vector3 ground)
            {
                var (x, y, z) = frame.Axes.ToView(ground.X, ground.Y, ground.Z);
                return new Vector3(x, y, z);
            }
            System.Numerics.Vector2 Screen(Vector3 view)
            {
                var at = frame.ToScreen(view);
                return new System.Numerics.Vector2((float)at.X, (float)at.Y);
            }
            // Over the horizon: the near half, or on a colony's ground in perspective, from the eye there (PlanetFrame.InSight).
            bool Seen(Vector3 view) => frame.InSight(view) && hidden?.Invoke(frame.ToScreen(view)) != true;

            _marks.Clear();
            for (int i = 0; i < armies.Count; i++)
            {
                var track = armies[i];
                if (track.Army.BodyId != bodyId)
                    continue;
                track.WayFrom(now, _way);
                for (int k = 1; k < _way.Count; k++)
                {
                    Vector3 from = View(_way[k - 1]), to = View(_way[k]), end = to;
                    if (hidden != null && (!Seen(from) && SurfaceLines.OnNearSide(from) || !Seen(to) && SurfaceLines.OnNearSide(to)) || !SurfaceLines.CutAtLimb(ref from, ref to))
                    {
                        _marks.EndLine(dl, track, alpha);
                        continue;
                    }
                    if (!_marks.LineBegun)
                        _marks.LineTo(Screen(from));
                    _marks.LineTo(Screen(to));
                    if (to != end)
                        _marks.EndLine(dl, track, alpha);
                }
                _marks.EndLine(dl, track, alpha);
                var here = View(_way[0]);
                if (Seen(here))
                    _marks.AddArmy(track, Screen(here));
                if (track.Goes && View(track.Goal) is var goal && Seen(goal))
                    _marks.AddGoal(track, Screen(goal));
            }
            return _marks.Draw(dl, alpha, pointer);
        }
    }
}
