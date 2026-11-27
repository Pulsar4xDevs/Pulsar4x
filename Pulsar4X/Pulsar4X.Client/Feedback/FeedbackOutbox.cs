using System;
using System.IO;
using System.Linq;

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

    /// <summary>Keeps the <paramref name="keep"/> newest zips (by file time) in <c>outbox/failed</c>. Returns how many were deleted.</summary>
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
        return deleted;
    }

    /// <summary>Removes work folders and partial zips older than <see cref="StaleWorkAge"/>. Returns how many were removed.</summary>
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
        return removed;
    }
}
