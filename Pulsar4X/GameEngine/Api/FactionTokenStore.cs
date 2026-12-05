using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// Persistent faction tokens for network play: the proof a player presents to bind to (or rejoin) a
    /// faction. Kept in its own file beside the host, <b>outside the game save</b> (a save is a world
    /// file that gets shared; tokens must not travel with it). Comparison is constant-time.
    /// </summary>
    public sealed class FactionTokenStore
    {
        private readonly Dictionary<int, string> _tokens = new();
        private readonly object _lock = new();
        private readonly string? _path;

        public FactionTokenStore(string? path = null)
        {
            _path = path;
            if (path != null && File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<int, string>>(File.ReadAllText(path));
                if (loaded != null) foreach (var kv in loaded) _tokens[kv.Key] = kv.Value;
            }
        }

        /// <summary>Faction ids that can be claimed.</summary>
        public IReadOnlyList<int> Slots { get { lock (_lock) return _tokens.Keys.OrderBy(k => k).ToList(); } }

        /// <summary>A token as it may appear in a log or message: its first 4 characters then <c>***</c>. Never print a whole token.</summary>
        public static string Mask(string? token)
            => string.IsNullOrEmpty(token) ? "***" : token.Length <= 8 ? "***" : token[..4] + "***";

        /// <summary>The token for a faction, minting and persisting one on first use.</summary>
        public string GetOrCreate(int factionId)
        {
            lock (_lock)
            {
                if (_tokens.TryGetValue(factionId, out var t)) return t;
                t = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
                _tokens[factionId] = t;
                Save();
                return t;
            }
        }

        public bool Validate(int factionId, string? presented)
        {
            if (presented is null) return false;
            string? expected;
            lock (_lock) if (!_tokens.TryGetValue(factionId, out expected)) return false;
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(presented));
        }

        private void Save()
        {
            if (_path == null) return;
            var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // Written owner-only from the first byte (a temp file created 0600 on Unix), then moved over the old file, so the
            // tokens are never readable by others, not even briefly, and a crash mid-write leaves the old file whole.
            var full = Path.GetFullPath(_path);
            var tmp = full + ".tmp-" + Environment.ProcessId;
            if (File.Exists(tmp)) File.Delete(tmp);   // a stale temp keeps its old mode if reused: start fresh
            var opts = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            try
            {
                using (var fs = new FileStream(tmp, opts)) fs.Write(JsonSerializer.SerializeToUtf8Bytes(_tokens));
                File.Move(tmp, full, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }
}
