using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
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
/// for good are kept, and painted again only when the camera moves. Bands of rows are painted side by side on all cores.
/// </summary>
/// <remarks>Depths are kept as 1 over the distance, which is linear across the screen; 0 is the sky.</remarks>
internal sealed unsafe class GroundRaster3D
{
    const int BandRows = 16;
    /// <summary>Above this many pixels the solid part is not painted larger than it is.</summary>
    const int MostDoubled = 1_500_000;

    struct Face
    {
        public float Ax, Ay, Bx, By, Cy, Long, Upper, Lower;
        public float Q, Qx, Qy, U, Ux, Uy, V, Vx, Vy;
        public uint Colour;
        public int From, To;
        /// <summary>Of 16 pixels, how many it covers.</summary>
        public byte Share;
        public bool Picture;
    }

    enum Kind : byte { Flat, Line, Cloud, Glow }

    struct Mark
    {
        public Kind Kind;
        /// <summary>For a flat mark its place among the flat faces.</summary>
        public int Flat;
        public float Ax, Ay, Bx, By, Aq, Bq, Ar, Br;
        public Vector4 A, B;
        public float Depth, Soft, Turn;
        public int From, To;
    }

    readonly record struct Corner(Vector3 P, float U, float V);

    int _width, _height, _times = 1;
    uint[] _still = [], _solid = [], _picture = [];
    float[] _stillDepth = [], _solidDepth = [], _depth = [];
    Face[] _stillFaces = new Face[1024], _faces = new Face[1024], _flats = new Face[256];
    int _stillCount, _count, _flatCount;
    Mark[] _marks = new Mark[256];
    int _markCount;
    int[] _order = [];
    float[] _keys = [];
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
            (_still, _solid, _picture) = (new uint[solid], new uint[solid], new uint[width * height]);
            (_stillDepth, _solidDepth, _depth) = (new float[solid], new float[solid], new float[width * height]);
            moved = true;
        }
        _count = _flatCount = _markCount = 0;
        if (!moved)
            return;
        _stillCount = 0;
        _onStill = true;
        still();
        _onStill = false;
        _stillPainted = false;
    }

    /// <summary>From metres to how far to the right, down and ahead of the camera.</summary>
    Vector3 Seen(Vector3 p)
    {
        var from = p - _camera.Eye;
        return new Vector3(Vector3.Dot(from, _camera.Right), -Vector3.Dot(from, _camera.Up), Vector3.Dot(from, _camera.Ahead));
    }

    /// <summary>A mesh of squares with the picture of the ground on it, by row from the south.</summary>
    public void Terrain(Vector3[] corners, int columns, int rows)
    {
        var seen = new Corner[corners.Length];
        Parallel.For(0, rows, r =>
        {
            for (int c = 0; c < columns; c++)
            {
                var p = corners[r * columns + c];
                seen[r * columns + c] = new Corner(Seen(p), p.X / _groundM.X * _groundWidth, p.Y / _groundM.Y * _groundHeight);
            }
        });
        for (int r = 0; r + 1 < rows; r++)
            for (int c = 0; c + 1 < columns; c++)
            {
                int at = r * columns + c;
                Add(seen[at], seen[at + 1], seen[at + columns + 1], 0, 16, true);
                Add(seen[at], seen[at + columns + 1], seen[at + columns], 0, 16, true);
            }
    }

    /// <summary>A solid face, seen from the side on which its corners go round to the left.</summary>
    /// <param name="alpha">Below 1 only this share of its pixels is painted.</param>
    public void Solid(Vector3 a, Vector3 b, Vector3 c, Vector3 colour, float alpha = 1)
    {
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), _camera.Eye - a) <= 0)
            return;
        Add(new Corner(Seen(a), 0, 0), new Corner(Seen(b), 0, 0), new Corner(Seen(c), 0, 0), Pack(colour), (byte)Math.Clamp((int)MathF.Round(16 * alpha), 0, 16), false);
    }

    void Add(in Corner a, in Corner b, in Corner c, uint colour, byte share, bool picture)
    {
        float near = _camera.NearM;
        if (a.P.Z >= near && b.P.Z >= near && c.P.Z >= near)
        {
            Put(a, b, c, colour, share, picture);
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
            Put(kept[0], kept[i - 1], kept[i], colour, share, picture);
    }

    void Put(in Corner a, in Corner b, in Corner c, uint colour, byte share, bool picture)
    {
        ref var list = ref _onStill ? ref _stillFaces : ref _faces;
        ref int count = ref _onStill ? ref _stillCount : ref _count;
        if (count == list.Length)
            Array.Resize(ref list, 2 * count);
        if (Set(ref list[count], a, b, c, _times, 0))
        {
            list[count].Colour = colour;
            list[count].Share = share;
            list[count].Picture = picture;
            count++;
        }
    }

    /// <summary>Works a face out for painting. False when none of it is in the picture.</summary>
    /// <param name="nearer">By what share it is taken to be nearer than it is, for marks on a surface.</param>
    bool Set(ref Face f, in Corner a, in Corner b, in Corner c, int times, float nearer)
    {
        float focal = _camera.Focal * times, midX = _width * times / 2f, midY = _height * times / 2f;
        double aq = 1.0 / a.P.Z, bq = 1.0 / b.P.Z, cq = 1.0 / c.P.Z;
        double ax = midX + a.P.X * focal * aq, ay = midY + a.P.Y * focal * aq, bx = midX + b.P.X * focal * bq, by = midY + b.P.Y * focal * bq, cx = midX + c.P.X * focal * cq, cy = midY + c.P.Y * focal * cq;
        if (Math.Max(ax, Math.Max(bx, cx)) <= 0 || Math.Min(ax, Math.Min(bx, cx)) >= _width * times)
            return false;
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
        Plane(a.U * aq, b.U * bq, c.U * cq, out f.U, out f.Ux, out f.Uy);
        Plane(a.V * aq, b.V * bq, c.V * cq, out f.V, out f.Vx, out f.Vy);
        // From here on the corners go from the top down.
        if (by < ay)
            (ax, ay, bx, by) = (bx, by, ax, ay);
        if (cy < by)
            (bx, by, cx, cy) = (cx, cy, bx, by);
        if (by < ay)
            (ax, ay, bx, by) = (bx, by, ax, ay);
        f.From = (int)Math.Max(0, Math.Ceiling(ay - 0.5));
        f.To = (int)Math.Min(_height * times, Math.Ceiling(cy - 0.5));
        if (f.From >= f.To)
            return false;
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

    /// <summary>A see-through face that lies on the ground, under all the other marks.</summary>
    public void Flat(Vector3 a, Vector3 b, Vector3 c, Vector4 colour)
    {
        Vector3 pa = Seen(a), pb = Seen(b), pc = Seen(c);
        float near = _camera.NearM;
        if (pa.Z < near || pb.Z < near || pc.Z < near || colour.W <= 0)
            return;
        if (_flatCount == _flats.Length)
            Array.Resize(ref _flats, 2 * _flatCount);
        if (!Set(ref _flats[_flatCount], new Corner(pa, 0, 0), new Corner(pb, 0, 0), new Corner(pc, 0, 0), 1, 0.006f))
            return;
        // Beyond everything else, in the order they come; a float still tells such numbers apart.
        ref var mark = ref NewMark(Kind.Flat, 8_000_000 - _markCount);
        mark.A = colour;
        mark.Flat = _flatCount;
        (mark.From, mark.To) = (_flats[_flatCount].From, _flats[_flatCount].To);
        _flatCount++;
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
        if (_keys.Length < _markCount)
            (_keys, _order) = (new float[2 * _markCount], new int[2 * _markCount]);
        for (int i = 0; i < _markCount; i++)
            (_keys[i], _order[i]) = (-_marks[i].Depth, i);
        Array.Sort(_keys, _order, 0, _markCount);
        bool stillToo = !_stillPainted;
        Parallel.For(0, (_height + BandRows - 1) / BandRows, band => Band(band * BandRows, Math.Min(_height, (band + 1) * BandRows), stillToo));
        _stillPainted = true;
    }

    void Band(int from, int to, bool stillToo)
    {
        int wide = _width * _times, top = from * _times, bottom = to * _times;
        fixed (uint* still = _still, solid = _solid, ground = _ground)
        fixed (float* stillDepth = _stillDepth, solidDepth = _solidDepth)
        {
            if (stillToo)
            {
                for (int y = top; y < bottom; y++)
                {
                    new Span<uint>(still + y * wide, wide).Fill(Pack(Sky(y / (float)_times)));
                    new Span<float>(stillDepth + y * wide, wide).Clear();
                }
                for (int i = 0; i < _stillCount; i++)
                    if (_stillFaces[i].From < bottom && _stillFaces[i].To > top)
                        Fill(ref _stillFaces[i], still, stillDepth, ground, wide, top, bottom);
            }
            int length = (bottom - top) * wide;
            new Span<uint>(still + top * wide, length).CopyTo(new Span<uint>(solid + top * wide, length));
            new Span<float>(stillDepth + top * wide, length).CopyTo(new Span<float>(solidDepth + top * wide, length));
            for (int i = 0; i < _count; i++)
                if (_faces[i].From < bottom && _faces[i].To > top)
                    Fill(ref _faces[i], solid, solidDepth, ground, wide, top, bottom);
            Average(solid, solidDepth, from, to);
        }
        for (int i = 0; i < _markCount; i++)
        {
            ref var mark = ref _marks[_order[i]];
            int first = Math.Max(from, mark.From), last = Math.Min(to, mark.To);
            if (first >= last)
                continue;
            switch (mark.Kind)
            {
                case Kind.Flat: FillFlat(ref _flats[mark.Flat], mark.A, first, last); break;
                case Kind.Line: FillLine(ref mark, first, last); break;
                default: FillRound(ref mark, first, last); break;
            }
        }
    }

    Vector3 Sky(float y) => Vector3.Lerp(SkyColours.High, SkyColours.Low,Math.Clamp(y / _height, 0, 1));

    void Fill(ref Face f, uint* pixels, float* depths, uint* ground, int wide, int top, int bottom)
    {
        // The 16 pixels of a 4 by 4 square in an order that spreads them.
        ReadOnlySpan<byte> spread = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];
        for (int y = Math.Max(top, f.From), last = Math.Min(bottom, f.To); y < last; y++)
        {
            float middle = y + 0.5f, a = f.Ax + f.Long * (middle - f.Ay), b = middle < f.By ? f.Ax + f.Upper * (middle - f.Ay) : f.Bx + f.Lower * (middle - f.By);
            int x = (int)MathF.Ceiling(Math.Clamp(MathF.Min(a, b), 0, wide) - 0.5f), end = (int)MathF.Ceiling(Math.Clamp(MathF.Max(a, b), 0, wide) - 0.5f);
            if (x >= end)
                continue;
            uint* pixel = pixels + y * wide;
            float* depth = depths + y * wide;
            float q = f.Q + f.Qy * middle + f.Qx * (x + 0.5f);
            if (f.Picture)
            {
                float u = f.U + f.Uy * middle + f.Ux * (x + 0.5f), v = f.V + f.Vy * middle + f.Vx * (x + 0.5f);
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

    /// <summary>From the size it was painted at to that of the picture, with haze over what is far.</summary>
    void Average(uint* solid, float* solidDepth, int from, int to)
    {
        int wide = _width * _times;
        float hazeFrom = _camera.Distance * 1.1f, haze = 0.5f / (_camera.Distance * 2 + 3000);
        for (int y = from; y < to; y++)
            for (int x = 0; x < _width; x++)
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
                _depth[here] = depth;
                var colour = new Vector3(red, green, blue) / (255f * _times * _times);
                if (depth > 0 && 1 / depth > hazeFrom)
                    colour = Vector3.Lerp(colour, SkyColours.Low,MathF.Min(0.55f, (1 / depth - hazeFrom) * haze));
                _picture[here] = Pack(colour);
            }
    }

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
            int x = (int)MathF.Ceiling(Math.Clamp(MathF.Min(a, b), 0, _width) - 0.5f), end = (int)MathF.Ceiling(Math.Clamp(MathF.Max(a, b), 0, _width) - 0.5f);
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

    static float Lumps(float x, float y)
    {
        int c = (int)x, r = (int)y;
        float u = x - c, v = y - r;
        int above = (r & 63) * 64, below = (r + 1 & 63) * 64, left = c & 63, right = c + 1 & 63;
        return (_puff[above + left] * (1 - u) + _puff[above + right] * u) * (1 - v) + (_puff[below + left] * (1 - u) + _puff[below + right] * u) * v;
    }

    void FillRound(ref Mark m, int from, int to)
    {
        bool cloud = m.Kind == Kind.Cloud;
        float own = 1 / m.Aq, one = 1 / m.Ar;
        for (int y = from; y < to; y++)
        {
            float v = (y + 0.5f - m.Ay) * one, half = m.Ar * MathF.Sqrt(MathF.Max(0, 1 - v * v));
            int end = (int)Math.Clamp(m.Ax + half + 1, 0, _width);
            for (int x = (int)Math.Clamp(m.Ax - half, 0, _width); x < end; x++)
            {
                float u = (x + 0.5f - m.Ax) * one, falls = 1 - u * u - v * v;
                if (falls <= 0)
                    continue;
                int at = y * _width + x;
                float depth = _depth[at], front = depth > 0 ? Math.Clamp((1 / depth - own) * m.Soft + (cloud ? 0.35f : 1), 0, 1) : 1;
                if (front <= 0)
                    continue;
                if (cloud)
                {
                    float lumps = Lumps((u + m.Turn * 9) * 22 + 640, (v + m.Turn * 5) * 22 + 640);
                    float light = 0.92f - 0.2f * v + 0.22f * (lumps - 0.5f);
                    Blend(at, new Vector4(m.A.X * light, m.A.Y * light, m.A.Z * light, m.A.W), front * MathF.Min(1, falls * (0.55f + 1.3f * lumps)));
                }
                else
                {
                    uint c = _picture[at];
                    var light = new Vector3(m.A.X, m.A.Y, m.A.Z) * (m.A.W * front * falls * falls);
                    _picture[at] = Pack(new Vector3(c & 255, c >> 8 & 255, c >> 16 & 255) / 255 + light);
                }
            }
        }
    }

    /// <summary>The distance of what is solid at a pixel, or infinity for the sky.</summary>
    internal float DepthAt(int x, int y) => _depth[y * _width + x] is > 0 and var q ? 1 / q : float.PositiveInfinity;
}
