using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace Pulsar4X.Client.Feedback;

/// <summary>
/// Outbox housekeeping: the cross-process upload lock, pruning the <c>failed</c> folder, and removing work left by a
/// process that died mid-package.
/// </summary>
public static class FeedbackOutbox
{
    /// <summary>The lock file in the outbox. Held while a process uploads, so two launches never send the same zip.</summary>
    public const string LockFileName = ".outbox.lock";

    /// <summary><c>failed/</c> keeps this many newest packages; older ones are deleted.</summary>
    public const int FailedKeep = 20;

    /// <summary>Work folders and <c>.partial</c> zips older than this were left by a process that died; they are removed.</summary>
    public static readonly TimeSpan StaleWorkAge = TimeSpan.FromHours(1);

    /// <summary>A retryable upload failure (403, 429, 5xx, timeout, network error) counts once; at this many the zip
    /// is moved to <c>failed/</c> with its sidecar. A cancelled upload (app closing) does not count.</summary>
    public const int MaxRetryAttempts = 5;

    /// <summary>The attempt sidecar next to a zip: <c>&lt;zip&gt;.attempts.json</c>.</summary>
    public const string AttemptsSuffix = ".attempts.json";

    public static string AttemptsPath(string zipPath) => zipPath + AttemptsSuffix;

    /// <summary>The sidecar's contents.</summary>
    public sealed class Attempts
    {
        [JsonProperty("attempts")] public int Count { get; set; }
        [JsonProperty("lastStatus")] public string? LastStatus { get; set; }
        [JsonProperty("lastAttemptUtc")] public string? LastAttemptUtc { get; set; }
    }

    /// <summary>The zip's attempt record (zero attempts when there is no sidecar or it is unreadable).</summary>
    public static Attempts ReadAttempts(string zipPath)
    {
        try
        {
            string path = AttemptsPath(zipPath);
            if (File.Exists(path))
                return JsonConvert.DeserializeObject<Attempts>(File.ReadAllText(path)) ?? new Attempts();
        }
        catch { /* corrupt: start again */ }
        return new Attempts();
    }

    /// <summary>Counts one failed attempt in the sidecar and returns the new count.</summary>
    public static int RecordFailedAttempt(string zipPath, string status, DateTime? nowUtc = null)
    {
        var a = ReadAttempts(zipPath);
        a.Count++;
        a.LastStatus = status;
        a.LastAttemptUtc = (nowUtc ?? DateTime.UtcNow).ToString("yyyy-MM-ddTHH:mm:ssZ");
        try
        {
            string path = AttemptsPath(zipPath);
            File.WriteAllText(path + ".tmp", JsonConvert.SerializeObject(a, Formatting.Indented));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Feedback: could not record the upload attempt for {Path.GetFileName(zipPath)}: {ex.Message}");
        }
        return a.Count;
    }

    public static void DeleteAttempts(string zipPath)
    {
        try { File.Delete(AttemptsPath(zipPath)); } catch { }
    }

    /// <summary>Deletes sidecars (and half-written sidecar temps) in <paramref name="dir"/> whose zip is gone. Returns how many.</summary>
    public static int DeleteOrphanSidecars(string dir)
    {
        if (!Directory.Exists(dir))
            return 0;
        int removed = 0;
        foreach (var sidecar in Directory.GetFiles(dir, "*" + AttemptsSuffix))
        {
            if (File.Exists(sidecar[..^AttemptsSuffix.Length]))
                continue;
            try { File.Delete(sidecar); removed++; } catch { }
        }
        foreach (var tmp in Directory.GetFiles(dir, "*" + AttemptsSuffix + ".tmp"))
        {
            try { File.Delete(tmp); removed++; } catch { }
        }
        return removed;
    }

    /// <summary>
    /// Takes the outbox upload lock, or returns null when another process (or another upload in this one) holds it.
    /// The lock is an exclusive open of <see cref="LockFileName"/> (FileShare.None: an advisory flock on Linux/macOS, a
    /// share lock on Windows); the OS drops it if the process dies, so a crash never leaves the outbox locked. Dispose
    /// to release. The file itself is left in place (deleting it would race the next taker).
    /// </summary>
    public static IDisposable? TryLock(string outbox)
    {
        try
        {
            Directory.CreateDirectory(outbox);
            return new FileStream(Path.Combine(outbox, LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Keeps the <paramref name="keep"/> newest zips (by file time) in <c>outbox/failed</c>, deleting older ones with
    /// their sidecars, and removes any sidecar whose zip is gone. Returns how many zips were deleted.
    /// </summary>
    public static int PruneFailed(string outbox, int keep = FailedKeep)
    {
        string dir = Path.Combine(outbox, FeedbackUploader.FailedFolderName);
        if (!Directory.Exists(dir))
            return 0;
        int deleted = 0;
        var old = new DirectoryInfo(dir).GetFiles("*" + FeedbackPackager.ZipExtension)
            .OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal)
            .Skip(Math.Max(0, keep));
        foreach (var file in old)
        {
            try { file.Delete(); deleted++; }
            catch { /* in use: next time */ }
        }
        DeleteOrphanSidecars(dir);
        return deleted;
    }

    /// <summary>
    /// Removes work folders and partial zips older than <see cref="StaleWorkAge"/>, and attempt sidecars in the
    /// outbox whose zip is gone. Returns how many were removed.
    /// </summary>
    public static int CleanStaleWork(string outbox, DateTime? nowUtc = null)
    {
        if (!Directory.Exists(outbox))
            return 0;
        DateTime cutoff = (nowUtc ?? DateTime.UtcNow) - StaleWorkAge;
        int removed = 0;
        foreach (var dir in new DirectoryInfo(outbox).GetDirectories(".work-*"))
        {
            if (dir.LastWriteTimeUtc >= cutoff)
                continue;
            try { dir.Delete(recursive: true); removed++; } catch { }
        }
        foreach (var file in new DirectoryInfo(outbox).GetFiles("*.partial"))
        {
            if (file.LastWriteTimeUtc >= cutoff)
                continue;
            try { file.Delete(); removed++; } catch { }
        }
        removed += DeleteOrphanSidecars(outbox);
        return removed;
    }
}
