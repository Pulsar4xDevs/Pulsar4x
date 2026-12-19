using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SDL3;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Writes the Hit Replay viewer's exported frames (raw RGBA, top row first) to a video through ffmpeg, or to a PNG sequence
    /// when there is no ffmpeg. The frames queue up (a few at most) and a background thread writes them, so the UI thread only
    /// renders. The static parts (ffmpeg arguments, frame counts, sizes, file names) need no GPU and no ffmpeg.
    /// </summary>
    public abstract class ReplayFrameWriter : IDisposable
    {
        /// <summary>Frames rendered but not yet written that the queue holds before <see cref="TryAdd"/> says "later".</summary>
        public const int QueueLength = 6;

        readonly BlockingCollection<byte[]> _queue = new(QueueLength);
        readonly Thread _thread;
        volatile string? _error;
        volatile bool _cancelled;
        int _written;

        public int Width { get; }
        public int Height { get; }

        /// <summary>The file (video) or folder (PNG sequence) being written.</summary>
        public string OutputPath { get; }

        /// <summary>Frames written so far.</summary>
        public int Written => Volatile.Read(ref _written);

        /// <summary>Why writing failed; null while all is well.</summary>
        public string? Error => _error;

        protected ReplayFrameWriter(string outputPath, int width, int height)
        {
            OutputPath = outputPath;
            Width = width;
            Height = height;
            _thread = new Thread(Run) { IsBackground = true, Name = "Replay export writer" };
        }

        protected void StartWriting() => _thread.Start();

        /// <summary>Queues one frame of <see cref="Width"/> × <see cref="Height"/> RGBA bytes; false when the queue is full (try again next UI frame) or writing stopped.</summary>
        public bool TryAdd(byte[] rgba)
        {
            if (rgba.Length != Width * Height * 4)
                throw new ArgumentException($"A frame is {Width} x {Height} x 4 bytes, not {rgba.Length}.", nameof(rgba));
            if (_error != null || _cancelled || _queue.IsAddingCompleted)
                return false;
            return _queue.TryAdd(rgba);
        }

        /// <summary>No more frames: waits (off the UI thread) for the queue to drain and the output to be closed. True when it was written whole.</summary>
        public Task<bool> FinishAsync()
        {
            _queue.CompleteAdding();
            return Task.Run(() =>
            {
                _thread.Join();
                if (_error != null || _cancelled)
                    return false;
                try
                {
                    return Close();
                }
                catch (Exception e)
                {
                    _error = e.Message;
                    return false;
                }
            });
        }

        /// <summary>Stops at once and deletes what was written.</summary>
        public void Cancel()
        {
            _cancelled = true;
            _queue.CompleteAdding();
            try
            {
                Abort();
            }
            catch
            {
                // Best effort: the process may already be gone.
            }
            _thread.Join(5000);
            try
            {
                DeleteOutput();
            }
            catch
            {
                // A file left behind is not worth a crash.
            }
        }

        void Run()
        {
            try
            {
                foreach (var frame in _queue.GetConsumingEnumerable())
                {
                    if (_cancelled)
                        break;
                    Write(frame, _written);
                    Interlocked.Increment(ref _written);
                }
            }
            catch (Exception e)
            {
                if (!_cancelled)
                    _error = DescribeFailure(e);
                // Drain, so a UI thread blocked on nothing keeps going and later TryAdd calls say no.
                _queue.CompleteAdding();
            }
        }

        protected abstract void Write(byte[] rgba, int index);

        /// <summary>After the last frame: close the output. True when it is complete.</summary>
        protected abstract bool Close();

        protected abstract void Abort();

        protected abstract void DeleteOutput();

        protected virtual string DescribeFailure(Exception e) => e.Message;

        protected void Fail(string message) => _error = message;

        public virtual void Dispose()
        {
            if (!_queue.IsAddingCompleted)
                Cancel();
            _queue.Dispose();
        }
    }

    /// <summary>Pipes raw RGBA frames to ffmpeg (libx264, yuv420p, faststart).</summary>
    public sealed class ReplayVideoEncoder : ReplayFrameWriter
    {
        public const int DefaultFps = 30;
        public const int DefaultWidth = 1280;
        public const int DefaultHeight = 720;

        readonly Process _process;
        readonly Stream _stdin;
        readonly StringBuilder _log = new();

        ReplayVideoEncoder(string ffmpeg, string outputPath, int width, int height, int fps) : base(outputPath, width, height)
        {
            var info = new ProcessStartInfo(ffmpeg)
            {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in Arguments(width, height, fps, outputPath))
                info.ArgumentList.Add(a);
            _process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {ffmpeg}.");
            _process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null)
                    return;
                lock (_log)
                {
                    if (_log.Length < 8000)
                        _log.AppendLine(e.Data);
                }
            };
            _process.OutputDataReceived += (_, _) => { };
            _process.BeginErrorReadLine();
            _process.BeginOutputReadLine();
            _stdin = _process.StandardInput.BaseStream;
            StartWriting();
        }

        /// <summary>Starts ffmpeg at <paramref name="ffmpeg"/> writing <paramref name="outputPath"/>; its folder is made if missing.</summary>
        public static ReplayVideoEncoder Start(string ffmpeg, string outputPath, int width, int height, int fps)
        {
            var (w, h) = EvenSize(width, height);
            if (w != width || h != height)
                throw new ArgumentException($"libx264 with yuv420p needs an even size, not {width} x {height}.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
            return new ReplayVideoEncoder(ffmpeg, outputPath, width, height, fps);
        }

        /// <summary>
        /// The ffmpeg command line: raw RGBA frames of <paramref name="width"/> × <paramref name="height"/> at <paramref name="fps"/> on
        /// stdin, H.264 (libx264) in yuv420p for players that need it, the index at the front (faststart), no audio, overwrite.
        /// </summary>
        public static IReadOnlyList<string> Arguments(int width, int height, int fps, string outputPath) => new[]
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", "rgba", "-s", $"{width}x{height}", "-r", fps.ToString(CultureInfo.InvariantCulture), "-i", "-",
            "-an", "-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p", "-movflags", "+faststart",
            outputPath,
        };

        /// <summary>
        /// Frames for <paramref name="durationS"/> seconds at <paramref name="fps"/>: one at 0 and one every 1/fps up to and including
        /// the end when it lands on a frame, so frame i shows <see cref="FrameTime"/>(i). At least 1.
        /// </summary>
        public static int FrameCount(double durationS, int fps)
        {
            if (fps <= 0)
                throw new ArgumentOutOfRangeException(nameof(fps));
            if (!(durationS > 0) || !double.IsFinite(durationS))
                return 1;
            return (int)Math.Floor(durationS * fps + 1e-6) + 1;
        }

        /// <summary>Playback seconds that frame <paramref name="index"/> shows.</summary>
        public static double FrameTime(int index, int fps) => (double)index / fps;

        /// <summary>A size libx264 accepts in yuv420p: each side rounded down to an even number, at least 2.</summary>
        public static (int Width, int Height) EvenSize(double width, double height)
        {
            static int even(double v) => Math.Max(2, (int)Math.Floor(double.IsFinite(v) ? v : 2) & ~1);
            return (even(width), even(height));
        }

        /// <summary>
        /// ffmpeg's path: an executable named ffmpeg (ffmpeg.exe on Windows) in a folder of <paramref name="pathVariable"/> (the
        /// process's PATH when null). Null when there is none.
        /// </summary>
        public static string? FindFfmpeg(string? pathVariable = null)
        {
            string exe = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "ffmpeg.exe" : "ffmpeg";
            foreach (var dir in (pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), exe);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch (ArgumentException)
                {
                    // A malformed PATH entry.
                }
            }
            return null;
        }

        /// <summary>
        /// "Replay ship 2050-01-01 12-00-05 damagesim3d.mp4": the ship, the game time and the engine, with characters a file name
        /// cannot hold replaced by '_'. <paramref name="extension"/> without the dot; empty for a folder name.
        /// </summary>
        public static string FileName(string ship, DateTime gameTime, string engine, string extension)
        {
            string raw = $"Replay {ship} {gameTime.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture)} {engine}";
            var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|', '[', ']' }).ToHashSet();
            var name = new string(raw.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray());
            name = string.Join(" ", name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Replace(" + ", "+");
            if (name.Length > 120)
                name = name[..120];
            return extension.Length == 0 ? name : $"{name}.{extension}";
        }

        /// <summary><paramref name="path"/>, or the same with " (2)", " (3)"... before the extension when it is taken.</summary>
        public static string Unique(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                return path;
            string dir = Path.GetDirectoryName(path) ?? "", stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
            for (int i = 2; ; i++)
            {
                var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
                if (!File.Exists(candidate) && !Directory.Exists(candidate))
                    return candidate;
            }
        }

        protected override void Write(byte[] rgba, int index) => _stdin.Write(rgba, 0, rgba.Length);

        protected override bool Close()
        {
            _stdin.Close();
            if (!_process.WaitForExit(120_000))
            {
                _process.Kill(true);
                Fail("ffmpeg did not finish within two minutes.");
                return false;
            }
            _process.WaitForExit();
            if (_process.ExitCode != 0)
            {
                Fail($"ffmpeg exited with code {_process.ExitCode}: {Log()}");
                return false;
            }
            return File.Exists(OutputPath);
        }

        protected override void Abort()
        {
            try
            {
                _stdin.Close();
            }
            catch (IOException)
            {
            }
            if (!_process.HasExited)
                _process.Kill(true);
            _process.WaitForExit(5000);
        }

        protected override void DeleteOutput()
        {
            if (File.Exists(OutputPath))
                File.Delete(OutputPath);
        }

        protected override string DescribeFailure(Exception e)
        {
            Thread.Sleep(200); // let ffmpeg's last words arrive
            string log = Log();
            return log.Length > 0 ? $"ffmpeg stopped: {log}" : $"Writing to ffmpeg failed: {e.Message}";
        }

        string Log()
        {
            lock (_log)
                return _log.ToString().Trim();
        }

        public override void Dispose()
        {
            base.Dispose();
            _process.Dispose();
        }
    }

    /// <summary>The fallback without ffmpeg: one PNG per frame, frame_00001.png on, in a folder of its own.</summary>
    public sealed class ReplayPngSequenceWriter : ReplayFrameWriter
    {
        ReplayPngSequenceWriter(string folder, int width, int height) : base(folder, width, height) => StartWriting();

        public static ReplayPngSequenceWriter Start(string folder, int width, int height)
        {
            Directory.CreateDirectory(folder);
            return new ReplayPngSequenceWriter(folder, width, height);
        }

        /// <summary>The name of frame <paramref name="index"/> (0 based): frame_00001.png for the first, as ffmpeg's %05d pattern counts from 1.</summary>
        public static string FrameFileName(int index) => $"frame_{index + 1:D5}.png";

        protected override void Write(byte[] rgba, int index)
        {
            var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try
            {
                var surface = SDL.CreateSurfaceFrom(Width, Height, SDL.PixelFormat.ABGR8888, handle.AddrOfPinnedObject(), Width * 4);
                if (surface == IntPtr.Zero)
                    throw new IOException($"SDL could not wrap the frame: {SDL.GetError()}");
                try
                {
                    if (!SDL.SavePNG(surface, Path.Combine(OutputPath, FrameFileName(index))))
                        throw new IOException($"SDL could not save the PNG: {SDL.GetError()}");
                }
                finally
                {
                    SDL.DestroySurface(surface);
                }
            }
            finally
            {
                handle.Free();
            }
        }

        protected override bool Close() => Directory.Exists(OutputPath);

        protected override void Abort()
        {
        }

        protected override void DeleteOutput()
        {
            if (Directory.Exists(OutputPath))
                Directory.Delete(OutputPath, true);
        }
    }
}
