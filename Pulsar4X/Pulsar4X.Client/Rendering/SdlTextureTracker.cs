using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>One source's texture (or surface) counts, as shown in the Performance Display and the memory log.</summary>
    public readonly record struct SdlTextureTagStats(string Tag, int LiveCount, long TotalCreated, long TotalDestroyed, long LiveBytes);

    /// <summary>
    /// A lightweight count of the live SDL textures (and surfaces) by the code that made them, so a native memory leak can be
    /// traced to its source. Every create/destroy call site reports here; each live pointer remembers its tag and estimated
    /// bytes (width * height * 4), so a destroy from a finalizer or another helper is charged to the right tag.
    /// <see cref="SampleMemory"/> also writes memory spikes to <see cref="LogPath"/> so the evidence survives an OOM kill.
    /// </summary>
    public static class SdlTextureTracker
    {
        readonly record struct Live(string Tag, long Bytes);

        sealed class Counters
        {
            public int LiveCount;
            public long TotalCreated;
            public long TotalDestroyed;
            public long LiveBytes;
        }

        static readonly ConcurrentDictionary<nint, Live> Textures = new();
        static readonly ConcurrentDictionary<nint, Live> Surfaces = new();
        static readonly Dictionary<string, Counters> TextureTags = new();
        static readonly Dictionary<string, Counters> SurfaceTags = new();
        static readonly object TagLock = new();
        static readonly object SampleLock = new();

        const long MiB = 1024 * 1024;
        static readonly long SampleIntervalMs = 500;
        static readonly long PeriodicLogMs = 5000;
        static readonly long RiseToLog = 256 * MiB;
        static readonly long HighRss = 1536 * MiB;

        static long _lastSampleTicks = long.MinValue / 2;
        static long _lastLoggedPeak;
        static long _lastLogTicks;
        static bool _loggedOnce;
        static long _rss, _gc;

        /// <summary>Where memory summaries are appended.</summary>
        public static string LogPath { get; set; } = Path.Combine(Path.GetTempPath(), "pulsar4x-mem.log");

        /// <summary>Set false to stop writing the memory log (tests).</summary>
        public static bool LogEnabled { get; set; } = true;

        /// <summary>Records a new texture. Ignored for <see cref="IntPtr.Zero"/> (a failed create). When the size is not
        /// given it is read from the texture.</summary>
        public static void TrackCreate(nint texture, string tag, int width = 0, int height = 0)
        {
            if (texture == IntPtr.Zero)
                return;
            if (width <= 0 || height <= 0)
            {
                try
                {
                    if (SDL.GetTextureSize(texture, out float w, out float h))
                    {
                        width = (int)w;
                        height = (int)h;
                    }
                }
                catch
                {
                    width = height = 0;
                }
            }
            Add(Textures, TextureTags, texture, tag, width > 0 && height > 0 ? (long)width * height * 4 : 0);
        }

        /// <summary>Records a texture about to be (or just) destroyed. Safe for <see cref="IntPtr.Zero"/> and unknown pointers.</summary>
        public static void TrackDestroy(nint texture) => Remove(Textures, TextureTags, texture);

        /// <summary>Records a new surface (native CPU image).</summary>
        public static void TrackSurfaceCreate(nint surface, string tag, int width = 0, int height = 0)
        {
            if (surface == IntPtr.Zero)
                return;
            if (width <= 0 || height <= 0)
            {
                try
                {
                    var s = Marshal.PtrToStructure<SDL.Surface>(surface);
                    width = s.Width;
                    height = s.Height;
                }
                catch
                {
                    width = height = 0;
                }
            }
            Add(Surfaces, SurfaceTags, surface, tag, width > 0 && height > 0 ? (long)width * height * 4 : 0);
        }

        /// <summary>Records a surface about to be destroyed. Safe for zero and unknown pointers.</summary>
        public static void TrackSurfaceDestroy(nint surface) => Remove(Surfaces, SurfaceTags, surface);

        static void Add(ConcurrentDictionary<nint, Live> live, Dictionary<string, Counters> tags, nint ptr, string tag, long bytes)
        {
            tag ??= "?";
            lock (TagLock)
            {
                // A pointer still tracked means its destroy was missed; drop the stale record so counts stay right.
                if (live.TryRemove(ptr, out var stale))
                    Decrement(tags, stale);
                live[ptr] = new Live(tag, bytes);
                if (!tags.TryGetValue(tag, out var c))
                    tags[tag] = c = new Counters();
                c.LiveCount++;
                c.TotalCreated++;
                c.LiveBytes += bytes;
            }
        }

        static void Remove(ConcurrentDictionary<nint, Live> live, Dictionary<string, Counters> tags, nint ptr)
        {
            if (ptr == IntPtr.Zero)
                return;
            lock (TagLock)
            {
                if (live.TryRemove(ptr, out var entry))
                    Decrement(tags, entry);
            }
        }

        static void Decrement(Dictionary<string, Counters> tags, Live entry)
        {
            if (!tags.TryGetValue(entry.Tag, out var c))
                return;
            c.LiveCount--;
            c.TotalDestroyed++;
            c.LiveBytes -= entry.Bytes;
        }

        static List<SdlTextureTagStats> SnapshotOf(Dictionary<string, Counters> tags)
        {
            lock (TagLock)
            {
                return tags.Select(kv => new SdlTextureTagStats(kv.Key, kv.Value.LiveCount, kv.Value.TotalCreated, kv.Value.TotalDestroyed, kv.Value.LiveBytes))
                    .OrderByDescending(s => s.LiveBytes)
                    .ThenByDescending(s => s.LiveCount)
                    .ThenBy(s => s.Tag, StringComparer.Ordinal)
                    .ToList();
            }
        }

        /// <summary>Per-tag texture stats, largest live bytes first (then live count).</summary>
        public static List<SdlTextureTagStats> Snapshot() => SnapshotOf(TextureTags);

        /// <summary>Per-tag surface stats, largest live bytes first (then live count).</summary>
        public static List<SdlTextureTagStats> SurfaceSnapshot() => SnapshotOf(SurfaceTags);

        public static (int Count, long Bytes) LiveTextures()
        {
            lock (TagLock)
                return (Textures.Count, TextureTags.Values.Sum(c => c.LiveBytes));
        }

        public static (int Count, long Bytes) LiveSurfaces()
        {
            lock (TagLock)
                return (Surfaces.Count, SurfaceTags.Values.Sum(c => c.LiveBytes));
        }

        /// <summary>Last sampled process RSS and managed heap, in bytes.</summary>
        public static (long Rss, long Managed) LastMemory
        {
            get { lock (SampleLock) return (_rss, _gc); }
        }

        /// <summary>Reads RSS and the managed heap at most every 0.5 s, and appends a summary to <see cref="LogPath"/> when RSS
        /// rose 256 MiB over the last logged peak, or every 5 s while RSS is 1.5 GiB or more. Never throws.</summary>
        public static void SampleMemory()
        {
            try
            {
                long now = Environment.TickCount64;
                lock (SampleLock)
                {
                    if (now - _lastSampleTicks < SampleIntervalMs)
                        return;
                    _lastSampleTicks = now;
                    using (var p = Process.GetCurrentProcess())
                        _rss = p.WorkingSet64;
                    _gc = GC.GetTotalMemory(false);

                    bool log = !_loggedOnce
                        || _rss >= _lastLoggedPeak + RiseToLog
                        || (_rss >= HighRss && now - _lastLogTicks >= PeriodicLogMs);
                    if (!log || !LogEnabled)
                        return;
                    _loggedOnce = true;
                    _lastLoggedPeak = Math.Max(_lastLoggedPeak, _rss);
                    _lastLogTicks = now;
                    File.AppendAllText(LogPath, SummaryLine(_rss, _gc) + Environment.NewLine);
                }
            }
            catch
            {
                // Diagnostics must never break the game.
            }
        }

        /// <summary>One compact line: time, RSS, managed heap, live textures and surfaces, top 5 tags of each.</summary>
        public static string SummaryLine(long rss, long gc)
        {
            var (tc, tb) = LiveTextures();
            var (sc, sb) = LiveSurfaces();
            string Top(List<SdlTextureTagStats> s) => string.Join(", ", s.Where(t => t.LiveCount > 0 || t.TotalCreated > 0).Take(5)
                .Select(t => $"{t.Tag}={t.LiveCount}/{F(t.LiveBytes / (double)MiB)}MiB (made {t.TotalCreated}, freed {t.TotalDestroyed})"));
            return string.Format(CultureInfo.InvariantCulture,
                "{0:yyyy-MM-dd HH:mm:ss} RSS={1}MiB GC={2}MiB liveTex={3}/{4}MiB liveSurf={5}/{6}MiB | tex: {7} | surf: {8}",
                DateTime.Now, rss / MiB, gc / MiB, tc, F(tb / (double)MiB), sc, F(sb / (double)MiB), Top(Snapshot()), Top(SurfaceSnapshot()));
        }

        static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

        /// <summary>Forgets everything (tests).</summary>
        public static void ResetForTests()
        {
            lock (TagLock)
            {
                Textures.Clear();
                Surfaces.Clear();
                TextureTags.Clear();
                SurfaceTags.Clear();
            }
        }
    }
}
