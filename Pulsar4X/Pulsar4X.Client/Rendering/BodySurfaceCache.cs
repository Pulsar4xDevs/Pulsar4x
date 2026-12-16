using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Pulsar4X.Api.Surfaces;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The map's body surfaces and their textures (docs/plans/map-3d.md §2.4): a <see cref="BodySurface"/> per params, its mean
    /// colour, and colour maps per params and size, filled on a background task and turned into an SDL texture on the UI thread
    /// the first time they are asked for once ready. Textures are kept least-recently-used under a byte budget (default 64 MB);
    /// until one is ready the caller draws a disc. Texture calls are UI thread only; the surface and colour calls are safe from
    /// any thread.
    /// </summary>
    public sealed class BodySurfaceCache
    {
        public const long DefaultBudgetBytes = 64L << 20;

        static BodySurfaceCache? s_shared;
        /// <summary>The map's cache.</summary>
        public static BodySurfaceCache Shared => s_shared ??= new BodySurfaceCache(DefaultBudgetBytes);

        public readonly record struct Key(BodySurfaceParams Params, int Width);

        sealed class Entry
        {
            public volatile byte[]? Pixels;
            public IntPtr Texture;
            public long Bytes;
            public long LastUsed;
            public int Width, Height;
        }

        readonly long _budget;
        readonly Func<IntPtr, byte[], int, int, IntPtr> _createTexture;
        readonly Action<IntPtr> _destroyTexture;
        readonly bool _inline;
        readonly Dictionary<Key, Entry> _entries = new();
        readonly ConcurrentDictionary<BodySurfaceParams, Lazy<BodySurface>> _surfaces = new();
        readonly ConcurrentDictionary<BodySurfaceParams, (byte r, byte g, byte b)> _means = new();
        readonly ConcurrentDictionary<BodySurfaceParams, byte> _meansPending = new();
        long _clock;
        long _bytes;

        /// <param name="budgetBytes">Texture bytes kept before the least recently used are dropped.</param>
        /// <param name="createTexture">Makes a texture from RGBA pixels (renderer, pixels, width, height); SDL by default.</param>
        /// <param name="destroyTexture">Frees a texture; SDL by default.</param>
        /// <param name="inline">Fill on the calling thread instead of a background task (tests).</param>
        public BodySurfaceCache(long budgetBytes, Func<IntPtr, byte[], int, int, IntPtr>? createTexture = null,
            Action<IntPtr>? destroyTexture = null, bool inline = false)
        {
            _budget = budgetBytes;
            _createTexture = createTexture ?? CreateSdlTexture;
            _destroyTexture = destroyTexture ?? SDL.DestroyTexture;
            _inline = inline;
        }

        /// <summary>Texture bytes held now (filled or being filled).</summary>
        public long Bytes => _bytes;

        /// <summary>Textures held (filled or being filled).</summary>
        public int Count => _entries.Count;

        public bool Contains(Key key) => _entries.ContainsKey(key);

        /// <summary>The surface for these params, built once (a few milliseconds) and shared.</summary>
        public BodySurface Surface(BodySurfaceParams p)
            => _surfaces.GetOrAdd(p, q => new Lazy<BodySurface>(() => new BodySurface(q))).Value;

        /// <summary>The surface if it is already built, else null (and it starts building in the background).</summary>
        public BodySurface? TrySurface(BodySurfaceParams p)
        {
            var lazy = _surfaces.GetOrAdd(p, q => new Lazy<BodySurface>(() => new BodySurface(q)));
            if (lazy.IsValueCreated)
                return lazy.Value;
            if (_inline)
                return lazy.Value;
            Task.Run(() => _ = lazy.Value);
            return null;
        }

        /// <summary>The surface's mean colour, or null until it has been worked out in the background.</summary>
        public (byte r, byte g, byte b)? TryMeanColour(BodySurfaceParams p)
        {
            if (_means.TryGetValue(p, out var mean))
                return mean;
            if (!_meansPending.TryAdd(p, 0))
                return null;
            void Work() => _means[p] = BodySurfaceTexture.MeanColour(Surface(p));
            if (_inline)
            {
                Work();
                return _means[p];
            }
            Task.Run(Work);
            return null;
        }

        /// <summary>
        /// The texture for <paramref name="key"/> (height half the width), or zero while it is being filled. The first call starts
        /// the fill; a later call once the pixels are in makes the texture. Marks it used, and drops the least recently used
        /// others while over budget. UI thread only.
        /// </summary>
        public IntPtr TryTexture(Key key, IntPtr renderer)
        {
            long now = ++_clock;
            if (!_entries.TryGetValue(key, out var entry))
            {
                int w = key.Width, h = Math.Max(1, key.Width / 2);
                entry = new Entry { Width = w, Height = h, Bytes = (long)w * h * 4, LastUsed = now };
                _entries[key] = entry;
                _bytes += entry.Bytes;
                StartFill(key.Params, entry);
                Evict(key);
            }
            entry.LastUsed = now;
            if (entry.Texture == IntPtr.Zero && entry.Pixels is { } pixels)
            {
                entry.Texture = _createTexture(renderer, pixels, entry.Width, entry.Height);
                entry.Pixels = null;
            }
            return entry.Texture;
        }

        void StartFill(BodySurfaceParams p, Entry entry)
        {
            void Work()
            {
                var surface = Surface(p);
                var pixels = new byte[entry.Width * entry.Height * 4];
                // Big maps in row bands on half the cores; a 512 map is quick enough on one.
                const int Band = 64;
                if (entry.Height > Band && !_inline)
                {
                    int bands = (entry.Height + Band - 1) / Band;
                    Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
                        b => BodySurfaceTexture.Fill(surface, entry.Width, entry.Height, pixels, b * Band, Band));
                }
                else
                {
                    BodySurfaceTexture.Fill(surface, entry.Width, entry.Height, pixels);
                }
                entry.Pixels = pixels;
            }
            if (_inline)
                Work();
            else
                Task.Run(Work);
        }

        // Drops least recently used textures (never the one just asked for) until within budget.
        void Evict(Key keep)
        {
            while (_bytes > _budget && _entries.Count > 1)
            {
                Key oldest = default;
                long oldestUse = long.MaxValue;
                foreach (var (key, e) in _entries)
                {
                    if (key != keep && e.LastUsed < oldestUse)
                    {
                        oldest = key;
                        oldestUse = e.LastUsed;
                    }
                }
                if (oldestUse == long.MaxValue)
                    return;
                var dropped = _entries[oldest];
                _entries.Remove(oldest);
                _bytes -= dropped.Bytes;
                if (dropped.Texture != IntPtr.Zero)
                    _destroyTexture(dropped.Texture);
            }
        }

        static unsafe IntPtr CreateSdlTexture(IntPtr renderer, byte[] pixels, int width, int height)
        {
            // Bytes r, g, b, a in memory: ABGR8888 on a little-endian machine (SDL's RGBA32).
            var texture = SDL.CreateTexture(renderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Static, width, height);
            if (texture == IntPtr.Zero)
                return IntPtr.Zero;
            fixed (byte* p = pixels)
                SDL.UpdateTexture(texture, IntPtr.Zero, (IntPtr)p, width * 4);
            SDL.SetTextureScaleMode(texture, SDL.ScaleMode.Linear);
            return texture;
        }
    }
}
