using System;
using System.Collections.Generic;
using System.Numerics;
using Pulsar4X.Api;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Draws a ship's 3D model (<see cref="ShipMapModel"/>) on the map: each corner turned by the ship's heading, seen through
    /// the camera's tilt (<see cref="MapFrames.WorldToView"/>) and scaled like the flat hull; each triangle lit flat from the
    /// star, back faces dropped, the rest sorted far to near and drawn in one <c>RenderGeometry</c> with the ship texture atlas
    /// (<see cref="ShipTextureAtlas"/>), whose texture multiplies the lit colour. A ship with a <see cref="ShipSkin"/> has each
    /// triangle's textured pieces, then its faction's paint and its damage marks on it, in that triangle's place in the order. One
    /// instance per ship icon: it keeps its vertex buffers.
    /// </summary>
    public sealed class ShipModelRenderer
    {
        /// <summary>Light on a face turned away from the star.</summary>
        public const float Ambient = 0.22f;
        /// <summary>Light from the camera's side, so the face toward the viewer is never black.</summary>
        public const float ViewFill = 0.16f;
        /// <summary>How far the hull's armour colour leans toward the owner's tint.</summary>
        public const float TintShare = 0.3f;

        // The parts that light themselves.
        static readonly bool[] Glows = GlowsOf();
        static bool[] GlowsOf()
        {
            var glows = new bool[256];
            for (int i = 0; i < glows.Length; i++)
            {
                byte part = (byte)i;
                glows[i] = DropPodCapsule.IsGlow(part) || EnginePlume.IsPlume(part) || part == CargoShuttle.Glow;
            }
            return glows;
        }

        SDL.Vertex[] _vertices = Array.Empty<SDL.Vertex>();
        int[] _indices = Array.Empty<int>();
        float[] _depth = Array.Empty<float>();
        int[] _order = Array.Empty<int>();
        float[] _sx = Array.Empty<float>(), _sy = Array.Empty<float>(), _sz = Array.Empty<float>();
        int _count;
        // Where the damage marks are among the triangles: they are nothing but texture, so without one they are left out.
        readonly List<int> _marks = new();
        double _texelPpm;

        // What the last build was made of: a ship that stands still on screen keeps its triangles.
        readonly record struct BuildKey(Mesh3D Mesh, double Heading, double Ppm, double Cx, double Cy, double Tilt, double Lx, double Ly,
            (byte, byte, byte) Hull, (byte, byte, byte) Tint, float Alpha, float PlumeGlow, bool DoorsOpen, EnginePlume.Propellant Propellant,
            Mesh3D? With, ShipSkin? Skin, ShipLivery? Livery, ShipDamage? Damage, double Roll);
        BuildKey? _built;
        double _builtPlumeTime;
        bool _shimmers;

        /// <summary>Triangles the last <see cref="Build"/> made: those facing the camera, a skinned one as its pieces, paint and marks.</summary>
        public int TriangleCount => _count;

        /// <summary>The last build's vertices (3 per kept triangle, far to near), for tests.</summary>
        public ReadOnlySpan<SDL.Vertex> Vertices => _vertices.AsSpan(0, _count * 3);

        /// <summary>
        /// Works out the screen triangles of <paramref name="mesh"/> for a ship at (<paramref name="cx"/>, <paramref name="cy"/>)
        /// on screen, nose at <paramref name="heading"/> (radians from world +X), <paramref name="ppm"/> pixels per metre,
        /// under a camera tilt <paramref name="viewTilt"/>, lit from the world direction (<paramref name="lx"/>, <paramref name="ly"/>)
        /// (0, 0: lit from above). Hull triangles take <paramref name="hull"/> leaned toward <paramref name="tint"/>, or the <paramref name="livery"/>'s own hull colour as it is, as do the bare tanks and cargo bays of a ship with no armour; other parts their
        /// <see cref="ExternalPartColours"/>; a triangle with a colour of its own (<see cref="Mesh3D.Colours"/>) that colour, but for a
        /// <see cref="MeshColour.Body"/> face of a part that is not an engine or a solar array, which takes the hull's colour (or its
        /// <see cref="MeshColour.Dark"/> or <see cref="MeshColour.Pale"/> shade); the bay doors (<see cref="ShipMapModel.DoorClosed"/>, <see cref="ShipMapModel.DoorOpen"/>) the
        /// hull's colour, closed unless <paramref name="doorsOpen"/>. Engine plume triangles (<see cref="EnginePlume"/>) are self-lit, their alpha scaled by
        /// <paramref name="plumeGlow"/> (1 for a missile; a ship's by its thrust, <see cref="EnginePlume.Glow"/>). A ship's vacuum plume
        /// shimmers with <paramref name="plumeTimeSeconds"/> (wall time) and takes the tint of its <paramref name="propellant"/>
        /// (<see cref="EnginePlume.VacuumColour"/>). <paramref name="with"/>, when given, is drawn with it in the same ship frame and
        /// sorted in with it (the cargo shuttles out this frame), as if the two were one mesh, so the cached model is not copied.
        /// <paramref name="skin"/> is the skin of <paramref name="mesh"/>, or of the mesh it was made from by adding triangles at the end
        /// (its plumes); on it go <paramref name="livery"/> and <paramref name="damage"/>. With no skin the triangles are drawn whole.
        /// <paramref name="roll"/> is the view's (<see cref="Camera.Roll"/>).
        /// </summary>
        public void Build(Mesh3D mesh, double heading, double ppm, double cx, double cy, double viewTilt, double lx, double ly,
            (byte r, byte g, byte b) hull, (byte r, byte g, byte b) tint, float alpha, float plumeGlow = 1f, bool doorsOpen = false,
            double plumeTimeSeconds = 0, EnginePlume.Propellant propellant = EnginePlume.Propellant.Default, Mesh3D? with = null,
            ShipSkin? skin = null, ShipLivery? livery = null, ShipDamage? damage = null, double roll = 0)
        {
            var key = new BuildKey(mesh, heading, ppm, cx, cy, viewTilt, lx, ly, hull, tint, alpha, plumeGlow, doorsOpen, propellant, with, skin, livery, damage, roll);
            if (_built == key && (!_shimmers || _builtPlumeTime == plumeTimeSeconds))
                return;
            // Only a skinned ship's model, which is never changed once made.
            _built = skin != null && with == null ? key : null;
            _builtPlumeTime = plumeTimeSeconds;
            _shimmers = false;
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
            }

            double ch = Math.Cos(heading), sh = Math.Sin(heading);
            double ct = Math.Cos(viewTilt), st = Math.Sin(viewTilt);
            double cr = Math.Cos(roll), sr = Math.Sin(roll);
            for (int i = 0; i < corners; i++)
            {
                var p = i < ownCorners ? mesh.Points : with!.Points;
                int at = i < ownCorners ? i : i - ownCorners;
                double x = p[3 * at], y = p[3 * at + 1], z = p[3 * at + 2];
                double wx = x * ch - y * sh, wy = x * sh + y * ch;
                // MapFrames.WorldToView, with the tilt's and the roll's cos and sin worked out once.
                double vy = wy * ct + z * st;
                _sx[i] = (float)(cx + (wx * cr - vy * sr) * ppm);
                _sy[i] = (float)(cy - (wx * sr + vy * cr) * ppm);
                _sz[i] = (float)(-wy * st + z * ct);
            }

            // The light in the world, then as a view-independent dot with world normals.
            double lz = 0;
            if (lx == 0 && ly == 0)
                lz = 1;
            // The camera's direction in the world (toward the viewer): view +Z.
            var (ex, ey, ez) = MapFrames.ViewToWorld(0, 0, 1, viewTilt);
            // Blinn-Phong half-vector between the star and the viewer, for livery specular sheen.
            double hx = lx + ex, hy = ly + ey, hz = lz + ez;
            double hLen = Math.Sqrt(hx * hx + hy * hy + hz * hz);
            if (hLen > 1e-6) { hx /= hLen; hy /= hLen; hz /= hLen; }

            // A hull colour its owner chose is shown as chosen, with no lean toward the tint.
            float lean = livery?.Primary == null ? TintShare : 0;
            hull = livery?.Primary ?? hull;
            float hr = (hull.r + (tint.r - hull.r) * lean) / 255f;
            float hg = (hull.g + (tint.g - hull.g) * lean) / 255f;
            float hb = (hull.b + (tint.b - hull.b) * lean) / 255f;
            float primarySpec = livery?.PrimarySpecular ?? 0f;
            // The darker and paler shades of the hull's colour, as the designer shades a part's category colour (ShipPartFigures.Colour).
            float dr = hr + (0.10f - hr) * 0.48f, dg = hg + (0.11f - hg) * 0.48f, db = hb + (0.13f - hb) * 0.48f;
            float pr = hr + (0.93f - hr) * 0.5f, pg = hg + (0.93f - hg) * 0.5f, pb = hb + (0.93f - hb) * 0.5f;

            int kept = 0;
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
                // A part's skin that detail stands on goes by its farthest corner, so the detail on it is drawn after it (MeshColour.Backed).
                uint face = k < ownTris ? mesh.Colours?[k] ?? 0 : with!.Colours?[k - ownTris] ?? 0;
                _depth[kept] = MeshColour.IsBacked(face) ? 3 * Math.Min(_sz[a], Math.Min(_sz[b], _sz[c])) : _sz[a] + _sz[b] + _sz[c];
                _order[kept] = k;
                kept++;
            }
            Array.Sort(_depth, _order, 0, kept);

            var paint = skin != null && livery != null ? skin.Livery(livery) : null;
            var marks = skin != null && damage != null ? skin.Damage(damage) : null;
            // A battered ship's outside parts are sooted over too, all alike.
            float soot = skin != null && damage is { Any: true } ? 1 - 0.3f * (float)damage.Severity(skin.Length) : 1;
            _texelPpm = ppm * (skin?.Scale ?? 1);
            _count = 0;
            _marks.Clear();
            for (int j = 0; j < kept; j++)
            {
                int k = _order[j];
                var n = k < ownTris ? mesh.Normals : with!.Normals;
                int nk = k < ownTris ? k : k - ownTris;
                double nx = n[3 * nk], ny = n[3 * nk + 1], nz = n[3 * nk + 2];
                byte part = PartOf(k);
                if (Glows[part] && Glow(part) is { } glow)
                {
                    AddWhole(k, part, glow);
                    continue;
                }
                double wnx = nx * ch - ny * sh, wny = nx * sh + ny * ch;
                double lit = Math.Max(0, wnx * lx + wny * ly + nz * lz);
                double toEye = Math.Max(0, wnx * ex + wny * ey + nz * ez);
                double ndoth = Math.Max(0, wnx * hx + wny * hy + nz * hz);
                float shade = (float)(Ambient + (1 - Ambient - ViewFill) * lit + ViewFill * toEye);
                float r, g, bl, bareSpec = 0f;
                uint own = k < ownTris ? mesh.Colours?[k] ?? 0 : with!.Colours?[k - ownTris] ?? 0;
                if (own != 0)
                {
                    // A part as the designer draws it, its painted faces in the hull's colour and its shades of it; metal, glass and
                    // lights as they are, and an engine and a solar array all as the designer has them.
                    if (MeshColour.Face(own) == MeshColour.Body && (ExternalPartKind)part is not (ExternalPartKind.Engine or ExternalPartKind.Solar))
                    {
                        uint shadeOf = MeshColour.Shade(own);
                        (r, g, bl) = shadeOf == MeshColour.Dark ? (soot * dr, soot * dg, soot * db)
                            : shadeOf == MeshColour.Pale ? (soot * pr, soot * pg, soot * pb)
                            : (soot * hr, soot * hg, soot * hb);
                        bareSpec = primarySpec * soot;
                    }
                    else
                    {
                        var (or, og, ob) = MeshColour.Rgb(own);
                        (r, g, bl) = (soot * or, soot * og, soot * ob);
                    }
                }
                else if (ShipMapModel.IsArmour(part))
                {
                    (r, g, bl) = (hr, hg, hb);
                    bareSpec = primarySpec;
                }
                else if ((ExternalPartKind)part is ExternalPartKind.Tank or ExternalPartKind.Cargo)
                {
                    (r, g, bl) = (soot * hr, soot * hg, soot * hb);
                    bareSpec = primarySpec * soot;
                }
                else if (CargoShuttle.IsShuttle(part))
                    (r, g, bl) = CargoShuttle.Colour(part);
                else if (RefuelHose.IsRefuel(part))
                    (r, g, bl) = RefuelHose.Colour(part);
                else if (DropPodCapsule.IsPod(part))
                    (r, g, bl) = DropPodCapsule.Colour(part);
                else
                {
                    var fill = ExternalPartColours.Fill((ExternalPartKind)part);
                    (r, g, bl) = (soot * fill.r / 255f, soot * fill.g / 255f, soot * fill.b / 255f);
                }
                if (skin == null || k >= skin.TriangleCount)
                {
                    AddWhole(k, part, Uvs(k) != null ? Textured(r, g, bl, shade, SpaceportShuttle.TileOf(part), alpha, bareSpec, lit, toEye, ndoth)
                        : Plain(r, g, bl, shade, alpha, bareSpec, lit, toEye, ndoth));
                    continue;
                }
                var bare = skin.Bare.On(k);
                SDL.FColor lit0 = default;
                int tile0 = -1;
                foreach (ref readonly var piece in bare)
                {
                    // The pieces of one triangle in one tile have one colour.
                    if ((int)piece.Tile != tile0)
                    {
                        tile0 = (int)piece.Tile;
                        lit0 = Textured(r, g, bl, shade, piece.Tile, alpha, bareSpec, lit, toEye, ndoth);
                    }
                    AddPiece(piece, lit0);
                }
                if (paint != null)
                    foreach (ref readonly var piece in paint.On(k))
                        AddPiece(piece, Textured(piece.Colour.X, piece.Colour.Y, piece.Colour.Z, shade, piece.Tile, alpha * Shown(piece.FeatureM), piece.Specular, lit, toEye, ndoth));
                if (marks != null)
                    foreach (ref readonly var piece in marks.On(k))
                    {
                        int at = _count;
                        AddPiece(piece, new SDL.FColor { R = shade, G = shade, B = shade, A = alpha * piece.Colour.W * Shown(piece.FeatureM) });
                        if (_count > at)
                            _marks.Add(at);
                    }
            }

            // A part that lights itself, or null: a drop pod's reentry glow or retro plume (prefab drop pods exit 1219), a ship's vacuum
            // plume (white-hot core, luminous plume, faint veil, each band faded and shimmering on its own), a missile's exhaust, as
            // bright as the thrust, and a shuttle's glow, always full. All see-through.
            SDL.FColor? Glow(byte part)
            {
                if (DropPodCapsule.IsGlow(part))
                {
                    var (gr, gg, gb, ga) = DropPodCapsule.GlowColour(part);
                    return new SDL.FColor { R = gr, G = gg, B = gb, A = alpha * ga };
                }
                if (EnginePlume.IsVacuumBand(part))
                {
                    _shimmers = true;
                    var (vr, vg, vb, va) = EnginePlume.VacuumColour(part, plumeGlow, plumeTimeSeconds, propellant);
                    return new SDL.FColor { R = vr, G = vg, B = vb, A = alpha * va };
                }
                if (part == CargoShuttle.Glow)
                    return new SDL.FColor { R = 0.75f, G = 0.9f, B = 1f, A = alpha * 0.9f };
                if (part == EnginePlume.PlumeCore)
                    return new SDL.FColor { R = 1f, G = 0.93f, B = 0.72f, A = alpha * 0.9f * plumeGlow };
                if (EnginePlume.IsPlume(part))
                    return new SDL.FColor { R = 1f, G = 0.55f, B = 0.18f, A = alpha * 0.6f * plumeGlow };
                return null;
            }

            // A mark thinner than a pixel or two fades out before it can shimmer.
            float Shown(float featureM) => (float)Math.Clamp((featureM * ppm - 0.7) / 1.3, 0, 1);

            // Blinn-Phong specular sheen on painted hull surfaces (0 when specular == 0, preserving matte output identically).
            static float SpecularBoost(float specular, double lit, double toEye, double ndoth)
            {
                if (specular <= 0f)
                    return 0f;
                float shininess = 10f + 38f * specular;
                float starGate = (float)Math.Min(1.0, lit * 4.0);
                return specular * (starGate * MathF.Pow((float)ndoth, shininess) * 0.85f + 0.14f * MathF.Pow((float)toEye, 10f));
            }

            static SDL.FColor Plain(float r, float g, float b, float shade, float a, float specular, double lit, double toEye, double ndoth)
            {
                float spec = SpecularBoost(specular, lit, toEye, ndoth);
                if (spec <= 0f)
                    return new SDL.FColor { R = r * shade, G = g * shade, B = b * shade, A = a };
                return new SDL.FColor
                {
                    R = Math.Min(1f, r * shade + spec * (0.68f + 0.32f * r)),
                    G = Math.Min(1f, g * shade + spec * (0.68f + 0.32f * g)),
                    B = Math.Min(1f, b * shade + spec * (0.68f + 0.32f * b)),
                    A = a
                };
            }

            // The lit colour under a tile, lifted by what the tile takes off on average, so the ship is as light as an untextured one.
            static SDL.FColor Textured(float r, float g, float b, float shade, ShipTile tile, float a, float specular, double lit, double toEye, double ndoth)
            {
                float k = shade * ShipTextureAtlas.Tile(tile).Gain;
                float spec = SpecularBoost(specular, lit, toEye, ndoth);
                if (spec <= 0f)
                    return new SDL.FColor { R = Math.Min(1, r * k), G = Math.Min(1, g * k), B = Math.Min(1, b * k), A = a };
                float gain = ShipTextureAtlas.Tile(tile).Gain;
                return new SDL.FColor
                {
                    R = Math.Min(1f, r * k + spec * gain * (0.68f + 0.32f * r)),
                    G = Math.Min(1f, g * k + spec * gain * (0.68f + 0.32f * g)),
                    B = Math.Min(1f, b * k + spec * gain * (0.68f + 0.32f * b)),
                    A = a
                };
            }

            void AddWhole(int k, byte part, SDL.FColor colour)
            {
                var (a, b, c) = CornersOf(k);
                Room();
                var p = k < ownTris ? mesh.Points : with!.Points;
                int less = k < ownTris ? 0 : ownCorners;
                Vector3 At(int corner) => new(p[3 * (corner - less)], p[3 * (corner - less) + 1], p[3 * (corner - less) + 2]);
                var (ua, ub, uc) = Uvs(k) ?? ShipSkin.Loose(part, At(a), At(b), At(c));
                Put(0, _sx[a], _sy[a], ua, colour);
                Put(1, _sx[b], _sy[b], ub, colour);
                Put(2, _sx[c], _sy[c], uc, colour);
                _count++;
            }

            void AddPiece(in SkinPiece piece, SDL.FColor colour)
            {
                if (colour.A <= 0)
                    return;
                Room();
                PutAt(0, piece.A, colour);
                PutAt(1, piece.B, colour);
                PutAt(2, piece.C, colour);
                _count++;
            }

            void PutAt(int v, in SkinCorner corner, SDL.FColor colour)
            {
                double x = corner.At.X, y = corner.At.Y, z = corner.At.Z;
                double wx = x * ch - y * sh, wy = x * sh + y * ch;
                Put(v, (float)(cx + wx * ppm), (float)(cy - (wy * ct + z * st) * ppm), corner.Uv, colour);
            }

            void Put(int v, float x, float y, Vector2 uv, SDL.FColor colour)
            {
                ref var vertex = ref _vertices[3 * _count + v];
                vertex.Position.X = x;
                vertex.Position.Y = y;
                vertex.Color = colour;
                vertex.TexCoord.X = uv.X;
                vertex.TexCoord.Y = uv.Y;
            }

            void Room()
            {
                if (_vertices.Length >= 3 * (_count + 1))
                    return;
                int had = _indices.Length, size = Math.Max(3 * tris, 2 * _vertices.Length);
                Array.Resize(ref _vertices, size);
                Array.Resize(ref _indices, size);
                for (int i = had; i < size; i++)
                    _indices[i] = i;
            }

            // Triangle k of the two meshes as one: the model's first, then the second's, its corners after the model's.
            byte PartOf(int k) => k < ownTris ? mesh.Parts[k] : with!.Parts[k - ownTris];
            // The triangle's own texture coordinates (a Spaceport's ferry), or null.
            (Vector2, Vector2, Vector2)? Uvs(int k)
            {
                var (uvs, at) = k < ownTris ? (mesh.Uvs, 6 * k) : (with!.Uvs, 6 * (k - ownTris));
                return uvs == null || float.IsNaN(uvs[at]) ? null
                    : (new Vector2(uvs[at], uvs[at + 1]), new Vector2(uvs[at + 2], uvs[at + 3]), new Vector2(uvs[at + 4], uvs[at + 5]));
            }
            (int, int, int) CornersOf(int k)
            {
                if (k < ownTris)
                    return (mesh.Triangles[3 * k], mesh.Triangles[3 * k + 1], mesh.Triangles[3 * k + 2]);
                var wt = with!.Triangles;
                int w = k - ownTris;
                return (wt[3 * w] + ownCorners, wt[3 * w + 1] + ownCorners, wt[3 * w + 2] + ownCorners);
            }
        }

        /// <summary>Draws the last <see cref="Build"/>, textured once the atlas is painted and plain until then.</summary>
        public void Draw(IntPtr renderer) => Draw(renderer, ShipTextureAtlas.Shared);

        internal void Draw(IntPtr renderer, ShipTextureAtlas atlas)
        {
            if (_count == 0)
                return;
            var texture = atlas.Texture(renderer, _texelPpm);
            if (texture == IntPtr.Zero)
            {
                foreach (int mark in _marks)
                    for (int v = 0; v < 3; v++)
                        _vertices[3 * mark + v].Color.A = 0;
                if (_marks.Count > 0)
                    _built = null;
            }
            SDL.RenderGeometry(renderer, texture, _vertices, _count * 3, _indices, _count * 3);
        }
    }
}
