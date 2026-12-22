using System;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client;

/// <summary>
/// A doom asteroid's debris cloud on the map: a faint circle as wide as the cloud is now (it grows from the split), never
/// smaller than a few pixels. Reddish when much of it meets the target, grey otherwise.
/// </summary>
public class DebrisCloudIcon : Icon
{
    const int Segments = 48;
    const float MinRadiusPx = 6;
    readonly Func<double> _radiusM;
    readonly SDL.Color _colour;

    public DebrisCloudIcon(IPosition position, Func<double> radiusM, double targetShare) : base(position)
    {
        _radiusM = radiusM;
        _colour = targetShare >= 0.01
            ? new SDL.Color { R = 220, G = 120, B = 90, A = 150 }
            : new SDL.Color { R = 150, G = 150, B = 150, A = 120 };
        OnPhysicsUpdate();
    }

    public override void OnFrameUpdate(Matrix matrix, Camera camera)
    {
        var pos = camera.ViewCoordinateV2_m(WorldPosition_m);
        ViewScreenPos = new SDL.Point { X = Camera.SaturateToInt(pos.X), Y = Camera.SaturateToInt(pos.Y) };

        float radius = Math.Max(MinRadiusPx, camera.ViewDistanceAt(Distance.MToAU(_radiusM()), WorldPosition_m));
        var points = new Vector2[Segments + 1];
        for (int i = 0; i <= Segments; i++)
        {
            double a = 2 * Math.PI * i / Segments;
            points[i] = new Vector2 { X = pos.X + radius * Math.Cos(a), Y = pos.Y + radius * Math.Sin(a) };
        }
        DrawShapes = new[] { new Shape { Points = points, Color = _colour } };
    }
}
