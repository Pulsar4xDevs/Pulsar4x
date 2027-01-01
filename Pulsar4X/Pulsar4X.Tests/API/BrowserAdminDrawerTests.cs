using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine.Api;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// The browser's Host / Admin drawer: its script and stylesheet served and wired in, the host's browser acting and any other
    /// reading only, the clock and time rules, the 15-minute join code, the seats, and named snapshots kept in their directory.
    /// </summary>
    [TestFixture]
    public class BrowserAdminDrawerTests : MultiplayerTestBase
    {
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private WebGameHost _web = null!;
        private HttpClient _http = null!;
        private string _dir = null!;

        [SetUp]
        public void SetUpHost()
        {
            _tokens = new FactionTokenStore(null);
            _tokens.GetOrCreate(_human);
            _tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;
            _server.HostFactionId = _human;
            _dir = Path.Combine(Path.GetTempPath(), "p4x-snapshots-" + Guid.NewGuid().ToString("N"));
            var saver = new HostedGameSaver(_game, null);
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
            _web = new WebGameHost(_host, _server, _tokens, IPAddress.Loopback, 0) { Snapshots = new SnapshotStore(_dir, path => saver.Save(path)) };
            _web.Start();
            _http = new HttpClient { BaseAddress = new Uri($"http://localhost:{_web.Port}") };
        }

        [TearDown]
        public void TearDownHost()
        {
            _http.Dispose();
            _host.Dispose();
            _web.Dispose();
            try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private async Task<(BrowserTab Tab, string Key)> Joined(int faction)
        {
            var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(faction, _tokens.GetOrCreate(faction));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            var hello = await tab.Until(f => f.GetProperty("Op").GetString() == MultiplayerChatHub.HelloOp, "the chat hello");
            return (tab, hello.GetProperty("Key").GetString()!);
        }

        private async Task<(HttpStatusCode Code, JsonElement Body)> Send(string path, string? key, object? body = null)
        {
            using var message = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
            if (key != null) message.Headers.Add("X-Chat-Key", key);
            if (body != null) message.Content = new StringContent(JsonSerializer.Serialize(body, WireJson.Options), Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(message);
            string text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }

        [Test]
        public async Task TheDrawer_IsServed_AndWiredIntoThePage()
        {
            Assert.That(await _http.GetStringAsync("/js/modules/admin-drawer.js"), Does.Contain("/api/admin/status"));
            Assert.That(await _http.GetStringAsync("/css/admin-drawer.css"), Does.Contain(".ad-drawer"));
            Assert.That(await _http.GetStringAsync("/"), Does.Contain("/css/admin-drawer.css"));
            Assert.That(await _http.GetStringAsync("/js/app.js"), Does.Contain("./modules/admin-drawer.js"));
        }

        [Test]
        public async Task AGuest_ReadsTheStatus_ButEveryActionIsRefused()
        {
            var (tab, key) = await Joined(_grey);
            using (tab)
            {
                foreach (var who in new[] { null, key, "not-a-key" })
                {
                    var (code, body) = await Send("/api/admin/status", who);
                    Assert.That(code, Is.EqualTo(HttpStatusCode.OK));
                    Assert.That((body.GetProperty("IsHost").GetBoolean(), body.GetProperty("Role").GetString()), Is.EqualTo((false, "guest")));
                }
                Assert.That((await Send("/api/admin/time", key, new { Action = "Pause" })).Code, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await Send("/api/admin/time-rules", key, new TimePolicy())).Code, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await Send("/api/admin/join-code", key, new { FactionId = _grey })).Code, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await Send("/api/admin/snapshots", key, new { Name = "x" })).Code, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await Send("/api/admin/snapshots", null, new { Name = "x" })).Code, Is.EqualTo(HttpStatusCode.Forbidden));
            }
            Assert.That(Directory.Exists(_dir), Is.False, "nothing was saved");
        }

        [Test]
        public async Task TheHost_IsShownAsHost_WithTheSeats()
        {
            var (tab, key) = await Joined(_human);
            using (tab)
            {
                var (_, body) = await Send("/api/admin/status", key);
                Assert.That((body.GetProperty("IsHost").GetBoolean(), body.GetProperty("Role").GetString()), Is.EqualTo((true, "host")));
                Assert.That(body.GetProperty("SnapshotsEnabled").GetBoolean(), Is.True);
                var seats = body.GetProperty("Seats").EnumerateArray().ToList();
                Assert.That(seats.Select(s => s.GetProperty("FactionId").GetInt32()), Is.EquivalentTo(new[] { _human, _grey }));
                var me = seats.Single(s => s.GetProperty("FactionId").GetInt32() == _human);
                Assert.That((me.GetProperty("Client").GetString(), me.GetProperty("Status").GetString(), me.GetProperty("IsHost").GetBoolean()),
                    Is.EqualTo(("browser", "connected", true)));
                Assert.That(seats.Single(s => s.GetProperty("FactionId").GetInt32() == _grey).GetProperty("Status").GetString(), Is.EqualTo("free"));
            }
        }

        [Test]
        public async Task TheHost_PausesResumesAndSteps_AndChangesTheTimeRules()
        {
            var (tab, key) = await Joined(_human);
            using (tab)
            {
                Assert.That((await Send("/api/admin/time", key, new { Action = "Resume" })).Body.GetProperty("Success").GetBoolean(), Is.True);
                Assert.That(System.Threading.SpinWait.SpinUntil(() => _game.TimePulse.IsRunning, TimeSpan.FromSeconds(5)), Is.True);
                Assert.That((await Send("/api/admin/time", key, new { Action = "Pause" })).Body.GetProperty("Success").GetBoolean(), Is.True);
                Assert.That(System.Threading.SpinWait.SpinUntil(() => !_game.TimePulse.IsRunning, TimeSpan.FromSeconds(10)), Is.True);
                var before = _game.TimePulse.GameGlobalDateTime;
                Assert.That((await Send("/api/admin/time", key, new { Action = "StepOnce", StepSeconds = 3600 })).Body.GetProperty("Success").GetBoolean(), Is.True);
                Assert.That(System.Threading.SpinWait.SpinUntil(() => _game.TimePulse.GameGlobalDateTime > before && !_game.TimePulse.IsRunning, TimeSpan.FromSeconds(10)), Is.True);
                Assert.That((await Send("/api/admin/time", key, new { Action = "SetStep" })).Code, Is.EqualTo(HttpStatusCode.BadRequest));

                var policy = _game.TimePolicy with { Chunks = null, RealtimeRate = null, GuestsMayPause = false, MaxPauseRealMinutes = 7 };
                var (code, body) = await Send("/api/admin/time-rules", key, policy);
                Assert.That((code, body.GetProperty("Success").GetBoolean()), Is.EqualTo((HttpStatusCode.OK, true)), body.ToString());
                var status = (await Send("/api/admin/status", key)).Body.GetProperty("TimePolicy");
                Assert.That((status.GetProperty("GuestsMayPause").GetBoolean(), status.GetProperty("MaxPauseRealMinutes").GetInt32()), Is.EqualTo((false, 7)));

                var bad = await Send("/api/admin/time-rules", key, policy with { RealtimeRate = 60, Chunks = new ChunkSchedule() });
                Assert.That(bad.Body.GetProperty("Success").GetBoolean(), Is.False);
                Assert.That(bad.Body.GetProperty("Reason").GetString(), Does.Contain("cannot be combined"));
            }
        }

        [Test]
        public async Task TheHost_MakesAFifteenMinuteJoinCode_ThatLetsAPlayerInOnce()
        {
            var (tab, key) = await Joined(_human);
            using (tab)
            {
                Assert.That((await Send("/api/admin/join-code", key, new { FactionId = 99999 })).Code, Is.EqualTo(HttpStatusCode.BadRequest));
                var (code, body) = await Send("/api/admin/join-code", key, new { FactionId = _grey });
                Assert.That(code, Is.EqualTo(HttpStatusCode.OK));
                string ticket = body.GetProperty("Code").GetString()!;
                Assert.That(ticket, Does.StartWith("ticket:"));
                var expires = body.GetProperty("ExpiresUtc").GetDateTime();
                Assert.That(expires, Is.EqualTo(DateTime.UtcNow + WebGameHost.HostTicketLifetime).Within(TimeSpan.FromMinutes(1)));
                Assert.That(body.GetProperty("JoinUrl").GetString(), Is.EqualTo($"http://localhost:{_web.Port}/"));

                using var guest = await BrowserTab.Open(_web.Port);
                Assert.That((await guest.Connect(_grey, ticket)).GetProperty("Success").GetBoolean(), Is.True);
                using var again = await BrowserTab.Open(_web.Port);
                Assert.That((await again.Connect(_grey, ticket)).GetProperty("Success").GetBoolean(), Is.False, "it works once");
            }
        }

        [Test]
        public async Task TheHost_SavesNamedSnapshots_ListsAndDeletesThem()
        {
            var (tab, key) = await Joined(_human);
            using (tab)
            {
                var (code, made) = await Send("/api/admin/snapshots", key, new { Name = "before-war_1" });
                Assert.That(code, Is.EqualTo(HttpStatusCode.OK), made.ToString());
                Assert.That(made.GetProperty("Name").GetString(), Is.EqualTo("before-war_1"));
                Assert.That(made.GetProperty("SizeBytes").GetInt64(), Is.GreaterThan(0));
                Assert.That(File.Exists(Path.Combine(_dir, "before-war_1.sav")), Is.True);

                var list = (await Send("/api/admin/snapshots", null)).Body;
                Assert.That(list.GetProperty("Enabled").GetBoolean(), Is.True);
                Assert.That(list.GetProperty("Snapshots").EnumerateArray().Select(s => s.GetProperty("Name").GetString()), Is.EqualTo(new[] { "before-war_1" }));

                Assert.That((await Send("/api/admin/snapshots/delete", key, new { Name = "before-war_1" })).Body.GetProperty("Success").GetBoolean(), Is.True);
                Assert.That((await Send("/api/admin/snapshots", null)).Body.GetProperty("Snapshots").GetArrayLength(), Is.Zero);
            }
        }

        [TestCase("../escape")]
        [TestCase("..")]
        [TestCase("a/b")]
        [TestCase("a\\b")]
        [TestCase("/etc/passwd")]
        [TestCase("name.sav")]
        [TestCase("")]
        [TestCase("this-name-is-far-too-long-for-a-snapshot-0123456789")]
        public async Task ABadSnapshotName_IsRefused_AndNothingIsWritten(string name)
        {
            var (tab, key) = await Joined(_human);
            using (tab)
            {
                Assert.That((await Send("/api/admin/snapshots", key, new { Name = name })).Code, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await Send("/api/admin/snapshots/delete", key, new { Name = name })).Code, Is.EqualTo(HttpStatusCode.BadRequest));
            }
            Assert.That(Directory.Exists(_dir), Is.False);
            Assert.That(SnapshotStore.IsValidName(name), Is.False);
        }
    }
}
