using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace Pulsar4X.Client.Feedback;

/// <summary>
/// Builds one feedback package: a zip in the outbox with report.json, log.txt, screenshot.png (if any) and
/// save.json.gz (if asked for, a game is loaded, and it fits the cap). The zip is written as <c>.partial</c> and renamed
/// when complete, so the outbox only ever holds whole packages.
/// </summary>
public static class FeedbackPackager
{
    /// <summary>
    /// The gzipped save is left out above this many bytes (noted in report.json as saveOmittedReason). About 8 MB, so a
    /// package fits the relay's Discord upload limit (10 MB).
    /// </summary>
    public const long DefaultSaveCapBytes = 8L * 1024 * 1024;

    /// <summary>
    /// The save is also left out when it would push the whole upload (save + screenshot + log + report) over this,
    /// leaving headroom under Discord's 10 MB.
    /// </summary>
    public const long UploadBudgetBytes = 9_500_000;

    /// <summary>Zip entry names, and the relay's multipart part name and content type for each.</summary>
    public const string ReportEntry = "report.json", LogEntry = "log.txt", ScreenshotEntry = "screenshot.png", SaveEntry = "save.json.gz";

    /// <summary>The client version (the assembly's informational version, else its version) for report.json and the X-Pulsar-Client header.</summary>
    public static string ClientVersion
    {
        get
        {
            var asm = typeof(FeedbackPackager).Assembly;
            var info = (System.Reflection.AssemblyInformationalVersionAttribute?)Attribute.GetCustomAttribute(
                asm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            return info?.InformationalVersion ?? asm.GetName().Version?.ToString() ?? "unknown";
        }
    }

    public const string ZipExtension = ".zip";
    const string PartialExtension = ".partial";

    /// <summary>
    /// Writes the package for <paramref name="report"/> into <paramref name="outbox"/> and returns its path.
    /// <paramref name="saveDeadline"/> bounds how long the save may take (an exit submit): past it the save is left
    /// out and noted. Throws when the zip cannot be written.
    /// </summary>
    public static string Build(FeedbackReport report, IFeedbackGame? game, string outbox, IReadOnlyList<string> logLines,
        long saveCapBytes = DefaultSaveCapBytes, DateTime? saveDeadline = null, DateTime? nowUtc = null)
    {
        Directory.CreateDirectory(outbox);
        DateTime now = nowUtc ?? DateTime.UtcNow;
        string name = $"feedback-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
        string work = Path.Combine(outbox, ".work-" + name);
        Directory.CreateDirectory(work);
        Task? detachedSave = null;
        try
        {
            var save = new SaveInfo { Requested = report.IncludeSave };
            string logText = string.Join(Environment.NewLine, logLines);
            byte[]? png = report.ScreenshotPng is { Length: > 0 } shot ? shot : null;
            string? gz = null;
            if (report.IncludeSave)
            {
                if (game == null)
                    save.OmittedReason = "no game loaded";
                else
                {
                    // report.json is small; reserve 64 KB for it and the multipart overhead.
                    long others = (png?.Length ?? 0) + System.Text.Encoding.UTF8.GetByteCount(logText) + 64 * 1024;
                    gz = SaveGzipped(game, work, save, Math.Min(saveCapBytes, UploadBudgetBytes - others), saveCapBytes, saveDeadline, out detachedSave);
                }
            }

            var info = new ReportJson
            {
                Text = report.Text ?? "",
                Contact = string.IsNullOrWhiteSpace(report.Contact) ? null : report.Contact,
                Source = report.Source ?? FeedbackReport.SourceInGame,
                GameVersion = ClientVersion,
                Commit = GitCommit(),
                Os = RuntimeInformation.OSDescription + " " + RuntimeInformation.OSArchitecture,
                Dotnet = RuntimeInformation.FrameworkDescription,
                GameDate = game?.GameDate?.ToString("yyyy-MM-dd HH:mm:ss"),
                Faction = game?.Faction,
                Utc = now.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                SaveOmittedReason = save.OmittedReason,
                SaveIncluded = save.Included,
                SaveRawBytes = save.RawBytes,
                SaveGzipBytes = save.GzipBytes,
                Screenshot = png != null,
                LogLines = logLines.Count,
            };

            string partial = Path.Combine(outbox, name + ZipExtension + PartialExtension);
            using (var zip = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                WriteText(zip, ReportEntry, JsonConvert.SerializeObject(info, Formatting.Indented));
                WriteText(zip, LogEntry, logText);
                if (png != null)
                {
                    using var s = zip.CreateEntry(ScreenshotEntry, CompressionLevel.NoCompression).Open();
                    s.Write(png, 0, png.Length);
                }
                if (gz != null)
                    zip.CreateEntryFromFile(gz, SaveEntry, CompressionLevel.NoCompression);
            }
            string final = Path.Combine(outbox, name + ZipExtension);
            File.Move(partial, final);
            return final;
        }
        finally
        {
            if (detachedSave == null)
                TryDeleteDirectory(work);
            else
                // An exit save past its deadline is still writing into the work folder: remove the folder when it
                // finishes (or on the next launch's stale-work clean-up if the process exits first).
                detachedSave.ContinueWith(t => { _ = t.Exception; TryDeleteDirectory(work); }, TaskScheduler.Default);
        }
    }

    /// <summary>The finished packages waiting in the outbox, oldest first (not the failed folder or ones with a .failed marker).</summary>
    public static IReadOnlyList<string> Pending(string outbox)
    {
        if (!Directory.Exists(outbox))
            return Array.Empty<string>();
        var files = new List<string>();
        foreach (var f in Directory.GetFiles(outbox, "*" + ZipExtension))
            if (!File.Exists(f + ".failed"))
                files.Add(f);
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    /// <summary>
    /// One feedback save at a time. An exit save that misses its deadline keeps the gate until it really finishes, so
    /// a later save never runs alongside it.
    /// </summary>
    static readonly SemaphoreSlim SaveGate = new(1, 1);

    /// <summary>
    /// Saves and gzips. An exit save (<paramref name="deadline"/> set) runs on its own task: past the deadline the
    /// package goes without it, and the task is returned in <paramref name="detached"/> (the engine save cannot be
    /// cancelled part-way, so it is left to finish; the caller must not delete its folder until then).
    /// </summary>
    static string? SaveGzipped(IFeedbackGame game, string work, SaveInfo save, long cap, long configuredCap, DateTime? deadline, out Task? detached)
    {
        detached = null;
        string raw = Path.Combine(work, "save.json");
        string gz = raw + ".gz";
        try
        {
            if (deadline is DateTime until)
            {
                var left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !SaveGate.Wait(left))
                {
                    save.OmittedReason = "save not finished within the exit time budget (another feedback save was running)";
                    return null;
                }
                var task = Task.Run(() =>
                {
                    try { game.SaveTo(raw, forExit: true); }
                    finally { SaveGate.Release(); }
                });
                left = until - DateTime.UtcNow;
                bool finished;
                try { finished = left > TimeSpan.Zero && task.Wait(left); }
                catch (AggregateException ae) { throw ae.InnerException ?? ae; }
                if (!finished)
                {
                    save.OmittedReason = "save not finished within the exit time budget";
                    detached = task;
                    return null;
                }
            }
            else
            {
                SaveGate.Wait();
                try { game.SaveTo(raw, forExit: false); }
                finally { SaveGate.Release(); }
            }

            if (!File.Exists(raw))
            {
                save.OmittedReason = "the save wrote no file";
                return null;
            }
            save.RawBytes = new FileInfo(raw).Length;
            if (IsGzipFile(raw))
            {
                // Saves are written gzip-compressed already (Game.SaveToFile): keep the bytes, do not gzip twice.
                File.Move(raw, gz, overwrite: true);
            }
            else
            {
                using (var input = File.OpenRead(raw))
                using (var output = File.Create(gz))
                using (var zipStream = new GZipStream(output, CompressionLevel.Optimal))
                    input.CopyTo(zipStream);
            }
            save.GzipBytes = new FileInfo(gz).Length;
            if (save.GzipBytes > cap)
            {
                save.OmittedReason = save.GzipBytes > configuredCap
                    ? $"save too large: {save.GzipBytes} bytes gzipped, cap {configuredCap}"
                    : $"save too large: {save.GzipBytes} bytes gzipped would push the upload over {UploadBudgetBytes} bytes with the screenshot and log";
                return null;
            }
            save.Included = true;
            return gz;
        }
        catch (Exception ex)
        {
            save.OmittedReason = "save failed: " + ex.Message;
            return null;
        }
    }

    static bool IsGzipFile(string path)
    {
        Span<byte> head = stackalloc byte[2];
        using var file = File.OpenRead(path);
        // The gzip magic bytes 1F 8B.
        return file.ReadAtLeast(head, 2, throwOnEndOfStream: false) == 2 && head[0] == 0x1F && head[1] == 0x8B;
    }

    static string? GitCommit()
    {
        try
        {
            string hash = AssemblyInfo.GetGitHash();
            return string.IsNullOrEmpty(hash) || hash.StartsWith("Could not", StringComparison.Ordinal) ? null : hash;
        }
        catch
        {
            return null;
        }
    }

    static void TryDeleteDirectory(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { }
    }

    static void WriteText(ZipArchive zip, string entry, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(entry, CompressionLevel.Optimal).Open());
        writer.Write(text);
    }

    /// <summary>
    /// report.json, also the relay's <c>report</c> part. The relay's fields: text, contact, source, gameVersion, commit,
    /// os, dotnet, gameDate, faction, utc, and saveOmittedReason (only when a requested save was left out). The save*,
    /// screenshot and logLines fields are extra detail for whoever reads the zip.
    /// </summary>
    public sealed class ReportJson
    {
        [JsonProperty("text")] public string Text { get; set; } = "";
        [JsonProperty("contact")] public string? Contact { get; set; }
        [JsonProperty("source")] public string Source { get; set; } = "";
        [JsonProperty("gameVersion")] public string? GameVersion { get; set; }
        [JsonProperty("commit")] public string? Commit { get; set; }
        [JsonProperty("os")] public string Os { get; set; } = "";
        [JsonProperty("dotnet")] public string Dotnet { get; set; } = "";
        [JsonProperty("gameDate")] public string? GameDate { get; set; }
        [JsonProperty("faction")] public string? Faction { get; set; }
        [JsonProperty("utc")] public string Utc { get; set; } = "";
        [JsonProperty("saveOmittedReason", NullValueHandling = NullValueHandling.Ignore)] public string? SaveOmittedReason { get; set; }
        [JsonProperty("saveIncluded")] public bool SaveIncluded { get; set; }
        [JsonProperty("saveRawBytes", NullValueHandling = NullValueHandling.Ignore)] public long? SaveRawBytes { get; set; }
        [JsonProperty("saveGzipBytes", NullValueHandling = NullValueHandling.Ignore)] public long? SaveGzipBytes { get; set; }
        [JsonProperty("screenshot")] public bool Screenshot { get; set; }
        [JsonProperty("logLines")] public int LogLines { get; set; }
    }

    sealed class SaveInfo
    {
        public bool Requested;
        public bool Included;
        public long? RawBytes;
        public long? GzipBytes;
        public string? OmittedReason;
    }
}
