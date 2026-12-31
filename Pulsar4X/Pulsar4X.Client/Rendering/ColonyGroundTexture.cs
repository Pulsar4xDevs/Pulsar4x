using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Pulsar4X.Api;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The ground of a colony's site as one picture (<see cref="ColonyGroundPatch.Ground"/>): what the battle map paints there
    /// (<see cref="GroundMapPaint.Ground"/>, its cells' edges frayed, its shores and banks smooth curves), a texel every few metres over the whole
    /// square of the patch's ground, north at the top, fading into the planet's colour from <see cref="ColonyGroundPatchBuilder.FadeFromShare"/>
    /// of the way out as the patch's rise and fall does. Without its roads, which are laid over it as strips, and without light: the patch's
    /// mesh is lit corner by corner as it is drawn.
    /// </summary>
    public static class ColonyGroundBake
    {
        /// <summary>About how many metres a texel is across at most, and the smallest and largest sides baked.</summary>
        public const double TexelM = 3;
        public const int MinSize = 512, MaxSize = 2048;

        /// <summary>The side of the picture for ground reaching <paramref name="halfM"/> from the site: a power of two, a texel no wider than
        /// <see cref="TexelM"/> where that fits in <see cref="MaxSize"/>.</summary>
        public static int SizeFor(double halfM)
        {
            int size = MinSize;
            while (size < MaxSize && 2 * halfM / size > TexelM)
                size *= 2;
            return size;
        }

        /// <summary>Where a place of the site frame (metres east and north of the site) is on the picture, 0 to 1 across and down.</summary>
        public static Vector2 Uv(double east, double north, double halfM) => new((float)((east + halfM) / (2 * halfM)), (float)((halfM - north) / (2 * halfM)));

        /// <summary>The picture, <paramref name="size"/> texels square, RGBA rows from the north, opaque, the planet's
        /// <paramref name="planet"/> colour at its edge.</summary>
        public static byte[] Pixels(ColonyGroundView ground, double halfM, int size, (byte r, byte g, byte b) planet)
        {
            var paint = new GroundMapPaint(ground.Map);
            var pixels = new byte[4 * size * size];
            var painted = new Vector3[size * size];
            var far = new Vector3(planet.r, planet.g, planet.b) / 255f;
            double texel = 2 * halfM / size;
            Parallel.For(0, size, row =>
            {
                double north = halfM - (row + 0.5) * texel;
                for (int column = 0; column < size; column++)
                {
                    double east = -halfM + (column + 0.5) * texel;
                    double fade = ColonyGroundPatchBuilder.Fade(ground, east, north, halfM);
                    var colour = fade > 0 ? Vector3.Lerp(far, paint.Ground((float)(east + ground.SiteXM), (float)(north + ground.SiteYM)), (float)fade) : far;
                    painted[row * size + column] = Vector3.Clamp(colour, Vector3.Zero, Vector3.One) * 255;
                }
            });
            // Each texel with a share of those round it, so the sharp edges of rock, woods and shores are smooth up close.
            Parallel.For(0, size, row =>
            {
                int above = Math.Max(0, row - 1) * size, on = row * size, below = Math.Min(size - 1, row + 1) * size;
                for (int column = 0; column < size; column++)
                {
                    int left = Math.Max(0, column - 1), right = Math.Min(size - 1, column + 1);
                    var colour = 0.25f * painted[on + column] + 0.125f * (painted[on + left] + painted[on + right] + painted[above + column] + painted[below + column])
                        + 0.0625f * (painted[above + left] + painted[above + right] + painted[below + left] + painted[below + right]);
                    int at = 4 * (on + column);
                    pixels[at] = (byte)MathF.Round(colour.X);
                    pixels[at + 1] = (byte)MathF.Round(colour.Y);
                    pixels[at + 2] = (byte)MathF.Round(colour.Z);
                    pixels[at + 3] = 255;
                }
            });
            return pixels;
        }
    }

    /// <summary>
    /// The baked grounds of colony patches (<see cref="ColonyGroundBake"/>) and their textures: one per ground, size and planet colour, baked on a
    /// background task the first time it is asked for and made a texture once per renderer on the UI thread, its pixels then let go. While one is
    /// baking the patch's ground is drawn in its plain colours. At most <see cref="MaxKept"/> are kept, the least recently drawn let go first, and
    /// one not drawn for <see cref="IdleMs"/> is let go too; <see cref="Clear"/> lets all go (a new game). Texture calls are UI thread only.
    /// </summary>
    public sealed class ColonyGroundTextures
    {
        /// <summary>The map's.</summary>
        public static ColonyGroundTextures Shared { get; } = new();

        public const int MaxKept = 4;
        public const long IdleMs = 60_000;

        sealed class Entry
        {
            public Func<byte[]> Bake = null!;
            public Task<byte[]>? Baking;
            public byte[]? Pixels;
            public IntPtr Texture;
            public int Size;
            public long Used;
            public double BakeMs;
        }

        readonly Dictionary<string, Entry> _entries = new();
        readonly Func<IntPtr, byte[], int, IntPtr> _create;
        readonly Action<IntPtr> _destroy;
        readonly Func<long> _clock;
        readonly bool _inline;
        IntPtr _renderer;

        /// <param name="create">Makes a texture from RGBA pixels (renderer, pixels, width), zero when it cannot; SDL by default.</param>
        /// <param name="destroy">Frees one; SDL by default.</param>
        /// <param name="clock">Milliseconds now; the system's by default.</param>
        /// <param name="inline">Bake on the calling thread (tests).</param>
        public ColonyGroundTextures(Func<IntPtr, byte[], int, IntPtr>? create = null, Action<IntPtr>? destroy = null, Func<long>? clock = null, bool inline = false)
        {
            _create = create ?? ShipTextureAtlas.CreateSdl;
            _destroy = destroy ?? (t => { SdlTextureTracker.TrackDestroy(t); SDL.DestroyTexture(t); });
            _clock = clock ?? (() => Environment.TickCount64);
            _inline = inline;
        }

        /// <summary>Bakes made so far, and textures made so far (for tests).</summary>
        public int Bakes { get; private set; }
        public int Made { get; private set; }

        /// <summary>Grounds held now (baking, baked or made into a texture).</summary>
        public int Count => _entries.Count;

        static string KeyOf(ColonyGroundPatch patch, (byte r, byte g, byte b) planet)
            => $"{patch.GroundKey}|{patch.GroundHalfM:R}|{planet.r},{planet.g},{planet.b}";

        Entry Get(ColonyGroundPatch patch, (byte r, byte g, byte b) planet)
        {
            string key = KeyOf(patch, planet);
            if (!_entries.TryGetValue(key, out var entry))
            {
                var ground = patch.Ground!;
                int size = ColonyGroundBake.SizeFor(patch.GroundHalfM);
                double half = patch.GroundHalfM;
                entry = new Entry { Size = size };
                byte[] Bake()
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var pixels = ColonyGroundBake.Pixels(ground, half, size, planet);
                    entry.BakeMs = watch.Elapsed.TotalMilliseconds;
                    return pixels;
                }
                entry.Bake = Bake;
                Start(entry);
                _entries[key] = entry;
            }
            entry.Used = _clock();
            return entry;
        }

        void Start(Entry entry)
        {
            if (_inline)
                entry.Pixels = entry.Bake();
            else
                entry.Baking = Task.Run(entry.Bake);
            Bakes++;
        }

        /// <summary>Whether <paramref name="patch"/>'s ground on a planet of <paramref name="planet"/> colour can be drawn baked now. The first call
        /// starts the bake. False for a patch with no ground of a site.</summary>
        public bool Ready(ColonyGroundPatch patch, (byte r, byte g, byte b) planet)
        {
            if (patch.Ground == null || patch.GroundTriangles == 0)
                return false;
            var entry = Get(patch, planet);
            if (entry.Texture != IntPtr.Zero || entry.Pixels != null)
                return true;
            if (entry.Baking is { IsCompletedSuccessfully: true } done)
            {
                entry.Pixels = done.Result;
                entry.Baking = null;
                return true;
            }
            return false;
        }

        /// <summary>Waits until it is baked (for tests and pictures).</summary>
        public void Wait(ColonyGroundPatch patch, (byte r, byte g, byte b) planet)
        {
            if (patch.Ground == null)
                return;
            Get(patch, planet).Baking?.Wait();
            Ready(patch, planet);
        }

        /// <summary>How long its bake took, milliseconds, and its side; 0 until it is baked.</summary>
        public (double BakeMs, int Size) Stats(ColonyGroundPatch patch, (byte r, byte g, byte b) planet)
            => _entries.TryGetValue(KeyOf(patch, planet), out var e) ? (e.BakeMs, e.Size) : (0, 0);

        /// <summary>
        /// Its texture on <paramref name="renderer"/>, made the first time once baked (its pixels then let go); zero until then or when it
        /// cannot be made. Lets go of the textures of another renderer (gone with it), of grounds past <see cref="MaxKept"/> and of those idle.
        /// </summary>
        public IntPtr Texture(IntPtr renderer, ColonyGroundPatch patch, (byte r, byte g, byte b) planet)
        {
            if (renderer == IntPtr.Zero || patch.Ground == null)
                return IntPtr.Zero;
            if (renderer != _renderer)
            {
                // Another renderer's textures went with it: baked again for this one.
                foreach (var e in _entries.Values)
                    if (e.Texture != IntPtr.Zero)
                    {
                        SdlTextureTracker.TrackDestroy(e.Texture);
                        e.Texture = IntPtr.Zero;
                        Start(e);
                    }
                _renderer = renderer;
            }
            var entry = Get(patch, planet);
            // Drawn because it was ready: a bake still going is one again for a new renderer, waited for once.
            if (entry.Texture == IntPtr.Zero && entry.Pixels == null && entry.Baking != null)
            {
                entry.Baking.Wait();
                Ready(patch, planet);
            }
            if (entry.Texture == IntPtr.Zero && entry.Pixels != null)
            {
                entry.Texture = _create(renderer, entry.Pixels, entry.Size);
                entry.Pixels = null;
                Made++;
            }
            Evict(entry);
            return entry.Texture;
        }

        // Lets go of the grounds idle too long, then of the least recently used past MaxKept, never the one in hand.
        void Evict(Entry keep)
        {
            long now = _clock();
            var order = _entries.Where(e => e.Value != keep).OrderBy(e => e.Value.Used).ToList();
            int over = _entries.Count - MaxKept;
            foreach (var (key, e) in order)
                if (over-- > 0 || now - e.Used > IdleMs)
                    Drop(key, e);
        }

        void Drop(string key, Entry e)
        {
            if (e.Texture != IntPtr.Zero)
                _destroy(e.Texture);
            _entries.Remove(key);
        }

        /// <summary>Lets every ground go, destroying its texture (a new game).</summary>
        public void Clear()
        {
            foreach (var (key, e) in _entries.ToList())
                Drop(key, e);
        }
    }
}
