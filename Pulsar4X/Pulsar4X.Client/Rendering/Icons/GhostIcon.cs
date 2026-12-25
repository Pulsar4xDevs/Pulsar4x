using System;
using Pulsar4X.Api;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client;

/// <summary>
/// A ship our sensors have lost, where it is predicted to be: a small faded ring of dashes, the same size at every zoom, in
/// the colour of whose ship it was. It has no hull: we do not see one.
/// </summary>
public class GhostIcon : Icon
{
    const int Dashes = 6;
    const int PointsPerDash = 4;
    const float RadiusPx = 9;
    internal const byte Alpha = 130;

    public GhostIcon(IPosition position, SDL.Color colour) : base(position)
    {
        for (int dash = 0; dash < Dashes; dash++)
        {
            var points = new Vector2[PointsPerDash];
            for (int i = 0; i < PointsPerDash; i++)
            {
                // Each dash fills 60 % of its share of the ring.
                double angle = 2 * Math.PI * (dash + 0.6 * i / (PointsPerDash - 1)) / Dashes;
                points[i] = new Vector2 { X = RadiusPx * Math.Cos(angle), Y = RadiusPx * Math.Sin(angle) };
            }
            Shapes.Add(new Shape { Points = points, Color = colour });
        }
    }
}

/// <summary>
/// The course a ghost is predicted on, in faded dashes: all of an ellipse, or the way it should have come since it was last seen.
/// </summary>
public class GhostTrackIcon : Icon
{
    const int RingPoints = 128;
    const int TrailPoints = 32;

    readonly IPosition? _parent;
    readonly OrbitView? _orbit;
    readonly LinearMotionView? _line;
    readonly DateTime _lastSeen;
    readonly Func<DateTime?> _now;
    readonly SDL.Color _colour;
    /// <summary>The ellipse round the parent, metres; null for a trail, which grows.</summary>
    readonly Vector3[]? _ring;

    /// <param name="parent">What the course is relative to; null when it is absolute.</param>
    public GhostTrackIcon(IPosition position, IPosition? parent, OrbitView? orbit, LinearMotionView? line, DateTime lastSeen,
        Func<DateTime?> now, SDL.Color colour) : base(position)
    {
        _parent = parent;
        _orbit = orbit;
        _line = line;
        _lastSeen = lastSeen;
        _now = now;
        _colour = colour;
        if (orbit is { Eccentricity: < 1 })
            _ring = Ring(orbit);
    }

    /// <summary>Points round an ellipse, evenly spread in eccentric anomaly.</summary>
    internal static Vector3[] Ring(OrbitView orbit)
    {
        var points = new Vector3[RingPoints + 1];
        for (int i = 0; i <= RingPoints; i++)
        {
            double e = 2 * Math.PI * i / RingPoints;
            double mean = e - orbit.Eccentricity * Math.Sin(e);
            points[i] = orbit.RelativePositionM(orbit.Epoch.AddSeconds((mean - orbit.MeanAnomalyAtEpochRad) / orbit.MeanMotionRadPerSec));
        }
        return points;
    }

    public override void OnFrameUpdate(Matrix matrix, Camera camera)
    {
    }

    public override void Draw(IntPtr rendererPtr, Camera camera)
    {
        var points = _ring;
        if (points == null)
        {
            if (_now() is not { } now || now <= _lastSeen)
                return;
            points = new Vector3[TrailPoints + 1];
            for (int i = 0; i <= TrailPoints; i++)
            {
                var at = _lastSeen.AddSeconds((now - _lastSeen).TotalSeconds * i / TrailPoints);
                points[i] = _orbit?.RelativePositionM(at) ?? _line!.RelativePositionM(at);
            }
        }

        var origin = _parent?.AbsolutePosition ?? Vector3.Zero;
        SDL.SetRenderDrawColor(rendererPtr, _colour.R, _colour.G, _colour.B, _colour.A);
        PolylineBatch.Begin(rendererPtr, camera);
        for (int i = 0; i + 1 < points.Length; i += 2)
            if (camera.TryProjectSegment_m((Vector2)(origin + points[i]), (Vector2)(origin + points[i + 1]), out var a, out var b))
                PolylineBatch.Add(a.X, a.Y, b.X, b.Y);
        PolylineBatch.Flush();
    }
}
