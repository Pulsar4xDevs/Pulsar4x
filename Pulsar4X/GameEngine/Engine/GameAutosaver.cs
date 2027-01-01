using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Pulsar4X.Api;

namespace Pulsar4X.Engine
{
    /// <summary>What happened to one autosave: written to <see cref="Path"/>, or not (<see cref="Error"/>).</summary>
    public sealed record AutosaveResult(bool Success, string? Path, int Slot, DateTime GameDate, string? Error);

    /// <summary>One autosave file found on disk.</summary>
    public sealed record AutosaveFile(string Path, string BaseName, int Slot, DateTime WrittenUtc);

    /// <summary>Saved with the game: which game day the last autosave was taken for, and which slot is written next.</summary>
    internal sealed class AutosaveProgress
    {
        /// <summary>Midnight of the game day the last autosave was taken for. Null until the first step of a new game, which counts
        /// from the day it started in.</summary>
        [JsonProperty] public DateTime? LastDay { get; set; }
        /// <summary>The slot (1 based) the next autosave goes to.</summary>
        [JsonProperty] public int NextSlot { get; set; } = 1;
    }

    /// <summary>
    /// The rotating autosave, for local games and hosted servers alike (it lives in the engine, on the clock).
    /// <para><b>When.</b> After a simulation step, on the simulation thread, so the snapshot is taken between steps. If the
    /// game date's midnight is <see cref="AutosaveSettings.IntervalDays"/> or more past the last autosave's day, one autosave
    /// is taken (a step that skips ten days writes one). A game that has never autosaved counts from the day it was in at its first step, so the first midnight writes the first save.</para>
    /// <para><b>Off the critical path.</b> Only the serialisation into memory runs on the simulation thread; compressing and
    /// writing happen on a worker. One write at a time: if the previous one is still running when the next is due, the
    /// check repeats after the next step (nothing is queued). A failure never reaches the simulation; it is traced and
    /// reported in <see cref="Completed"/>.</para>
    /// <para><b>Files.</b> <c>&lt;savename&gt;.autosave1</c> .. <c>.autosaveN</c> beside the game's save file
    /// (<see cref="SaveFilePath"/>; set by <see cref="Game.LoadFromFile"/> and <see cref="Game.SaveToFile"/>). The name is the
    /// save file's name without its extension, and an <c>.autosaveN</c> file loaded as a game continues the same set. A
    /// game with no save file goes to <c>&lt;folder&gt;/&lt;game name&gt;.autosaveN</c>, folder =
    /// <see cref="FolderOverride"/> or <see cref="UserSavesFolder"/>. With neither, nothing is written.</para>
    /// <para><b>Which one is overwritten.</b> A rotation index saved with the game (<c>NextSlot</c>), not file times: slot
    /// 1, 2, .. N, then 1 again. It is part of the snapshot it is written into, so a game loaded from an autosave carries
    /// on from where that autosave was. A deleted file is simply recreated when its turn comes; a smaller count wraps the
    /// index; files above the count are left alone.</para>
    /// <para><b>Never during Space Master.</b> <see cref="SuspendWhen"/> (the server sets it to "a paused SM session holds
    /// the clock") defers the autosave. It is not forgotten: the day check still holds, so the first step after the session
    /// writes it. The SM hold is never part of a save (it is not saved state).</para>
    /// <para><b>Writes</b> go to <c>&lt;file&gt;.tmp</c> and are moved over the slot, so a slot is always a whole save or the previous one.</para>
    /// </summary>
    public sealed class GameAutosaver
    {
        /// <summary>File extension prefix; the slot number follows (<c>.autosave2</c>).</summary>
        public const string ExtensionPrefix = ".autosave";

        /// <summary>The folder for a game that has no save file yet (the user's saves folder). Process-wide; the client sets it once
        /// at start, the engine does not know where it is.</summary>
        public static string? UserSavesFolder { get; set; }

        private static readonly Regex AutosaveName = new(@"^(?<base>.+)\.autosave(?<slot>[0-9]+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly Game _game;
        private string? _saveFilePath;
        private int _writing;
        private bool _warnedNoPlace;

        internal GameAutosaver(Game game) { _game = game; }

        /// <summary>The game's save file (what it was loaded from or last saved to). The autosaves go beside it.</summary>
        public string? SaveFilePath { get => Volatile.Read(ref _saveFilePath); set => Volatile.Write(ref _saveFilePath, string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value)); }

        /// <summary>Folder for this game when it has no save file, instead of <see cref="UserSavesFolder"/>.</summary>
        public string? FolderOverride { get; set; }

        /// <summary>When this returns true the autosave is held back (see the class notes). Called on the simulation thread; keep it quick.</summary>
        public Func<bool>? SuspendWhen { get; set; }

        /// <summary>Raised on the worker thread after each autosave attempt that got as far as writing (or failed to).</summary>
        public event Action<AutosaveResult>? Completed;

        /// <summary>The latest result, or null before the first autosave.</summary>
        public AutosaveResult? LastResult { get; private set; }

        /// <summary>True while a write is in progress.</summary>
        public bool IsWriting => Volatile.Read(ref _writing) != 0;

        /// <summary>Test seam: runs on the worker just before it writes.</summary>
        internal Action? BeforeWrite { get; set; }

        /// <summary>Waits until no write is in progress (the server calls it before it exits). True when idle.</summary>
        public bool WaitIdle(TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            while (IsWriting)
            {
                if (sw.Elapsed >= timeout) return false;
                Thread.Sleep(5);
            }
            return true;
        }

        /// <summary>Where the files would go: the path without the slot ("&lt;folder&gt;/&lt;name&gt;"), or null when there is nowhere.</summary>
        public string? BasePath()
        {
            var file = SaveFilePath;
            if (file != null)
                return BasePathFor(file);
            var folder = !string.IsNullOrWhiteSpace(FolderOverride) ? FolderOverride : UserSavesFolder;
            if (string.IsNullOrWhiteSpace(folder)) return null;
            return Path.Combine(Path.GetFullPath(folder), SafeFileName(_game.Name));
        }

        /// <summary>The autosave file for <paramref name="slot"/>, or null when there is nowhere to put it.</summary>
        public string? PathForSlot(int slot) => BasePath() is { } b ? b + ExtensionPrefix + slot : null;

        /// <summary>"dir/Game.sav" gives "dir/Game"; "dir/Game.autosave2" also gives "dir/Game".</summary>
        public static string BasePathFor(string saveFile)
        {
            var full = Path.GetFullPath(saveFile);
            var dir = Path.GetDirectoryName(full) ?? "";
            var stem = Path.GetFileNameWithoutExtension(full);
            if (AutosaveName.Match(Path.GetFileName(full)) is { Success: true } m) stem = m.Groups["base"].Value;
            if (stem.Length == 0) stem = "game";
            return Path.Combine(dir, stem);
        }

        /// <summary>True for a file name ending <c>.autosave</c> and a number.</summary>
        public static bool IsAutosaveFile(string path, out string baseName, out int slot)
        {
            baseName = ""; slot = 0;
            var m = AutosaveName.Match(Path.GetFileName(path));
            if (!m.Success || !int.TryParse(m.Groups["slot"].Value, out slot)) return false;
            baseName = m.Groups["base"].Value;
            return true;
        }

        /// <summary>Every autosave file in <paramref name="folder"/>, newest first (for a load screen).</summary>
        public static IReadOnlyList<AutosaveFile> List(string folder)
        {
            if (!Directory.Exists(folder)) return Array.Empty<AutosaveFile>();
            var found = new List<AutosaveFile>();
            foreach (var path in Directory.EnumerateFiles(folder))
                if (IsAutosaveFile(path, out var b, out var s))
                    found.Add(new AutosaveFile(path, b, s, File.GetLastWriteTimeUtc(path)));
            return found.OrderByDescending(f => f.WrittenUtc).ThenBy(f => f.BaseName, StringComparer.Ordinal).ThenBy(f => f.Slot).ToList();
        }

        /// <summary>Turns a game name into a safe file name stem.</summary>
        public static string SafeFileName(string? name)
        {
            // The characters Windows refuses too, so a game named on one system gets the same file name on another.
            var bad = Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*").ToArray();
            var chars = (name ?? "").Trim().Select(c => bad.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
            var s = new string(chars).Trim(' ', '.');
            if (s.Length > 64) s = s[..64].TrimEnd(' ', '.');
            return s.Length == 0 ? "game" : s;
        }

        /// <summary>Applies command-line style overrides to the game's saved settings. Null leaves a value as it is.
        /// Returns what is wrong when a value is out of range (nothing is changed then).</summary>
        public static string? ApplyOverrides(Game game, bool? enabled, int? intervalDays, int? count)
        {
            var next = game.Autosave with
            {
                Enabled = enabled ?? game.Autosave.Enabled,
                IntervalDays = intervalDays ?? game.Autosave.IntervalDays,
                Count = count ?? game.Autosave.Count,
            };
            if (next.Validate() is { } bad) return bad;
            game.Autosave = next;
            return null;
        }

        /// <summary>Called by the clock after each completed step, on the simulation thread. Never throws.</summary>
        internal void OnStepCompleted(DateTime stepStart)
        {
            try { Check(stepStart); }
            catch (Exception e) { Trace.WriteLine("Autosave check failed: " + e); }
        }

        private void Check(DateTime stepStart)
        {
            var settings = _game.Autosave;
            if (settings is not { Enabled: true }) return;
            var progress = _game.AutosaveProgress;
            var day = _game.TimePulse.GameGlobalDateTime.Date;
            // A game with no autosave yet starts counting from the day it was in before this step (so its first midnight saves);
            // a date set back (an SM edit) moves the baseline back. Nothing is written for either.
            if (progress.LastDay is null) progress.LastDay = stepStart.Date;
            else if (day < progress.LastDay) { progress.LastDay = day; return; }
            var last = progress.LastDay.Value;
            if (day < last.AddDays(settings.EffectiveIntervalDays)) return;
            if (SuspendWhen?.Invoke() == true) return;   // still due: the first step after the session writes it

            var basePath = BasePath();
            if (basePath == null)
            {
                if (!_warnedNoPlace)
                {
                    _warnedNoPlace = true;
                    Trace.WriteLine("Autosave: no save file and no saves folder set, so nothing is autosaved.");
                }
                return;
            }
            if (Interlocked.CompareExchange(ref _writing, 1, 0) != 0) return;   // the last one is still being written; ask again next step

            int count = settings.EffectiveCount;
            int slot = progress.NextSlot < 1 || progress.NextSlot > count ? 1 : progress.NextSlot;
            var previousNext = progress.NextSlot;
            progress.LastDay = day;                       // a failure waits for the next interval rather than retrying every step
            progress.NextSlot = slot % count + 1;         // part of the snapshot, so a game loaded from this file carries on
            byte[] json;
            try
            {
                using var ms = new MemoryStream(1 << 20);
                Game.Save(_game, ms, compress: false);
                json = ms.ToArray();
            }
            catch (Exception e)
            {
                progress.NextSlot = previousNext;
                Volatile.Write(ref _writing, 0);
                Report(new AutosaveResult(false, null, slot, day, "Could not take the snapshot: " + e.Message));
                return;
            }
            string target = basePath + ExtensionPrefix + slot;
            _ = Task.Run(() => Write(json, target, slot, day));
        }

        private void Write(byte[] json, string target, int slot, DateTime gameDate)
        {
            AutosaveResult result;
            string temp = target + ".tmp";
            try
            {
                BeforeWrite?.Invoke();
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                using (var gz = new GZipStream(file, CompressionLevel.Fastest))
                    gz.Write(json, 0, json.Length);
                File.Move(temp, target, overwrite: true);
                result = new AutosaveResult(true, target, slot, gameDate, null);
            }
            catch (Exception e)
            {
                try { File.Delete(temp); } catch (Exception) { /* nothing more to do */ }
                result = new AutosaveResult(false, target, slot, gameDate, "Could not write the autosave: " + e.Message);
            }
            finally
            {
                Volatile.Write(ref _writing, 0);
            }
            Report(result);
        }

        private void Report(AutosaveResult result)
        {
            LastResult = result;
            if (!result.Success) Trace.WriteLine($"Autosave failed (slot {result.Slot}, game date {result.GameDate:yyyy-MM-dd}): {result.Error}");
            try { Completed?.Invoke(result); }
            catch (Exception e) { Trace.WriteLine("Autosave listener failed: " + e.Message); }
        }
    }
}
