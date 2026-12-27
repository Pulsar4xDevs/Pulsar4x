using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>
/// A camera round one model by itself, far enough off to see all of it. Its zoom and its shift are shares of that distance, so the model stays
/// in the picture when it grows.
/// </summary>
internal sealed class GroundModelCamera : IGroundRasterCamera
{
    const float FovDeg = 24;

    GroundModel3D? _model;
    Vector2 _size = Vector2.One;
    float _openYaw, _openPitch, _yaw, _pitch, _zoom = 1, _whole = 1;
    Vector3 _middle, _shift;

    public Vector3 Eye { get; private set; }
    public Vector3 Ahead { get; private set; }
    public Vector3 Right { get; private set; }
    public Vector3 Up { get; private set; }
    public float Focal { get; private set; }
    public float NearM { get; private set; }
    public float Distance { get; private set; }
    /// <summary>Another number whenever anything of it has changed.</summary>
    public int Version { get; private set; }

    /// <summary>The whole model from this angle, which is the one to go back to.</summary>
    public void Open(float yawDeg, float pitchDeg)
    {
        (_openYaw, _openPitch) = (yawDeg * MathF.PI / 180, pitchDeg * MathF.PI / 180);
        (_yaw, _pitch, _zoom, _shift) = (_openYaw, _openPitch, 1, Vector3.Zero);
        Fit();
    }

    /// <summary>What it looks at, and the size of the picture in pixels.</summary>
    public void Look(GroundModel3D model, Vector2 size)
    {
        if (model == _model && size == _size)
            return;
        (_model, _size) = (model, size);
        Fit();
    }

    public void Orbit(Vector2 pixels)
    {
        _yaw -= pixels.X * 0.008f;
        _pitch = Math.Clamp(_pitch + pixels.Y * 0.008f, -1.5f, 1.5f);
        Settle();
    }

    /// <summary>The model goes with the mouse.</summary>
    public void Pan(Vector2 pixels)
    {
        _shift += (Up * pixels.Y - Right * pixels.X) * (_zoom / Focal);
        _shift = Vector3.Clamp(_shift, new Vector3(-0.6f), new Vector3(0.6f));
        Settle();
    }

    public void Zoom(float wheel)
    {
        _zoom = Math.Clamp(_zoom * MathF.Pow(0.88f, wheel), 0.1f, 3);
        Settle();
    }

    static (Vector3 ToEye, Vector3 Right, Vector3 Up) Ways(float yaw, float pitch)
    {
        var toEye = new Vector3(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch));
        var right = Vector3.Normalize(Vector3.Cross(-toEye, Vector3.UnitZ));
        return (toEye, right, Vector3.Cross(right, -toEye));
    }

    /// <summary>How far off shows all of it from the opening angle, whatever the angle is now: it does not come and go while it is turned.</summary>
    void Fit()
    {
        if (_model == null)
            return;
        var (toEye, right, up) = Ways(_openYaw, _openPitch);
        var seen = new List<Vector3>(3 * _model.Faces.Count);
        foreach (var face in _model.Faces)
            foreach (var p in new[] { face.A, face.B, face.C })
                seen.Add(new Vector3(Vector3.Dot(p, right), Vector3.Dot(p, up), Vector3.Dot(p, toEye)));
        var middle = (seen.Aggregate(Vector3.Min) + seen.Aggregate(Vector3.Max)) / 2;
        _middle = right * middle.X + up * middle.Y + toEye * middle.Z;
        float high = 0.9f * MathF.Tan(FovDeg * MathF.PI / 360), wide = high * _size.X / _size.Y;
        _whole = seen.Max(p => MathF.Max(MathF.Abs(p.X - middle.X) / wide, MathF.Abs(p.Y - middle.Y) / high) + p.Z - middle.Z);
        Settle();
    }

    void Settle()
    {
        (var toEye, Right, Up) = Ways(_yaw, _pitch);
        Ahead = -toEye;
        Distance = _whole * _zoom;
        Eye = _middle + _shift * _whole + toEye * Distance;
        Focal = _size.Y / 2 / MathF.Tan(FovDeg * MathF.PI / 360);
        NearM = 0.02f * Distance;
        Version++;
    }
}
