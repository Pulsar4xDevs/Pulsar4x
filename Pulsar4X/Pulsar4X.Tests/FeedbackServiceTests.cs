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
        public Func<HttpStatusCode> Status = () => HttpStatusCode.OK;
        public Exception? Throw;
        public int Calls;
        public Uri? Uri;
        public string? ClientHeader;
        public List<Captured> Parts = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Throw != null)
                throw Throw;
            Uri = request.RequestUri;
            ClientHeader = request.Headers.TryGetValues(FeedbackUploader.ClientHeader, out var v) ? v.Single() : null;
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

    [TestCase(HttpStatusCode.TooManyRequests)]
    [TestCase(HttpStatusCode.InternalServerError)]
    [TestCase(HttpStatusCode.BadGateway)]
    [TestCase(HttpStatusCode.ServiceUnavailable)]
    public async Task Status429And5xx_KeepsZipForRetry(HttpStatusCode code)
    {
        string zip = BuildZip(save: false);
        var r = await new FeedbackUploader(new HttpClient(new FakeHandler { Status = () => code }), "v").UploadAsync(zip, "https://relay.example/f");
        Assert.That(r.Status, Is.EqualTo(FeedbackSendStatus.UploadFailed));
        Assert.That(r.HttpStatus, Is.EqualTo((int)code));
        Assert.That(FeedbackPackager.Pending(Outbox), Is.EqualTo(new[] { zip }));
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
        FeedbackService.Initialize(_dir, handler, captureLog: false, retryOutbox: false);
        FeedbackService.FeedbackEndpoint = "https://relay.example/f";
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
        FeedbackService.Initialize(_dir, handler, captureLog: false, retryOutbox: false);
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
        FeedbackService.Initialize(_dir, handler, captureLog: false, retryOutbox: false);
        FeedbackService.FeedbackEndpoint = "https://relay.example/f";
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
        FeedbackService.Initialize(_dir, handler, captureLog: false, retryOutbox: false);
        FeedbackService.FeedbackEndpoint = "https://relay.example/f";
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
        FeedbackService.Initialize(_dir, new FakeHandler(), captureLog: false, retryOutbox: false);
        var game = new FakeGame { Delay = TimeSpan.FromSeconds(4) };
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
        FeedbackService.Initialize(_dir, new FakeHandler(), captureLog: false, retryOutbox: false);
        Assert.That(FeedbackService.ExitPromptDisabled, Is.False);
        Assert.That(FeedbackService.FeedbackEndpoint, Is.EqualTo(""));

        FeedbackService.ExitPromptDisabled = true;
        FeedbackService.FeedbackEndpoint = " https://relay.example/f ";
        Assert.That(File.Exists(Path.Combine(_dir, FeedbackSettings.FileName)));

        FeedbackService.Initialize(Path.Combine(_dir, "other"), new FakeHandler(), captureLog: false, retryOutbox: false);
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
    public void Settings_CorruptFile_FallsBackToDefaults()
    {
        File.WriteAllText(Path.Combine(_dir, FeedbackSettings.FileName), "{ not json");
        var s = FeedbackSettings.Load(_dir);
        Assert.That(s.ExitPromptDisabled, Is.False);
        Assert.That(s.FeedbackEndpoint, Is.EqualTo(""));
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
        public GameActivation? Quickstart() => throw new NotSupportedException();
        public GameActivation? LoadGame(string filePath) => throw new NotSupportedException();
        public void SetGameMasterMode(bool enabled) => throw new NotSupportedException();
        public GameRules? GetGameRules() => null;
        public void ApplyGameRules(GameRules rules) { }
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
        FeedbackService.Initialize(_dir, new FakeHandler(), captureLog: false, retryOutbox: false);
        Assert.That(FeedbackService.SubmitForExit(new FeedbackReport { Text = "bye", IncludeSave = true }, game));
        Assert.That(life.Saves, Is.EqualTo(1));
        Assert.That(life.Running, Is.False);
        Assert.That(resumes(), Is.Zero);
    }

    [Test]
    public void RunState_InGameSubmit_RestoresRunningClock()
    {
        var (life, game, resumes) = GameWithClock(running: true);
        FeedbackService.Initialize(_dir, new FakeHandler(), captureLog: false, retryOutbox: false);
        FeedbackService.Submit(new FeedbackReport { Text = "hi", IncludeSave = true }, game);
        Assert.That(FeedbackService.Flush(TimeSpan.FromSeconds(10)));
        Assert.That(life.Running, Is.True);
        Assert.That(resumes(), Is.EqualTo(1));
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
