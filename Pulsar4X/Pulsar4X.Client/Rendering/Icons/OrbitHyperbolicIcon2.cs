using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client;

public class OrbitHyperbolicIcon2 : OrbitIconBase
{
    private readonly double _parentSoiRadiusM;
    private bool _hasSyncedPosition;
    internal Vector2 SyncedBodyAbsolutePos_m => _bodyAbsolutePos;
    internal int SyncedBodyIndex => _index;

    internal OrbitHyperbolicIcon2(Pulsar4X.Api.OrbitView orbit, IPosition bodyPosition,
        IPosition parentPosition, UserOrbitSettings.OrbitBodyType bodyType,
        List<List<UserOrbitSettings>> settings)
        : base(orbit, bodyPosition, parentPosition, bodyType, settings)
    {
        TrajectoryType = UserOrbitSettings.OrbitTrajectoryType.Hyperbolic;
        _parentSoiRadiusM = orbit.ParentSoiRadiusM;

        UpdateUserSettings();
        CreatePointArray();
        OnPhysicsUpdate();
    }

    protected override void CreatePointArray()
    {
        _hasSyncedPosition = false;
        double p = EllipseMath.SemiLatusRectum(SemiMaj, _eccentricity);
        double angleToSOIPoint = EllipseMath.TrueAnomalyAtRadus(_parentSoiRadiusM, p, _eccentricity);

        _points = CreatePrimitiveShapes.HyperbolicPoints(SemiMaj, _eccentricity, _loP_radians, angleToSOIPoint, _numberOfArcSegments + 1);
    }

    void SyncBodyPosition()
    {
        if (_points == null || _points.Length == 0)
            return;

        Vector3 pos = BodyPositionDB.RelativePosition;
        var apos = BodyPositionDB.AbsolutePosition;
        if (_hasSyncedPosition
            && pos.X == _bodyrelativePos.X && pos.Y == _bodyrelativePos.Y
            && apos.X == _bodyAbsolutePos.X && apos.Y == _bodyAbsolutePos.Y)
            return;

        _hasSyncedPosition = true;
        _bodyrelativePos = new Vector2() { X = pos.X, Y = pos.Y };
        _bodyAbsolutePos = new Vector2(apos.X, apos.Y);

        // Find the point on the hyperbola closest to the body so the trail starts at the body.
        int bestIndex = 0;
        double dx = pos.X - _points[0].X;
        double dy = pos.Y - _points[0].Y;
        double minDistSq = dx * dx + dy * dy;

        for (int i = 1; i < _points.Length; i++)
        {
            dx = pos.X - _points[i].X;
            dy = pos.Y - _points[i].Y;
            double distSq = dx * dx + dy * dy;
            if (distSq < minDistSq)
            {
                minDistSq = distSq;
                bestIndex = i;
            }
        }
        _index = bestIndex;
    }

    public override void OnPhysicsUpdate()
    {
        SyncBodyPosition();
        UpdateUserSettings();
    }

    public override void OnFrameUpdate(Matrix matrix, Camera camera)
    {
        SyncBodyPosition();

        //resize for zoom
        //translate to position

        var foo = camera.ViewCoordinateV2_m(WorldPosition_m); //camera position and zoom
        var trns = Matrix.IDTranslate(foo.X, foo.Y);
        var scAU = Matrix.IDScale(6.6859E-12, 6.6859E-12);
        var mtrx =  scAU * matrix * trns; //scale to au, scale for camera zoom, and move to camera position and zoom
        var spos = camera.ViewCoordinateV2_m(_bodyAbsolutePos);

        int remaining = RemainingPointCount();
        if (_drawPoints.Length != remaining + 1)
        {
            _drawPoints = new SDL.Point[remaining + 1];
            _numberOfDrawSegments = Math.Max(1, _drawPoints.Length - 1);
            _alphaChangeAmount = ((float)_userSettings.MaxAlpha - _userSettings.MinAlpha) / _numberOfDrawSegments;
        }

        _drawPoints[0] = new SDL.Point(){ X = (int)spos.X, Y = (int)spos.Y};

        bool perspective = camera.TiltRad > 0 && camera.MapPerspectiveBlend > 0;
        var origin = WorldPosition_m;
        int i2 = 1;
        if (IsRetrogradeOrbit)
        {
            for (int i = _index - 1; i >= 0 && i2 < _drawPoints.Length; i--)
            {
                _drawPoints[i2] = perspective
                    ? camera.ViewCoordinate_m(new Vector2(origin.X + _points[i].X, origin.Y + _points[i].Y))
                    : mtrx.TransformToSDL_Point(_points[i].X, _points[i].Y);
                i2++;
            }
        }
        else
        {
            for (int i = _index + 1; i < _points.Length && i2 < _drawPoints.Length; i++)
            {
                _drawPoints[i2] = perspective
                    ? camera.ViewCoordinate_m(new Vector2(origin.X + _points[i].X, origin.Y + _points[i].Y))
                    : mtrx.TransformToSDL_Point(_points[i].X, _points[i].Y);
                i2++;
            }
        }
    }

    /// <summary>
    /// Hyperbola is an open arc (SOI → periapsis → SOI). Do not wrap like an ellipse.
    /// Remaining trail is toward array start (retrograde) or array end (prograde).
    /// </summary>
    int RemainingPointCount()
    {
        if (_points == null || _points.Length == 0)
            return 0;
        if (IsRetrogradeOrbit)
            return Math.Max(0, _index);
        return Math.Max(0, _points.Length - _index - 1);
    }

    public override void UpdateUserSettings()
    {
        int remaining = RemainingPointCount();
        _drawPoints = new SDL.Point[remaining + 1];
        _numberOfDrawSegments = Math.Max(1, _drawPoints.Length - 1);
        _alphaChangeAmount = ((float)_userSettings.MaxAlpha - _userSettings.MinAlpha) / _numberOfDrawSegments;
    }

    public override void Draw(IntPtr rendererPtr, Camera camera)
    {
        //now we draw a line between each of the points in the translatedPoints[] array.
        if (_drawPoints.Length <= _numberOfDrawSegments - 1)
            return;
        float alpha = _userSettings.MaxAlpha;
        if (camera.TiltRad > 0 && camera.MapPerspectiveBlend > 0 && _points != null && _points.Length > 1)
        {
            var origin = WorldPosition_m;
            var prev = _bodyAbsolutePos;
            int step = IsRetrogradeOrbit ? -1 : 1;
            int idx = _index + step;
            int drawn = 0;
            while (idx >= 0 && idx < _points.Length && drawn < _drawPoints.Length - 1)
            {
                var next = new Vector2(origin.X + _points[idx].X, origin.Y + _points[idx].Y);
                if (camera.TryProjectSegment_m(prev, next, out var sa, out var sb))
                {
                    SDL.SetRenderDrawColor(rendererPtr, _userSettings.Red, _userSettings.Grn, _userSettings.Blu, (byte)alpha);
                    DrawPrimitive.RenderLineClipped(rendererPtr, camera, (float)sa.X, (float)sa.Y, (float)sb.X, (float)sb.Y);
                }
                prev = next;
                idx += step;
                drawn++;
                alpha -= _alphaChangeAmount;
            }
            return;
        }
        for (int i = 0; i < _drawPoints.Length - 1; i++)
        {
            SDL.SetRenderDrawColor(rendererPtr, _userSettings.Red, _userSettings.Grn, _userSettings.Blu, (byte)alpha);//we cast the alpha here to stop rounding errors creaping up.
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, _drawPoints[i].X, _drawPoints[i].Y, _drawPoints[i + 1].X, _drawPoints[i + 1].Y);
            alpha -= _alphaChangeAmount;
        }
    }
}