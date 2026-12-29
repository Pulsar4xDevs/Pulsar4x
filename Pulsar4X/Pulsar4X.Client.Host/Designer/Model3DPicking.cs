using System;
using System.Numerics;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The selection a caller shares with a <see cref="Model3DView"/>: a click in the view sets <see cref="Selected"/>, and the part
    /// named there is highlighted.
    /// </summary>
    public sealed class Model3DSelection
    {
        /// <summary>The selected part's slot, or null.</summary>
        public string? Selected { get; set; }

        /// <summary>A module's name by its slot, or null for one that cannot be selected (a support, the truss).</summary>
        public Func<string, string?> NameOf { get; set; } = _ => null;
    }

    /// <summary>
    /// Tells a click from a drag of the left button: a press that moves further than <see cref="SlopPx"/> is a drag, even if it comes
    /// back to where it began.
    /// </summary>
    public sealed class Model3DClick
    {
        /// <summary>How far the pointer may wander in a click, pixels.</summary>
        public const float SlopPx = 4f;

        Vector2? _from;
        bool _dragged;

        /// <summary>The button went down at <paramref name="at"/>. <paramref name="ignore"/>: this press is no click (a double-click's second).</summary>
        public void Press(Vector2 at, bool ignore = false)
        {
            _from = at;
            _dragged = ignore;
        }

        /// <summary>The pointer is at <paramref name="at"/> while the button is held.</summary>
        public void Move(Vector2 at)
        {
            if (_from is { } from && Vector2.Distance(from, at) > SlopPx)
                _dragged = true;
        }

        /// <summary>The press is a drag whatever the pointer does: another button is held too.</summary>
        public void Cancel() => _dragged = true;

        /// <summary>The button came up at <paramref name="at"/>. True when the press was a click.</summary>
        public bool Release(Vector2 at)
        {
            Move(at);
            bool click = _from != null && !_dragged;
            _from = null;
            return click;
        }

        /// <summary>True while a press is followed.</summary>
        public bool Held => _from != null;
    }

    /// <summary>Which part of a model is under a screen point, by the triangles it is drawn as. No ImGui.</summary>
    public sealed class Model3DPicking
    {
        /// <summary>From this hull alpha on the hull hides the parts behind it; below it a click goes through.</summary>
        public const float SolidHullAlpha = 0.99f;

        ReplayModel3D? _model;
        (Vector3 Min, Vector3 Max)[] _bounds = Array.Empty<(Vector3, Vector3)>();

        static Vector3 V(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);

        /// <summary>The box around what module <paramref name="index"/> is drawn as: its figure may reach out of its own box.</summary>
        public (Vector3 Min, Vector3 Max) BoundsOf(XRayRenderer xray, ReplayModel3D model, XRayOptions opt, int index)
        {
            if (!ReferenceEquals(_model, model))
            {
                _model = model;
                _bounds = new (Vector3, Vector3)[model.Modules.Count];
                for (int i = 0; i < model.Modules.Count; i++)
                {
                    var m = model.Modules[i];
                    Vector3 min = V(m.Min), max = V(m.Max);
                    if (xray.MeshOf(model, i, opt) is { Points.Length: > 0 } mesh)
                    {
                        min = new Vector3(float.MaxValue);
                        max = new Vector3(float.MinValue);
                        foreach (var p in mesh.Points)
                        {
                            min = Vector3.Min(min, p);
                            max = Vector3.Max(max, p);
                        }
                    }
                    _bounds[i] = (min, max);
                }
            }
            return _bounds[index];
        }

        /// <summary>
        /// The slot of the nearest part that <paramref name="pickable"/> allows under <paramref name="screen"/>, or null. A see-through
        /// hull is clicked through. A solid hull, and what a cutaway leaves of it, hides the parts behind it. A see-through hull section
        /// is picked only where no other part is behind it.
        /// </summary>
        public string? PartAt(XRayCamera cam, XRayRenderer xray, ReplayModel3D model, XRayOptions opt, Vector2 screen, Func<string, bool> pickable)
        {
            var (eye, ray) = (cam.Eye, cam.RayThrough(screen));
            string? found = null, section = null;
            float nearest = float.MaxValue, nearestSection = float.MaxValue;
            for (int i = 0; i < model.Modules.Count; i++)
            {
                var m = model.Modules[i];
                if (!pickable(m.SlotId))
                    continue;
                var (min, max) = BoundsOf(xray, model, opt, i);
                if (Box(eye, ray, min, max) is not { } into || into >= nearest)
                    continue;
                float far = into;
                if (xray.MeshOf(model, i, opt) is { } mesh)
                {
                    far = float.MaxValue;
                    foreach (var (a, b, c) in mesh.Tris)
                        if (Triangle(eye, ray, mesh.Points[a], mesh.Points[b], mesh.Points[c]) is { } t && t < far)
                            far = t;
                    if (far == float.MaxValue)
                        continue;
                }
                if (opt.SectionAlpha is { } thin && thin < SolidHullAlpha && m.Category.StartsWith("HullSection", StringComparison.Ordinal))
                {
                    if (far < nearestSection)
                        (section, nearestSection) = (m.SlotId, far);
                }
                else if (far < nearest)
                    (found, nearest) = (m.SlotId, far);
            }
            if (found == null)
                (found, nearest) = (section, nearestSection);
            if (found != null && HullHides(model, opt, eye, ray, nearest))
                return null;
            return found;
        }

        /// <summary>Whether solid hull stands between the eye and a point <paramref name="far"/> along the ray.</summary>
        static bool HullHides(ReplayModel3D model, XRayOptions opt, Vector3 eye, Vector3 ray, float far)
        {
            if (opt.Cut == null && opt.HullAlpha < SolidHullAlpha)
                return false;
            for (int i = 0; i < model.Plates.Count; i++)
            {
                var p = model.Plates[i];
                if (p.Bulkhead && !opt.ShowBulkheads || opt.PlateHidden?.Invoke(i) == true)
                    continue;
                if (Triangle(eye, ray, V(model.Vertices[p.A]), V(model.Vertices[p.B]), V(model.Vertices[p.C])) is not { } t || t >= far)
                    continue;
                if (opt.Cut is { } cut && Plane.DotCoordinate(cut, eye + ray * t) > 0)
                    continue;
                return true;
            }
            return false;
        }

        /// <summary>How far along a ray a box begins (0 from inside it), or null where it misses it.</summary>
        public static float? Box(Vector3 eye, Vector3 ray, Vector3 min, Vector3 max)
        {
            float into = 0, outOf = float.MaxValue;
            for (int k = 0; k < 3; k++)
            {
                float o = eye[k], d = ray[k];
                if (MathF.Abs(d) < 1e-12f)
                {
                    if (o < min[k] || o > max[k])
                        return null;
                    continue;
                }
                float a = (min[k] - o) / d, b = (max[k] - o) / d;
                into = MathF.Max(into, MathF.Min(a, b));
                outOf = MathF.Min(outOf, MathF.Max(a, b));
                if (into > outOf)
                    return null;
            }
            return into;
        }

        /// <summary>How far along a ray a triangle is, from either side, or null where it misses it.</summary>
        public static float? Triangle(Vector3 eye, Vector3 ray, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, p = Vector3.Cross(ray, ac);
            float det = Vector3.Dot(ab, p);
            if (MathF.Abs(det) < 1e-12f)
                return null;
            var from = eye - a;
            float u = Vector3.Dot(from, p) / det;
            if (u < 0 || u > 1)
                return null;
            var q = Vector3.Cross(from, ab);
            float v = Vector3.Dot(ray, q) / det, far = Vector3.Dot(ac, q) / det;
            return v >= 0 && u + v <= 1 && far > 0 ? far : null;
        }
    }
}
