using System;
using System.Collections.Generic;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// One textured triangle of a colony's ground patch, in the plane of one of its mesh's triangles. A corner's Uv is its place in the
    /// full-size atlas (<see cref="ColonyAtlasTile.Uv"/>). <see cref="Tone"/> is what the part's colour is multiplied by,
    /// <see cref="Detail"/> the full-size texels to a metre (a power of two), <see cref="FeatureM"/> the narrow side of a thing laid over
    /// the surface, metres, so that one under a pixel can be left out (0: the surface itself).
    /// </summary>
    public struct ColonyPiece
    {
        public SkinCorner A, B, C;
        public Vector3 Tone;
        public float Detail;
        public float FeatureM;
        public ColonyTile Tile;
    }

    /// <summary>Pieces by the mesh triangle they lie on, in the order they are drawn: triangle t's are <see cref="Pieces"/>[<see cref="First"/>[t]] up to First[t + 1].</summary>
    public sealed record ColonySkin(int[] First, ColonyPiece[] Pieces)
    {
        public ReadOnlySpan<ColonyPiece> On(int triangle) => Pieces.AsSpan(First[triangle], First[triangle + 1] - First[triangle]);

        /// <summary>Each place a corner of the pieces is at, once, and which of them each piece's A, B and C are (three a piece).</summary>
        internal (Vector3[] Places, int[] Of) Corners { get; } = CornersOf(Pieces);

        static (Vector3[], int[]) CornersOf(ColonyPiece[] pieces)
        {
            var index = new Dictionary<(int, int, int), int>();
            var places = new List<Vector3>();
            var of = new int[3 * pieces.Length];
            for (int i = 0; i < pieces.Length; i++)
            {
                of[3 * i] = Place(pieces[i].A.At);
                of[3 * i + 1] = Place(pieces[i].B.At);
                of[3 * i + 2] = Place(pieces[i].C.At);
            }
            return (places.ToArray(), of);

            int Place(Vector3 at)
            {
                var key = (BitConverter.SingleToInt32Bits(at.X), BitConverter.SingleToInt32Bits(at.Y), BitConverter.SingleToInt32Bits(at.Z));
                if (!index.TryGetValue(key, out int p))
                {
                    index[key] = p = places.Count;
                    places.Add(at);
                }
                return p;
            }
        }
    }

    /// <summary>What a solid of the patch is dressed as.</summary>
    public enum ColonyLook : byte
    {
        Plain, Ground, Earth, Concrete, Hall, Office, Tank, Glass, Shell, Greenhouse, Basin, Stack, Truss, Solar, Radiator, Field, Heap, Pit, Pad,
    }

    /// <summary>
    /// The textures of a <see cref="ColonyGroundPatch"/> (<see cref="ColonyTextureAtlas"/>): while the patch is built each solid is given a
    /// look (<see cref="Cover"/>), then every face is laid out as a piece of architecture (<see cref="Build"/>): a whole number of bays,
    /// storeys, slabs or crop rows fitted to it, whatever its size, with its trims along its edges and a hall's roof units over that. A
    /// round top is one picture. So nothing is cut off at an edge, and a face takes a handful of triangles. Where the bays start, how
    /// they are turned, the shade and the roof units come from the solid's seed: the same every time, but not from one building to the next.
    /// </summary>
    public sealed class ColonyPatchSkin
    {
        /// <summary>A solid: its look, plan (middle, half sides), foot and top, sides (4: a box), how much narrower its top is, seed,
        /// whether it goes without trims and roof units, and whether it is laid over the ground (each triangle a top, however it slopes).</summary>
        readonly record struct Solid(ColonyLook Look, double X, double Y, double HalfX, double HalfY, double Foot, double Top, int Sides, double Taper, uint Seed, bool Bare, bool Draped, double HeadingRad = 0);

        readonly List<Solid> _of = new();

        /// <summary>Dresses every triangle added to <paramref name="b"/> since the last call as one solid. A <paramref name="draped"/> one
        /// lies over the rise and fall of the ground: each of its triangles is laid out as a top seen from above.</summary>
        public void Cover(ModelMeshBuilder b, ColonyLook look, double x = 0, double y = 0, double halfX = 1, double halfY = 1, double foot = 0, double top = 0,
            int sides = 4, double taper = 1, uint seed = 0, bool bare = false, bool draped = false, double headingRad = 0)
        {
            while (_of.Count < b.TriangleCount)
                _of.Add(new Solid(look, x, y, halfX, halfY, foot, top, sides, taper, seed, bare, draped, headingRad));
        }

        /// <summary>The look of a solid of a facility's model (<see cref="ColonySolidView.Form"/>) by the zone it stands for: what that is called
        /// and what it holds.</summary>
        public static ColonyLook LookOf(ColonyZoneView zone, string form)
        {
            var look = NamedLook(zone, form is "Cylinder" or "Dome" or "Ellipsoid" or "Cone" or "Tower");
            return form switch
            {
                // Only a dome is dressed as one.
                "Dome" => IsDome(look) ? look : ColonyLook.Shell,
                "Cone" => ColonyLook.Heap,
                "Tower" => ColonyLook.Stack,
                "Frame" => ColonyLook.Truss,
                "Fence" => ColonyLook.Concrete,
                _ => look switch { ColonyLook.Glass => ColonyLook.Greenhouse, ColonyLook.Shell => ColonyLook.Tank, _ => look },
            };
        }

        static ColonyLook NamedLook(ColonyZoneView zone, bool round)
        {
            bool Is(params string[] names)
            {
                foreach (string name in names)
                    if (zone.Id.Contains(name, StringComparison.Ordinal))
                        return true;
                return false;
            }
            if (Is("greenhouse", "grow-rack"))
                return ColonyLook.Greenhouse;
            if (Is("containment"))
                return round ? ColonyLook.Shell : ColonyLook.Concrete;
            if (Is("dome"))
                return round ? ColonyLook.Glass : ColonyLook.Greenhouse;
            if (Is("solar"))
                return ColonyLook.Solar;
            if (Is("chimney", "cooling-tower"))
                return round ? ColonyLook.Stack : ColonyLook.Concrete;
            if (Is("radiator", "condenser", "cooling"))
                return ColonyLook.Radiator;
            if (Is("crane", "gantry", "headframe", "derrick", "mast", "pipe-rack", "conveyor"))
                return ColonyLook.Truss;
            if (Is("strip", "berm", "dredge", "heap"))
                return round ? ColonyLook.Heap : ColonyLook.Earth;
            if (Is("field"))
                return ColonyLook.Field;
            if (Is("basin"))
                return round ? ColonyLook.Basin : ColonyLook.Concrete;
            if (Is("shed"))
                return ColonyLook.Hall;
            if (Is("pad", "yard", "plaza", "ground", "slipway", "wall", "fence", "collar", "platform", "dock", "apron"))
                return ColonyLook.Concrete;
            if (round || zone.Contents == "fuel" || Is("tank", "silo", "hopper"))
                return ColonyLook.Tank;
            return Is("office", "tower", "barracks", "lecture", "lab", "clean-room", "archive", "terminal", "utility", "control", "hut", "service", "airlock")
                ? ColonyLook.Office : ColonyLook.Hall;
        }

        /// <summary>Whether a look is built as a dome.</summary>
        public static bool IsDome(ColonyLook look) => look is ColonyLook.Glass or ColonyLook.Shell;

        /// <summary>A seed made of another and a number, well apart for neighbouring numbers.</summary>
        public static uint Seed(uint seed, int n)
        {
            uint h = unchecked((seed ^ (uint)n) * 0x9E3779B1u);
            h = unchecked((h ^ (h >> 15)) * 0x85EBCA77u);
            return h ^ (h >> 13);
        }

        /// <summary>A share, 0 to 1, from a seed.</summary>
        static float Share(uint seed, int n) => (Seed(seed, n) & 0xFFFF) / 65535f;

        /// <summary>The skin of <paramref name="mesh"/>, the mesh built.</summary>
        public ColonySkin Build(Mesh3D mesh)
        {
            var first = new int[mesh.TriangleCount + 1];
            var face = new Face();
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                Dress(mesh, t, _of[t], face);
                first[t + 1] = face.Pieces.Count;
            }
            return new ColonySkin(first, face.Pieces.ToArray());
        }

        // Lays a triangle out on the flat of its face, metres from the face's top left corner (a round top or a dome: from its middle).
        static void Dress(Mesh3D mesh, int t, Solid s, Face face)
        {
            Vector3 a = Corner(0), b = Corner(1), c = Corner(2);
            var middle = (a + b + c) / 3;
            float nx = MathF.Abs(mesh.Normals[3 * t]), ny = MathF.Abs(mesh.Normals[3 * t + 1]);
            // Its corners all as high (the sides of a low, tapering solid face up nearly as much).
            bool top = s.Draped || a.Z == b.Z && a.Z == c.Z, round = s.Sides != 4, dome = IsDome(s.Look);
            float hx = (float)s.HalfX, hy = (float)s.HalfY, high = (float)(s.Top - s.Foot);
            // A shade of its own for every solid, a touch warmer or colder.
            float shade = 1 + 0.09f * (Share(s.Seed, 1) - 0.5f), warm = 0.03f * (Share(s.Seed, 2) - 0.5f);
            face.Tone = s.Look is ColonyLook.Plain or ColonyLook.Ground ? Vector3.One : new Vector3(shade * (1 + warm), shade, shade * (1 - warm));
            face.Seed = s.Seed;
            face.Bare = s.Bare;

            if (dome)
            {
                // Seen from above, its height taken up by spreading the lower rings outward.
                face.Set(a, b, c, OnDome(a, s), OnDome(b, s), OnDome(c, s), new Vector2(hx, hy));
                face.Round(s.Look == ColonyLook.Glass ? ColonyTile.DomeGlass : ColonyTile.DomeShell);
                return;
            }
            double cos = s.HeadingRad == 0 ? 1 : Math.Cos(s.HeadingRad), sin = s.HeadingRad == 0 ? 0 : Math.Sin(s.HeadingRad);
            Vector2 Local(Vector3 p)
            {
                double dx = p.X - s.X, dy = p.Y - s.Y;
                return s.HeadingRad == 0 ? new((float)dx, (float)dy) : new((float)(dx * cos + dy * sin), (float)(-dx * sin + dy * cos));
            }
            if (top && round)
            {
                hx *= (float)s.Taper;
                hy *= (float)s.Taper;
                Vector2 Flat(Vector3 p) { var q = Local(p); return new(q.X, -q.Y); }
                face.Set(a, b, c, Flat(a), Flat(b), Flat(c), new Vector2(hx, hy));
                face.RoundTop(s.Look);
                return;
            }
            if (top)
            {
                // Its long side across.
                bool turned = hy > hx;
                Vector2 Flat(Vector3 p)
                {
                    var q = Local(p);
                    float x = q.X + hx, y = -q.Y + hy;
                    return turned ? new Vector2(y, x) : new Vector2(x, y);
                }
                face.Set(a, b, c, Flat(a), Flat(b), Flat(c), turned ? new Vector2(2 * hy, 2 * hx) : new Vector2(2 * hx, 2 * hy));
                face.Top(s.Look);
                return;
            }
            float smallest = 2 * MathF.Min(hx, hy);
            if (round)
            {
                // One of its flat sides: along it by the turn round the axis.
                var midL = Local(middle);
                double step = 2 * Math.PI / s.Sides, mid = Math.Atan2(midL.Y / hy, midL.X / hx);
                int side = (int)Math.Floor(mid / step);
                double a0 = side * step, a1 = a0 + step;
                float length = MathF.Sqrt(MathF.Pow(hx * (float)(Math.Cos(a1) - Math.Cos(a0)), 2) + MathF.Pow(hy * (float)(Math.Sin(a1) - Math.Sin(a0)), 2));
                Vector2 Along(Vector3 p)
                {
                    var q = Local(p);
                    double turn = Math.Atan2(q.Y / hy, q.X / hx) - (a0 + a1) / 2;
                    turn -= 2 * Math.PI * Math.Round(turn / (2 * Math.PI));
                    return new Vector2((float)(turn / step + 0.5) * length, (float)s.Top - p.Z);
                }
                face.Set(a, b, c, Along(a), Along(b), Along(c), new Vector2(length, high));
                face.Side = ((side % s.Sides) + s.Sides) % s.Sides;
            }
            else
            {
                float lnx = nx, lny = ny;
                if (s.HeadingRad != 0)
                {
                    float wnx = mesh.Normals[3 * t], wny = mesh.Normals[3 * t + 1];
                    lnx = MathF.Abs((float)(wnx * cos + wny * sin));
                    lny = MathF.Abs((float)(-wnx * sin + wny * cos));
                }
                bool alongY = lnx > lny;
                var midL = Local(middle);
                Vector2 Along(Vector3 p) { var q = Local(p); return new(alongY ? q.Y + hy : q.X + hx, (float)s.Top - p.Z); }
                face.Set(a, b, c, Along(a), Along(b), Along(c), new Vector2(2 * (alongY ? hy : hx), high));
                face.Side = (alongY ? 1 : 0) + ((alongY ? midL.X > 0 : midL.Y > 0) ? 2 : 0);
            }
            face.Wall(s.Look, round, smallest);

            Vector3 Corner(int k)
            {
                int v = 3 * mesh.Triangles[3 * t + k];
                return new Vector3(mesh.Points[v], mesh.Points[v + 1], mesh.Points[v + 2]);
            }
        }

        // A dome's corner on its picture: out from the middle by its share of the way down the curve from the crown to the foot.
        static Vector2 OnDome(Vector3 p, in Solid s)
        {
            double dx = p.X - s.X, dy = p.Y - s.Y, cos = Math.Cos(s.HeadingRad), sin = Math.Sin(s.HeadingRad);
            float x = (float)((dx * cos + dy * sin) / s.HalfX), y = (float)((dx * sin - dy * cos) / s.HalfY), wide = MathF.Sqrt(x * x + y * y);
            double radius = (s.HalfX + s.HalfY) / 2, high = s.Top - s.Foot, before = 0, whole = 0, w = 0, h = high;
            for (int ring = ColonyGroundPatchBuilder.DomeRings.Length - 1; ring >= 0; ring--)
            {
                var (up, across) = ColonyGroundPatchBuilder.DomeRings[ring];
                double length = Math.Sqrt(Math.Pow((across - w) * radius, 2) + Math.Pow(h - up * high, 2));
                whole += length;
                // Its corners are all on a ring or at the crown.
                if (wide > (w + across) / 2)
                    before = whole;
                (w, h) = (across, up * high);
            }
            return wide < 1e-4f ? Vector2.Zero : new Vector2(x, y) * ((float)(before / whole) / wide) * new Vector2((float)s.HalfX, (float)s.HalfY);
        }

        /// <summary>One triangle on the flat of its face, and the pictures put on it.</summary>
        sealed class Face
        {
            public readonly List<ColonyPiece> Pieces = new();
            public Vector3 Tone;
            public uint Seed;
            public int Side;
            public bool Bare;

            // Its corners' Uv are metres on the face; the face's size (a round one: half its size).
            readonly SkinCorner[] _whole = new SkinCorner[3];
            Vector2 _min, _max, _size;

            public void Set(Vector3 a, Vector3 b, Vector3 c, Vector2 fa, Vector2 fb, Vector2 fc, Vector2 size)
            {
                _whole[0] = new SkinCorner { At = a, Uv = fa };
                _whole[1] = new SkinCorner { At = b, Uv = fb };
                _whole[2] = new SkinCorner { At = c, Uv = fc };
                _min = Vector2.Min(fa, Vector2.Min(fb, fc));
                _max = Vector2.Max(fa, Vector2.Max(fb, fc));
                _size = size;
            }

            // ---- Faces ----

            public void Top(ColonyLook look)
            {
                float w = _size.X, h = _size.Y;
                switch (look)
                {
                    case ColonyLook.Ground:
                        Loose(ColonyTile.Soil, 1, Whole(w / 260), Whole(h / 260), Vector2.Zero, _size);
                        break;
                    case ColonyLook.Earth:
                        Loose(ColonyTile.Soil, 1, Whole(w / 40), Whole(h / 40), Vector2.Zero, _size);
                        break;
                    case ColonyLook.Concrete:
                        Slabs(Vector2.Zero, _size);
                        break;
                    case ColonyLook.Hall:
                        HallRoof();
                        break;
                    case ColonyLook.Office:
                        Grid(ColonyTile.Concrete, 8, 8, Whole(w / RoofSlab), Whole(h / RoofSlab), Vector2.Zero, _size);
                        Units(MathF.Min(h, 16), 0.5f);
                        Rim(ColonyTile.Parapet, Math.Clamp(0.05f * h, 0.3f, 1.4f));
                        break;
                    case ColonyLook.Tank:
                    {
                        float plate = MathF.Max(3, w / 56);
                        Grid(ColonyTile.TankWall, 8, 4, Whole(w / plate), Whole(h / plate), Vector2.Zero, _size);
                        break;
                    }
                    case ColonyLook.Greenhouse:
                    {
                        float span = Math.Clamp(h / 4, 2, 9);
                        Grid(ColonyTile.Greenhouse, 4, 4, Whole(w / span), Whole(h / span), Vector2.Zero, _size);
                        Rim(ColonyTile.Parapet, 0.12f * span);
                        break;
                    }
                    case ColonyLook.Field:
                    {
                        // Each plot sown apart: from blue-green to a riper olive.
                        float ripe = Share(Seed, 3);
                        Tone *= new Vector3(0.84f + 0.28f * ripe, 1, 1.1f - 0.25f * ripe);
                        float block = Math.Clamp(h / 3, 4, 30);
                        Grid(ColonyTile.Field, 2, 2, Whole(w / block), Whole(h / block), Vector2.Zero, _size);
                        Rim(ColonyTile.Margin, 0.16f * block);
                        break;
                    }
                    case ColonyLook.Truss:
                        Bays(ColonyTile.Truss, 4, Math.Clamp(h, 1.5f, 8));
                        break;
                    case ColonyLook.Solar:
                        Bays(ColonyTile.Solar, 4, Math.Clamp(h / 4, 2, 8));
                        break;
                    case ColonyLook.Radiator:
                        Bays(ColonyTile.Radiator, 2, Math.Clamp(h / 2, 2, 10));
                        break;
                    case ColonyLook.Pit:
                        Stamp(ColonyTile.Pit, Vector2.Zero, _size, Vector2.Zero, Vector2.One, 0);
                        break;
                    default:
                        Plain();
                        break;
                }
            }

            /// <summary>A round solid's top, from its middle.</summary>
            public void RoundTop(ColonyLook look)
            {
                switch (look)
                {
                    case ColonyLook.Tank:
                        Round(ColonyTile.TankTop);
                        break;
                    case ColonyLook.Basin:
                        Round(ColonyTile.Basin);
                        break;
                    case ColonyLook.Stack:
                        Round(ColonyTile.StackTop);
                        break;
                    case ColonyLook.Pad:
                        Once(ColonyTile.PadTop);
                        break;
                    case ColonyLook.Heap:
                        Once(ColonyTile.Heap);
                        break;
                    case ColonyLook.Truss:
                        Grid(ColonyTile.Truss, 4, 4, 4, 4, -_size, _size);
                        break;
                    case ColonyLook.Concrete:
                        Slabs(-_size, _size);
                        break;
                    default:
                        Plain();
                        break;
                }
            }

            /// <summary>An upright face, down from its top edge; <paramref name="smallest"/> the solid's narrow side.</summary>
            public void Wall(ColonyLook look, bool round, float smallest)
            {
                float w = _size.X, h = _size.Y;
                switch (look)
                {
                    case ColonyLook.Hall when h > 1.5f:
                    {
                        int floors = Whole(h / 14);
                        float floor = h / floors;
                        int bays = Whole(w / Math.Clamp(0.65f * floor, 2.5f, 12));
                        if (floors > 1)
                            Grid(ColonyTile.SidingHigh, 8, 1, bays, floors - 1, Vector2.Zero, new Vector2(w, h - floor));
                        Grid(ColonyTile.SidingLow, 8, 1, bays, 1, new Vector2(0, h - floor), _size);
                        Trims(Math.Clamp(0.08f * floor, 0.3f, 1.1f));
                        break;
                    }
                    case ColonyLook.Office when h > 1.5f:
                    {
                        // Storeys of 4 m, taller on a very long front.
                        float storey = MathF.Max(4, w / 56);
                        Grid(ColonyTile.Office, 8, 4, Whole(w / storey), Whole(h / storey), Vector2.Zero, _size);
                        Trims(Math.Clamp(0.2f * h, 0.3f, 0.9f));
                        break;
                    }
                    case ColonyLook.Tank when h > 0.5f:
                        Grid(ColonyTile.TankWall, 8, 4, Whole(w / MathF.Max(Math.Clamp(h / 3, 0.8f, 5), w / 56)), Whole(h / Math.Clamp(h / 4, 0.8f, 4)), Vector2.Zero, _size);
                        Trims(Math.Clamp(0.06f * h, 0.15f, 0.8f));
                        break;
                    case ColonyLook.Greenhouse when h > 1.5f:
                        Grid(ColonyTile.Greenhouse, 4, 4, Whole(w / Math.Clamp(h, 2, 9)), Whole(h / 9), Vector2.Zero, _size);
                        Trims(Math.Clamp(0.1f * h, 0.2f, 0.6f));
                        break;
                    case ColonyLook.Truss:
                    {
                        // A round mast has one bay a side.
                        float bay = round ? w : MathF.Max(Math.Clamp(smallest, 1.5f, 8), h / 5);
                        Grid(ColonyTile.Truss, 4, 4, Whole(w / bay), Whole(h / bay), Vector2.Zero, _size);
                        break;
                    }
                    case ColonyLook.Radiator:
                        Bays(ColonyTile.Radiator, 2, Math.Clamp(h, 2, 10));
                        break;
                    case ColonyLook.Heap or ColonyLook.Earth or ColonyLook.Field:
                        Tone *= 0.85f;
                        Loose(ColonyTile.Soil, 1, 1, 1, Vector2.Zero, _size);
                        break;
                    case ColonyLook.Plain or ColonyLook.Ground or ColonyLook.Pit:
                        Plain();
                        break;
                    default:
                    {
                        // Longer ones on a long low wall.
                        float panel = MathF.Max(Math.Clamp(h / 3, 1.5f, 7), w / 40);
                        Grid(ColonyTile.ConcreteWall, 4, 4, Whole(w / panel), Whole(h / panel), Vector2.Zero, _size);
                        if (h > 1.5f)
                            Trims(Math.Clamp(0.05f * h, 0.25f, 0.8f));
                        break;
                    }
                }
            }

            /// <summary>Metres across a slab of an office's flat roof.</summary>
            const float RoofSlab = 3.5f;

            // A whole number of bays about 22 m a side, bigger on a roof more than four of them deep, a glazed ridge along some roofs, units on some bays, a parapet round it all.
            void HallRoof()
            {
                float w = _size.X, h = _size.Y;
                if (Bare)
                {
                    Grid(ColonyTile.Roof, 2, 2, Math.Min(2, Whole(w / h)), 1, Vector2.Zero, _size);
                    return;
                }
                int down = Math.Min(4, Whole(h / 22));
                float bay = h / down;
                int along = Whole(w / bay);
                Grid(ColonyTile.Roof, 2, 2, along, down, Vector2.Zero, _size);
                if (along > 2 && bay > 6 && Share(Seed, 4) < 0.6f)
                {
                    // On the ridge of the middle span, stopping half a bay short of the ends.
                    float ridge = (down / 2 + 0.5f) * bay, half = Math.Clamp(0.17f * bay, 1.2f, 3.2f), end = 0.5f * w / along;
                    Grid(ColonyTile.Monitor, 2, 1, Whole((w - 2 * end) / (2 * half)), 1, new Vector2(end, ridge - half), new Vector2(w - end, ridge + half), 2 * half);
                }
                Units(bay, 0.25f);
                Rim(ColonyTile.Parapet, Math.Clamp(0.045f * bay, 0.3f, 1.4f));
            }

            // Air handling units and fans on a share of a roof's bays, between its ridges and valleys: never more than a dozen, and at least one.
            void Units(float bay, float share)
            {
                int along = Whole(_size.X / bay), down = Whole(_size.Y / bay), bays = along * down;
                if (Bare || bay < 3)
                    return;
                share = MathF.Min(share, 12f / bays);
                var cell = _size / new Vector2(along, down);
                int always = (int)(Seed % (uint)bays);
                float size = Math.Clamp(0.16f * bay, 0.9f, 3.6f);
                for (int i = 0; i < bays; i++)
                {
                    float draw = Share(Seed, 100 + i);
                    if (draw > share && i != always)
                        continue;
                    // Between the rooflights.
                    var at = new Vector2(i % along + 0.5f, i / along + (Share(Seed, 300 + i) < 0.5f ? 0.24f : 0.76f)) * cell;
                    bool fan = draw < 0.4f * share;
                    float half = fan ? 0.75f * size : size;
                    Stamp(fan ? ColonyTile.Fan : ColonyTile.Hvac, at - new Vector2(half), at + new Vector2(half), Vector2.Zero, Vector2.One, half);
                }
            }

            // A face's cap along the top and its plinth along the foot.
            void Trims(float height)
            {
                if (Bare || _size.Y < 4 * height)
                    return;
                Stamp(ColonyTile.Cornice, Vector2.Zero, new Vector2(_size.X, height), Vector2.Zero, Vector2.One, height);
                Stamp(ColonyTile.Plinth, new Vector2(0, _size.Y - height), _size, Vector2.Zero, Vector2.One, height);
            }

            // Slabs at a size to suit the face.
            void Slabs(Vector2 from, Vector2 to)
            {
                var size = to - from;
                float slab = Math.Clamp(MathF.Sqrt(size.X * size.Y) / 16, 1.5f, 16);
                Loose(ColonyTile.Concrete, 8, Whole(size.X / slab), Whole(size.Y / slab), from, to);
            }

            void Bays(ColonyTile tile, int modules, float bay)
            {
                // Bigger on a very long face, for eight pictures along it at most.
                bay = MathF.Max(bay, _size.X / (8 * modules));
                Grid(tile, modules, modules, Whole(_size.X / bay), Whole(_size.Y / bay), Vector2.Zero, _size);
            }

            static int Whole(float n) => Math.Max(1, (int)MathF.Round(n));

            // ---- Stamps ----

            /// <summary>Fits <paramref name="across"/> by <paramref name="down"/> modules of a tile that holds <paramref name="tileAcross"/> by
            /// <paramref name="tileDown"/> to a rectangle, starting at a module the seed picks and mirrored for half the seeds.</summary>
            void Grid(ColonyTile tile, int tileAcross, int tileDown, int across, int down, Vector2 from, Vector2 to, float feature = 0)
            {
                // Each side of a box starts elsewhere; round a tank it runs on from side to side.
                uint seed = ColonyPatchSkin.Seed(Seed, 7);
                int ox = (int)(seed % 97) + Side * across, oy = (int)(seed / 97 % 89);
                bool mirror = (seed >> 20) % 2 == 1;
                var cell = (to - from) / new Vector2(across, down);
                if (cell.X <= 0 || cell.Y <= 0)
                    return;
                int iMin = Math.Max(0, (int)MathF.Floor((_min.X - from.X) / cell.X));
                int iMax = Math.Min(across, (int)MathF.Ceiling((_max.X - from.X) / cell.X));
                int jMin = Math.Max(0, (int)MathF.Floor((_min.Y - from.Y) / cell.Y));
                int jMax = Math.Min(down, (int)MathF.Ceiling((_max.Y - from.Y) / cell.Y));
                for (int i = iMin, run; i < iMax; i += run)
                {
                    int s = (i + ox) % tileAcross;
                    run = Math.Min(tileAcross - s, across - i);
                    for (int j = jMin, fall; j < jMax; j += fall)
                    {
                        int d = (j + oy) % tileDown;
                        fall = Math.Min(tileDown - d, down - j);
                        float u0 = (float)s / tileAcross, u1 = (float)(s + run) / tileAcross;
                        if (mirror)
                            (u0, u1) = (1 - u0, 1 - u1);
                        Stamp(tile, from + cell * new Vector2(i, j), from + cell * new Vector2(i + run, j + fall),
                            new Vector2(u0, (float)d / tileDown), new Vector2(u1, (float)(d + fall) / tileDown), feature);
                    }
                }
            }

            /// <summary>As <see cref="Grid"/>, for a square tile of <paramref name="modules"/> that fits beside itself any way up: each copy is turned its own way.</summary>
            void Loose(ColonyTile tile, int modules, int across, int down, Vector2 from, Vector2 to)
            {
                var cell = (to - from) / new Vector2(across, down);
                if (cell.X <= 0 || cell.Y <= 0)
                    return;
                int iMin = Math.Max(0, (int)MathF.Floor((_min.X - from.X) / (cell.X * modules)) * modules);
                int iMax = Math.Min(across, (int)MathF.Ceiling((_max.X - from.X) / (cell.X * modules)) * modules);
                int jMin = Math.Max(0, (int)MathF.Floor((_min.Y - from.Y) / (cell.Y * modules)) * modules);
                int jMax = Math.Min(down, (int)MathF.Ceiling((_max.Y - from.Y) / (cell.Y * modules)) * modules);
                for (int i = iMin; i < iMax; i += modules)
                    for (int j = jMin; j < jMax; j += modules)
                    {
                        int run = Math.Min(modules, across - i), fall = Math.Min(modules, down - j);
                        uint way = ColonyPatchSkin.Seed(Seed, 1000 + 64 * i + j);
                        Vector2 a = Vector2.Zero, b = new Vector2(run, fall) / modules;
                        if ((way & 1) != 0)
                            (a.X, b.X) = (1 - a.X, 1 - b.X);
                        if ((way & 2) != 0)
                            (a.Y, b.Y) = (1 - a.Y, 1 - b.Y);
                        Stamp(tile, from + cell * new Vector2(i, j), from + cell * new Vector2(i + run, j + fall), a, b, 0);
                    }
            }

            /// <summary>A quarter picture mirrored about the middle of a round face.</summary>
            public void Round(ColonyTile tile)
            {
                foreach (int x in stackalloc int[] { -1, 1 })
                    foreach (int y in stackalloc int[] { -1, 1 })
                    {
                        var corner = _size * new Vector2(x, y);
                        Stamp(tile, Vector2.Min(corner, Vector2.Zero), Vector2.Max(corner, Vector2.Zero),
                            new Vector2(x < 0 ? 1 : 0, y < 0 ? 1 : 0), new Vector2(x < 0 ? 0 : 1, y < 0 ? 0 : 1), 0);
                    }
            }

            /// <summary>A whole picture over a round face, mirrored by the seed.</summary>
            void Once(ColonyTile tile)
            {
                float left = Seed & 1, top = (Seed >> 1) & 1;
                Stamp(tile, -_size, _size, new Vector2(left, top), new Vector2(1 - left, 1 - top), 0);
            }

            void Plain() => Stamp(ColonyTile.White, _min, _max, new Vector2(0.5f), new Vector2(0.5f), 0);

            /// <summary>A trim of a width along all four edges of a rectangular face, mitred at the corners.</summary>
            void Rim(ColonyTile tile, float width)
            {
                if (Bare)
                    return;
                float w = _size.X, h = _size.Y, d = MathF.Min(width, h / 4);
                Span<Vector2> strip = stackalloc Vector2[4];
                for (int side = 0; side < 4; side++)
                {
                    // Along the top edge, inward down; the others are that turned.
                    float run = side % 2 == 0 ? w : h;
                    strip[0] = new Vector2(0, 0);
                    strip[1] = new Vector2(run, 0);
                    strip[2] = new Vector2(run - d, d);
                    strip[3] = new Vector2(d, d);
                    // Face metres to shares of the picture: along the edge, and in from it.
                    var to = side switch
                    {
                        0 => new Matrix3x2(1 / run, 0, 0, 1 / d, 0, 0),
                        1 => new Matrix3x2(0, -1 / d, 1 / run, 0, 0, w / d),
                        2 => new Matrix3x2(-1 / run, 0, 0, -1 / d, 1, h / d),
                        _ => new Matrix3x2(0, 1 / d, -1 / run, 0, 1, 0),
                    };
                    for (int k = 0; k < 4; k++)
                        strip[k] = side switch
                        {
                            0 => strip[k],
                            1 => new Vector2(w - strip[k].Y, strip[k].X),
                            2 => new Vector2(w - strip[k].X, h - strip[k].Y),
                            _ => new Vector2(strip[k].Y, h - strip[k].X),
                        };
                    Stamp(tile, strip, to, d);
                }
            }

            /// <summary>Puts the part of a picture from <paramref name="uvA"/> to <paramref name="uvB"/> (shares of it) on the rectangle from <paramref name="a"/> to <paramref name="b"/>.</summary>
            void Stamp(ColonyTile tile, Vector2 a, Vector2 b, Vector2 uvA, Vector2 uvB, float feature)
            {
                if (b.X <= _min.X || b.Y <= _min.Y || a.X >= _max.X || a.Y >= _max.Y)
                    return;
                var scale = (uvB - uvA) / (b - a);
                Span<Vector2> box = stackalloc Vector2[4] { a, new Vector2(b.X, a.Y), b, new Vector2(a.X, b.Y) };
                Stamp(tile, box, new Matrix3x2(scale.X, 0, 0, scale.Y, uvA.X - a.X * scale.X, uvA.Y - a.Y * scale.Y), feature);
            }

            /// <summary>Adds the triangle's part inside a convex outline (clockwise on the face, y down), its texture by <paramref name="to"/>
            /// (metres on the face to shares of the picture).</summary>
            void Stamp(ColonyTile tile, ReadOnlySpan<Vector2> outline, Matrix3x2 to, float feature)
            {
                Span<SkinCorner> from = stackalloc SkinCorner[ShipSkin.MaxCorners], kept = stackalloc SkinCorner[ShipSkin.MaxCorners];
                _whole.CopyTo(from);
                int n = 3;
                for (int i = 0; i < outline.Length && n > 0; i++)
                {
                    Vector2 p = outline[i], q = outline[(i + 1) % outline.Length];
                    var outward = Vector2.Normalize(new Vector2(q.Y - p.Y, p.X - q.X));
                    n = ShipSkin.Cut(from[..n], kept, outward, Vector2.Dot(outward, p), true);
                    var swap = from;
                    from = kept;
                    kept = swap;
                }
                if (n == 0)
                    return;
                var picture = ColonyTextureAtlas.Tile(tile);
                var piece = new ColonyPiece
                {
                    Tile = tile, Tone = Tone * picture.Gain, FeatureM = feature,
                    // The denser way of the two: a trim is drawn out along its edge.
                    Detail = MathF.Log2(MathF.Max(1e-3f, MathF.Max(new Vector2(to.M11, to.M21).Length() * picture.Inner.X, new Vector2(to.M12, to.M22).Length() * picture.Inner.Y))),
                };
                for (int k = 0; k < n; k++)
                {
                    var uv = Vector2.Clamp(Vector2.Transform(from[k].Uv, to), Vector2.Zero, Vector2.One);
                    from[k].Uv = picture.Uv(uv.X, uv.Y);
                }
                for (int k = 2; k < n; k++)
                {
                    // Left out: slivers of under a square centimetre.
                    if (Vector3.Cross(from[k - 1].At - from[0].At, from[k].At - from[0].At).LengthSquared() < 4e-8f)
                        continue;
                    piece.A = from[0];
                    piece.B = from[k - 1];
                    piece.C = from[k];
                    Pieces.Add(piece);
                }
            }
        }
    }
}
