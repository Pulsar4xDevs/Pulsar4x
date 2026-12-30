using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Feedback;

namespace Pulsar4X.Tests;

[TestFixture, NonParallelizable]
public class FeedbackServiceTests
{
    string _dir = "";

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "pulsar-feedback-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        FeedbackService.Flush(TimeSpan.FromSeconds(5));
        try { Directory.Delete(_dir, true); } catch { }
        Assert.That(FakeHandler.LiveHits, Is.Zero, "a test sent a request to the live relay URL");
    }

    const string TestEndpoint = "https://relay.example/f";

    /// <summary>
    /// Initialize for tests: always a fake handler, and the settings file is written first with an explicit endpoint
    /// ("" = uploads off by default, or a test URL), so the live default relay is never in effect.
    /// </summary>
    void Init(HttpMessageHandler handler, string endpoint = "", bool retryOutbox = false, string? dir = null)
    {
        string d = dir ?? _dir;
        var existing = FeedbackSettings.Load(d);
        existing.FeedbackEndpoint = endpoint;
        existing.Save(d);
        FeedbackService.Initialize(d, handler, captureLog: false, retryOutbox: retryOutbox);
        Assert.That(FeedbackService.FeedbackEndpoint, Is.Not.EqualTo(FeedbackSettings.DefaultEndpoint));
    }

    sealed class FakeGame : IFeedbackGame
    {
        public byte[] Bytes = System.Text.Encoding.UTF8.GetBytes("{\"save\":true}");
        public TimeSpan Delay = TimeSpan.Zero;
        public int Saves;
        public DateTime? GameDate => new DateTime(2045, 3, 4, 5, 6, 7);
        public string? Faction => "Terran Federation";

        public void SaveTo(string path, bool forExit)
        {
            Interlocked.Increment(ref Saves);
            if (Delay > TimeSpan.Zero)
                Thread.Sleep(Delay);
            File.WriteAllBytes(path, Bytes);
        }
    }

    sealed record Captured(string? Name, string? FileName, string? ContentType, byte[] Body);

    sealed class FakeHandler : HttpMessageHandler
    {
        static readonly string LiveHost = new Uri(FeedbackSettings.DefaultEndpoint).Host;
        public static int LiveHits;

        public Func<HttpStatusCode> Status = () => HttpStatusCode.OK;
        public Exception? Throw;
        public bool Hang;
        public int Calls;
        public Uri? Uri;
        public string? ClientHeader;
        public string? UserAgent;
        public List<Captured> Parts = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (string.Equals(request.RequestUri?.Host, LiveHost, StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref LiveHits);
                throw new InvalidOperationException("test request to the live relay");
            }
            Interlocked.Increment(ref Calls);
            if (Throw != null)
                throw Throw;
            if (Hang)
                await Task.Delay(Timeout.Infinite, ct);
            Uri = request.RequestUri;
            ClientHeader = request.Headers.TryGetValues(FeedbackUploader.ClientHeader, out var v) ? v.Single() : null;
            UserAgent = request.Headers.TryGetValues("User-Agent", out var ua) ? string.Join(" ", ua) : null;
            Parts.Clear();
            if (request.Content is MultipartFormDataContent multi)
                foreach (var part in multi)
                    Parts.Add(new Captured(part.Headers.ContentDisposition?.Name?.Trim('"'),
                        part.Headers.ContentDisposition?.FileName?.Trim('"'),
                        part.Headers.ContentType?.MediaType, await part.ReadAsByteArrayAsync(ct)));
            return new HttpResponseMessage(Status());
        }
    }

    static byte[] Random(int n)
    {
        var b = new byte[n];
        new Random(42).NextBytes(b);
        return b;
    }

    static JObject ReadReport(string zip)
    {
        using var z = ZipFile.OpenRead(zip);
        using var r = new StreamReader(z.GetEntry("report.json")!.Open());
        return Parse(r.ReadToEnd());
    }

    // Keep dates as the strings the relay receives.
    static JObject Parse(string json)
    {
        using var reader = new Newtonsoft.Json.JsonTextReader(new StringReader(json)) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None };
        return JObject.Load(reader);
    }

    string Outbox => Path.Combine(_dir, FeedbackService.OutboxFolderName);

    string BuildZip(bool save = true, byte[]? png = null, FakeGame? game = null, long cap = FeedbackPackager.DefaultSaveCapBytes)
    {
        var report = new FeedbackReport { Text = "Ships stall at Ceres", Contact = "tester#1", IncludeSave = save, ScreenshotPng = png, Source = "ingame" };
        return FeedbackPackager.Build(report, game ?? new FakeGame(), Outbox, new[] { "line one", "line two" }, cap);
    }

    // ---- packaging ----

    [Test]
    public void Package_HasAllEntries_AndReportFields()
    {
        string zip = BuildZip(png: new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        Assert.That(File.Exists(zip));
        Assert.That(Directory.GetFiles(Outbox, "*.partial"), Is.Empty);
        Assert.That(Directory.GetDirectories(Outbox), Is.Empty, "work folder cleaned up");

        using (var z = ZipFile.OpenRead(zip))
        {
            Assert.That(z.Entries.Select(e => e.FullName), Is.EquivalentTo(new[] { "report.json", "log.txt", "screenshot.png", "save.json.gz" }));
            using var log = new StreamReader(z.GetEntry("log.txt")!.Open());
            StringAssert.Contains("line two", log.ReadToEnd());
            using var gz = new GZipStream(z.GetEntry("save.json.gz")!.Open(), CompressionMode.Decompress);
            using var save = new StreamReader(gz);
            Assert.That(save.ReadToEnd(), Is.EqualTo("{\"save\":true}"));
        }

        var j = ReadReport(zip);
        foreach (var key in new[] { "text", "contact", "source", "gameVersion", "commit", "os", "dotnet", "gameDate", "faction", "utc" })
            Assert.That(j.ContainsKey(key), key);
        Assert.That((string?)j["text"], Is.EqualTo("Ships stall at Ceres"));
        Assert.That((string?)j["contact"], Is.EqualTo("tester#1"));
        Assert.That((string?)j["source"], Is.EqualTo("ingame"));
        Assert.That((string?)j["faction"], Is.EqualTo("Terran Federation"));
        Assert.That((string?)j["gameDate"], Is.EqualTo("2045-03-04 05:06:07"));
        Assert.That((string?)j["utc"], Does.EndWith("Z"));
        Assert.That((string?)j["dotnet"], Is.Not.Empty);
        Assert.That(j.ContainsKey("saveOmittedReason"), Is.False, "only present when the save is left out");
        Assert.That((bool)j["saveIncluded"]!, Is.True);
    }

    [Test]
    public void Package_NoSaveRequested_NoScreenshot_OmitsThoseEntries()
    {
        string zip = BuildZip(save: false);
        using var z = ZipFile.OpenRead(zip);
        Assert.That(z.Entries.Select(e => e.FullName), Is.EquivalentTo(new[] { "report.json", "log.txt" }));
        Assert.That(ReadReport(zip).ContainsKey("saveOmittedReason"), Is.False);
    }

    [Test]
    public void Package_SaveRequestedWithoutGame_NotesReason()
    {
        var report = new FeedbackReport { Text = "menu bug", IncludeSave = true };
        string zip = FeedbackPackager.Build(report, null, Outbox, Array.Empty<string>());
        var j = ReadReport(zip);
        Assert.That((string?)j["saveOmittedReason"], Is.EqualTo("no game loaded"));
        Assert.That(j["faction"]!.Type, Is.EqualTo(JTokenType.Null));
    }

    // ---- size cap ----

    [Test]
    public void SaveCap_DefaultIsAbout8MB()
    {
        Assert.That(FeedbackPackager.DefaultSaveCapBytes, Is.EqualTo(8L * 1024 * 1024));
        Assert.That(FeedbackPackager.UploadBudgetBytes, Is.LessThan(10_000_000));
    }

    [Test]
    public void SaveCap_SaveOver8MBGzipped_IsLeftOutAndNoted()
    {
        // Random bytes do not compress, so the gzipped save is over 8 MB.
        var game = new FakeGame { Bytes = Random(8 * 1024 * 1024 + 200_000) };
        string zip = BuildZip(game: game);
        using (var z = ZipFile.OpenRead(zip))
            Assert.That(z.GetEntry("save.json.gz"), Is.Null);
        var j = ReadReport(zip);
        StringAssert.StartsWith("save too large", (string?)j["saveOmittedReason"]);
        Assert.That((long)j["saveGzipBytes"]!, Is.GreaterThan(FeedbackPackager.DefaultSaveCapBytes));
        Assert.That(new FileInfo(zip).Length, Is.LessThan(1_000_000));
    }

    [Test]
    public void SaveCap_SaveUnder8MB_IsIncluded()
    {
        var game = new FakeGame { Bytes = Random(6 * 1024 * 1024) };
        string zip = BuildZip(game: game);
        using var z = ZipFile.OpenRead(zip);
        Assert.That(z.GetEntry("save.json.gz"), Is.Not.Null);
        Assert.That(ReadReport(zip).ContainsKey("saveOmittedReason"), Is.False);
    }

    [Test]
    public void SaveCap_SavePlusScreenshotOverUploadBudget_SaveLeftOut()
    {
        var game = new FakeGame { Bytes = Random(7 * 1024 * 1024) };
        string zip = BuildZip(game: game, png: Random(3 * 1024 * 1024));
        using (var z = ZipFile.OpenRead(zip))
        {
            Assert.That(z.GetEntry("save.json.gz"), Is.Null);
            Assert.That(z.GetEntry("screenshot.png"), Is.Not.Null);
        }
        StringAssert.Contains("would push the upload over", (string?)ReadReport(zip)["saveOmittedReason"]);
    }

    [Test]
    public void SaveCap_IsInjectable()
    {
        string zip = BuildZip(game: new FakeGame { Bytes = Random(50_000) }, cap: 1000);
        StringAssert.StartsWith("save too large", (string?)ReadReport(zip)["saveOmittedReason"]);
    }

    // ---- upload format ----

    [Test]
    public async Task Upload_SendsExactPartsContentTypesAndHeader()
    {
        string zip = BuildZip(png: new byte[] { 1, 2, 3 });
        var handler = new FakeHandler();
        var up = new FeedbackUploader(new HttpClient(handler), "1.2.3-test");
        var result = await up.UploadAsync(zip, "https://relay.example/feedback");

        Assert.That(result.Status, Is.EqualTo(FeedbackSendStatus.Uploaded));
        Assert.That(handler.Uri, Is.EqualTo(new Uri("https://relay.example/feedback")));
        Assert.That(handler.ClientHeader, Is.EqualTo("1.2.3-test"));
        Assert.That(handler.UserAgent, Is.EqualTo("Pulsar4X/1.2.3-test (+https://github.com/Pulsar4xDevs/Pulsar4x)"));
        var byName = handler.Parts.ToDictionary(p => p.Name!, p => p);
        Assert.That(byName.Keys, Is.EquivalentTo(new[] { "report", "log", "screenshot", "save" }));
        Assert.That(byName["report"].ContentType, Is.EqualTo("application/json"));
        Assert.That(byName["log"].ContentType, Is.EqualTo("text/plain"));
        Assert.That(byName["screenshot"].ContentType, Is.EqualTo("image/png"));
        Assert.That(byName["save"].ContentType, Is.EqualTo("application/gzip"));
        Assert.That(byName["screenshot"].Body, Is.EqualTo(new byte[] { 1, 2, 3 }));
        var report = Parse(System.Text.Encoding.UTF8.GetString(byName["report"].Body));
        Assert.That((string?)report["text"], Is.EqualTo("Ships stall at Ceres"));
    }

    [Test]
    public async Task Upload_DefaultHeaderIsClientVersion()
    {
        string zip = BuildZip(save: false);
        var handler = new FakeHandler();
        await new FeedbackUploader(new HttpClient(handler)).UploadAsync(zip, "https://relay.example/f");
        Assert.That(handler.ClientHeader, Is.EqualTo(FeedbackPackager.ClientVersion).And.Not.Empty);
    }

    [Test]
    public async Task Upload_AbsentPartsAreOmitted()
    {
        string zip = BuildZip(save: false);
        var handler = new FakeHandler();
        await new FeedbackUploader(new HttpClient(handler), "v").UploadAsync(zip, "https://relay.example/f");
        Assert.That(handler.Parts.Select(p => p.Name), Is.EquivalentTo(new[] { "report", "log" }));
    }

    // ---- status classes ----

    [TestCase(HttpStatusCode.OK)]
    [TestCase(HttpStatusCode.Created)]
    [TestCase(HttpStatusCode.NoContent)]
    public async Task Status2xx_DeletesZip(HttpStatusCode code)
    {
        string zip = BuildZip(save: false);
        var r = await new FeedbackUploader(new HttpClient(new FakeHandler { Status = () => code }), "v").UploadAsync(zip, "https://relay.example/f");
        Assert.That(r.Status, Is.EqualTo(FeedbackSendStatus.Uploaded));
        Assert.That(r.HttpStatus, Is.EqualTo((int)code));
        Assert.That(File.Exists(zip), Is.False);
        Assert.That(FeedbackPackager.Pending(Outbox), Is.Empty);
    }

    [TestCase(HttpStatusCode.BadRequest)]
    [TestCase(HttpStatusCode.RequestEntityTooLarge)]
    [TestCase(HttpStatusCode.NotFound)]
    public async Task Status4xx_MovesToFailed_NotRetried(HttpStatusCode code)
    {
        string zip = BuildZip(save: false);
        var handler = new FakeHandler { Status = () => code };
        var up = new FeedbackUploader(new HttpClient(handler), "v");
        var r = await up.UploadAsync(zip, "https://relay.example/f");
        Assert.That(r.Status, Is.EqualTo(FeedbackSendStatus.Rejected));
        Assert.That(File.Exists(zip), Is.False);
        string failed = Path.Combine(Outbox, FeedbackUploader.FailedFolderName, Path.GetFileName(zip));
        Assert.That(File.Exists(failed), "kept in the failed folder");
        Assert.That(r.ZipPath, Is.EqualTo(failed));

        var again = await up.RetryOutboxAsync(Outbox, "https://relay.example/f");
        Assert.That(again, Is.Empty);
        Assert.That(handler.Calls, Is.EqualTo(1));
    }

    [TestCase(HttpStatusCode.Forbidden)]
    [TestCase(HttpStatusCode.TooManyRequests)]
    [TestCase(HttpStatusCode.InternalServerError)]
    [TestCase(HttpStatusCode.BadGateway)]
    [TestCase(HttpStatusCode.ServiceUnavailable)]
    public async Task Status403And429And5xx_KeepsZipForRetry(HttpStatusCode code)
    {
        string zip = BuildZip(save: false);
        var r = await new FeedbackUploader(new HttpClient(new FakeHandler { Status = () => code }), "v").UploadAsync(zip, "https://relay.example/f");
        Assert.That(r.Status, Is.EqualTo(FeedbackSendStatus.UploadFailed));
        Assert.That(r.HttpStatus, Is.EqualTo((int)code));
        Assert.That(FeedbackPackager.Pending(Outbox), Is.EqualTo(new[] { zip }));
        Assert.That(Directory.Exists(Path.Combine(Outbox, FeedbackUploader.FailedFolderName)), Is.False);
    }

    [Test]
    public async Task NetworkError_KeepsZipForRetry()
    {
        string zip = BuildZip(save: false);
        var handler = new FakeHandler { Throw = new HttpRequestException("connection refused") };
        var r = await new FeedbackUploader(new HttpClient(handler), "v").UploadAsync(zip, "https://relay.example/f");
        Assert.That(r.Status, Is.EqualTo(FeedbackSendStatus.UploadFailed));
        Assert.That(r.HttpStatus, Is.Null);
        Assert.That(FeedbackPackager.Pending(Outbox), Is.EqualTo(new[] { zip }));
    }

    [Test]
    public async Task Timeout_KeepsZipForRetry()
    {
        string zip = BuildZip(save: false);
        var handler = new FakeHandler { Throw = new TaskCanceledException("timed out") };
        var r = await new FeedbackUploader(new HttpClient(handler), "v").UploadAsync(zip, "https://relay.example/f");
        Assert.That(r.Status, Is.EqualTo(FeedbackSendStatus.UploadFailed));
        Assert.That(File.Exists(zip));
    }

    [Test]
    public async Task CorruptZip_MovesToFailed()
    {
        Directory.CreateDirectory(Outbox);
        string zip = Path.Combine(Outbox, "feedback-bad.zip");
        File.WriteAllText(zip, "not a zip");
        var handler = new FakeHandler();
        var r = await new FeedbackUploader(new HttpClient(handler), "v").UploadAsync(zip, "https://relay.example/f");
        Assert.That(r.Status, Is.EqualTo(FeedbackSendStatus.Rejected));
        Assert.That(handler.Calls, Is.Zero);
        Assert.That(FeedbackPackager.Pending(Outbox), Is.Empty);
    }

    // ---- service: outbox retry, submit, exit, settings ----

    [Test]
    public async Task Service_RetryOutbox_2xxDeletes_5xxKeeps()
    {
        var handler = new FakeHandler { Status = () => HttpStatusCode.ServiceUnavailable };
        Init(handler, TestEndpoint);
        BuildZip(save: false);
        BuildZip(save: false);

        Assert.That(await FeedbackService.RetryOutboxAsync(), Is.Zero);
        Assert.That(FeedbackPackager.Pending(Outbox).Count, Is.EqualTo(2));
        Assert.That(FeedbackService.LastResult!.Status, Is.EqualTo(FeedbackSendStatus.UploadFailed));

        handler.Status = () => HttpStatusCode.OK;
        Assert.That(await FeedbackService.RetryOutboxAsync(), Is.EqualTo(2));
        Assert.That(FeedbackPackager.Pending(Outbox), Is.Empty);
        Assert.That(handler.Calls, Is.EqualTo(4));
    }

    [Test]
    public void Service_Initialize_RetriesOutboxOnLaunch()
    {
        BuildZip(save: false);
        new FeedbackSettings { FeedbackEndpoint = "https://relay.example/f" }.Save(_dir);
        var handler = new FakeHandler();
        FeedbackService.Initialize(_dir, handler, captureLog: false, retryOutbox: true);
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        Assert.That(handler.Calls, Is.EqualTo(1));
        Assert.That(FeedbackPackager.Pending(Outbox), Is.Empty);
    }

    [Test]
    public void Service_NoEndpoint_SubmitQueuesInOutbox_NoUpload()
    {
        var handler = new FakeHandler();
        Init(handler);
        var results = new List<FeedbackSendResult>();
        void OnSend(FeedbackSendResult r) { lock (results) results.Add(r); }
        FeedbackService.SendCompleted += OnSend;
        try
        {
            FeedbackService.Submit(new FeedbackReport { Text = "hi", IncludeSave = true }, new FakeGame());
            Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        }
        finally { FeedbackService.SendCompleted -= OnSend; }
        Assert.That(handler.Calls, Is.Zero);
        Assert.That(FeedbackService.LastResult!.Status, Is.EqualTo(FeedbackSendStatus.Queued));
        Assert.That(results.Single().ZipPath, Is.EqualTo(FeedbackPackager.Pending(Outbox).Single()));
        Assert.That(FeedbackService.IsBusy, Is.False);
    }

    [Test]
    public void Service_WithEndpoint_SubmitUploads()
    {
        var handler = new FakeHandler();
        Init(handler, TestEndpoint);
        FeedbackService.Submit(new FeedbackReport { Text = "hi" }, null);
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        Assert.That(handler.Calls, Is.EqualTo(1));
        Assert.That(FeedbackService.LastResult!.Status, Is.EqualTo(FeedbackSendStatus.Uploaded));
        Assert.That(FeedbackPackager.Pending(Outbox), Is.Empty);
    }

    [Test]
    public void Service_SubmitForExit_WritesZipWithinWait_NoUpload()
    {
        var handler = new FakeHandler();
        Init(handler, TestEndpoint);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool ok = FeedbackService.SubmitForExit(new FeedbackReport { Text = "bye", IncludeSave = true }, new FakeGame());
        Assert.That(ok);
        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2.5)));
        Assert.That(handler.Calls, Is.Zero, "exit does not upload; next launch does");
        string zip = FeedbackPackager.Pending(Outbox).Single();
        Assert.That((string?)ReadReport(zip)["source"], Is.EqualTo("exit"));
    }

    [Test]
    public void Service_SubmitForExit_SlowSave_LeftOutWithinBudget()
    {
        Init(new FakeHandler());
        var game = new FakeGame { Delay = TimeSpan.FromSeconds(2) };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool ok = FeedbackService.SubmitForExit(new FeedbackReport { Text = "bye", IncludeSave = true }, game, TimeSpan.FromSeconds(1));
        Assert.That(ok);
        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1.5)));
        var j = ReadReport(FeedbackPackager.Pending(Outbox).Single());
        StringAssert.Contains("exit time budget", (string?)j["saveOmittedReason"]);
    }

    [Test]
    public void Settings_RoundTrip()
    {
        Init(new FakeHandler());
        Assert.That(FeedbackService.ExitPromptDisabled, Is.False);

        FeedbackService.ExitPromptDisabled = true;
        FeedbackService.FeedbackEndpoint = " https://relay.example/f ";
        Assert.That(File.Exists(Path.Combine(_dir, FeedbackSettings.FileName)));

        Init(new FakeHandler(), dir: Path.Combine(_dir, "other"));
        Assert.That(FeedbackService.ExitPromptDisabled, Is.False);

        FeedbackService.Initialize(_dir, new FakeHandler(), captureLog: false, retryOutbox: false);
        Assert.That(FeedbackService.ExitPromptDisabled, Is.True);
        Assert.That(FeedbackService.FeedbackEndpoint, Is.EqualTo("https://relay.example/f"));
        Assert.That(FeedbackService.OutboxDirectory, Is.EqualTo(Outbox));

        var loaded = FeedbackSettings.Load(_dir);
        Assert.That(loaded.ExitPromptDisabled, Is.True);
        Assert.That(loaded.FeedbackEndpoint, Is.EqualTo("https://relay.example/f"));
    }

    [Test]
    public void Endpoint_DefaultsToLiveRelay_WhenFileOrKeyMissing()
    {
        Assert.That(FeedbackSettings.DefaultEndpoint, Is.EqualTo("https://pulsar4x-feedback-relay.pulsar4x.workers.dev/feedback"));
        // No file: the default. (Initialize with no retry and a fake handler; nothing is sent.)
        Assert.That(FeedbackSettings.Load(_dir).EffectiveEndpoint, Is.EqualTo(FeedbackSettings.DefaultEndpoint));
        var handler = new FakeHandler();
        FeedbackService.Initialize(_dir, handler, captureLog: false, retryOutbox: false);
        Assert.That(FeedbackService.FeedbackEndpoint, Is.EqualTo(FeedbackSettings.DefaultEndpoint));
        Assert.That(handler.Calls, Is.Zero);

        // A file without the key: still the default.
        File.WriteAllText(Path.Combine(_dir, FeedbackSettings.FileName), "{ \"ExitPromptDisabled\": true }");
        var s = FeedbackSettings.Load(_dir);
        Assert.That(s.FeedbackEndpoint, Is.Null);
        Assert.That(s.EffectiveEndpoint, Is.EqualTo(FeedbackSettings.DefaultEndpoint));
        Assert.That(s.ExitPromptDisabled, Is.True);

        // Saving an unset endpoint does not pin the default into the file.
        s.Save(_dir);
        StringAssert.DoesNotContain("FeedbackEndpoint", File.ReadAllText(Path.Combine(_dir, FeedbackSettings.FileName)));
    }

    [Test]
    public void Endpoint_ExplicitEmpty_TurnsUploadsOff_AndSurvivesReload()
    {
        File.WriteAllText(Path.Combine(_dir, FeedbackSettings.FileName), "{ \"FeedbackEndpoint\": \"\" }");
        Assert.That(FeedbackSettings.Load(_dir).EffectiveEndpoint, Is.EqualTo(""));

        var handler = new FakeHandler();
        FeedbackService.Initialize(_dir, handler, captureLog: false, retryOutbox: false);
        Assert.That(FeedbackService.FeedbackEndpoint, Is.EqualTo(""));
        FeedbackService.ExitPromptDisabled = true; // re-saves the file
        FeedbackService.Initialize(_dir, handler, captureLog: false, retryOutbox: false);
        Assert.That(FeedbackService.FeedbackEndpoint, Is.EqualTo(""), "a user's empty string is not replaced by the default");

        // Set through the service, then reload.
        FeedbackService.FeedbackEndpoint = TestEndpoint;
        FeedbackService.FeedbackEndpoint = "";
        FeedbackService.Initialize(_dir, handler, captureLog: false, retryOutbox: false);
        Assert.That(FeedbackService.FeedbackEndpoint, Is.EqualTo(""));

        FeedbackService.Submit(new FeedbackReport { Text = "offline" }, null);
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        Assert.That(handler.Calls, Is.Zero, "uploads off");
        Assert.That(FeedbackService.LastResult!.Status, Is.EqualTo(FeedbackSendStatus.Queued));
    }

    [Test]
    public void Endpoint_OverrideAndResetToDefault()
    {
        File.WriteAllText(Path.Combine(_dir, FeedbackSettings.FileName), "{ \"FeedbackEndpoint\": \"https://relay.example/custom\" }");
        FeedbackService.Initialize(_dir, new FakeHandler(), captureLog: false, retryOutbox: false);
        Assert.That(FeedbackService.FeedbackEndpoint, Is.EqualTo("https://relay.example/custom"));
        FeedbackService.FeedbackEndpoint = null;
        Assert.That(FeedbackService.FeedbackEndpoint, Is.EqualTo(FeedbackSettings.DefaultEndpoint));
        Assert.That(FeedbackSettings.Load(_dir).FeedbackEndpoint, Is.Null);
    }

    [Test]
    public void Settings_CorruptFile_FallsBackToDefaults()
    {
        File.WriteAllText(Path.Combine(_dir, FeedbackSettings.FileName), "{ not json");
        var s = FeedbackSettings.Load(_dir);
        Assert.That(s.ExitPromptDisabled, Is.False);
        Assert.That(s.FeedbackEndpoint, Is.Null);
        Assert.That(s.EffectiveEndpoint, Is.EqualTo(FeedbackSettings.DefaultEndpoint));
    }

    // ---- run state around the save (FeedbackGame) ----

    /// <summary>Stands in for the host lifecycle: SaveGame pauses the clock like the real one.</summary>
    sealed class FakeLifecycle : IGameLifecycle
    {
        public bool Running;
        public bool Fail;
        public int Saves;

        public void SaveGame(string filePath)
        {
            Saves++;
            Running = false; // the normal save pauses the clock and leaves it paused
            if (Fail)
                throw new IOException("disk full");
            File.WriteAllText(filePath, "{}");
        }

        public IReadOnlyList<ModOption> GetAvailableMods() => throw new NotSupportedException();
        public IReadOnlyList<ScenarioOption> GetAvailableScenarios() => throw new NotSupportedException();
        public NewGameCatalog LoadMods(IReadOnlyList<string> m, string? s = null, string? p = null) => throw new NotSupportedException();
        public GameActivation? CreateNewGame(NewGameRequest request) => throw new NotSupportedException();
        public GameActivation? Quickstart(int masterSeed, NewGameGalaxyOptions? galaxy = null, int? galaxySize = null, string? profileFolder = null, bool? profileLibraryEnabled = null) => throw new NotSupportedException();
        public GameActivation? LoadGame(string filePath) => throw new NotSupportedException();
        public PreparedGame? PrepareNewGame(NewGameRequest request) => throw new NotSupportedException();
        public PreparedGame PrepareQuickstart(int masterSeed, NewGameGalaxyOptions? galaxy = null, int? galaxySize = null, string? profileFolder = null, bool? profileLibraryEnabled = null) => throw new NotSupportedException();
        public PreparedGame PrepareLoad(string filePath) => throw new NotSupportedException();
        public GameActivation Activate(PreparedGame prepared) => throw new NotSupportedException();
        public void SetGameMasterMode(bool enabled) => throw new NotSupportedException();
        public GameRules? GetGameRules() => null;
        public void ApplyGameRules(GameRules rules) { }
        public System.Threading.Tasks.Task<string>? AutoTuneDamageEngine() => null;
    }

    static (FakeLifecycle Life, FeedbackGame Game, Func<int> Resumes) GameWithClock(bool running, bool fail = false)
    {
        var life = new FakeLifecycle { Running = running, Fail = fail };
        int resumes = 0;
        var game = new FeedbackGame(life, null, "F", clockWasRunning: running, resumeClock: () => { resumes++; life.Running = true; });
        return (life, game, () => resumes);
    }

    [Test]
    public void RunState_RunningStaysRunning()
    {
        var (life, game, resumes) = GameWithClock(running: true);
        game.SaveTo(Path.Combine(_dir, "s.json"), forExit: false);
        Assert.That(life.Saves, Is.EqualTo(1));
        Assert.That(life.Running, Is.True);
        Assert.That(resumes(), Is.EqualTo(1));
    }

    [Test]
    public void RunState_PausedStaysPaused()
    {
        var (life, game, resumes) = GameWithClock(running: false);
        game.SaveTo(Path.Combine(_dir, "s.json"), forExit: false);
        Assert.That(life.Running, Is.False);
        Assert.That(resumes(), Is.Zero);
    }

    [Test]
    public void RunState_FailedSaveStillRestores()
    {
        var (life, game, resumes) = GameWithClock(running: true, fail: true);
        Assert.Throws<IOException>(() => game.SaveTo(Path.Combine(_dir, "s.json"), forExit: false));
        Assert.That(life.Running, Is.True);
        Assert.That(resumes(), Is.EqualTo(1));
    }

    [Test]
    public void RunState_FailedSaveThroughPackager_RestoresAndNotesReason()
    {
        var (life, game, _) = GameWithClock(running: true, fail: true);
        string zip = FeedbackPackager.Build(new FeedbackReport { Text = "x", IncludeSave = true }, game, Outbox, Array.Empty<string>());
        Assert.That(life.Running, Is.True);
        StringAssert.StartsWith("save failed", (string?)ReadReport(zip)["saveOmittedReason"]);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RunState_ExitSaveNeverRestartsClock(bool fail)
    {
        var (life, game, resumes) = GameWithClock(running: true, fail: fail);
        Init(new FakeHandler());
        Assert.That(FeedbackService.SubmitForExit(new FeedbackReport { Text = "bye", IncludeSave = true }, game));
        Assert.That(life.Saves, Is.EqualTo(1));
        Assert.That(life.Running, Is.False);
        Assert.That(resumes(), Is.Zero);
    }

    // ---- P2-1: restart through the real command guard ----

    sealed class FakeGalaxy : IClientGalaxy
    {
        public TimeState Time { get; set; } = new(default, false, false, TimeSpan.FromHours(1), TimeSpan.FromSeconds(1));
        public IReadOnlyCollection<SystemSummary> KnownSystems => Array.Empty<SystemSummary>();
        public IClientSystem? GetSystem(string systemId) => null;
        public IReadOnlyList<FleetSnapshot> Fleets => Array.Empty<FleetSnapshot>();
        public IReadOnlyList<ShipSnapshot> UnattachedShips => Array.Empty<ShipSnapshot>();
        public FactionSnapshot? Faction => null;
        public ResearchSnapshot? Research => null;
        public ComponentDesignsSnapshot? ComponentDesigns => null;
        public IReadOnlyList<CommanderSnapshot> Commanders => Array.Empty<CommanderSnapshot>();
        public IReadOnlyList<FactionStanceRow> Stances => Array.Empty<FactionStanceRow>();
        public IReadOnlyList<FreeAgentSnapshot> FreeAgents => Array.Empty<FreeAgentSnapshot>();
        public IReadOnlyList<LogEvent> EventLog => Array.Empty<LogEvent>();
        public CommsSnapshot Comms => CommsSnapshot.Empty;
    }

    /// <summary>The engine side of the client: Start/Pause drive the fake lifecycle's clock, like the in-process adapter.</summary>
    sealed class FakeGameClient : IGameClient
    {
        readonly FakeLifecycle _life;
        public readonly FakeGalaxy FakeGalaxy = new();
        public readonly List<TimeControlAction> TimeRequests = new();

        public FakeGameClient(FakeLifecycle life)
        {
            _life = life;
            FakeGalaxy.Time = FakeGalaxy.Time with { IsRunning = life.Running };
        }

        public IClientGalaxy Galaxy => FakeGalaxy;

        public Task SetTimeControlAsync(TimeControlRequest request, CancellationToken cancellationToken = default)
        {
            lock (TimeRequests)
                TimeRequests.Add(request.Action);
            if (request.Action == TimeControlAction.Start) _life.Running = true;
            if (request.Action == TimeControlAction.Pause) _life.Running = false;
            return Task.CompletedTask;
        }

        public PlayerSession Session => throw new NotSupportedException();
        public bool IsConnected => true;
        public Task<ConnectResult> ConnectAsync(ConnectRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<CommandResult> SubmitCommandAsync(GameCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public TripPreview PreviewMove(int shipId, int bodyId, MoveOrderOptions? options = null) => throw new NotSupportedException();
        public GoodAppraisal AppraiseGood(int colonyId, string cargoId, long quantity = 1) => throw new NotSupportedException();
        public PriceIntelView GetPriceIntel(int colonyId) => throw new NotSupportedException();
        public ProfitHintsView GetProfitHints(int colonyId) => throw new NotSupportedException();
        public GoodInfoView? GetGoodInfo(string goodId, int? placeId) => throw new NotSupportedException();
        public TransferWindowTable PreviewTransferWindows(string systemId, int? originBodyId = null) => throw new NotSupportedException();
        public DeltaVMapView PreviewDeltaVMap(string systemId) => throw new NotSupportedException();
        public GroundForcesView GetGroundForces() => throw new NotSupportedException();
        public GroundMarchForecast PreviewMarch(int armyId, int colonyId) => throw new NotSupportedException();
        public GroundDesignStats PreviewGroundDesign(GroundDesignSpec design) => throw new NotSupportedException();
        public GroundKitStats PreviewGroundKit(GroundKitSpec kit) => throw new NotSupportedException();
        public GroundClashView GetGroundClash(int battleId, int clash) => throw new NotSupportedException();
        public GroundInteriorView GetGroundInterior(int colonyId) => throw new NotSupportedException();
        public GroundHitView ReplayGroundHit(int battleId, int clash, int hitEvent) => throw new NotSupportedException();
        public ShipMapModel? GetShipModel(int shipId) => null;
        public Task SetSystemFocusAsync(string? systemId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Update() { }
        public event Action<GameEventEnvelope>? EventReceived { add { } remove { } }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RunState_InGameSubmit_ThroughCommandGuard_RestoresRunState(bool running)
    {
        var life = new FakeLifecycle { Running = running };
        var inner = new FakeGameClient(life);
        // The guard blocks for the whole submit, as FeedbackWindow.BlocksCommands does while the save submit is in flight.
        bool blocking = true;
        var guarded = new FeedbackWindowCommands(inner, () => blocking);
        var game = FeedbackGame.FromClient(life, guarded, new DateTime(2045, 1, 1));
        Assert.That(game.ClockWasRunning, Is.EqualTo(running));

        Init(new FakeHandler());
        FeedbackService.Submit(new FeedbackReport { Text = "hi", IncludeSave = true }, game);
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        blocking = false;

        Assert.That(life.Saves, Is.EqualTo(1));
        Assert.That(life.Running, Is.EqualTo(running), running ? "running stays running" : "paused stays paused");
        Assert.That(inner.TimeRequests, Is.EqualTo(running ? new[] { TimeControlAction.Start } : Array.Empty<TimeControlAction>()));
    }

    [Test]
    public void CommandGuard_DropsPlayerTimeControlWhileBlocking()
    {
        // Why the restart goes to the unwrapped client: the guard drops time control (the original P2-1 bug).
        var inner = new FakeGameClient(new FakeLifecycle());
        var guarded = new FeedbackWindowCommands(inner, () => true);
        guarded.SetTimeControlAsync(new TimeControlRequest(TimeControlAction.Start)).Wait();
        Assert.That(inner.TimeRequests, Is.Empty);
        Assert.That(FeedbackWindowCommands.Unwrap(guarded), Is.SameAs(inner));
    }

    [Test]
    public void RunState_FailedSave_ThroughCommandGuard_StillRestores()
    {
        var life = new FakeLifecycle { Running = true, Fail = true };
        var inner = new FakeGameClient(life);
        var game = FeedbackGame.FromClient(life, new FeedbackWindowCommands(inner, () => true), default);
        Init(new FakeHandler());
        FeedbackService.Submit(new FeedbackReport { Text = "hi", IncludeSave = true }, game);
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        Assert.That(life.Running, Is.True);
        StringAssert.StartsWith("save failed", (string?)ReadReport(FeedbackPackager.Pending(Outbox).Single())["saveOmittedReason"]);
    }

    // ---- P2-2: exit submit not starved by a hanging upload ----

    [Test]
    public void ExitSubmit_WithHangingUpload_WritesZipWithinWait_AndKeepsHungZip()
    {
        var handler = new FakeHandler { Hang = true };
        Init(handler, TestEndpoint);
        FeedbackService.Submit(new FeedbackReport { Text = "in game" }, null);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref handler.Calls) == 0 && DateTime.UtcNow < until)
            Thread.Sleep(10);
        Assert.That(handler.Calls, Is.EqualTo(1), "the in-game upload is hanging");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool ok = FeedbackService.SubmitForExit(new FeedbackReport { Text = "bye", IncludeSave = true }, new FakeGame());
        Assert.That(ok, "the exit zip is written despite the hanging upload");
        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2.2)));
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(2)), "the hung upload was cancelled");

        var pending = FeedbackPackager.Pending(Outbox);
        Assert.That(pending.Count, Is.EqualTo(2), "the cancelled upload's zip stays for the next launch");
        Assert.That(pending.Select(z => (string?)ReadReport(z)["source"]), Is.EquivalentTo(new[] { "ingame", "exit" }));
        Assert.That(handler.Calls, Is.EqualTo(1), "exit does not upload");
    }

    // ---- P3a: exit save past its deadline ----

    [Test]
    public void ExitSave_PastDeadline_WorkFolderKeptUntilSaveFinishes()
    {
        Init(new FakeHandler());
        var game = new FakeGame { Delay = TimeSpan.FromMilliseconds(1500) };
        Assert.That(FeedbackService.SubmitForExit(new FeedbackReport { Text = "bye", IncludeSave = true }, game, TimeSpan.FromMilliseconds(400)));
        StringAssert.Contains("exit time budget", (string?)ReadReport(FeedbackPackager.Pending(Outbox).Single())["saveOmittedReason"]);
        Assert.That(Directory.GetDirectories(Outbox, ".work-*"), Has.Length.EqualTo(1), "the save is still writing there");

        var until = DateTime.UtcNow.AddSeconds(5);
        while (Directory.GetDirectories(Outbox, ".work-*").Length > 0 && DateTime.UtcNow < until)
            Thread.Sleep(20);
        Assert.That(Directory.GetDirectories(Outbox, ".work-*"), Is.Empty, "removed once the detached save finished");
        Assert.That(game.Saves, Is.EqualTo(1));
    }

    [Test]
    public void StaleWork_FromADeadProcess_IsCleaned()
    {
        Directory.CreateDirectory(Outbox);
        string oldWork = Path.Combine(Outbox, ".work-old");
        string newWork = Path.Combine(Outbox, ".work-new");
        string oldPartial = Path.Combine(Outbox, "x.zip.partial");
        Directory.CreateDirectory(oldWork);
        Directory.CreateDirectory(newWork);
        File.WriteAllText(oldPartial, "");
        Directory.SetLastWriteTimeUtc(oldWork, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(oldPartial, DateTime.UtcNow.AddHours(-2));
        Assert.That(FeedbackOutbox.CleanStaleWork(Outbox), Is.EqualTo(2));
        Assert.That(Directory.Exists(oldWork), Is.False);
        Assert.That(File.Exists(oldPartial), Is.False);
        Assert.That(Directory.Exists(newWork), "a live work folder is left alone");
    }

    // ---- P3b: size checks before reading ----

    string RawZip(params (string Name, byte[] Bytes)[] entries) => RawZip(CompressionLevel.NoCompression, entries);

    string RawZip(CompressionLevel level, params (string Name, byte[] Bytes)[] entries)
    {
        Directory.CreateDirectory(Outbox);
        string zip = Path.Combine(Outbox, "feedback-raw-" + Guid.NewGuid().ToString("N")[..6] + ".zip");
        using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var (name, bytes) in entries)
        {
            using var s = z.CreateEntry(name, level).Open();
            s.Write(bytes, 0, bytes.Length);
        }
        return zip;
    }

    async Task AssertOversizedMovedToFailed(string zip, string expect)
    {
        var handler = new FakeHandler();
        var r = await new FeedbackUploader(new HttpClient(handler), "v").UploadAsync(zip, TestEndpoint);
        Assert.That(r.Status, Is.EqualTo(FeedbackSendStatus.Rejected));
        StringAssert.Contains(expect, r.Message);
        Assert.That(handler.Calls, Is.Zero, "never sent");
        Assert.That(File.Exists(Path.Combine(Outbox, FeedbackUploader.FailedFolderName, Path.GetFileName(zip))));
        Assert.That(FeedbackPackager.Pending(Outbox), Is.Empty);
    }

    [Test]
    public Task Oversized_PartOverItsCap_MovedToFailed()
        => AssertOversizedMovedToFailed(RawZip(("report.json", new byte[10]), ("save.json.gz", Random(9 * 1024 * 1024))), "part save.json.gz too large");

    [Test]
    public Task Oversized_PartsTotalOverLimit_MovedToFailed()
        => AssertOversizedMovedToFailed(RawZip(CompressionLevel.Optimal, ("report.json", new byte[10]), ("screenshot.png", new byte[6_000_000]), ("save.json.gz", new byte[5_000_000])), "parts total");

    [Test]
    public Task Oversized_ZipFileOverLimit_MovedToFailed()
        => AssertOversizedMovedToFailed(RawZip(("report.json", new byte[10]), ("extra.bin", Random(10_200_000))), "package too large");

    // ---- P3c: outbox lock and failed/ pruning ----

    [Test]
    public async Task OutboxLock_SecondLaunchSkipsRetry()
    {
        string zip = BuildZip(save: false);
        var handler = new FakeHandler();
        var up = new FeedbackUploader(new HttpClient(handler), "v");
        using (var held = FeedbackOutbox.TryLock(Outbox))
        {
            Assert.That(held, Is.Not.Null);
            Assert.That(FeedbackOutbox.TryLock(Outbox), Is.Null, "a second taker is refused");
            Assert.That(await up.RetryOutboxAsync(Outbox, TestEndpoint), Is.Empty);
            Assert.That(handler.Calls, Is.Zero);
            Assert.That(File.Exists(zip));
        }
        var results = await up.RetryOutboxAsync(Outbox, TestEndpoint);
        Assert.That(results.Single().Status, Is.EqualTo(FeedbackSendStatus.Uploaded));
        using var again = FeedbackOutbox.TryLock(Outbox);
        Assert.That(again, Is.Not.Null, "released after the retry");
    }

    [Test]
    public void OutboxLock_InGameSubmitWhileLocked_StaysQueued()
    {
        var handler = new FakeHandler();
        Init(handler, TestEndpoint);
        using (FeedbackOutbox.TryLock(Outbox))
        {
            FeedbackService.Submit(new FeedbackReport { Text = "hi" }, null);
            Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        }
        Assert.That(handler.Calls, Is.Zero);
        Assert.That(FeedbackService.LastResult!.Status, Is.EqualTo(FeedbackSendStatus.Queued));
        Assert.That(FeedbackPackager.Pending(Outbox).Count, Is.EqualTo(1));
    }

    [Test]
    public void FailedFolder_PrunedToNewest20()
    {
        string failed = Path.Combine(Outbox, FeedbackUploader.FailedFolderName);
        Directory.CreateDirectory(failed);
        var t0 = DateTime.UtcNow.AddDays(-30);
        for (int i = 0; i < 25; i++)
        {
            string f = Path.Combine(failed, $"feedback-{i:D2}.zip");
            File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(f, t0.AddHours(i));
        }
        Assert.That(FeedbackOutbox.PruneFailed(Outbox), Is.EqualTo(5));
        var left = Directory.GetFiles(failed).Select(Path.GetFileName).OrderBy(n => n).ToArray();
        Assert.That(left.Length, Is.EqualTo(FeedbackOutbox.FailedKeep));
        Assert.That(left.First(), Is.EqualTo("feedback-05.zip"), "the oldest five went");
    }

    [Test]
    public async Task FailedFolder_PrunedWhenAZipIsRejected()
    {
        string failed = Path.Combine(Outbox, FeedbackUploader.FailedFolderName);
        Directory.CreateDirectory(failed);
        for (int i = 0; i < 20; i++)
        {
            string f = Path.Combine(failed, $"old-{i:D2}.zip");
            File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-10).AddMinutes(i));
        }
        string zip = BuildZip(save: false);
        await new FeedbackUploader(new HttpClient(new FakeHandler { Status = () => HttpStatusCode.BadRequest }), "v").UploadAsync(zip, TestEndpoint);
        var names = Directory.GetFiles(failed).Select(Path.GetFileName).ToArray();
        Assert.That(names.Length, Is.EqualTo(20));
        Assert.That(names, Does.Contain(Path.GetFileName(zip)));
        Assert.That(names, Does.Not.Contain("old-00.zip"));
    }

    [Test]
    public async Task Upload_Request_QuotesMultipartDispositionNames()
    {
        string zip = BuildZip(save: false);
        using var req = new FeedbackUploader(new HttpClient()).BuildRequest(zip, TestEndpoint);
        using var ms = new MemoryStream();
        await req.Content!.CopyToAsync(ms);
        string body = System.Text.Encoding.UTF8.GetString(ms.ToArray());
        StringAssert.Contains("name=\"report\"", body);
        StringAssert.Contains("filename=\"report.json\"", body);
        StringAssert.Contains("name=\"log\"", body);
        Assert.That(body.Contains("name=report;"), Is.False);
        Assert.That(body.Contains("filename*="), Is.False);
    }

    [Test]
    public void UserAgent_IsExplicit_OnServiceUploads()
    {
        var handler = new FakeHandler();
        Init(handler, TestEndpoint);
        FeedbackService.Submit(new FeedbackReport { Text = "hi" }, null);
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        Assert.That(handler.UserAgent, Is.EqualTo(FeedbackUploader.UserAgent()));
        StringAssert.StartsWith("Pulsar4X/", handler.UserAgent);
        StringAssert.EndsWith("(+https://github.com/Pulsar4xDevs/Pulsar4x)", handler.UserAgent);
        Assert.That(handler.ClientHeader, Is.EqualTo(FeedbackPackager.ClientVersion));
    }

    // ---- retry cap: attempt sidecar ----

    string Failed => Path.Combine(Outbox, FeedbackUploader.FailedFolderName);

    [Test]
    public async Task RetryCap_CounterIncrementsAndPersistsAcrossReinitialize()
    {
        string zip = BuildZip(save: false);
        var handler = new FakeHandler { Status = () => HttpStatusCode.Forbidden };
        Init(handler, TestEndpoint);
        Assert.That(await FeedbackService.RetryOutboxAsync(), Is.Zero);
        var a = FeedbackOutbox.ReadAttempts(zip);
        Assert.That(a.Count, Is.EqualTo(1));
        Assert.That(a.LastStatus, Is.EqualTo("403"));
        Assert.That(FeedbackPackager.Pending(Outbox), Is.EqualTo(new[] { zip }), "the sidecar is not listed as a package");

        // A "next launch": re-Initialize (retry on launch) with a timeout this time.
        handler.Throw = new TaskCanceledException("timed out");
        Init(handler, TestEndpoint, retryOutbox: true);
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        a = FeedbackOutbox.ReadAttempts(zip);
        Assert.That(a.Count, Is.EqualTo(2));
        Assert.That(a.LastStatus, Is.EqualTo("timeout"));
        StringAssert.Contains("attempt 2 of 5", FeedbackService.LastResult!.Message);

        handler.Throw = new HttpRequestException("refused");
        Init(handler, TestEndpoint, retryOutbox: true);
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        Assert.That(FeedbackOutbox.ReadAttempts(zip).Count, Is.EqualTo(3));
        Assert.That(FeedbackOutbox.ReadAttempts(zip).LastStatus, Is.EqualTo("network error"));
    }

    [TestCase(HttpStatusCode.Forbidden)]
    [TestCase(HttpStatusCode.TooManyRequests)]
    [TestCase(HttpStatusCode.ServiceUnavailable)]
    public async Task RetryCap_FifthRetryableFailure_MovesZipAndSidecarToFailed(HttpStatusCode code)
    {
        Assert.That(FeedbackOutbox.MaxRetryAttempts, Is.EqualTo(5));
        string zip = BuildZip(save: false);
        var handler = new FakeHandler { Status = () => code };
        var up = new FeedbackUploader(new HttpClient(handler), "v");
        for (int i = 1; i < FeedbackOutbox.MaxRetryAttempts; i++)
        {
            var r = (await up.RetryOutboxAsync(Outbox, TestEndpoint)).Single();
            Assert.That(r.Status, Is.EqualTo(FeedbackSendStatus.UploadFailed), $"attempt {i}");
            Assert.That(File.Exists(zip));
        }
        var last = (await up.RetryOutboxAsync(Outbox, TestEndpoint)).Single();
        Assert.That(last.Status, Is.EqualTo(FeedbackSendStatus.Rejected));
        StringAssert.Contains("gave up after 5 attempts", last.Message);
        string moved = Path.Combine(Failed, Path.GetFileName(zip));
        Assert.That(last.ZipPath, Is.EqualTo(moved));
        Assert.That(File.Exists(moved));
        Assert.That(File.Exists(FeedbackOutbox.AttemptsPath(moved)), "the sidecar goes with it");
        Assert.That(FeedbackOutbox.ReadAttempts(moved).Count, Is.EqualTo(5));
        Assert.That(File.Exists(zip), Is.False);
        Assert.That(File.Exists(FeedbackOutbox.AttemptsPath(zip)), Is.False);
        Assert.That(await up.RetryOutboxAsync(Outbox, TestEndpoint), Is.Empty, "no more retries");
        Assert.That(handler.Calls, Is.EqualTo(5));
    }

    [Test]
    public async Task RetryCap_SuccessClearsSidecar()
    {
        string zip = BuildZip(save: false);
        var handler = new FakeHandler { Status = () => HttpStatusCode.BadGateway };
        var up = new FeedbackUploader(new HttpClient(handler), "v");
        await up.UploadAsync(zip, TestEndpoint);
        await up.UploadAsync(zip, TestEndpoint);
        Assert.That(FeedbackOutbox.ReadAttempts(zip).Count, Is.EqualTo(2));
        handler.Status = () => HttpStatusCode.OK;
        var r = await up.UploadAsync(zip, TestEndpoint);
        Assert.That(r.Status, Is.EqualTo(FeedbackSendStatus.Uploaded));
        Assert.That(File.Exists(zip), Is.False);
        Assert.That(File.Exists(FeedbackOutbox.AttemptsPath(zip)), Is.False);
        Assert.That(Directory.GetFiles(Outbox), Has.None.EndsWith(FeedbackOutbox.AttemptsSuffix));
    }

    [Test]
    public void RetryCap_ExitCancelDoesNotCount()
    {
        var handler = new FakeHandler { Hang = true };
        Init(handler, TestEndpoint);
        FeedbackService.Submit(new FeedbackReport { Text = "in game" }, null);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref handler.Calls) == 0 && DateTime.UtcNow < until)
            Thread.Sleep(10);
        Assert.That(handler.Calls, Is.EqualTo(1));
        Assert.That(FeedbackService.SubmitForExit(new FeedbackReport { Text = "bye" }, null));
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(2)));
        var pending = FeedbackPackager.Pending(Outbox);
        Assert.That(pending.Count, Is.EqualTo(2));
        foreach (var zip in pending)
        {
            Assert.That(FeedbackOutbox.ReadAttempts(zip).Count, Is.Zero, Path.GetFileName(zip));
            Assert.That(File.Exists(FeedbackOutbox.AttemptsPath(zip)), Is.False);
        }
    }

    [Test]
    public void RetryCap_PruneAndCleanupLeaveNoOrphanSidecars()
    {
        Directory.CreateDirectory(Failed);
        var t0 = DateTime.UtcNow.AddDays(-30);
        for (int i = 0; i < 22; i++)
        {
            string f = Path.Combine(Failed, $"feedback-{i:D2}.zip");
            File.WriteAllText(f, "x");
            File.WriteAllText(FeedbackOutbox.AttemptsPath(f), "{\"attempts\":5}");
            File.SetLastWriteTimeUtc(f, t0.AddHours(i));
        }
        File.WriteAllText(Path.Combine(Failed, "gone.zip" + FeedbackOutbox.AttemptsSuffix), "{}");
        Assert.That(FeedbackOutbox.PruneFailed(Outbox), Is.EqualTo(2));
        var zips = Directory.GetFiles(Failed, "*.zip");
        var sidecars = Directory.GetFiles(Failed, "*" + FeedbackOutbox.AttemptsSuffix);
        Assert.That(zips.Length, Is.EqualTo(20));
        Assert.That(sidecars.Select(p => p[..^FeedbackOutbox.AttemptsSuffix.Length]), Is.EquivalentTo(zips));

        // In the outbox itself: a sidecar whose zip was sent (or lost) is removed by the leftover clean-up.
        string live = BuildZip(save: false);
        FeedbackOutbox.RecordFailedAttempt(live, "500");
        File.WriteAllText(Path.Combine(Outbox, "sent.zip" + FeedbackOutbox.AttemptsSuffix), "{}");
        Assert.That(FeedbackOutbox.CleanStaleWork(Outbox), Is.EqualTo(1));
        Assert.That(File.Exists(FeedbackOutbox.AttemptsPath(live)), "a live zip keeps its sidecar");
        Assert.That(File.Exists(Path.Combine(Outbox, "sent.zip" + FeedbackOutbox.AttemptsSuffix)), Is.False);
    }

    [Test]
    public async Task Version_IsSanitisedInBothHeaders()
    {
        Assert.That(FeedbackUploader.SanitizeVersion("1.2.3\r\nX-Evil: 1"), Is.EqualTo("1.2.3X-Evil:1"));
        Assert.That(FeedbackUploader.SanitizeVersion("1.0\u0007\u00e9+abc"), Is.EqualTo("1.0+abc"));
        Assert.That(FeedbackUploader.SanitizeVersion("\r\n"), Is.EqualTo("unknown"));
        Assert.That(FeedbackUploader.UserAgent("2.0\n"), Is.EqualTo("Pulsar4X/2.0 (+https://github.com/Pulsar4xDevs/Pulsar4x)"));

        string zip = BuildZip(save: false);
        var handler = new FakeHandler();
        await new FeedbackUploader(new HttpClient(handler), "1.2.3\r\nInjected: yes").UploadAsync(zip, TestEndpoint);
        Assert.That(handler.ClientHeader, Is.EqualTo("1.2.3Injected:yes"));
        Assert.That(handler.UserAgent, Is.EqualTo("Pulsar4X/1.2.3Injected:yes (+https://github.com/Pulsar4xDevs/Pulsar4x)"));
    }

    [Test]
    public void Log_KeepsLast500Lines()
    {
        FeedbackLog.ClearForTests();
        for (int i = 0; i < 600; i++)
            FeedbackLog.Append("line " + i);
        var lines = FeedbackLog.Snapshot();
        Assert.That(lines.Count, Is.EqualTo(FeedbackLog.Capacity));
        StringAssert.EndsWith("line 100", lines[0]);
        StringAssert.EndsWith("line 599", lines[^1]);
    }
}
