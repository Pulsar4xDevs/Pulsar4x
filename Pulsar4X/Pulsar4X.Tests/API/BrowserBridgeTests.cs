using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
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
    /// <summary>The browser bridge over real HTTP and WebSockets: what it serves, who may join, and what each faction is sent.</summary>
    [TestFixture]
    public class BrowserBridgeTests : MultiplayerTestBase
    {
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private WebGameHost _web = null!;
        private HttpClient _http = null!;

        [SetUp]
        public void SetUpHost()
        {
            _tokens = new FactionTokenStore(null);
            _tokens.GetOrCreate(_human);
            _tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;   // the host's faction controls the clock
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
            Serve(localJoin: false);
        }

        private void Serve(bool localJoin, bool newcomers = false)
        {
            _web?.Dispose();
            _http?.Dispose();
            _web = new WebGameHost(_host, _server, _tokens, IPAddress.Loopback, 0, localJoin, newcomers);
            _web.Start();
            _http = new HttpClient { BaseAddress = new Uri($"http://localhost:{_web.Port}") };
        }

        [TearDown]
        public void TearDownHost()
        {
            _http.Dispose();
            _host.Dispose();
            _web.Dispose();
        }

        private async Task<BrowserTab> Join(int faction, string? credential = null)
        {
            var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(faction, credential ?? _tokens.GetOrCreate(faction));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            await tab.Send("subscribe");
            await tab.Event("FactionChanged");
            return tab;
        }

        /// <summary>Everything the server pushes for the state so far has come once the answer to a later question has.</summary>
        private static Task Settle(BrowserTab tab) => tab.Ask("lobby", new { });

        private static DateTime Date(JsonElement timeChanged) => timeChanged.GetProperty("Time").GetProperty("GameDateTime").GetDateTime();

        // ---- HTTP ----

        [TestCase("/", "text/html")]
        [TestCase("/index.html", "text/html")]
        [TestCase("/style.css", "text/css")]
        [TestCase("/js/app.js", "text/javascript")]
        [TestCase("/favicon.svg", "image/svg+xml")]
        public async Task Serves_the_page_and_its_assets(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            Assert.That(response.Headers.GetValues("Content-Security-Policy").Single(), Does.Contain("script-src 'self'").And.Not.Contains("unsafe"));
            Assert.That(response.Headers.GetValues("X-Content-Type-Options").Single(), Is.EqualTo("nosniff"));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.Not.Empty);
        }

        [Test]
        public async Task Every_file_the_page_and_its_scripts_name_is_served()
        {
            var seen = new HashSet<string>();
            var todo = new Queue<string>(new[] { "/" });
            while (todo.TryDequeue(out var path))
            {
                if (!seen.Add(path)) continue;
                var response = await _http.GetAsync(path);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), path);
                var text = await response.Content.ReadAsStringAsync();
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"(?:src|href)=""(/[^""]+)""|from '\./([^']+)'"))
                    todo.Enqueue(m.Groups[1].Success ? m.Groups[1].Value : path[..(path.LastIndexOf('/') + 1)] + m.Groups[2].Value);
                // The content policy refuses these, so they would silently do nothing.
                if (path == "/") Assert.That(text, Does.Not.Match(@"<script>|<style|\sstyle=|\son\w+="));
            }
            Assert.That(seen, Has.Count.GreaterThan(5));
        }

        [TestCase("/nothing")]
        [TestCase("/js/../../server-tokens.json")]
        [TestCase("/%2e%2e/server-tokens.json")]
        [TestCase("/api/other")]
        public async Task Anything_else_is_not_found(string path)
            => Assert.That((await _http.GetAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));

        [Test]
        public async Task Lobby_lists_the_slots_and_no_token()
        {
            using var tab = await Join(_human);
            var text = await _http.GetStringAsync("/api/lobby");
            var lobby = WireJson.Deserialize<WebLobby>(text)!;
            Assert.That(lobby.Slots.Select(s => s.FactionId), Is.EquivalentTo(new[] { _human, _grey }));
            Assert.That(lobby.Slots.Single(s => s.FactionId == _human).Claimed, Is.True);
            Assert.That(lobby.Slots.Single(s => s.FactionId == _grey).Claimed, Is.False);
            Assert.That(lobby.LocalJoin, Is.False);
            Assert.That(text, Does.Not.Contain(_tokens.GetOrCreate(_human)).And.Not.Contain(_tokens.GetOrCreate(_grey)));
        }

        // ---- Who may join ----

        [Test]
        public async Task A_wrong_token_or_another_factions_is_refused_and_nothing_follows()
        {
            foreach (var (faction, credential) in new (int?, string?)[]
                     {
                         (_human, "not-the-token"), (_human, _tokens.GetOrCreate(_grey)), (_human, null), (_human, ""), (null, _tokens.GetOrCreate(_human)),
                         (_human, ConnectRequest.SpaceMasterCredential), (_game.GameMasterFaction.Id, ConnectRequest.SpaceMasterCredential),
                         (_human, "ticket:made-up"),
                     })
            {
                using var tab = await BrowserTab.Open(_web.Port);
                var result = await tab.Connect(faction, credential);
                Assert.That(result.GetProperty("Success").GetBoolean(), Is.False, $"faction {faction} with {credential}");
                Assert.That(result.TryGetProperty("Game", out _), Is.False);

                await tab.Send("subscribe");
                await tab.Send("time", new TimeControlRequest(TimeControlAction.StepOnce));
                await tab.Send("command", new { }, 99);
                Assert.That(await tab.OnlyAnswersLobby(), Is.True, "a client that has not joined is told nothing");
            }
            Assert.That(_game.TimePulse.GameGlobalDateTime, Is.EqualTo(new DateTime(2050, 1, 1)));
        }

        [Test]
        public async Task Joining_with_the_token_gives_that_faction_and_says_who_controls_the_clock()
        {
            using var host = await BrowserTab.Open(_web.Port);
            using var guest = await BrowserTab.Open(_web.Port);
            var a = await host.Connect(_human, _tokens.GetOrCreate(_human));
            var b = await guest.Connect(_grey, _tokens.GetOrCreate(_grey));
            Assert.That(a.GetProperty("Session").GetProperty("FactionId").GetInt32(), Is.EqualTo(_human));
            Assert.That(b.GetProperty("Session").GetProperty("FactionId").GetInt32(), Is.EqualTo(_grey));
            Assert.That(a.GetProperty("ControlsClock").GetBoolean(), Is.True);
            Assert.That(b.GetProperty("ControlsClock").GetBoolean(), Is.False);
        }

        [Test]
        public async Task A_page_from_another_site_cannot_open_the_game()
        {
            using (await BrowserTab.Open(_web.Port, $"http://localhost:{_web.Port}")) { }
            Assert.That(async () => await BrowserTab.Open(_web.Port, "https://elsewhere.example"), Throws.InstanceOf<WebSocketException>());
            Assert.That(async () => await BrowserTab.Open(_web.Port, "null"), Throws.InstanceOf<WebSocketException>());
        }

        // ---- Joining from the server's own machine ----

        private Task<HttpResponseMessage> AskTicket(int faction, Action<HttpRequestMessage>? change = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/local-join") { Content = new StringContent(WireJson.Serialize(new LocalJoinRequest(faction)), Encoding.UTF8, "application/json") };
            change?.Invoke(request);
            return _http.SendAsync(request);
        }

        [Test]
        public async Task A_local_ticket_joins_its_own_faction_once()
        {
            Serve(localJoin: true);
            Assert.That(WireJson.Deserialize<WebLobby>(await _http.GetStringAsync("/api/lobby"))!.LocalJoin, Is.True);

            async Task<string> Ticket() => WireJson.Deserialize<LocalJoinTicket>(await (await AskTicket(_grey)).Content.ReadAsStringAsync())!.Ticket;
            string ticket = await Ticket();
            Assert.That(ticket, Does.Not.Contain(_tokens.GetOrCreate(_grey)));

            using (var wrong = await BrowserTab.Open(_web.Port))
                Assert.That((await wrong.Connect(_human, ticket)).GetProperty("Success").GetBoolean(), Is.False, "a ticket is for one faction");

            ticket = await Ticket();
            using var tab = await Join(_grey, ticket);
            using (var again = await BrowserTab.Open(_web.Port))
                Assert.That((await again.Connect(_grey, ticket)).GetProperty("Success").GetBoolean(), Is.False, "a ticket works once");
            Assert.That(string.Concat(tab.Raw), Does.Not.Contain(_tokens.GetOrCreate(_grey)));
        }

        [Test]
        public async Task Local_tickets_are_refused_to_anyone_but_our_own_page_on_this_machine()
        {
            Assert.That((await AskTicket(_grey)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "off unless asked for");

            Serve(localJoin: true);
            Assert.That((await AskTicket(_grey)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await AskTicket(_grey, r => r.Headers.Add("Origin", "https://elsewhere.example"))).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await AskTicket(_grey, r => r.Headers.Host = "elsewhere.example")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "a name pointed at 127.0.0.1");
            Assert.That((await AskTicket(_grey, r => r.Headers.Add("X-Forwarded-For", "203.0.113.9"))).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "through a proxy");
            Assert.That((await AskTicket(_grey, r => r.Content = new StringContent($"{{\"FactionId\":{_grey}}}", Encoding.UTF8, "text/plain"))).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await AskTicket(_game.GameMasterFaction.Id)).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "only a player's slot");
        }

        [Test]
        public void Local_joining_cannot_be_offered_to_a_network()
            => Assert.That(() => new WebGameHost(_host, _server, _tokens, IPAddress.Any, 0, localJoin: true), Throws.ArgumentException);

        // ---- Newcomers ----

        private Task<HttpResponseMessage> AskSeat(string name, string? origin = null, string type = "application/json")
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/newcomer") { Content = new StringContent(WireJson.Serialize(new NewcomerRequest(name)), Encoding.UTF8, type) };
            if (origin != null) request.Headers.Add("Origin", origin);
            return _http.SendAsync(request);
        }

        [Test]
        public async Task Founding_a_faction_is_off_unless_asked_for_and_only_from_our_own_page()
        {
            Assert.That((await AskSeat("New")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Serve(localJoin: false, newcomers: true);
            Assert.That(WireJson.Deserialize<WebLobby>(await _http.GetStringAsync("/api/lobby"))!.Newcomers, Is.True);
            Assert.That((await AskSeat("New", "https://elsewhere.example")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await AskSeat("New", type: "text/plain")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

            // This game has no galaxy to place anyone in: a refusal with its reason, and nothing founded.
            var seat = WireJson.Deserialize<NewcomerSeat>(await (await AskSeat("New")).Content.ReadAsStringAsync())!;
            Assert.That(seat.FactionId, Is.Null);
            Assert.That(seat.Token, Is.Null);
            Assert.That(seat.Refusal, Is.Not.Empty);
            Assert.That(_tokens.Slots, Is.EquivalentTo(new[] { _human, _grey }));
        }

        // ---- The persistent clock ----

        [Test]
        public async Task On_the_persistent_clock_a_browser_sees_time_pass_and_cannot_stop_it()
        {
            Assert.That(_server.AdminSetTimePolicy(new TimePolicy { RealtimeRate = 60 }).Accepted, Is.True);
            using var host = await Join(_human);
            var policy = host.Raw.Select(r => JsonDocument.Parse(r).RootElement).Where(f => f.GetProperty("Op").GetString() == "event")
                .Select(f => f.GetProperty("Body")).Single(b => b.GetProperty("Type").GetString() == "TimePolicyChanged");
            Assert.That(policy.GetProperty("Policy").GetProperty("RealtimeRate").GetDouble(), Is.EqualTo(60));

            await host.Send("time", new { Action = "Pause" });
            await Settle(host);
            var start = _game.TimePulse.GameGlobalDateTime;
            await host.Event("TimeChanged", e => Date(e) > start && e.GetProperty("Time").GetProperty("IsRunning").GetBoolean());

            // Away for longer than a reload: what was missed is told once.
            host.Dispose();
            _game.LastPlayed[_human] = start.AddDays(-2);
            _game.Events.Publish(Pulsar4X.Events.Event.Create(Pulsar4X.Events.EventType.ResearchCompleted, start, "Done", _human));
            using var back = await BrowserTab.Open(_web.Port);
            Assert.That((await back.Connect(_human, _tokens.GetOrCreate(_human))).GetProperty("ControlsClock").GetBoolean(), Is.False);
            // The old connection may count once more before it is closed.
            _game.LastPlayed[_human] = start.AddDays(-2);
            await back.Send("subscribe");
            var missed = (await back.Event("CaughtUp")).GetProperty("CatchUp");
            Assert.That(missed.GetProperty("EventCounts").GetProperty("ResearchCompleted").GetInt32(), Is.EqualTo(1));

            _server.AdminSetTimeControl(new TimeControlRequest(TimeControlAction.Pause));
            Assert.That(_game.TimePulse.WaitUntilStopped(TimeSpan.FromSeconds(5)), Is.True);
        }

        // ---- What each is sent ----

        [Test]
        public async Task Each_browser_is_sent_only_what_its_faction_knows()
        {
            using var human = await Join(_human);
            using var grey = await Join(_grey);
            await human.Send("time", new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(1)));
            var after = _game.TimePulse.GameGlobalDateTime.AddHours(1);
            await human.Event("TimeChanged", e => Date(e) >= after);
            await grey.Event("TimeChanged", e => Date(e) >= after);
            await Settle(human);
            await Settle(grey);

            string ours = string.Concat(human.Raw), theirs = string.Concat(grey.Raw);
            Assert.That(ours, Does.Contain("Serial Peacemaker").And.Contain("New Terran Utopian Empire"));
            Assert.That(theirs, Does.Contain("The Grey Empire"));
            Assert.That(theirs, Does.Not.Contain("Serial Peacemaker"));
            Assert.That(theirs, Does.Not.Contain("ColonyView"));
            Assert.That(theirs, Does.Not.Contain($"\"Id\":{_colony.Id},"), "nor that there is something there");

            foreach (var token in new[] { _human, _grey }.Select(_tokens.GetOrCreate))
                Assert.That(ours + theirs, Does.Not.Contain(token));
            Assert.That(ours, Does.Not.Contain("TexturePath").And.Not.Contain("MaskPath"), "folders on the server's disk");
        }

        [Test]
        public async Task A_clock_tick_is_pushed_and_only_the_host_can_make_one()
        {
            using var host = await Join(_human);
            using var guest = await Join(_grey);
            var start = _game.TimePulse.GameGlobalDateTime;

            await guest.Send("time", new TimeControlRequest(TimeControlAction.StepOnce));
            await guest.Send("time", new TimeControlRequest(TimeControlAction.Start));
            await guest.Send("time", new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromDays(9)));
            await Settle(guest);
            Assert.That(_game.TimePulse.GameGlobalDateTime, Is.EqualTo(start));
            Assert.That(_game.TimePulse.IsRunning, Is.False);
            Assert.That(_game.TimePulse.Ticklength, Is.Not.EqualTo(TimeSpan.FromDays(9)));

            // The very text the page's speed control sends.
            await host.Send("time", new { Action = "SetTickLength", TickLength = "0.06:00:00.000" });
            await host.Event("TimeChanged", e => e.GetProperty("Time").GetProperty("TickLength").GetString() == "06:00:00");
            await host.Send("time", new { Action = "StepOnce" });
            await guest.Event("TimeChanged", e => !e.TryGetProperty("SystemId", out _) && Date(e) == start.AddHours(6));
        }

        [Test]
        public async Task An_order_is_carried_out_for_its_owner_and_refused_to_others()
        {
            using var human = await Join(_human);
            using var grey = await Join(_grey);

            var refused = await grey.Ask("command", new Dictionary<string, object> { ["$type"] = "RenameCommand", ["TargetEntityId"] = _colony.Id, ["NewName"] = "Mine Now" });
            Assert.That(refused.GetProperty("Accepted").GetBoolean(), Is.False);

            var accepted = await human.Ask("command", new Dictionary<string, object> { ["$type"] = "RenameCommand", ["TargetEntityId"] = _colony.Id, ["NewName"] = "New Harbour" });
            Assert.That(accepted.GetProperty("Accepted").GetBoolean(), Is.True, accepted.ToString());
            await human.Send("time", new TimeControlRequest(TimeControlAction.StepOnce));
            await human.Until(f => f.ToString().Contains("New Harbour"), "the new name");

            await Settle(grey);
            Assert.That(string.Concat(grey.Raw), Does.Not.Contain("New Harbour"));

            var unknown = await human.Ask("command", new Dictionary<string, object> { ["$type"] = "NoSuchCommand", ["TargetEntityId"] = _colony.Id });
            Assert.That(unknown.GetProperty("Accepted").GetBoolean(), Is.False);
        }
    }
}
