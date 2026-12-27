using System;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>
/// The camera over a battle's ground in 3D. It circles a point on the ground, which stays on the map, and never goes under the ground.
/// X is east, Y north and Z up, in metres.
/// </summary>
public sealed class GroundCamera3D : IGroundRasterCamera
{
    public const float FovDeg = 40, NearestM = 150;
    /// <summary>Radians above the level: neither quite flat nor quite from above, where left and right would lose their meaning.</summary>
    public const float LowestPitch = 0.07f, HighestPitch = 1.52f;

    readonly GroundRelief _relief;

    /// <summary>Where the camera is from what it looks at: 0 is east of it, and minus a quarter turn south, with north up the screen.</summary>
    public float Yaw { get; private set; }
    public float Pitch { get; private set; }
    public float Distance { get; private set; }
    /// <summary>What it looks at, in metres east and north.</summary>
    public Vector2 Middle { get; private set; }
    public float FarthestM { get; }

    public Vector3 Target { get; private set; }
    public Vector3 Eye { get; private set; }
    public Vector3 Ahead { get; private set; }
    public Vector3 Right { get; private set; }
    public Vector3 Up { get; private set; }
    /// <summary>Pixels to a metre at a metre's distance.</summary>
    public float Focal { get; private set; }
    /// <summary>Nothing nearer than this is drawn.</summary>
    public float NearM { get; private set; }
    public Vector2 Size { get; private set; } = new(900, 560);

    public GroundCamera3D(GroundRelief relief)
    {
        _relief = relief;
        FarthestM = 2.5f * new Vector2(relief.LengthM, relief.WidthM).Length();
        Reset();
    }

    /// <summary>The view it opens with: the whole field, from the south and a little to one side.</summary>
    public void Reset() => Whole(-112, 33);

    /// <summary>The whole field from high up, north at the top as on the map.</summary>
    public void Overview() => Whole(-90, 62);

    /// <summary>Close over the ground at a place.</summary>
    public void LowAngle(Vector2 at) => Look(at, Yaw * 180 / MathF.PI, 11, 0.24f * _relief.LengthM);

    public void Look(Vector2 at, float yawDeg, float pitchDeg, float distanceM)
    {
        Middle = at;
        Yaw = yawDeg * MathF.PI / 180;
        Pitch = pitchDeg * MathF.PI / 180;
        Distance = distanceM;
        Settle();
    }

    void Whole(float yawDeg, float pitchDeg) => Frame(Vector2.Zero, new Vector2(_relief.LengthM, _relief.WidthM), yawDeg, pitchDeg);

    /// <summary>A part of the field, from its south-west corner to its north-east one, as near as shows all of it.</summary>
    public void Frame(Vector2 min, Vector2 max, float yawDeg, float pitchDeg)
    {
        var middle = (min + max) / 2;
        // As near as shows all four corners.
        float near = NearestM, far = FarthestM;
        for (int i = 0; i < 24; i++)
        {
            float distance = (near + far) / 2;
            Look(middle, yawDeg, pitchDeg, distance);
            bool all = true;
            for (int corner = 0; corner < 4; corner++)
                all &= Project(_relief.On(corner % 2 == 0 ? min.X : max.X, corner / 2 == 0 ? min.Y : max.Y), out var at, out _)
                    && at.X > 0.02f * Size.X && at.X < 0.98f * Size.X && at.Y > 0.02f * Size.Y && at.Y < 0.98f * Size.Y;
            if (all)
                far = distance;
            else
                near = distance;
        }
        Look(middle, yawDeg, pitchDeg, far);
    }

    public void Resize(Vector2 size)
    {
        Size = Vector2.Max(size, Vector2.One);
        Settle();
    }

    public void Orbit(Vector2 pixels)
    {
        Yaw = MathF.IEEERemainder(Yaw - pixels.X * 0.007f, 2 * MathF.PI);
        Pitch += pixels.Y * 0.007f;
        Settle();
    }

    /// <summary>The ground goes with the mouse.</summary>
    public void Pan(Vector2 pixels)
    {
        float metres = Distance / Focal;
        var away = new Vector2(-MathF.Cos(Yaw), -MathF.Sin(Yaw));
        // Seen flat, the ground is short on the screen; not so much that a small drag crosses the field.
        Middle += (new Vector2(-away.Y, away.X) * pixels.X + away * (pixels.Y / MathF.Max(0.35f, MathF.Sin(Pitch)))) * metres;
        Settle();
    }

    public void Zoom(float wheel)
    {
        Distance *= MathF.Pow(0.86f, wheel);
        Settle();
    }

    void Settle()
    {
        Pitch = Math.Clamp(Pitch, LowestPitch, HighestPitch);
        Distance = Math.Clamp(Distance, NearestM, FarthestM);
        Middle = Vector2.Clamp(Middle, Vector2.Zero, new Vector2(_relief.LengthM, _relief.WidthM));
        Focal = Size.Y / 2 / MathF.Tan(FovDeg * MathF.PI / 360);
        NearM = MathF.Max(2, 0.01f * Distance);
        Target = _relief.On(Middle.X, Middle.Y);
        var eye = Target + Distance * new Vector3(MathF.Cos(Pitch) * MathF.Cos(Yaw), MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch));
        // A hill in the way lifts it.
        eye.Z = MathF.Max(eye.Z, _relief.HeightAt(eye.X, eye.Y) + 3 * NearM + 8);
        Eye = eye;
        Ahead = Vector3.Normalize(Target - Eye);
        Right = Vector3.Normalize(Vector3.Cross(Ahead, Vector3.UnitZ));
        Up = Vector3.Cross(Right, Ahead);
    }

    /// <summary>From the ground to pixels of the picture, from its upper left. False for what is behind the camera or too near to it.</summary>
    /// <param name="depth">Metres straight ahead of the camera.</param>
    public bool Project(Vector3 p, out Vector2 at, out float depth)
    {
        var from = p - Eye;
        depth = Vector3.Dot(from, Ahead);
        if (!(depth >= NearM))
        {
            at = default;
            return false;
        }
        at = Size / 2 + new Vector2(Vector3.Dot(from, Right), -Vector3.Dot(from, Up)) * (Focal / depth);
        return true;
    }
}
