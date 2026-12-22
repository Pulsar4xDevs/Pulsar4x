using System;
using Pulsar4X.Api;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Draws a ship's 3D model (<see cref="ShipMapModel"/>) on the map: each corner turned by the ship's heading, seen through
    /// the camera's tilt (<see cref="MapFrames.WorldToView"/>) and scaled like the flat hull; each triangle lit flat from the
    /// star, back faces dropped, the rest sorted far to near and drawn in one <c>RenderGeometry</c>. One instance per ship
    /// icon: it keeps its vertex buffers.
    /// </summary>
    public sealed class ShipModelRenderer
    {
        /// <summary>Light on a face turned away from the star.</summary>
        public const float Ambient = 0.22f;
        /// <summary>Light from the camera's side, so the face toward the viewer is never black.</summary>
        public const float ViewFill = 0.16f;
        /// <summary>How far the hull's armour colour leans toward the owner's tint.</summary>
        public const float TintShare = 0.3f;

        SDL.Vertex[] _vertices = Array.Empty<SDL.Vertex>();
        int[] _indices = Array.Empty<int>();
        float[] _depth = Array.Empty<float>();
        int[] _order = Array.Empty<int>();
        float[] _sx = Array.Empty<float>(), _sy = Array.Empty<float>(), _sz = Array.Empty<float>();
        int _count;

        /// <summary>Triangles the last <see cref="Build"/> kept (facing the camera).</summary>
        public int TriangleCount => _count;

        /// <summary>The last build's vertices (3 per kept triangle, far to near), for tests.</summary>
        public ReadOnlySpan<SDL.Vertex> Vertices => _vertices.AsSpan(0, _count * 3);

        /// <summary>
        /// Works out the screen triangles of <paramref name="mesh"/> for a ship at (<paramref name="cx"/>, <paramref name="cy"/>)
        /// on screen, nose at <paramref name="heading"/> (radians from world +X), <paramref name="ppm"/> pixels per metre,
        /// under a camera tilt <paramref name="viewTilt"/>, lit from the world direction (<paramref name="lx"/>, <paramref name="ly"/>)
        /// (0, 0: lit from above). Hull triangles take <paramref name="hull"/> leaned toward <paramref name="tint"/>; parts their
        /// <see cref="ExternalPartColours"/>; the bay doors (<see cref="ShipMapModel.DoorClosed"/>, <see cref="ShipMapModel.DoorOpen"/>) the
        /// hull's colour, closed unless <paramref name="doorsOpen"/>. Engine plume triangles (<see cref="EnginePlume"/>) are self-lit, their alpha scaled by
        /// <paramref name="plumeGlow"/> (1 for a missile; a ship's by its thrust, <see cref="EnginePlume.Glow"/>). A ship's vacuum plume
        /// shimmers with <paramref name="plumeTimeSeconds"/> (wall time) and takes the tint of its <paramref name="propellant"/>
        /// (<see cref="EnginePlume.VacuumColour"/>). <paramref name="with"/>, when given, is drawn with it in the same ship frame and
        /// sorted in with it (the cargo shuttles out this frame), as if the two were one mesh, so the cached model is not copied.
        /// </summary>
        public void Build(Mesh3D mesh, double heading, double ppm, double cx, double cy, double viewTilt, double lx, double ly,
            (byte r, byte g, byte b) hull, (byte r, byte g, byte b) tint, float alpha, float plumeGlow = 1f, bool doorsOpen = false,
            double plumeTimeSeconds = 0, EnginePlume.Propellant propellant = EnginePlume.Propellant.Default, Mesh3D? with = null)
        {
            int ownCorners = mesh.Points.Length / 3, ownTris = mesh.TriangleCount;
            int corners = ownCorners + (with?.Points.Length ?? 0) / 3, tris = ownTris + (with?.TriangleCount ?? 0);
            if (_sx.Length < corners)
            {
                _sx = new float[corners];
                _sy = new float[corners];
                _sz = new float[corners];
            }
            if (_depth.Length < tris)
            {
                _depth = new float[tris];
                _order = new int[tris];
                _vertices = new SDL.Vertex[tris * 3];
                _indices = new int[tris * 3];
                for (int i = 0; i < _indices.Length; i++)
                    _indices[i] = i;
            }

            double ch = Math.Cos(heading), sh = Math.Sin(heading);
            double ct = Math.Cos(viewTilt), st = Math.Sin(viewTilt);
            for (int i = 0; i < corners; i++)
            {
                var p = i < ownCorners ? mesh.Points : with!.Points;
                int at = i < ownCorners ? i : i - ownCorners;
                double x = p[3 * at], y = p[3 * at + 1], z = p[3 * at + 2];
                double wx = x * ch - y * sh, wy = x * sh + y * ch;
                // MapFrames.WorldToView, with the tilt's cos and sin worked out once.
                _sx[i] = (float)(cx + wx * ppm);
                _sy[i] = (float)(cy - (wy * ct + z * st) * ppm);
                _sz[i] = (float)(-wy * st + z * ct);
            }

            // The light in the world, then as a view-independent dot with world normals.
            double lz = 0;
            if (lx == 0 && ly == 0)
                lz = 1;
            // The camera's direction in the world (toward the viewer): view +Z.
            var (ex, ey, ez) = MapFrames.ViewToWorld(0, 0, 1, viewTilt);

            float hr = (hull.r + (tint.r - hull.r) * TintShare) / 255f;
            float hg = (hull.g + (tint.g - hull.g) * TintShare) / 255f;
            float hb = (hull.b + (tint.b - hull.b) * TintShare) / 255f;

            _count = 0;
            for (int k = 0; k < tris; k++)
            {
                // Shuttlebay rework 1219: the bay doors closed, or open while the ship's shuttles fly (doorsOpen).
                if (!ShipMapModel.Shown(PartOf(k), doorsOpen))
                    continue;
                var (a, b, c) = CornersOf(k);
                // Kept when its corners run clockwise on screen (counter-clockwise seen from outside, with screen Y down).
                float cross = (_sx[b] - _sx[a]) * (_sy[c] - _sy[a]) - (_sy[b] - _sy[a]) * (_sx[c] - _sx[a]);
                if (cross >= 0)
                    continue;
                _depth[_count] = _sz[a] + _sz[b] + _sz[c];
                _order[_count] = k;
                _count++;
            }
            Array.Sort(_depth, _order, 0, _count);

            for (int j = 0; j < _count; j++)
            {
                int k = _order[j];
                var n = k < ownTris ? mesh.Normals : with!.Normals;
                int nk = k < ownTris ? k : k - ownTris;
                double nx = n[3 * nk], ny = n[3 * nk + 1], nz = n[3 * nk + 2];
                var (c0, c1, c2) = CornersOf(k);
                double wnx = nx * ch - ny * sh, wny = nx * sh + ny * ch;
                double lit = Math.Max(0, wnx * lx + wny * ly + nz * lz);
                double toEye = Math.Max(0, wnx * ex + wny * ey + nz * ez);
                float shade = (float)(Ambient + (1 - Ambient - ViewFill) * lit + ViewFill * toEye);
                float r, g, bl;
                byte part = PartOf(k);
                if (DropPodCapsule.IsGlow(part))
                {
                    // Prefab drop pods exit 1219: a drop pod's reentry glow or retro plume, self-lit and see-through.
                    var (gr, gg, gb, ga) = DropPodCapsule.GlowColour(part);
                    var glow = new SDL.FColor { R = gr, G = gg, B = gb, A = alpha * ga };
                    for (int v = 0; v < 3; v++)
                    {
                        int corner = v == 0 ? c0 : v == 1 ? c1 : c2;
                        _vertices[3 * j + v] = new SDL.Vertex { Position = new SDL.FPoint { X = _sx[corner], Y = _sy[corner] }, Color = glow };
                    }
                    continue;
                }
                if (EnginePlume.IsVacuumBand(part))
                {
                    // A ship's vacuum plume: white-hot core, luminous plume, faint veil, each band faded and shimmering on its own.
                    var (vr, vg, vb, va) = EnginePlume.VacuumColour(part, plumeGlow, plumeTimeSeconds, propellant);
                    var gas = new SDL.FColor { R = vr, G = vg, B = vb, A = alpha * va };
                    for (int v = 0; v < 3; v++)
                    {
                        int corner = v == 0 ? c0 : v == 1 ? c1 : c2;
                        _vertices[3 * j + v] = new SDL.Vertex { Position = new SDL.FPoint { X = _sx[corner], Y = _sy[corner] }, Color = gas };
                    }
                    continue;
                }
                if (EnginePlume.IsPlume(part) || part == CargoShuttle.Glow)
                {
                    // Exhaust: self-lit, see-through, as bright as the thrust (a shuttle's glow always full).
                    var hot = part == CargoShuttle.Glow
                        ? new SDL.FColor { R = 0.75f, G = 0.9f, B = 1f, A = alpha * 0.9f }
                        : part == EnginePlume.PlumeCore
                        ? new SDL.FColor { R = 1f, G = 0.93f, B = 0.72f, A = alpha * 0.9f * plumeGlow }
                        : new SDL.FColor { R = 1f, G = 0.55f, B = 0.18f, A = alpha * 0.6f * plumeGlow };
                    for (int v = 0; v < 3; v++)
                    {
                        int corner = v == 0 ? c0 : v == 1 ? c1 : c2;
                        _vertices[3 * j + v] = new SDL.Vertex { Position = new SDL.FPoint { X = _sx[corner], Y = _sy[corner] }, Color = hot };
                    }
                    continue;
                }
                if (ShipMapModel.IsArmour(part))
                    (r, g, bl) = (hr, hg, hb);
                else if (CargoShuttle.IsShuttle(part))
                    (r, g, bl) = CargoShuttle.Colour(part);
                else if (RefuelHose.IsRefuel(part))
                    (r, g, bl) = RefuelHose.Colour(part);
                else if (DropPodCapsule.IsPod(part))
                    (r, g, bl) = DropPodCapsule.Colour(part);
                else
                {
                    var fill = ExternalPartColours.Fill((ExternalPartKind)part);
                    (r, g, bl) = (fill.r / 255f, fill.g / 255f, fill.b / 255f);
                }
                var colour = new SDL.FColor { R = r * shade, G = g * shade, B = bl * shade, A = alpha };
                for (int v = 0; v < 3; v++)
                {
                    int corner = v == 0 ? c0 : v == 1 ? c1 : c2;
                    _vertices[3 * j + v] = new SDL.Vertex
                    {
                        Position = new SDL.FPoint { X = _sx[corner], Y = _sy[corner] },
                        Color = colour,
                    };
                }
            }

            // Triangle k of the two meshes as one: the model's first, then the second's, its corners after the model's.
            byte PartOf(int k) => k < ownTris ? mesh.Parts[k] : with!.Parts[k - ownTris];
            (int, int, int) CornersOf(int k)
            {
                if (k < ownTris)
                    return (mesh.Triangles[3 * k], mesh.Triangles[3 * k + 1], mesh.Triangles[3 * k + 2]);
                var wt = with!.Triangles;
                int w = k - ownTris;
                return (wt[3 * w] + ownCorners, wt[3 * w + 1] + ownCorners, wt[3 * w + 2] + ownCorners);
            }
        }

        /// <summary>Draws the last <see cref="Build"/>.</summary>
        public void Draw(IntPtr renderer)
        {
            if (_count > 0)
                SDL.RenderGeometry(renderer, IntPtr.Zero, _vertices, _count * 3, _indices, _count * 3);
        }
    }
}
