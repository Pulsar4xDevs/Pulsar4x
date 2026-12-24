using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>A corner of a skin piece: where it is in the ship's frame, its texture coordinate, and its place on the hull (<see cref="ShipHullFrame"/>).</summary>
    public struct SkinCorner
    {
        public Vector3 At;
        public Vector2 Uv;
        public Vector2 Hull;

        public static SkinCorner Mix(in SkinCorner a, in SkinCorner b, float f) => new()
        {
            At = a.At + f * (b.At - a.At),
            Uv = a.Uv + f * (b.Uv - a.Uv),
            Hull = a.Hull + f * (b.Hull - a.Hull),
        };
    }

    /// <summary>
    /// One textured triangle of a ship: a piece of one of its model's triangles, in its plane. <see cref="Colour"/> is the paint or
    /// the decal's strength (unused for the bare skin); <see cref="FeatureM"/> the narrowest width of the mark it is part of, metres,
    /// so a mark thinner than a pixel can fade out.
    /// </summary>
    public struct SkinPiece
    {
        public SkinCorner A, B, C;
        public Vector4 Colour;
        public float FeatureM;
        public ShipTile Tile;
    }

    /// <summary>Pieces by the model triangle they lie on: triangle t's are <see cref="Pieces"/>[<see cref="First"/>[t]] up to First[t + 1].</summary>
    public sealed record SkinLayer(int[] First, SkinPiece[] Pieces)
    {
        public ReadOnlySpan<SkinPiece> On(int triangle) => Pieces.AsSpan(First[triangle], First[triangle + 1] - First[triangle]);

        /// <summary>A layer over <paramref name="triangles"/> triangles, each asked for its pieces in turn.</summary>
        public static SkinLayer Build(int triangles, Action<int, List<SkinPiece>> piecesOf)
        {
            var first = new int[triangles + 1];
            var pieces = new List<SkinPiece>();
            for (int t = 0; t < triangles; t++)
            {
                piecesOf(t, pieces);
                first[t + 1] = pieces.Count;
            }
            return new SkinLayer(first, pieces.ToArray());
        }
    }

    /// <summary>
    /// A ship model's texture coordinates, worked out from its shape in metres: the hull's plates wrapped round it
    /// (<see cref="ShipHullFrame"/>), each outside part by the face it shows (a box projection from the part's own corner), an
    /// engine round its thrust axis from the lip in. A tile holds only so many metres, so a triangle is cut where the tile
    /// repeats: every piece lies inside its tile at the same scale. The pieces keep their triangle's plane and its place in the
    /// draw order; a faction's paint (<see cref="Livery"/>) and a ship's damage (<see cref="Damage"/>) are cut from the same
    /// pieces and drawn straight after them, so nothing can fight over depth. Made once per model (<see cref="For"/>).
    /// </summary>
    public sealed class ShipSkin
    {
        static readonly ConditionalWeakTable<Mesh3D, ShipSkin> Skins = new();

        public static ShipSkin For(Mesh3D mesh) => Skins.GetValue(mesh, m => new ShipSkin(m));

        /// <summary>A nose or tail face looking this much along the ship is laid flat instead of wrapped.</summary>
        const float CapFacing = 0.8f;
        /// <summary>Height of a row of hull plates, metres.</summary>
        const float PlateRowM = 2;

        /// <summary>The most ships' damage marks kept per model (a megabyte or so each for a wreck).</summary>
        const int MaxDamageKept = 64;

        /// <summary>The most liveries kept per model: the designer's preview tries a new one with every move of a colour picker.</summary>
        const int MaxLiveriesKept = 32;

        public Mesh3D Mesh { get; }
        /// <summary>The hull laid out flat; null for a model with no hull.</summary>
        public ShipHullFrame? Hull { get; }
        /// <summary>
        /// Metres of ship per metre of texture: 1, a power of two under it on a hull too small for 2 to 4 m plates and over it on one so
        /// big they would be a haze.
        /// </summary>
        public float Scale { get; }
        public SkinLayer Bare { get; }

        readonly Dictionary<ShipLivery, SkinLayer> _liveries = new();
        readonly Dictionary<int, (ShipDamage Damage, SkinLayer Layer)> _damage = new();

        public int TriangleCount => Mesh.TriangleCount;

        ShipSkin(Mesh3D mesh)
        {
            Mesh = mesh;
            Hull = ShipHullFrame.Of(mesh);
            Scale = Hull == null ? 1 : ScaleFor(Hull.Length);
            var groups = PartGroups(mesh);
            float rows = Hull == null ? 1 : MathF.Max(1, MathF.Round(Hull.TypicalGirth / (PlateRowM * Scale)));
            float down = Hull == null ? 1 : rows * PlateRowM / Hull.Girth;
            Bare = SkinLayer.Build(mesh.TriangleCount, (t, pieces) =>
            {
                byte part = mesh.Parts[t];
                SkinCorner a = CornerOf(3 * t), b = CornerOf(3 * t + 1), c = CornerOf(3 * t + 2);
                var n = new Vector3(mesh.Normals[3 * t], mesh.Normals[3 * t + 1], mesh.Normals[3 * t + 2]);
                bool armour = ShipMapModel.IsArmour(part);
                ShipTile tile;
                if (Hull != null && armour)
                    (a.Hull, b.Hull, c.Hull) = Hull.Place(a.At, b.At, c.At);
                if (Hull != null && part == ShipMapModel.Hull)
                {
                    tile = ShipTile.Hull;
                    if (MathF.Abs(n.X) > CapFacing)
                    {
                        a.Uv = new Vector2(a.At.Y, a.At.Z) / Scale;
                        b.Uv = new Vector2(b.At.Y, b.At.Z) / Scale;
                        c.Uv = new Vector2(c.At.Y, c.At.Z) / Scale;
                    }
                    else
                    {
                        // A row of plates sits astride the middle of the back.
                        a.Uv = new Vector2((a.Hull.X - Hull.MinX) / Scale, a.Hull.Y * down + PlateRowM / 2);
                        b.Uv = new Vector2((b.Hull.X - Hull.MinX) / Scale, b.Hull.Y * down + PlateRowM / 2);
                        c.Uv = new Vector2((c.Hull.X - Hull.MinX) / Scale, c.Hull.Y * down + PlateRowM / 2);
                    }
                }
                else
                {
                    var group = groups[t];
                    tile = armour ? ShipTile.Door : TileOf(part, group);
                    if (tile == ShipTile.Door)
                    {
                        DoorLeaf(a, b, c, group, pieces);
                        return;
                    }
                    a.Uv = OnPart(a.At, n, tile, group) / Scale;
                    b.Uv = OnPart(b.At, n, tile, group) / Scale;
                    c.Uv = OnPart(c.At, n, tile, group) / Scale;
                    if (tile == ShipTile.Engine)
                    {
                        // Round the axis the short way.
                        float turn = 2 * MathF.PI * group.Radius / Scale;
                        b.Uv.Y -= turn * MathF.Round((b.Uv.Y - a.Uv.Y) / turn);
                        c.Uv.Y -= turn * MathF.Round((c.Uv.Y - a.Uv.Y) / turn);
                    }
                }
                CutToTile(a, b, c, tile, pieces);
            });

            SkinCorner CornerOf(int i)
            {
                int v = 3 * mesh.Triangles[i];
                return new SkinCorner { At = new Vector3(mesh.Points[v], mesh.Points[v + 1], mesh.Points[v + 2]) };
            }
        }

        static float ScaleFor(float lengthM)
        {
            float scale = 1;
            while (lengthM / scale < 14 && scale > 1 / 16f)
                scale /= 2;
            while (lengthM / scale > 280)
                scale *= 2;
            return scale;
        }

        /// <summary>The faction's paint on this hull, made once per livery.</summary>
        public SkinLayer Livery(ShipLivery livery)
        {
            if (_liveries.TryGetValue(livery, out var layer))
                return layer;
            if (_liveries.Count >= MaxLiveriesKept)
                _liveries.Clear();
            var regions = Hull == null ? new List<PaintRegion>() : livery.Regions(Hull);
            return _liveries[livery] = SkinLayer.Build(TriangleCount, (t, pieces) =>
            {
                if (OnSkin(t))
                    foreach (var region in regions)
                        foreach (ref readonly var piece in Bare.On(t))
                            Paint(piece, region, pieces);
            });
        }

        /// <summary>A ship's damage marks on this hull, or null for an unhurt one. Kept for each ship until its damage changes.</summary>
        public SkinLayer? Damage(ShipDamage damage)
        {
            if (Hull == null || !damage.Any)
            {
                _damage.Remove(damage.Seed);
                return null;
            }
            if (_damage.TryGetValue(damage.Seed, out var kept) && kept.Damage.Same(damage))
                return kept.Layer;
            var decals = damage.Decals(Hull);
            var layer = SkinLayer.Build(TriangleCount, (t, pieces) =>
            {
                if (OnSkin(t))
                    foreach (var decal in decals)
                        foreach (ref readonly var piece in Bare.On(t))
                            Stick(piece, decal, pieces);
            });
            // Ships lost or gone home are never asked for again: start over now and then.
            if (_damage.Count >= MaxDamageKept)
                _damage.Clear();
            _damage[damage.Seed] = (damage, layer);
            return layer;
        }

        // Paint and damage go on the hull and its closed doors (an open leaf has swung away from the skin).
        bool OnSkin(int triangle) => Mesh.Parts[triangle] is ShipMapModel.Hull or ShipMapModel.DoorClosed;

        // ---- Parts ----

        /// <summary>One connected solid of an outside part: its box, how far it reaches from its own axis along the ship, and whether it is rounded.</summary>
        public sealed class PartGroup
        {
            public Vector3 Min = new(float.MaxValue), Max = new(float.MinValue);
            public float Radius;
            public bool Round;
            /// <summary>The box (y, z) of its corners nearer its aft end, and of those nearer its fore end: a door on a tapering hull is wider at one.</summary>
            public Vector2 AftMin = new(float.MaxValue), AftMax = new(float.MinValue), ForeMin = new(float.MaxValue), ForeMax = new(float.MinValue);
        }

        /// <summary>The solid each triangle belongs to: triangles of one part that share a corner.</summary>
        static PartGroup[] PartGroups(Mesh3D mesh)
        {
            int n = mesh.TriangleCount;
            var parent = new int[n];
            for (int i = 0; i < n; i++)
                parent[i] = i;
            int Find(int i)
            {
                while (parent[i] != i)
                    i = parent[i] = parent[parent[i]];
                return i;
            }
            var byCorner = new Dictionary<(int, int, int, byte), int>();
            for (int t = 0; t < n; t++)
                for (int k = 0; k < 3; k++)
                {
                    var p = PointOf(t, k);
                    var key = ((int)MathF.Round(p.X * 500), (int)MathF.Round(p.Y * 500), (int)MathF.Round(p.Z * 500), mesh.Parts[t]);
                    if (byCorner.TryGetValue(key, out int other))
                        parent[Find(t)] = Find(other);
                    else
                        byCorner[key] = t;
                }

            var groups = new PartGroup?[n];
            var skew = new float[n];
            var area = new float[n];
            for (int t = 0; t < n; t++)
            {
                int root = Find(t);
                var g = groups[root] ??= new PartGroup();
                Vector3 a = PointOf(t, 0), b = PointOf(t, 1), c = PointOf(t, 2);
                g.Min = Vector3.Min(g.Min, Vector3.Min(a, Vector3.Min(b, c)));
                g.Max = Vector3.Max(g.Max, Vector3.Max(a, Vector3.Max(b, c)));
                float size = Vector3.Cross(b - a, c - a).Length();
                float square = MathF.Max(MathF.Abs(mesh.Normals[3 * t]), MathF.Max(MathF.Abs(mesh.Normals[3 * t + 1]), MathF.Abs(mesh.Normals[3 * t + 2])));
                area[root] += size;
                if (square < 0.97f)
                    skew[root] += size;
            }
            var of = new PartGroup[n];
            for (int t = 0; t < n; t++)
            {
                int root = Find(t);
                var g = groups[root]!;
                g.Round = skew[root] > 0.3f * area[root];
                g.Radius = MathF.Max(0.01f, MathF.Max(g.Max.Y - g.Min.Y, g.Max.Z - g.Min.Z) / 2);
                of[t] = g;
                for (int k = 0; k < 3; k++)
                {
                    var p = PointOf(t, k);
                    var across = new Vector2(p.Y, p.Z);
                    if (2 * p.X < g.Min.X + g.Max.X)
                        (g.AftMin, g.AftMax) = (Vector2.Min(g.AftMin, across), Vector2.Max(g.AftMax, across));
                    else
                        (g.ForeMin, g.ForeMax) = (Vector2.Min(g.ForeMin, across), Vector2.Max(g.ForeMax, across));
                }
            }
            return of;

            Vector3 PointOf(int t, int k)
            {
                int v = 3 * mesh.Triangles[3 * t + k];
                return new Vector3(mesh.Points[v], mesh.Points[v + 1], mesh.Points[v + 2]);
            }
        }

        /// <summary>The tile a part's triangle is drawn with; <paramref name="group"/> its solid (null: not known).</summary>
        public static ShipTile TileOf(byte part, PartGroup? group = null)
        {
            if (DropPodCapsule.IsGlow(part) || EnginePlume.IsPlume(part) || part == CargoShuttle.Glow)
                return ShipTile.White;
            if (part == ShipMapModel.Hull)
                return ShipTile.Hull;
            if (ShipMapModel.IsArmour(part))
                return ShipTile.Door;
            if (CargoShuttle.IsShuttle(part) || RefuelHose.IsRefuel(part) || DropPodCapsule.IsPod(part))
                return ShipTile.Craft;
            return (ExternalPartKind)part switch
            {
                // A warp ring is an engine too, but a hoop with no nozzle; so are the flat sides of its pylons.
                ExternalPartKind.Engine => group != null && (!group.Round || group.Radius > 3 * (group.Max.X - group.Min.X)) ? ShipTile.Machined : ShipTile.Engine,
                ExternalPartKind.Weapon or ExternalPartKind.Sensor => ShipTile.Machined,
                ExternalPartKind.Radiator => ShipTile.Radiator,
                ExternalPartKind.Solar => ShipTile.Solar,
                ExternalPartKind.Antenna => ShipTile.Lattice,
                // Nothing marks a tank, but the rounded solids of no other kind are nearly all tanks and pressure vessels.
                _ => group is { Round: true } ? ShipTile.Tank : ShipTile.Plate,
            };
        }

        // A part's corner in metres of texture.
        static Vector2 OnPart(Vector3 p, Vector3 normal, ShipTile tile, PartGroup g)
        {
            if (tile == ShipTile.Engine)
            {
                float across = MathF.Atan2(p.Y - (g.Min.Y + g.Max.Y) / 2, p.Z - (g.Min.Z + g.Max.Z) / 2) * g.Radius;
                // The nozzle's lip is the aft end; one longer than the tile is squeezed into it, or the heat bands would come round again.
                float length = g.Max.X - g.Min.X, fits = ShipTextureAtlas.Tile(ShipTile.Engine).Metres - 0.6f;
                return new Vector2((p.X - g.Min.X) * MathF.Min(1, fits / MathF.Max(length, 1e-3f)), across);
            }
            var q = p - g.Min;
            float x = MathF.Abs(normal.X), y = MathF.Abs(normal.Y), z = MathF.Abs(normal.Z);
            return x > y && x > z ? new Vector2(q.Y, q.Z) : y > z ? new Vector2(q.X, q.Z) : new Vector2(q.X, q.Y);
        }

        // ---- Cutting ----

        /// <summary>The most corners a cut polygon can have: a triangle's three and one for each side cut along.</summary>
        const int MaxCorners = 40;

        /// <summary>The most a triangle is repeated across, tiles; a longer one is drawn at a coarser scale.</summary>
        const float MaxRepeats = 24;

        /// <summary>
        /// Adds the triangle whose <see cref="SkinCorner.Uv"/> are metres of texture as pieces inside <paramref name="tile"/>, cut
        /// where the tile repeats, their Uv the atlas's.
        /// </summary>
        static void CutToTile(in SkinCorner a, in SkinCorner b, in SkinCorner c, ShipTile tile, List<SkinPiece> pieces)
        {
            var t = ShipTextureAtlas.Tile(tile);
            Span<SkinCorner> whole = stackalloc SkinCorner[3] { a, b, c };
            var min = Vector2.Min(a.Uv, Vector2.Min(b.Uv, c.Uv));
            var max = Vector2.Max(a.Uv, Vector2.Max(b.Uv, c.Uv));
            float across = MathF.Max(max.X - min.X, max.Y - min.Y) / t.Metres;
            float shrink = across > MaxRepeats ? MaxRepeats / across : 1;
            foreach (ref var corner in whole)
                corner.Uv *= shrink / t.Metres;
            min *= shrink / t.Metres;
            max *= shrink / t.Metres;

            Span<SkinCorner> column = stackalloc SkinCorner[MaxCorners], cell = stackalloc SkinCorner[MaxCorners], spare = stackalloc SkinCorner[MaxCorners];
            // An edge right on a cut (rounding) does not start another cell.
            const float eps = 1e-4f;
            for (int i = (int)MathF.Floor(min.X + eps); i < max.X - eps || i == (int)MathF.Floor(min.X + eps); i++)
            {
                int n = Cut(whole, spare, new Vector2(-1, 0), -i, true);
                n = Cut(spare[..n], column, new Vector2(1, 0), i + 1, true);
                for (int j = (int)MathF.Floor(min.Y + eps); j < max.Y - eps || j == (int)MathF.Floor(min.Y + eps); j++)
                {
                    int m = Cut(column[..n], spare, new Vector2(0, -1), -j, true);
                    m = Cut(spare[..m], cell, new Vector2(0, 1), j + 1, true);
                    for (int k = 0; k < m; k++)
                        cell[k].Uv = t.Uv(Math.Clamp(cell[k].Uv.X - i, 0, 1), Math.Clamp(cell[k].Uv.Y - j, 0, 1));
                    Fan(cell[..m], new SkinPiece { Tile = tile }, pieces);
                }
            }
        }

        /// <summary>Metres of door tile across a leaf's shorter side, as near as the two limits under it allow.</summary>
        const float DoorAcrossM = 3.2f;
        /// <summary>The least and most metres of door tile to a metre of texture elsewhere: beyond these its lines would blur or shimmer.</summary>
        const float DoorCoarsest = 0.7f, DoorFinest = 1.25f;

        /// <summary>
        /// Adds a triangle of a bay door's leaf (<paramref name="g"/>). The door tile is a corner of a leaf, laid inward from its
        /// edges: the leaf is cut across its middle both ways and each quarter drawn from its own corner, so the striped frame
        /// follows every edge whatever the leaf's size and the quarters meet as mirror images.
        /// </summary>
        void DoorLeaf(SkinCorner a, SkinCorner b, SkinCorner c, PartGroup g, List<SkinPiece> pieces)
        {
            var size = g.Max - g.Min;
            // Across the leaf: along its chord, measured on whichever of y and z it covers more of (an open leaf lies flat).
            bool upright = size.Z > size.Y;
            var leaf = new Vector2(size.X, MathF.Sqrt(size.Y * size.Y + size.Z * size.Z)) / Scale;
            var tile = ShipTextureAtlas.Tile(ShipTile.Door);
            float k = Math.Clamp(DoorAcrossM / MathF.Max(MathF.Min(leaf.X, leaf.Y), 1e-3f), DoorCoarsest, DoorFinest);
            // Short of the tile's far side, where the frame comes round again.
            k = MathF.Min(k, 2 * (tile.Metres - 0.5f) / MathF.Max(leaf.X, leaf.Y));
            var half = k * leaf / 2;

            Span<SkinCorner> whole = stackalloc SkinCorner[3] { a, b, c }, part = stackalloc SkinCorner[MaxCorners], quarter = stackalloc SkinCorner[MaxCorners];
            foreach (ref var corner in whole)
            {
                // A leaf's corners are all at one end or the other.
                float along = (corner.At.X - g.Min.X) / size.X;
                var (low, high) = along < 0.5f ? (g.AftMin, g.AftMax) : (g.ForeMin, g.ForeMax);
                float up = upright ? (corner.At.Z - low.Y) / (high.Y - low.Y) : (corner.At.Y - low.X) / (high.X - low.X);
                corner.Uv = new Vector2(2 * along - 1, 2 * up - 1) * half;
            }
            ReadOnlySpan<float> sides = stackalloc float[] { -1, 1 };
            foreach (float sx in sides)
                foreach (float sy in sides)
                {
                    int n = Cut(whole, part, new Vector2(sx, 0), 0, true);
                    n = Cut(part[..n], quarter, new Vector2(0, sy), 0, true);
                    for (int i = 0; i < n; i++)
                    {
                        var inward = Vector2.Clamp(half - Vector2.Abs(quarter[i].Uv), Vector2.Zero, half) / tile.Metres;
                        quarter[i].Uv = tile.Uv(inward.X, inward.Y);
                    }
                    Fan(quarter[..n], new SkinPiece { Tile = ShipTile.Door }, pieces);
                }
        }

        // The part of a bare piece inside a region of paint, in the paint's colour: the plates show through as they are the same texture.
        void Paint(in SkinPiece piece, in PaintRegion region, List<SkinPiece> pieces)
        {
            Span<SkinCorner> from = stackalloc SkinCorner[MaxCorners], to = stackalloc SkinCorner[MaxCorners];
            foreach (float round in stackalloc float[] { -Hull!.Girth, 0, Hull.Girth })
            {
                var (min, max) = Bounds(piece, round);
                if (max.X <= region.Min.X || min.X >= region.Max.X || max.Y <= region.Min.Y || min.Y >= region.Max.Y)
                    continue;
                Load(piece, round, from);
                int n = 3;
                var corners = region.Corners;
                for (int i = 0; i < corners.Length && n > 0; i++)
                {
                    Vector2 p = corners[i], q = corners[(i + 1) % corners.Length];
                    // The region runs counter-clockwise: outside is to the right of each side.
                    var right = new Vector2(q.Y - p.Y, p.X - q.X);
                    n = Cut(from[..n], to, right, Vector2.Dot(right, p), false);
                    var swap = from;
                    from = to;
                    to = swap;
                }
                Fan(from[..n], new SkinPiece { Tile = piece.Tile, Colour = region.Colour, FeatureM = region.FeatureM }, pieces);
            }
        }

        // The part of a bare piece under a decal, with the decal's texture.
        void Stick(in SkinPiece piece, in DamageDecal decal, List<SkinPiece> pieces)
        {
            var tile = ShipTextureAtlas.Tile(decal.Tile);
            Span<SkinCorner> from = stackalloc SkinCorner[MaxCorners], to = stackalloc SkinCorner[MaxCorners];
            foreach (float round in stackalloc float[] { -Hull!.Girth, 0, Hull.Girth })
            {
                var (min, max) = Bounds(piece, round);
                if (max.X <= decal.Min.X || min.X >= decal.Max.X || max.Y <= decal.Min.Y || min.Y >= decal.Max.Y)
                    continue;
                Load(piece, round, from);
                // The decal's own square, -1 to 1 each way.
                for (int k = 0; k < 3; k++)
                    from[k].Uv = decal.Within(from[k].Hull);
                int n = Cut(from[..3], to, new Vector2(1, 0), 1, true);
                n = Cut(to[..n], from, new Vector2(-1, 0), 1, true);
                n = Cut(from[..n], to, new Vector2(0, 1), 1, true);
                n = Cut(to[..n], from, new Vector2(0, -1), 1, true);
                for (int k = 0; k < n; k++)
                    from[k].Uv = tile.Uv(Math.Clamp((from[k].Uv.X + 1) / 2, 0, 1), Math.Clamp((from[k].Uv.Y + 1) / 2, 0, 1));
                Fan(from[..n], new SkinPiece { Tile = decal.Tile, Colour = new Vector4(1, 1, 1, decal.Strength), FeatureM = decal.HalfM }, pieces);
            }
        }

        static (Vector2 Min, Vector2 Max) Bounds(in SkinPiece p, float round)
        {
            var shift = new Vector2(0, round);
            return (Vector2.Min(p.A.Hull, Vector2.Min(p.B.Hull, p.C.Hull)) + shift, Vector2.Max(p.A.Hull, Vector2.Max(p.B.Hull, p.C.Hull)) + shift);
        }

        static void Load(in SkinPiece piece, float round, Span<SkinCorner> to)
        {
            to[0] = piece.A;
            to[1] = piece.B;
            to[2] = piece.C;
            for (int k = 0; k < 3; k++)
                to[k].Hull.Y += round;
        }

        /// <summary>
        /// The part of a polygon where its Uv (or its place on the hull) dotted with <paramref name="along"/> is at most
        /// <paramref name="limit"/>, into <paramref name="kept"/>; its corner count (0: nothing left).
        /// </summary>
        static int Cut(ReadOnlySpan<SkinCorner> polygon, Span<SkinCorner> kept, Vector2 along, float limit, bool byUv)
        {
            int n = 0;
            for (int i = 0; i < polygon.Length; i++)
            {
                ref readonly var p = ref polygon[i];
                ref readonly var q = ref polygon[(i + 1) % polygon.Length];
                float dp = Vector2.Dot(along, byUv ? p.Uv : p.Hull) - limit, dq = Vector2.Dot(along, byUv ? q.Uv : q.Hull) - limit;
                if (dp <= 0 && n < kept.Length)
                    kept[n++] = p;
                if ((dp < 0 && dq > 0 || dp > 0 && dq < 0) && n < kept.Length)
                    kept[n++] = SkinCorner.Mix(p, q, dp / (dp - dq));
            }
            return n < 3 ? 0 : n;
        }

        static void Fan(ReadOnlySpan<SkinCorner> polygon, SkinPiece like, List<SkinPiece> pieces)
        {
            for (int k = 2; k < polygon.Length; k++)
            {
                // A sliver with no area is left out.
                if (Vector3.Cross(polygon[k - 1].At - polygon[0].At, polygon[k].At - polygon[0].At).LengthSquared() < 1e-14f)
                    continue;
                like.A = polygon[0];
                like.B = polygon[k - 1];
                like.C = polygon[k];
                pieces.Add(like);
            }
        }

        /// <summary>
        /// The texture coordinates of a triangle with no skin, one of the small craft built anew each frame (shuttles, pods, hoses,
        /// missiles): laid from its own first corner and side on the plain craft tile, so they do not swim as it turns; the white tile's
        /// middle for anything self-lit.
        /// </summary>
        public static (Vector2 A, Vector2 B, Vector2 C) Loose(byte part, Vector3 a, Vector3 b, Vector3 c)
        {
            if (TileOf(part) == ShipTile.White)
                return (ShipTextureAtlas.WhiteUv, ShipTextureAtlas.WhiteUv, ShipTextureAtlas.WhiteUv);
            var tile = ShipTextureAtlas.Tile(ShipTile.Craft);
            Vector3 ab = b - a, ac = c - a;
            float side = ab.Length();
            float x = side > 0 ? Vector3.Dot(ac, ab) / side : 0;
            float y = MathF.Sqrt(MathF.Max(0, ac.LengthSquared() - x * x));
            float left = MathF.Min(0, x), width = MathF.Max(side, x) - left;
            float per = 1 / MathF.Max(tile.Metres, MathF.Max(width, y));
            return (tile.Uv(-left * per, 0), tile.Uv((side - left) * per, 0), tile.Uv((x - left) * per, y * per));
        }
    }
}
