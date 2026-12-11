using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace Pulsar4X.Client.Feedback;

/// <summary>
/// Uploads outbox packages to the relay. The zip is the on-disk form; each upload unpacks it into one
/// multipart/form-data POST to the endpoint with the parts <c>report</c> (application/json), <c>log</c> (text/plain),
/// <c>screenshot</c> (image/png) and <c>save</c> (application/gzip), leaving out any that are absent, and the header
/// <c>X-Pulsar-Client: &lt;version&gt;</c>, plus an explicit <see cref="UserAgent"/>. No credentials: the endpoint is a plain URL.
/// <list type="bullet">
/// <item>2xx: sent; the zip is deleted.</item>
/// <item>4xx other than 403 and 429: refused; the zip is moved to <c>outbox/failed</c> (kept, never retried). So is a zip over
/// <see cref="MaxUploadBytes"/> or a part cap (checked before reading) and an unreadable zip.</item>
/// <item>403 (an edge block, e.g. Cloudflare error 1010), 429, 5xx, network error or timeout: the zip stays in the
/// outbox for the next launch, counted in <c>&lt;zip&gt;.attempts.json</c>; after
/// <see cref="FeedbackOutbox.MaxRetryAttempts"/> it goes to <c>failed/</c> with that sidecar. A cancelled upload (app
/// closing) is kept and not counted.</item>
/// </list>
/// </summary>
public sealed class FeedbackUploader
{
    public const string ClientHeader = "X-Pulsar-Client";

    /// <summary>
    /// The User-Agent every upload sends. Cloudflare's edge in front of the relay refuses some default library agents
    /// (403, error 1010), so it is always explicit.
    /// </summary>
    public static string UserAgent(string? version = null)
        => $"Pulsar4X/{SanitizeVersion(version ?? FeedbackPackager.ClientVersion)} (+https://github.com/Pulsar4xDevs/Pulsar4x)";

    /// <summary>
    /// A zip, or the sum of its parts, over this many bytes is never sent (moved to <c>failed/</c>): the relay posts the
    /// parts to Discord as they are, and Discord's upload limit is 10 MB.
    /// </summary>
    public const long MaxUploadBytes = 10_000_000;

    /// <summary>Per-part caps, checked against the zip's recorded sizes before anything is read into memory.</summary>
    public static long PartCap(string entry) => entry switch
    {
        FeedbackPackager.ReportEntry => 1_000_000,
        FeedbackPackager.LogEntry => 4_000_000,
        FeedbackPackager.SaveEntry => FeedbackPackager.DefaultSaveCapBytes,
        _ => MaxUploadBytes,
    };
    public const string FailedFolderName = "failed";

    /// <summary>Zip entry → (part name, content type).</summary>
    public static readonly IReadOnlyList<(string Entry, string Part, string ContentType)> Parts = new[]
    {
        (FeedbackPackager.ReportEntry, "report", "application/json"),
        (FeedbackPackager.LogEntry, "log", "text/plain"),
        (FeedbackPackager.ScreenshotEntry, "screenshot", "image/png"),
        (FeedbackPackager.SaveEntry, "save", "application/gzip"),
    };

    readonly HttpClient _http;
    readonly string _clientVersion;

    public FeedbackUploader(HttpClient http, string? clientVersion = null)
    {
        _http = http;
        _clientVersion = SanitizeVersion(clientVersion ?? FeedbackPackager.ClientVersion);
    }

    /// <summary>Uploads one zip and deletes, moves or keeps it by the answer.</summary>
    public async Task<FeedbackSendResult> UploadAsync(string zipPath, string endpoint, CancellationToken ct = default)
    {
        HttpRequestMessage request;
        try
        {
            request = BuildRequest(zipPath, endpoint);
        }
        catch (FeedbackPackageTooLargeException ex)
        {
            string moved = MoveToFailed(zipPath);
            return new FeedbackSendResult(FeedbackSendStatus.Rejected, moved, ex.Message + "; moved to the failed folder");
        }
        catch (InvalidDataException ex)
        {
            // Not a readable zip: retrying will never help.
            string moved = MoveToFailed(zipPath);
            return new FeedbackSendResult(FeedbackSendStatus.Rejected, moved, "unreadable package moved to the failed folder: " + ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FeedbackSendResult(FeedbackSendStatus.UploadFailed, zipPath, "could not read the package: " + ex.Message + "; kept in the outbox");
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            return new FeedbackSendResult(FeedbackSendStatus.UploadFailed, zipPath, "bad feedback endpoint: " + ex.Message + "; kept in the outbox");
        }

        using (request)
        {
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new FeedbackSendResult(FeedbackSendStatus.UploadFailed, zipPath, "upload cancelled; kept for the next launch");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                string kind = ex is TaskCanceledException ? "timeout" : "network error";
                return RetryableFailure(zipPath, kind, "upload failed: " + ex.Message, null);
            }

            using (response)
            {
                int code = (int)response.StatusCode;
                if (code is >= 200 and < 300)
                {
                    TryDelete(zipPath);
                    FeedbackOutbox.DeleteAttempts(zipPath);
                    return new FeedbackSendResult(FeedbackSendStatus.Uploaded, zipPath, $"sent ({code})", code);
                }
                // 403 is retried: Cloudflare's edge answers 403 for things like a blocked agent (error 1010), which says
                // nothing about the report itself.
                if (code is >= 400 and < 500 && response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden))
                {
                    string moved = MoveToFailed(zipPath);
                    return new FeedbackSendResult(FeedbackSendStatus.Rejected, moved, $"relay refused the report ({code}); moved to the failed folder", code);
                }
                return RetryableFailure(zipPath, code.ToString(), $"relay answered {code}", code);
            }
        }
    }

    /// <summary>
    /// Uploads every finished zip in the outbox (not the failed folder), oldest first, holding the outbox lock
    /// (<see cref="FeedbackOutbox.TryLock"/>). Returns one result per zip; empty when another process holds the lock.
    /// Also removes stale work and prunes <c>failed/</c>.
    /// </summary>
    public async Task<IReadOnlyList<FeedbackSendResult>> RetryOutboxAsync(string outbox, string endpoint, CancellationToken ct = default)
    {
        var results = new List<FeedbackSendResult>();
        using var outboxLock = FeedbackOutbox.TryLock(outbox);
        if (outboxLock == null)
        {
            Console.WriteLine("Feedback: the outbox is being uploaded by another Pulsar4X; skipping the retry.");
            return results;
        }
        FeedbackOutbox.CleanStaleWork(outbox);
        FeedbackOutbox.PruneFailed(outbox);
        foreach (var zip in FeedbackPackager.Pending(outbox))
        {
            if (ct.IsCancellationRequested)
                break;
            results.Add(await UploadAsync(zip, endpoint, ct).ConfigureAwait(false));
        }
        return results;
    }

    /// <summary>The POST for one zip: its entries as the relay's parts (in memory; packages are under ~10 MB).</summary>
    public HttpRequestMessage BuildRequest(string zipPath, string endpoint)
    {
        var uri = new Uri(endpoint, UriKind.Absolute);
        long zipBytes = new FileInfo(zipPath).Length;
        if (zipBytes > MaxUploadBytes)
            throw new FeedbackPackageTooLargeException($"package too large: {zipBytes} bytes, limit {MaxUploadBytes}");
        var content = new MultipartFormDataContent();
        try
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                // Check the recorded sizes first, so nothing oversized is read into memory.
                long total = 0;
                foreach (var (entryName, _, _) in Parts)
                {
                    if (zip.GetEntry(entryName) is not { } entry)
                        continue;
                    if (entry.Length > PartCap(entryName))
                        throw new FeedbackPackageTooLargeException($"package part {entryName} too large: {entry.Length} bytes, limit {PartCap(entryName)}");
                    total += entry.Length;
                }
                if (total > MaxUploadBytes)
                    throw new FeedbackPackageTooLargeException($"package too large: parts total {total} bytes, limit {MaxUploadBytes}");

                foreach (var (entryName, part, type) in Parts)
                {
                    var entry = zip.GetEntry(entryName);
                    if (entry == null)
                        continue;
                    var body = new ByteArrayContent(ReadBounded(entry));
                    body.Headers.ContentType = new MediaTypeHeaderValue(type);
                    // workerd's formData() rejects the unquoted name=report tokens Add() would emit.
                    SetQuotedDisposition(body, part, entryName);
                    content.Add(body, part, entryName);
                }
            }
            var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
            request.Headers.TryAddWithoutValidation(ClientHeader, _clientVersion);
            request.Headers.Remove("User-Agent");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent(_clientVersion));
            return request;
        }
        catch
        {
            content.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Quoted <c>name</c>/<c>filename</c> on a part, with no <c>filename*</c>. Must be set before
    /// <see cref="MultipartFormDataContent.Add"/>, which would otherwise write unquoted tokens that
    /// Cloudflare Workers' formData() parser rejects (HTTP 400, "could not parse multipart body").
    /// </summary>
    internal static void SetQuotedDisposition(HttpContent content, string name, string fileName)
    {
        if (name.Length == 0 || fileName.Length == 0
            || name.IndexOfAny(DispositionUnsafe) >= 0 || fileName.IndexOfAny(DispositionUnsafe) >= 0)
            throw new ArgumentException("invalid multipart part name");
        string header = "form-data; name=\"" + name + "\"; filename=\"" + fileName + "\"";
        if (!content.Headers.TryAddWithoutValidation("Content-Disposition", header))
            throw new InvalidOperationException("could not set Content-Disposition for " + name);
    }

    static readonly char[] DispositionUnsafe = { '"', '\r', '\n', ';' };

    /// <summary>Reads an entry, refusing more bytes than its recorded size (a zip that lies about it is unreadable).</summary>
    static byte[] ReadBounded(ZipArchiveEntry entry)
    {
        long declared = entry.Length;
        var bytes = new byte[declared];
        using var stream = entry.Open();
        int read = 0;
        while (read < declared)
        {
            int n = stream.Read(bytes, read, (int)Math.Min(int.MaxValue, declared - read));
            if (n == 0)
                throw new InvalidDataException($"{entry.FullName} is shorter than its recorded size");
            read += n;
        }
        if (stream.ReadByte() != -1)
            throw new InvalidDataException($"{entry.FullName} is longer than its recorded size");
        return bytes;
    }

    /// <summary>
    /// A retryable failure (403, 429, 5xx, timeout, network error): counted in the zip's sidecar; the zip stays for the
    /// next launch until <see cref="FeedbackOutbox.MaxRetryAttempts"/>, then goes to <c>failed/</c> with its sidecar.
    /// </summary>
    static FeedbackSendResult RetryableFailure(string zipPath, string status, string message, int? code)
    {
        int attempts = FeedbackOutbox.RecordFailedAttempt(zipPath, status);
        if (attempts >= FeedbackOutbox.MaxRetryAttempts)
        {
            string moved = MoveToFailed(zipPath);
            return new FeedbackSendResult(FeedbackSendStatus.Rejected, moved,
                $"{message}; gave up after {attempts} attempts, moved to the failed folder", code);
        }
        return new FeedbackSendResult(FeedbackSendStatus.UploadFailed, zipPath,
            $"{message}; kept for the next launch (attempt {attempts} of {FeedbackOutbox.MaxRetryAttempts})", code);
    }

    /// <summary>Header-safe version: printable ASCII only (no CR/LF, controls, spaces or non-ASCII); "unknown" if nothing is left.</summary>
    public static string SanitizeVersion(string? version)
    {
        var sb = new System.Text.StringBuilder();
        foreach (char c in version ?? "")
            if (c > ' ' && c < 0x7F)
                sb.Append(c);
        return sb.Length == 0 ? "unknown" : sb.ToString();
    }

    static string MoveToFailed(string zipPath)
    {
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(zipPath)!, FailedFolderName);
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, Path.GetFileName(zipPath));
            File.Move(zipPath, target, overwrite: true);
            string sidecar = FeedbackOutbox.AttemptsPath(zipPath);
            if (File.Exists(sidecar))
            {
                try { File.Move(sidecar, FeedbackOutbox.AttemptsPath(target), overwrite: true); }
                catch { FeedbackOutbox.DeleteAttempts(zipPath); }
            }
            FeedbackOutbox.PruneFailed(Path.GetDirectoryName(zipPath)!);
            return target;
        }
        catch
        {
            // Could not move it: fall back to a marker so it is not retried.
            try { File.WriteAllText(zipPath + ".failed", "refused by the relay"); } catch { }
            return zipPath;
        }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}

/// <summary>A package over the upload caps; it is moved to <c>failed/</c>, never sent.</summary>
public sealed class FeedbackPackageTooLargeException : Exception
{
    public FeedbackPackageTooLargeException(string message) : base(message) { }
}
