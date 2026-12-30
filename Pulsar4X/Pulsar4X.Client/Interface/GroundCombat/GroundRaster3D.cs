using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Threading.Tasks;

namespace Pulsar4X.Client;

/// <summary>What <see cref="GroundRaster3D"/> has to know of a camera, in metres.</summary>
internal interface IGroundRasterCamera
{
    Vector3 Eye { get; }
    Vector3 Ahead { get; }
    Vector3 Right { get; }
    Vector3 Up { get; }
    /// <summary>Pixels to a metre at a metre's distance.</summary>
    float Focal { get; }
    /// <summary>Nothing nearer than this is drawn.</summary>
    float NearM { get; }
    /// <summary>To what it looks at. The haze begins behind that.</summary>
    float Distance { get; }
}

/// <summary>
/// Paints a scene in 3D into a picture on the CPU, with a depth for every pixel. The solid part is painted at twice the size each way and
/// averaged, for smooth edges; what is see-through goes over it far to near: flat marks, lines, clouds and glows. The ground and what stands on it
/// for good are kept, averaged too, and painted again only when the camera moves: until then only the tiles with a solid face in them are averaged
/// again. Bands of rows are painted side by side on all cores.
/// </summary>
/// <remarks>Depths are kept as 1 over the distance, which is linear across the screen; 0 is the sky.</remarks>
internal sealed unsafe class GroundRaster3D
{
    const int BandRows = 16;
    /// <summary>A band is averaged again in tiles this many pixels wide.</summary>
    const int TileColumns = 32;
    /// <summary>How many rows of the ground's mesh, and how many of a list of faces, are worked out together.</summary>
    const int RowsTogether = 8, FacesTogether = 2048;
    /// <summary>Above this many pixels the solid part is not painted larger than it is.</summary>
    const int MostDoubled = 1_500_000;

    struct Face
    {
        public float Ax, Ay, Bx, By, Cy, Long, Upper, Lower;
        public float Q, Qx, Qy, U, Ux, Uy, V, Vx, Vy;
        public uint Colour;
        /// <summary>The rows and columns that it is in.</summary>
        public int From, To, Left, Right;
        /// <summary>Of 16 pixels, how many it covers.</summary>
        public byte Share;
        public bool Picture;
    }

    /// <summary>Which of a number of things are in each band, in the order they come in.</summary>
    sealed class Bands
    {
        int[] _starts = [], _items = [];

        /// <summary>First each is counted, and after <see cref="Counted"/> each is put in.</summary>
        public void Begin(int bands)
        {
            if (_starts.Length != bands + 2)
                _starts = new int[bands + 2];
            Array.Clear(_starts);
        }

        public void Count(int first, int last)
        {
            for (int band = first; band <= last; band++)
                _starts[band + 2]++;
        }

        public void Counted()
        {
            for (int i = 1; i < _starts.Length; i++)
                _starts[i] += _starts[i - 1];
            if (_items.Length < _starts[^1])
                _items = new int[2 * _starts[^1]];
        }

        public void Put(int item, int first, int last)
        {
            for (int band = first; band <= last; band++)
                _items[_starts[band + 1]++] = item;
        }

        public ReadOnlySpan<int> In(int band) => _items.AsSpan(_starts[band], _starts[band + 1] - _starts[band]);
    }

    /// <summary>Faces that are worked out one after another.</summary>
    sealed class FaceList
    {
        public Face[] Faces = new Face[256];
        public int Count;
        public readonly Bands Bands = new();

        public ref Face Next()
        {
            if (Count == Faces.Length)
                Array.Resize(ref Faces, 2 * Count);
            return ref Faces[Count];
        }

        public void Sort(int bands, int rows)
        {
            Bands.Begin(bands);
            for (int i = 0; i < Count; i++)
                Bands.Count(Faces[i].From / rows, (Faces[i].To - 1) / rows);
            Bands.Counted();
            for (int i = 0; i < Count; i++)
                Bands.Put(i, Faces[i].From / rows, (Faces[i].To - 1) / rows);
        }
    }

    enum Kind : byte { Line, Cloud, Glow }

    struct Mark
    {
        public Kind Kind;
        public float Ax, Ay, Bx, By, Aq, Bq, Ar, Br;
        public Vector4 A, B;
        public float Depth, Soft, Turn;
        public int From, To;
    }

    readonly record struct Corner(Vector3 P, float U, float V);

    int _width, _height, _times = 1;
    /// <summary>What stands there for good and that with the rest, as large as they are painted, and the first of them and the picture as they are shown.</summary>
    uint[] _still = [], _solid = [], _stillPicture = [], _picture = [];
    float[] _stillDepth = [], _solidDepth = [], _stillShownDepth = [], _depth = [];
    /// <summary>The faces that stand there for good, in the order they came, of which so many lists are in use; the last may still take single ones.</summary>
    readonly List<FaceList> _stills = new();
    int _stillsUsed;
    bool _takesMore;
    readonly FaceList _faces = new(), _flats = new();
    Vector4[] _flatColours = new Vector4[256];
    Mark[] _marks = new Mark[256];
    int _markCount;
    /// <summary>The marks from the farthest to the nearest, each with its place among them in the lower half.</summary>
    ulong[] _order = [];
    readonly Bands _markBands = new();
    Corner[] _seen = [];
    bool _onStill, _stillPainted;
    IGroundRasterCamera _camera = null!;

    uint[] _ground = [];
    int _groundWidth, _groundHeight;
    Vector2 _groundM;

    static readonly float[] _puff = Puff();
    /// <summary>The sky at the bottom of the picture, which is also the colour of the haze, and at the top. To be set before the first picture.</summary>
    public (Vector3 Low, Vector3 High) SkyColours { get; init; } = (new(0.33f, 0.36f, 0.41f), new(0.09f, 0.11f, 0.15f));

    public int Width => _width;
    public int Height => _height;
    /// <summary>Red in the lowest byte, then green, blue and alpha.</summary>
    public uint[] Pixels => _picture;

    static float[] Puff()
    {
        // Lumps for the clouds, 64 pixels across, that repeat.
        var puff = new float[64 * 64];
        for (int i = 0; i < puff.Length; i++)
            for (int size = 16, salt = 0; size >= 4; size /= 2, salt++)
            {
                float x = i % 64 / (float)size, y = i / 64 / (float)size;
                int c = (int)x, r = (int)y, n = 64 / size;
                float u = x - c, v = y - r;
                (u, v) = (u * u * (3 - 2 * u), v * v * (3 - 2 * v));
                float At(int a, int b) => GroundRelief.Chance(b % n * n + a % n, 200 + salt);
                puff[i] += ((At(c, r) * (1 - u) + At(c + 1, r) * u) * (1 - v) + (At(c, r + 1) * (1 - u) + At(c + 1, r + 1) * u) * v) * size / 28f;
            }
        return puff;
    }

    /// <summary>The picture that lies over the ground, with south at the top, and how many metres of it.</summary>
    public void Ground(Vector3[] colours, int width, int height, Vector2 metres)
    {
        _ground = new uint[width * height];
        for (int i = 0; i < colours.Length; i++)
            _ground[i] = Pack(colours[i]);
        (_groundWidth, _groundHeight, _groundM) = (width, height, metres);
    }

    static uint Pack(Vector3 c)
    {
        c = Vector3.Clamp(c, Vector3.Zero, Vector3.One) * 255 + new Vector3(0.5f);
        return 0xFF000000u | (uint)c.Z << 16 | (uint)c.Y << 8 | (uint)c.X;
    }

    /// <summary>Begins a picture.</summary>
    /// <param name="moved">The camera or what always stands there is not as it was: <paramref name="still"/> is asked for that again.</param>
    public void Begin(IGroundRasterCamera camera, int width, int height, bool moved, Action still)
    {
        _camera = camera;
        int times = width * height > MostDoubled ? 1 : 2;
        if (width != _width || height != _height || times != _times)
        {
            (_width, _height, _times) = (width, height, times);
            int solid = width * height * times * times;
            (_still, _solid, _stillPicture, _picture) = (new uint[solid], new uint[solid], new uint[width * height], new uint[width * height]);
            (_stillDepth, _solidDepth, _stillShownDepth, _depth) = (new float[solid], new float[solid], new float[width * height], new float[width * height]);
            moved = true;
        }
        _faces.Count = _flats.Count = _markCount = 0;
        if (!moved)
            return;
        _stillsUsed = 0;
        _takesMore = false;
        _onStill = true;
        still();
        _onStill = false;
        Parallel.For(0, _stillsUsed, i => _stills[i].Sort(BandCount, BandRows * _times));
        _stillPainted = false;
    }

    int BandCount => (_height + BandRows - 1) / BandRows;

    /// <summary>Begins to collect solid and flat faces for the picture of <paramref name="of"/> on another thread, for <see cref="Take"/>.</summary>
    public void Beside(GroundRaster3D of)
    {
        (_camera, _width, _height, _times) = (of._camera, of._width, of._height, of._times);
        _faces.Count = _flats.Count = _markCount = 0;
    }

    /// <summary>The faces that <paramref name="other"/> has collected, after those here.</summary>
    public void Take(GroundRaster3D other)
    {
        static void Append(FaceList to, FaceList from)
        {
            if (to.Count + from.Count > to.Faces.Length)
                Array.Resize(ref to.Faces, Math.Max(2 * to.Faces.Length, to.Count + from.Count));
            Array.Copy(from.Faces, 0, to.Faces, to.Count, from.Count);
            to.Count += from.Count;
        }
        Append(_faces, other._faces);
        if (_flats.Count + other._flats.Count > _flatColours.Length)
            Array.Resize(ref _flatColours, Math.Max(2 * _flatColours.Length, _flats.Count + other._flats.Count));
        Array.Copy(other._flatColours, 0, _flatColours, _flats.Count, other._flats.Count);
        Append(_flats, other._flats);
    }

    /// <summary>Lists for more faces that stand there for good, after those there are.</summary>
    int NewStills(int lists)
    {
        int first = _stillsUsed;
        _stillsUsed += lists;
        while (_stills.Count < _stillsUsed)
            _stills.Add(new FaceList());
        for (int i = first; i < _stillsUsed; i++)
            _stills[i].Count = 0;
        _takesMore = false;
        return first;
    }

    /// <summary>Where the next single face goes.</summary>
    FaceList Takes()
    {
        if (!_onStill)
            return _faces;
        if (!_takesMore)
            NewStills(1);
        _takesMore = true;
        return _stills[_stillsUsed - 1];
    }

    /// <summary>From metres to how far to the right, down and ahead of the camera.</summary>
    Vector3 Seen(Vector3 p)
    {
        var from = p - _camera.Eye;
        return new Vector3(Vector3.Dot(from, _camera.Right), -Vector3.Dot(from, _camera.Up), Vector3.Dot(from, _camera.Ahead));
    }

    /// <summary>A mesh of squares with the picture of the ground on it, by row from the south. It stands there for good.</summary>
    public void Terrain(Vector3[] corners, int columns, int rows)
    {
        if (_seen.Length < corners.Length)
            _seen = new Corner[corners.Length];
        Parallel.For(0, rows, r =>
        {
            for (int c = 0; c < columns; c++)
            {
                var p = corners[r * columns + c];
                _seen[r * columns + c] = new Corner(Seen(p), p.X / _groundM.X * _groundWidth, p.Y / _groundM.Y * _groundHeight);
            }
        });
        int lists = (rows - 1 + RowsTogether - 1) / RowsTogether, first = NewStills(lists);
        Parallel.For(0, lists, i =>
        {
            var to = _stills[first + i];
            for (int r = i * RowsTogether; r < Math.Min(rows - 1, (i + 1) * RowsTogether); r++)
                for (int c = 0; c + 1 < columns; c++)
                {
                    int at = r * columns + c;
                    Add(to, _seen[at], _seen[at + 1], _seen[at + columns + 1], 0, 16, true);
                    Add(to, _seen[at], _seen[at + columns + 1], _seen[at + columns], 0, 16, true);
                }
        });
    }

    /// <summary>Many solid faces that stand there for good, each as with <see cref="Solid"/>.</summary>
    public void Solids(List<(Vector3 A, Vector3 B, Vector3 C, Vector3 Colour)> faces)
    {
        int lists = (faces.Count + FacesTogether - 1) / FacesTogether, first = NewStills(lists);
        Parallel.For(0, lists, i =>
        {
            foreach (var (a, b, c, colour) in CollectionsMarshal.AsSpan(faces).Slice(i * FacesTogether, Math.Min(FacesTogether, faces.Count - i * FacesTogether)))
                Solid(_stills[first + i], a, b, c, colour, 1);
        });
    }

    /// <summary>A solid face, seen from the side on which its corners go round to the left.</summary>
    /// <param name="alpha">Below 1 only this share of its pixels is painted.</param>
    public void Solid(Vector3 a, Vector3 b, Vector3 c, Vector3 colour, float alpha = 1) => Solid(Takes(), a, b, c, colour, alpha);

    void Solid(FaceList to, Vector3 a, Vector3 b, Vector3 c, Vector3 colour, float alpha)
    {
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), _camera.Eye - a) <= 0)
            return;
        Add(to, new Corner(Seen(a), 0, 0), new Corner(Seen(b), 0, 0), new Corner(Seen(c), 0, 0), Pack(colour), (byte)Math.Clamp((int)MathF.Round(16 * alpha), 0, 16), false);
    }

    void Add(FaceList to, in Corner a, in Corner b, in Corner c, uint colour, byte share, bool picture)
    {
        float near = _camera.NearM;
        if (a.P.Z >= near && b.P.Z >= near && c.P.Z >= near)
        {
            Put(to, a, b, c, colour, share, picture);
            return;
        }
        // Cut off what is too near.
        Span<Corner> from = [a, b, c], kept = stackalloc Corner[4];
        int count = 0;
        for (int i = 0; i < 3; i++)
        {
            Corner p = from[i], q = from[(i + 1) % 3];
            if (p.P.Z >= near)
                kept[count++] = p;
            if (p.P.Z >= near != q.P.Z >= near)
            {
                float at = (near - p.P.Z) / (q.P.Z - p.P.Z);
                kept[count++] = new Corner(Vector3.Lerp(p.P, q.P, at) with { Z = near }, p.U + (q.U - p.U) * at, p.V + (q.V - p.V) * at);
            }
        }
        for (int i = 2; i < count; i++)
            Put(to, kept[0], kept[i - 1], kept[i], colour, share, picture);
    }

    void Put(FaceList to, in Corner a, in Corner b, in Corner c, uint colour, byte share, bool picture)
    {
        ref var face = ref to.Next();
        if (Set(ref face, a, b, c, _times, 0, picture))
        {
            face.Colour = colour;
            face.Share = share;
            to.Count++;
        }
    }

    /// <summary>Works a face out for painting. False when none of it is in the picture.</summary>
    /// <param name="nearer">By what share it is taken to be nearer than it is, for marks on a surface.</param>
    /// <param name="picture">It shows the picture of the ground, and not a colour.</param>
    bool Set(ref Face f, in Corner a, in Corner b, in Corner c, int times, float nearer, bool picture)
    {
        float focal = _camera.Focal * times, midX = _width * times / 2f, midY = _height * times / 2f;
        double aq = 1.0 / a.P.Z, bq = 1.0 / b.P.Z, cq = 1.0 / c.P.Z;
        double ax = midX + a.P.X * focal * aq, ay = midY + a.P.Y * focal * aq, bx = midX + b.P.X * focal * bq, by = midY + b.P.Y * focal * bq, cx = midX + c.P.X * focal * cq, cy = midY + c.P.Y * focal * cq;
        double left = Math.Min(ax, Math.Min(bx, cx)), right = Math.Max(ax, Math.Max(bx, cx));
        if (right <= 0 || left >= _width * times)
            return false;
        f.From = (int)Math.Max(0, Math.Ceiling(Math.Min(ay, Math.Min(by, cy)) - 0.5));
        f.To = (int)Math.Min(_height * times, Math.Ceiling(Math.Max(ay, Math.Max(by, cy)) - 0.5));
        if (f.From >= f.To)
            return false;
        (f.Left, f.Right) = ((int)Math.Max(0, left), (int)Math.Min(_width * times, Math.Ceiling(right)));
        double area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
        if (!(Math.Abs(area) > 1e-6))
            return false;
        // A value given at the corners, as a plane across the screen.
        void Plane(double va, double vb, double vc, out float v, out float x, out float y)
        {
            double dx = ((vb - va) * (cy - ay) - (vc - va) * (by - ay)) / area, dy = ((vc - va) * (bx - ax) - (vb - va) * (cx - ax)) / area;
            (v, x, y) = ((float)(va - dx * ax - dy * ay), (float)dx, (float)dy);
        }
        Plane(aq * (1 + nearer), bq * (1 + nearer), cq * (1 + nearer), out f.Q, out f.Qx, out f.Qy);
        f.Picture = picture;
        if (picture)
        {
            Plane(a.U * aq, b.U * bq, c.U * cq, out f.U, out f.Ux, out f.Uy);
            Plane(a.V * aq, b.V * bq, c.V * cq, out f.V, out f.Vx, out f.Vy);
        }
        // From here on the corners go from the top down.
        if (by < ay)
            (ax, ay, bx, by) = (bx, by, ax, ay);
        if (cy < by)
            (bx, by, cx, cy) = (cx, cy, bx, by);
        if (by < ay)
            (ax, ay, bx, by) = (bx, by, ax, ay);
        (f.Ax, f.Ay, f.Bx, f.By, f.Cy) = ((float)ax, (float)ay, (float)bx, (float)by, (float)cy);
        f.Long = (float)((cx - ax) / (cy - ay));
        f.Upper = by > ay ? (float)((bx - ax) / (by - ay)) : 0;
        f.Lower = cy > by ? (float)((cx - bx) / (cy - by)) : 0;
        return true;
    }

    // ----- what is see-through -----

    ref Mark NewMark(Kind kind, float depth)
    {
        if (_markCount == _marks.Length)
            Array.Resize(ref _marks, 2 * _markCount);
        ref var mark = ref _marks[_markCount++];
        mark = default;
        mark.Kind = kind;
        mark.Depth = depth;
        return ref mark;
    }

    /// <summary>A see-through face that lies on the ground, under all the other marks, and over those that came before it.</summary>
    public void Flat(Vector3 a, Vector3 b, Vector3 c, Vector4 colour)
    {
        Vector3 pa = Seen(a), pb = Seen(b), pc = Seen(c);
        float near = _camera.NearM;
        if (pa.Z < near || pb.Z < near || pc.Z < near || colour.W <= 0)
            return;
        if (!Set(ref _flats.Next(), new Corner(pa, 0, 0), new Corner(pb, 0, 0), new Corner(pc, 0, 0), 1, 0.006f, false))
            return;
        if (_flats.Count == _flatColours.Length)
            Array.Resize(ref _flatColours, 2 * _flats.Count);
        _flatColours[_flats.Count++] = colour;
    }

    /// <summary>A line through the air.</summary>
    /// <param name="wide">Pixels across.</param>
    public void Line(Vector3 a, Vector3 b, Vector4 colourA, Vector4 colourB, float wide)
    {
        Vector3 pa = Seen(a), pb = Seen(b);
        float near = _camera.NearM;
        if (pa.Z < near && pb.Z < near || colourA.W <= 0 && colourB.W <= 0)
            return;
        if (pa.Z < near)
        {
            float at = (near - pa.Z) / (pb.Z - pa.Z);
            (pa, colourA) = (Vector3.Lerp(pa, pb, at) with { Z = near }, Vector4.Lerp(colourA, colourB, at));
        }
        else if (pb.Z < near)
        {
            float at = (near - pb.Z) / (pa.Z - pb.Z);
            (pb, colourB) = (Vector3.Lerp(pb, pa, at) with { Z = near }, Vector4.Lerp(colourB, colourA, at));
        }
        ref var m = ref NewMark(Kind.Line, (pa.Z + pb.Z) / 2);
        (m.Aq, m.Bq) = (1 / pa.Z, 1 / pb.Z);
        (m.Ax, m.Ay, m.Bx, m.By) = (_width / 2f + pa.X * _camera.Focal * m.Aq, _height / 2f + pa.Y * _camera.Focal * m.Aq, _width / 2f + pb.X * _camera.Focal * m.Bq, _height / 2f + pb.Y * _camera.Focal * m.Bq);
        (m.A, m.B, m.Ar) = (colourA, colourB, wide / 2);
        Rows(ref m, MathF.Min(m.Ay, m.By) - m.Ar - 1, MathF.Max(m.Ay, m.By) + m.Ar + 1);
    }

    void Rows(ref Mark m, float from, float to)
    {
        m.From = (int)Math.Clamp(from, 0, _height);
        m.To = (int)Math.Clamp(to + 1, 0, _height);
        if (m.From >= m.To)
            _markCount--;
    }

    /// <summary>A soft cloud, that ends softly too where it meets something solid.</summary>
    /// <param name="turn">Which part of the lumps it shows.</param>
    public void Cloud(Vector3 at, float radiusM, Vector4 colour, float turn) => Round(Kind.Cloud, at, radiusM, 0, colour, turn);

    /// <summary>A light, added to what is behind it, at least so many pixels in radius.</summary>
    public void Glow(Vector3 at, float radiusM, float leastPx, Vector4 colour) => Round(Kind.Glow, at, radiusM, leastPx, colour, 0);

    void Round(Kind kind, Vector3 at, float radiusM, float leastPx, Vector4 colour, float turn)
    {
        var p = Seen(at);
        // One goes softly away before the camera is in it.
        colour.W *= Math.Clamp((p.Z - _camera.NearM) / (radiusM + 1), 0, 1);
        if (p.Z < _camera.NearM || colour.W <= 0.004f)
            return;
        float q = 1 / p.Z, radius = MathF.Max(leastPx, radiusM * _camera.Focal * q), x = _width / 2f + p.X * _camera.Focal * q, y = _height / 2f + p.Y * _camera.Focal * q;
        if (x + radius < 0 || x - radius > _width)
            return;
        ref var m = ref NewMark(kind, p.Z);
        (m.Ax, m.Ay, m.Ar, m.Aq, m.A, m.Turn) = (x, y, radius, q, colour, turn);
        m.Soft = 1 / MathF.Max(radiusM * 0.7f, 1);
        Rows(ref m, y - radius, y + radius);
    }

    // ----- painting -----

    public void Paint()
    {
        _faces.Sort(BandCount, BandRows * _times);
        _flats.Sort(BandCount, BandRows);
        if (_order.Length < _markCount)
            _order = new ulong[2 * _markCount];
        // Far ones first, and of two as far away the one that came first. All depths are above 0, where the bits of a float go up with it.
        for (int i = 0; i < _markCount; i++)
            _order[i] = (ulong)~BitConverter.SingleToUInt32Bits(_marks[i].Depth) << 32 | (uint)i;
        Array.Sort(_order, 0, _markCount);
        _markBands.Begin(BandCount);
        for (int i = 0; i < _markCount; i++)
            _markBands.Count(_marks[i].From / BandRows, (_marks[i].To - 1) / BandRows);
        _markBands.Counted();
        for (int i = 0; i < _markCount; i++)
        {
            int mark = (int)(uint)_order[i];
            _markBands.Put(mark, _marks[mark].From / BandRows, (_marks[mark].To - 1) / BandRows);
        }
        Parallel.For(0, BandCount, Band);
        _stillPainted = true;
    }

    void Band(int band)
    {
        int from = band * BandRows, to = Math.Min(_height, from + BandRows), wide = _width * _times, top = from * _times, bottom = to * _times;
        fixed (uint* still = _still, solid = _solid, ground = _ground, stillPicture = _stillPicture, picture = _picture)
        fixed (float* stillDepth = _stillDepth, solidDepth = _solidDepth, stillShownDepth = _stillShownDepth, shownDepth = _depth)
        {
            if (!_stillPainted)
            {
                for (int y = top; y < bottom; y++)
                {
                    new Span<uint>(still + y * wide, wide).Fill(Pack(Sky(y / (float)_times)));
                    new Span<float>(stillDepth + y * wide, wide).Clear();
                }
                for (int i = 0; i < _stillsUsed; i++)
                    foreach (int face in _stills[i].Bands.In(band))
                        Fill(ref _stills[i].Faces[face], still, stillDepth, ground, wide, top, bottom);
                Average(still, stillDepth, stillPicture, stillShownDepth, from, to, 0, _width);
            }
            int shown = from * _width, length = (to - from) * _width;
            new Span<uint>(stillPicture + shown, length).CopyTo(new Span<uint>(picture + shown, length));
            new Span<float>(stillShownDepth + shown, length).CopyTo(new Span<float>(shownDepth + shown, length));

            // Only the tiles in which something else stands are made anew.
            var faces = _faces.Bands.In(band);
            int tiles = (_width + TileColumns - 1) / TileColumns;
            Span<bool> touched = stackalloc bool[tiles];
            touched.Clear();
            foreach (int face in faces)
            {
                ref var f = ref _faces.Faces[face];
                touched[(f.Left / _times / TileColumns)..((f.Right - 1) / _times / TileColumns + 1)].Fill(true);
            }
            for (int tile = 0; tile < tiles; tile++)
                if (touched[tile])
                    for (int y = top; y < bottom; y++)
                    {
                        int at = y * wide + tile * TileColumns * _times, count = (Math.Min(_width, (tile + 1) * TileColumns) - tile * TileColumns) * _times;
                        new Span<uint>(still + at, count).CopyTo(new Span<uint>(solid + at, count));
                        new Span<float>(stillDepth + at, count).CopyTo(new Span<float>(solidDepth + at, count));
                    }
            foreach (int face in faces)
                Fill(ref _faces.Faces[face], solid, solidDepth, ground, wide, top, bottom);
            for (int tile = 0; tile < tiles; tile++)
                if (touched[tile])
                    Average(solid, solidDepth, picture, shownDepth, from, to, tile * TileColumns, Math.Min(_width, (tile + 1) * TileColumns));
        }
        foreach (int flat in _flats.Bands.In(band))
            FillFlat(ref _flats.Faces[flat], _flatColours[flat], Math.Max(from, _flats.Faces[flat].From), Math.Min(to, _flats.Faces[flat].To));
        foreach (int item in _markBands.In(band))
        {
            ref var mark = ref _marks[item];
            int first = Math.Max(from, mark.From), last = Math.Min(to, mark.To);
            if (mark.Kind == Kind.Line)
                FillLine(ref mark, first, last);
            else
                FillRound(ref mark, first, last);
        }
    }

    Vector3 Sky(float y) => Vector3.Lerp(SkyColours.High, SkyColours.Low, Math.Clamp(y / _height, 0, 1));

    void Fill(ref Face f, uint* pixels, float* depths, uint* ground, int wide, int top, int bottom)
    {
        // The 16 pixels of a 4 by 4 square in an order that spreads them.
        var steps = Vector256.Create(0f, 1, 2, 3, 4, 5, 6, 7);
        ReadOnlySpan<byte> spread = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];
        for (int y = Math.Max(top, f.From), last = Math.Min(bottom, f.To); y < last; y++)
        {
            float middle = y + 0.5f, a = f.Ax + f.Long * (middle - f.Ay), b = middle < f.By ? f.Ax + f.Upper * (middle - f.Ay) : f.Bx + f.Lower * (middle - f.By);
            int x = (int)MathF.Ceiling(Math.Clamp(MathF.Min(a, b), f.Left, f.Right) - 0.5f), end = (int)MathF.Ceiling(Math.Clamp(MathF.Max(a, b), f.Left, f.Right) - 0.5f);
            if (x >= end)
                continue;
            uint* pixel = pixels + y * wide;
            float* depth = depths + y * wide;
            float q = f.Q + f.Qy * middle + f.Qx * (x + 0.5f);
            if (f.Picture)
            {
                float u = f.U + f.Uy * middle + f.Ux * (x + 0.5f), v = f.V + f.Vy * middle + f.Vx * (x + 0.5f);
                // Eight at once; those beyond the face's end stay as they are.
                for (; x < end && x + 8 <= wide; x += 8, q += 8 * f.Qx, u += 8 * f.Ux, v += 8 * f.Vx)
                {
                    var qs = Vector256.Create(q) + steps * f.Qx;
                    var before = Vector256.Load(depth + x);
                    var nearer = Vector256.GreaterThan(qs, before) & Vector256.LessThan(steps, Vector256.Create((float)(end - x)));
                    if (nearer == Vector256<float>.Zero)
                        continue;
                    var texels = Texels(ground, (Vector256.Create(u) + steps * f.Ux) / qs, (Vector256.Create(v) + steps * f.Vx) / qs);
                    Vector256.ConditionalSelect(nearer, qs, before).Store(depth + x);
                    Vector256.ConditionalSelect(nearer.AsUInt32(), texels, Vector256.Load(pixel + x)).Store(pixel + x);
                }
                for (; x < end; x++, q += f.Qx, u += f.Ux, v += f.Vx)
                    if (q > depth[x])
                    {
                        depth[x] = q;
                        pixel[x] = Texel(ground, u / q, v / q);
                    }
            }
            else
                for (; x < end; x++, q += f.Qx)
                    if (q > depth[x] && (f.Share == 16 || spread[(y & 3) * 4 + (x & 3)] < f.Share))
                    {
                        depth[x] = q;
                        pixel[x] = f.Colour;
                    }
        }
    }

    /// <summary>The ground's picture between its pixels.</summary>
    uint Texel(uint* ground, float u, float v)
    {
        u = Math.Clamp(u - 0.5f, 0, _groundWidth - 1.001f);
        v = Math.Clamp(v - 0.5f, 0, _groundHeight - 1.001f);
        int x = (int)u, y = (int)v;
        uint across = (uint)((u - x) * 256), down = (uint)((v - y) * 256);
        uint* p = ground + y * _groundWidth + x;
        return Mix(Mix(p[0], p[1], across), Mix(p[_groundWidth], p[_groundWidth + 1], across), down);
    }

    static uint Mix(uint a, uint b, uint share)
        => ((a & 0xFF00FF) * (256 - share) + (b & 0xFF00FF) * share >> 8 & 0xFF00FF) | ((a >> 8 & 0xFF00FF) * (256 - share) + (b >> 8 & 0xFF00FF) * share & 0xFF00FF00);

    /// <summary>As <see cref="Texel"/>, for eight places.</summary>
    Vector256<uint> Texels(uint* ground, Vector256<float> u, Vector256<float> v)
    {
        var half = Vector256.Create(0.5f);
        u = Vector256.Min(Vector256.Max(u - half, Vector256<float>.Zero), Vector256.Create(_groundWidth - 1.001f));
        v = Vector256.Min(Vector256.Max(v - half, Vector256<float>.Zero), Vector256.Create(_groundHeight - 1.001f));
        Vector256<int> x = Vector256.ConvertToInt32(u), y = Vector256.ConvertToInt32(v);
        var across = Vector256.ConvertToInt32((u - Vector256.ConvertToSingle(x)) * 256).AsUInt32();
        var down = Vector256.ConvertToInt32((v - Vector256.ConvertToSingle(y)) * 256).AsUInt32();
        var at = y * _groundWidth + x;
        float* here = (float*)ground, below = here + _groundWidth;
        return Mix(Mix(Pick(here, at).AsUInt32(), Pick(here + 1, at).AsUInt32(), across), Mix(Pick(below, at).AsUInt32(), Pick(below + 1, at).AsUInt32(), across), down);
    }

    static Vector256<uint> Mix(Vector256<uint> a, Vector256<uint> b, Vector256<uint> share)
    {
        Vector256<uint> twoBytes = Vector256.Create(0xFF00FFu), left = Vector256.Create(256u) - share;
        return (((a & twoBytes) * left + (b & twoBytes) * share) >>> 8 & twoBytes) | (((a >>> 8 & twoBytes) * left + (b >>> 8 & twoBytes) * share) & ~twoBytes);
    }

    /// <summary>From the size it was painted at to that of the picture, with haze over what is far.</summary>
    void Average(uint* solid, float* solidDepth, uint* picture, float* shownDepth, int from, int to, int left, int right)
    {
        int wide = _width * _times;
        float hazeFrom = _camera.Distance * 1.1f, haze = 0.5f / (_camera.Distance * 2 + 3000);
        for (int y = from; y < to; y++)
        {
            int x = left;
            for (; _times == 2 && x + 8 <= right; x += 8)
            {
                uint* above = solid + 2 * (y * wide + x), below = above + wide;
                float* depthAbove = solidDepth + 2 * (y * wide + x), depthBelow = depthAbove + wide;
                Vector256<uint> a = Vector256.Load(above), b = Vector256.Load(above + 8), c = Vector256.Load(below), d = Vector256.Load(below + 8);
                var depths = Paired(Vector256.MaxNative(Vector256.Load(depthAbove), Vector256.Load(depthBelow)), Vector256.MaxNative(Vector256.Load(depthAbove + 8), Vector256.Load(depthBelow + 8)));
                depths.Store(shownDepth + y * _width + x);
                var far = Vector256<float>.One / depths;
                var share = Vector256.MinNative(Vector256.Create(0.55f), (far - Vector256.Create(hazeFrom)) * haze);
                share &= Vector256.GreaterThan(depths, Vector256<float>.Zero) & Vector256.GreaterThan(far, Vector256.Create(hazeFrom));
                var colour = Vector256.Create(0xFF000000u);
                for (int part = 0; part < 3; part++)
                {
                    var low = Vector256.Create(255u);
                    int shift = 8 * part;
                    Vector256<uint> first = (a >>> shift & low) + (c >>> shift & low), second = (b >>> shift & low) + (d >>> shift & low);
                    colour |= Bits(Vector256.Lerp(Vector256.ConvertToSingle(Paired(first, second).AsInt32()) / 1020, Vector256.Create(SkyColours.Low[part]), share)) << shift;
                }
                colour.Store(picture + y * _width + x);
            }
            for (; x < right; x++)
            {
                uint red = 0, green = 0, blue = 0;
                float depth = 0;
                for (int j = 0; j < _times; j++)
                    for (int i = 0; i < _times; i++)
                    {
                        int at = (y * _times + j) * wide + x * _times + i;
                        uint c = solid[at];
                        red += c & 255;
                        green += c >> 8 & 255;
                        blue += c >> 16 & 255;
                        depth = MathF.Max(depth, solidDepth[at]);
                    }
                int here = y * _width + x;
                shownDepth[here] = depth;
                var colour = new Vector3(red, green, blue) / (255f * _times * _times);
                if (depth > 0 && 1 / depth > hazeFrom)
                    colour = Vector3.Lerp(colour, SkyColours.Low, MathF.Min(0.55f, (1 / depth - hazeFrom) * haze));
                picture[here] = Pack(colour);
            }
        }
    }

    /// <summary>Each two that lie side by side in sixteen small numbers added up.</summary>
    static Vector256<uint> Paired(Vector256<uint> first, Vector256<uint> second)
        => Vector256.Narrow(first.AsUInt64() + (first.AsUInt64() >>> 32), second.AsUInt64() + (second.AsUInt64() >>> 32));

    /// <summary>The larger of each two that lie side by side in sixteen numbers.</summary>
    static Vector256<float> Paired(Vector256<float> first, Vector256<float> second)
        => Vector256.Narrow(Vector256.MaxNative(first, (first.AsUInt64() >>> 32).AsSingle()).AsUInt64(), Vector256.MaxNative(second, (second.AsUInt64() >>> 32).AsSingle()).AsUInt64()).AsSingle();

    void Blend(int at, Vector4 colour, float share)
    {
        uint c = _picture[at];
        var under = new Vector3(c & 255, c >> 8 & 255, c >> 16 & 255) / 255;
        _picture[at] = Pack(Vector3.Lerp(under, new Vector3(colour.X, colour.Y, colour.Z), MathF.Min(1, colour.W * share)));
    }

    void FillFlat(ref Face f, Vector4 colour, int from, int to)
    {
        for (int y = from; y < to; y++)
        {
            float middle = y + 0.5f, a = f.Ax + f.Long * (middle - f.Ay), b = middle < f.By ? f.Ax + f.Upper * (middle - f.Ay) : f.Bx + f.Lower * (middle - f.By);
            int x = (int)MathF.Ceiling(Math.Clamp(MathF.Min(a, b), f.Left, f.Right) - 0.5f), end = (int)MathF.Ceiling(Math.Clamp(MathF.Max(a, b), f.Left, f.Right) - 0.5f);
            float q = f.Q + f.Qy * middle + f.Qx * (x + 0.5f);
            for (int at = y * _width + x; x < end; x++, at++, q += f.Qx)
                if (q >= _depth[at])
                    Blend(at, colour, 1);
        }
    }

    void FillLine(ref Mark m, int from, int to)
    {
        Vector2 a = new(m.Ax, m.Ay), way = new Vector2(m.Bx, m.By) - a;
        float length = way.Length(), reach = m.Ar + 0.5f;
        var along = length > 1e-3f ? way / length : Vector2.UnitX;
        for (int y = from; y < to; y++)
        {
            float left = MathF.Min(m.Ax, m.Bx) - reach, right = MathF.Max(m.Ax, m.Bx) + reach;
            if (MathF.Abs(along.Y) > 0.01f)
            {
                // Where the line crosses this row, and how far to both sides it covers it.
                float x = m.Ax + (y + 0.5f - m.Ay) * along.X / along.Y, half = reach / MathF.Abs(along.Y) + 1;
                (left, right) = (MathF.Max(left, x - half), MathF.Min(right, x + half));
            }
            int end = (int)Math.Clamp(right + 1, 0, _width);
            for (int x = (int)Math.Clamp(left, 0, _width); x < end; x++)
            {
                var off = new Vector2(x + 0.5f, y + 0.5f) - a;
                float share = Math.Clamp(Vector2.Dot(off, along), 0, length), cover = MathF.Min(1, reach - Vector2.Distance(off, along * share));
                if (cover <= 0)
                    continue;
                share = length > 1e-3f ? share / length : 0;
                int at = y * _width + x;
                if ((m.Aq + (m.Bq - m.Aq) * share) * 1.004f >= _depth[at])
                    Blend(at, Vector4.Lerp(m.A, m.B, share), cover * MathF.Min(1, 2 * m.Ar));
            }
        }
    }

    /// <summary>Eight numbers of a list at once.</summary>
    static Vector256<float> Pick(float* list, Vector256<int> at) => Avx2.IsSupported ? Avx2.GatherVector256(list, at, 4)
        : Vector256.Create(list[at[0]], list[at[1]], list[at[2]], list[at[3]], list[at[4]], list[at[5]], list[at[6]], list[at[7]]);

    /// <summary>A colour from 0 to 1 as it is in a pixel, eight at once.</summary>
    static Vector256<uint> Bits(Vector256<float> colour)
        => Vector256.ConvertToInt32(Vector256.Min(Vector256.Max(colour, Vector256<float>.Zero), Vector256<float>.One) * 255 + Vector256.Create(0.5f)).AsUInt32();

    /// <summary>A cloud or a glow, eight pixels at once: smoke that fills the picture is most of the work in it.</summary>
    void FillRound(ref Mark m, int from, int to)
    {
        bool cloud = m.Kind == Kind.Cloud;
        float own = 1 / m.Aq, one = 1 / m.Ar;
        var steps = Vector256.Create(0f, 1, 2, 3, 4, 5, 6, 7);
        // The last pixels of a row, when they are fewer than eight: what comes after them may be another band's.
        uint* lastPixels = stackalloc uint[8];
        float* lastDepths = stackalloc float[8];
        fixed (uint* picture = _picture)
        fixed (float* depths = _depth, puff = _puff)
            for (int y = from; y < to; y++)
            {
                float v = (y + 0.5f - m.Ay) * one, half = m.Ar * MathF.Sqrt(MathF.Max(0, 1 - v * v));
                float down = (v + m.Turn * 5) * 22 + 640, below = down - (int)down;
                float* lumpsAbove = puff + ((int)down & 63) * 64, lumpsBelow = puff + ((int)down + 1 & 63) * 64;
                int end = (int)Math.Clamp(m.Ax + half + 1, 0, _width);
                for (int x = (int)Math.Clamp(m.Ax - half, 0, _width); x < end; x += 8)
                {
                    int count = Math.Min(8, end - x);
                    uint* pixels = picture + y * _width + x;
                    float* depth = depths + y * _width + x;
                    if (count < 8)
                    {
                        new Span<uint>(pixels, count).CopyTo(new Span<uint>(lastPixels, 8));
                        new Span<float>(depth, count).CopyTo(new Span<float>(lastDepths, 8));
                    }
                    var u = (Vector256.Create((float)x) + steps + Vector256.Create(0.5f) - Vector256.Create(m.Ax)) * one;
                    var falls = Vector256<float>.One - u * u - Vector256.Create(v * v);
                    var near = Vector256.Load(count < 8 ? lastDepths : depth);
                    var front = (Vector256<float>.One / near - Vector256.Create(own)) * m.Soft + Vector256.Create(cloud ? 0.35f : 1);
                    front = Vector256.ConditionalSelect(Vector256.GreaterThan(near, Vector256<float>.Zero), Vector256.Min(Vector256.Max(front, Vector256<float>.Zero), Vector256<float>.One), Vector256<float>.One);
                    var painted = Vector256.GreaterThan(falls, Vector256<float>.Zero) & Vector256.GreaterThan(front, Vector256<float>.Zero);
                    if (painted == Vector256<float>.Zero)
                        continue;
                    var under = Vector256.Load(count < 8 ? lastPixels : pixels);
                    var low = Vector256.Create(255u);
                    var red = Vector256.ConvertToSingle((under & low).AsInt32()) / 255;
                    var green = Vector256.ConvertToSingle((under >>> 8 & low).AsInt32()) / 255;
                    var blue = Vector256.ConvertToSingle((under >>> 16 & low).AsInt32()) / 255;
                    if (cloud)
                    {
                        var across = (u + Vector256.Create(m.Turn * 9)) * 22 + Vector256.Create(640f);
                        var column = Vector256.ConvertToInt32(across);
                        var right = across - Vector256.ConvertToSingle(column);
                        var left = Vector256<float>.One - right;
                        var next = column + Vector256<int>.One & Vector256.Create(63);
                        column &= Vector256.Create(63);
                        var lumps = (Pick(lumpsAbove, column) * left + Pick(lumpsAbove, next) * right) * (1 - below) + (Pick(lumpsBelow, column) * left + Pick(lumpsBelow, next) * right) * below;
                        var light = Vector256.Create(0.92f - 0.2f * v) + 0.22f * (lumps - Vector256.Create(0.5f));
                        var share = front * Vector256.Min(Vector256<float>.One, falls * (Vector256.Create(0.55f) + 1.3f * lumps));
                        share = Vector256.Min(Vector256<float>.One, m.A.W * share);
                        red = Vector256.Lerp(red, m.A.X * light, share);
                        green = Vector256.Lerp(green, m.A.Y * light, share);
                        blue = Vector256.Lerp(blue, m.A.Z * light, share);
                    }
                    else
                    {
                        var light = m.A.W * front * falls * falls;
                        red += m.A.X * light;
                        green += m.A.Y * light;
                        blue += m.A.Z * light;
                    }
                    var colour = Vector256.Create(0xFF000000u) | Bits(blue) << 16 | Bits(green) << 8 | Bits(red);
                    colour = Vector256.ConditionalSelect(painted.AsUInt32(), colour, under);
                    if (count == 8)
                        colour.Store(pixels);
                    else
                    {
                        colour.Store(lastPixels);
                        new Span<uint>(lastPixels, count).CopyTo(new Span<uint>(pixels, count));
                    }
                }
            }
    }

    /// <summary>The distance of what is solid at a pixel, or infinity for the sky.</summary>
    internal float DepthAt(int x, int y) => _depth[y * _width + x] is > 0 and var q ? 1 / q : float.PositiveInfinity;
}
