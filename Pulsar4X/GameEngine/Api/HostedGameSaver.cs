using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// Writes a hosted game to disk from the server process: on the admin channel's Save and Shutdown, and when the server
    /// is stopped (SIGTERM, Ctrl+C). The clock is stopped first so the save is taken between ticks, and the file goes
    /// through <see cref="Game.SaveToFile"/> (temp file, then move), so a failed save leaves the previous one in place.
    /// One save at a time.
    /// </summary>
    public sealed class HostedGameSaver
    {
        private readonly Game _game;
        private readonly object _lock = new();

        /// <summary>Where a save with no path goes: the save the server was started from (or <c>--save-path</c>). Null = nowhere.</summary>
        public string? DefaultPath { get; }

        /// <summary>How long to wait for a running clock to stop before giving up on the save.</summary>
        public TimeSpan StopWait { get; init; } = TimeSpan.FromSeconds(60);

        public HostedGameSaver(Game game, string? defaultPath)
        {
            _game = game;
            DefaultPath = string.IsNullOrWhiteSpace(defaultPath) ? null : Path.GetFullPath(defaultPath);
        }

        public sealed record Result(bool Success, string? Path, string? Error);

        /// <summary>Save to <paramref name="path"/> (relative paths resolve beside <see cref="DefaultPath"/>), or to
        /// <see cref="DefaultPath"/> when null. A clock that was running is started again afterwards unless
        /// <paramref name="resume"/> is false (stopping the server).</summary>
        public Result Save(string? path = null, bool resume = true)
        {
            string? target = ResolvePath(path);
            if (target == null) return new Result(false, null, "No save path: the server was not started from a save; give a path.");
            lock (_lock)
            {
                var tp = _game.TimePulse;
                bool wasRunning = tp.IsRunning;
                if (wasRunning)
                {
                    tp.PauseTime();
                    var sw = Stopwatch.StartNew();
                    while (tp.IsRunning && sw.Elapsed < StopWait) Thread.Sleep(10);
                    if (tp.IsRunning) return new Result(false, target, "The clock did not stop in time; nothing was saved.");
                }
                try
                {
                    var dir = System.IO.Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    // The clock is stopped, but a newcomer's faction could be half founded.
                    tp.BetweenSteps(() => Game.SaveToFile(_game, target, setAutosaveBase: false));   // the server pins the autosave base itself (see Program)
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    if (wasRunning && resume) tp.StartTime();
                    return new Result(false, target, "Could not write the save: " + e.Message);
                }
                if (wasRunning && resume) tp.StartTime();
                return new Result(true, target, null);
            }
        }

        private string? ResolvePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return DefaultPath;
            if (System.IO.Path.IsPathRooted(path)) return System.IO.Path.GetFullPath(path);
            var baseDir = DefaultPath != null ? System.IO.Path.GetDirectoryName(DefaultPath) : null;
            return System.IO.Path.GetFullPath(baseDir != null ? System.IO.Path.Combine(baseDir, path) : path);
        }
    }
}
