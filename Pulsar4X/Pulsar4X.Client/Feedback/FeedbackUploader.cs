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
/// <c>X-Pulsar-Client: &lt;version&gt;</c>. No credentials: the endpoint is a plain URL.
/// <list type="bullet">
/// <item>2xx: sent; the zip is deleted.</item>
/// <item>4xx other than 429: refused; the zip is moved to <c>outbox/failed</c> (kept, never retried).</item>
/// <item>429, 5xx, network error or timeout: the zip stays in the outbox for the next launch.</item>
/// </list>
/// </summary>
public sealed class FeedbackUploader
{
    public const string ClientHeader = "X-Pulsar-Client";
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
        _clientVersion = clientVersion ?? FeedbackPackager.ClientVersion;
    }

    /// <summary>Uploads one zip and deletes, moves or keeps it by the answer.</summary>
    public async Task<FeedbackSendResult> UploadAsync(string zipPath, string endpoint, CancellationToken ct = default)
    {
        HttpRequestMessage request;
        try
        {
            request = BuildRequest(zipPath, endpoint);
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
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException && !ct.IsCancellationRequested)
            {
                return new FeedbackSendResult(FeedbackSendStatus.UploadFailed, zipPath, "upload failed: " + ex.Message + "; kept for the next launch");
            }

            using (response)
            {
                int code = (int)response.StatusCode;
                if (code is >= 200 and < 300)
                {
                    TryDelete(zipPath);
                    return new FeedbackSendResult(FeedbackSendStatus.Uploaded, zipPath, $"sent ({code})", code);
                }
                if (code is >= 400 and < 500 && response.StatusCode != HttpStatusCode.TooManyRequests)
                {
                    string moved = MoveToFailed(zipPath);
                    return new FeedbackSendResult(FeedbackSendStatus.Rejected, moved, $"relay refused the report ({code}); moved to the failed folder", code);
                }
                return new FeedbackSendResult(FeedbackSendStatus.UploadFailed, zipPath, $"relay answered {code}; kept for the next launch", code);
            }
        }
    }

    /// <summary>Uploads every finished zip in the outbox (not the failed folder), oldest first. One result per zip.</summary>
    public async Task<IReadOnlyList<FeedbackSendResult>> RetryOutboxAsync(string outbox, string endpoint, CancellationToken ct = default)
    {
        var results = new List<FeedbackSendResult>();
        foreach (var zip in FeedbackPackager.Pending(outbox))
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await UploadAsync(zip, endpoint, ct).ConfigureAwait(false));
        }
        return results;
    }

    /// <summary>The POST for one zip: its entries as the relay's parts (in memory; packages are under ~10 MB).</summary>
    public HttpRequestMessage BuildRequest(string zipPath, string endpoint)
    {
        var uri = new Uri(endpoint, UriKind.Absolute);
        var content = new MultipartFormDataContent();
        try
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (var (entryName, part, type) in Parts)
                {
                    var entry = zip.GetEntry(entryName);
                    if (entry == null)
                        continue;
                    using var stream = entry.Open();
                    using var buffer = new MemoryStream();
                    stream.CopyTo(buffer);
                    var body = new ByteArrayContent(buffer.ToArray());
                    body.Headers.ContentType = new MediaTypeHeaderValue(type);
                    content.Add(body, part, entryName);
                }
            }
            var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
            request.Headers.TryAddWithoutValidation(ClientHeader, _clientVersion);
            return request;
        }
        catch
        {
            content.Dispose();
            throw;
        }
    }

    static string MoveToFailed(string zipPath)
    {
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(zipPath)!, FailedFolderName);
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, Path.GetFileName(zipPath));
            File.Move(zipPath, target, overwrite: true);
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
