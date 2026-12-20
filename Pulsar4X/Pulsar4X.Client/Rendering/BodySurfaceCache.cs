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

        /// <summary>A texture: the generated surface of <paramref name="Params"/> (and <paramref name="Mask"/>, a land/sea mask
        /// path) at <paramref name="Width"/> × Width/2, or, with <paramref name="File"/>, that premade picture as it is, or, with
        /// <paramref name="Clouds"/>, the body's clouds (<see cref="CloudField"/>; alpha is the cover).</summary>
        public readonly record struct Key(BodySurfaceParams Params, int Width, string? File = null, string? Mask = null, bool Clouds = false);

        sealed class Entry
        {
            public volatile byte[]? Pixels;
            /// <summary>A premade picture loaded as an SDL surface on the background task, turned into a texture on the UI thread.</summary>
            public IntPtr FileSurface;
            public volatile bool Loaded;
            public volatile bool Failed;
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
        readonly ConcurrentDictionary<(BodySurfaceParams, string?), Lazy<BodySurface>> _surfaces = new();
        readonly ConcurrentDictionary<(BodySurfaceParams, string?), (byte r, byte g, byte b)> _means = new();
        readonly ConcurrentDictionary<(BodySurfaceParams, string?), byte> _meansPending = new();
        readonly ConcurrentDictionary<string, SurfaceMask?> _masks = new();
        readonly ConcurrentDictionary<string, byte> _failedFiles = new();
        readonly Func<string, IntPtr> _loadFile;
        readonly Action<string> _log;
        long _clock;
        long _bytes;

        /// <param name="budgetBytes">Texture bytes kept before the least recently used are dropped.</param>
        /// <param name="createTexture">Makes a texture from RGBA pixels (renderer, pixels, width, height); SDL by default.</param>
        /// <param name="destroyTexture">Frees a texture; SDL by default.</param>
        /// <param name="inline">Fill on the calling thread instead of a background task (tests).</param>
        /// <param name="loadFile">Loads a picture file as an SDL surface, zero when it cannot; SDL_image by default.</param>
        /// <param name="log">Where a missing or unreadable picture or mask is reported (once per file); the console by default.</param>
        public BodySurfaceCache(long budgetBytes, Func<IntPtr, byte[], int, int, IntPtr>? createTexture = null,
            Action<IntPtr>? destroyTexture = null, bool inline = false, Func<string, IntPtr>? loadFile = null, Action<string>? log = null)
        {
            _budget = budgetBytes;
            _createTexture = createTexture ?? CreateSdlTexture;
            _destroyTexture = destroyTexture ?? (t => { SdlTextureTracker.TrackDestroy(t); SDL.DestroyTexture(t); });
            _inline = inline;
            _loadFile = loadFile ?? (path => System.IO.File.Exists(path) ? Image.Load(path) : IntPtr.Zero);
            _log = log ?? Console.WriteLine;
        }

        /// <summary>True once a premade picture has failed to load (missing or unreadable): the caller draws the generated look.</summary>
        public bool FileFailed(string path) => _failedFiles.ContainsKey(path);

        /// <summary>The land/sea mask at <paramref name="path"/>, read once; null (logged once) when missing or unreadable.</summary>
        public SurfaceMask? Mask(string? path)
        {
            if (string.IsNullOrEmpty(path))
                return null;
            return _masks.GetOrAdd(path, p =>
            {
                var mask = SurfaceMask.Load(p, out var problem);
                if (mask == null)
                    _log($"Body surface mask {p}: {problem}; land and sea come from the generated surface instead.");
                return mask;
            });
        }

        /// <summary>Texture bytes held now (filled or being filled).</summary>
        public long Bytes => _bytes;

        /// <summary>Textures held (filled or being filled).</summary>
        public int Count => _entries.Count;

        public bool Contains(Key key) => _entries.ContainsKey(key);

        /// <summary>The surface for these params (and land/sea mask path), built once (a few milliseconds) and shared.</summary>
        public BodySurface Surface(BodySurfaceParams p, string? mask = null)
            => _surfaces.GetOrAdd((p, mask), q => new Lazy<BodySurface>(() => new BodySurface(q.Item1, Mask(q.Item2)))).Value;

        /// <summary>The surface if it is already built, else null (and it starts building in the background).</summary>
        public BodySurface? TrySurface(BodySurfaceParams p, string? mask = null)
        {
            var lazy = _surfaces.GetOrAdd((p, mask), q => new Lazy<BodySurface>(() => new BodySurface(q.Item1, Mask(q.Item2))));
            if (lazy.IsValueCreated)
                return lazy.Value;
            if (_inline)
                return lazy.Value;
            Task.Run(() => _ = lazy.Value);
            return null;
        }

        /// <summary>The surface's mean colour, or null until it has been worked out in the background.</summary>
        public (byte r, byte g, byte b)? TryMeanColour(BodySurfaceParams p, string? mask = null)
        {
            if (_means.TryGetValue((p, mask), out var mean))
                return mean;
            if (!_meansPending.TryAdd((p, mask), 0))
                return null;
            void Work() => _means[(p, mask)] = BodySurfaceTexture.MeanColour(Surface(p, mask));
            if (_inline)
            {
                Work();
                return _means[(p, mask)];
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
            if (key.File != null && FileFailed(key.File))
                return IntPtr.Zero;
            if (!_entries.TryGetValue(key, out var entry))
            {
                int w = key.Width, h = Math.Max(1, key.Width / 2);
                entry = new Entry { Width = w, Height = h, Bytes = (long)w * h * 4, LastUsed = now };
                _entries[key] = entry;
                _bytes += entry.Bytes;
                if (key.File != null)
                    StartLoad(key.File, entry);
                else
                    StartFill(key.Params, key.Mask, key.Clouds, entry);
                Evict(key);
            }
            entry.LastUsed = now;
            if (entry.Failed)
            {
                _entries.Remove(key);
                _bytes -= entry.Bytes;
                return IntPtr.Zero;
            }
            if (entry.Texture == IntPtr.Zero && entry.Loaded)
            {
                entry.Texture = SDL.CreateTextureFromSurface(renderer, entry.FileSurface);
                SdlTextureTracker.TrackCreate(entry.Texture, "BodySurfaceCache", entry.Width, entry.Height);
                SDL.DestroySurface(entry.FileSurface);
                entry.FileSurface = IntPtr.Zero;
                entry.Loaded = false;
                if (entry.Texture != IntPtr.Zero)
                    SDL.SetTextureScaleMode(entry.Texture, SDL.ScaleMode.Linear);
            }
            if (entry.Texture == IntPtr.Zero && entry.Pixels is { } pixels)
            {
                entry.Texture = _createTexture(renderer, pixels, entry.Width, entry.Height);
                entry.Pixels = null;
            }
            return entry.Texture;
        }

        // A premade picture: loaded on a background task; a missing or unreadable file is logged once and remembered.
        void StartLoad(string path, Entry entry)
        {
            void Work()
            {
                var surface = _loadFile(path);
                if (surface == IntPtr.Zero)
                {
                    if (_failedFiles.TryAdd(path, 0))
                        _log($"Body texture {path}: {(System.IO.File.Exists(path) ? "unreadable (" + SDL.GetError() + ")" : "not found")}; drawing the generated surface instead.");
                    entry.Failed = true;
                    return;
                }
                entry.FileSurface = surface;
                entry.Loaded = true;
            }
            if (_inline)
                Work();
            else
                Task.Run(Work);
        }

        void StartFill(BodySurfaceParams p, string? mask, bool clouds, Entry entry)
        {
            void Work()
            {
                var pixels = new byte[entry.Width * entry.Height * 4];
                void FillRows(int first, int rows)
                {
                    if (clouds)
                        CloudField.For(p.Seed).FillTexture(entry.Width, entry.Height, pixels, first, rows);
                    else
                        BodySurfaceTexture.Fill(Surface(p, mask), entry.Width, entry.Height, pixels, first, rows);
                }
                // Big maps in row bands on half the cores; a 512 map is quick enough on one.
                const int Band = 64;
                if (entry.Height > Band && !_inline)
                {
                    int bands = (entry.Height + Band - 1) / Band;
                    Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
                        b => FillRows(b * Band, Band));
                }
                else
                {
                    FillRows(0, entry.Height);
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
            SdlTextureTracker.TrackCreate(texture, "BodySurfaceCache", width, height);
            if (texture == IntPtr.Zero)
                return IntPtr.Zero;
            fixed (byte* p = pixels)
                SDL.UpdateTexture(texture, IntPtr.Zero, (IntPtr)p, width * 4);
            SDL.SetTextureScaleMode(texture, SDL.ScaleMode.Linear);
            return texture;
        }
    }
}
