using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine.Api;
using Pulsar4X.Server.Host;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// The host console's hold on a running server over the admin channel: starting, stopping and restarting its browser UI while
    /// the game runs on, the browser UI's state, browsers and the server's recent output, one-time join codes, and the time rules
    /// changed live.
    /// </summary>
    [TestFixture]
    public class AdminWebControlTests : MultiplayerTestBase
    {
        private const string Token = "0123456789abcdef0123456789abcdef";
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private RecentLog _recent = null!;
        private WebServerController _web = null!;
        private AdminControlHost _admin = null!;
        private AdminChannelClient _client = null!;

        [SetUp]
        public async Task SetUpServer()
        {
            _tokens = new FactionTokenStore(null);
            _tokens.GetOrCreate(_human);
            _tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;
            _server.HostFactionId = _human;
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
            _recent = new RecentLog();
            _web = new WebServerController(_host, _server, _tokens, new AdminWebSettings(0, "127.0.0.1", false), _recent, (line, error) => _recent.Add(line, error));
            _admin = new AdminControlHost(_server, _host.GetLobby, 0, token: Token)
            {
                WebStatusHandler = _web.Status,
                WebControlHandler = _web.Control,
                JoinTicketHandler = _web.JoinTicket,
            };
            _admin.Start();
            _client = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
        }

        [TearDown]
        public void TearDownServer()
        {
            _client.Dispose();
            _admin.Dispose();
            _host.Dispose();
            _web.Dispose();
        }

        private static async Task<bool> Answers(int port)
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}"), Timeout = TimeSpan.FromSeconds(5) };
            try { return (await http.GetAsync("/api/lobby")).IsSuccessStatusCode; }
            catch (HttpRequestException) { return false; }
        }

        [Test]
        public async Task TheConsole_StartsStopsAndRestartsTheBrowserUI_AndTheGameRunsOn()
        {
            var status = (await _client.GetWebStatusAsync())!;
            Assert.That((status.State, status.BoundPort), Is.EqualTo((AdminWebState.Stopped, (int?)null)));

            Assert.That((await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Start)))!.Success, Is.True);
            status = (await _client.GetWebStatusAsync())!;
            Assert.That(status.State, Is.EqualTo(AdminWebState.Running));
            int first = status.BoundPort!.Value;
            Assert.That(await Answers(first), Is.True);

            var newcomers = new AdminWebSettings(0, "127.0.0.1", Newcomers: true);
            var restarted = await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Restart, newcomers));
            Assert.That(restarted!.Success, Is.True, restarted.Reason);
            status = (await _client.GetWebStatusAsync())!;
            Assert.That((status.State, status.Settings.Newcomers), Is.EqualTo((AdminWebState.Running, true)));
            Assert.That(await Answers(status.BoundPort!.Value), Is.True);

            Assert.That((await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Stop)))!.Success, Is.True);
            status = (await _client.GetWebStatusAsync())!;
            Assert.That(status.State, Is.EqualTo(AdminWebState.Stopped));
            Assert.That(status.Settings.Newcomers, Is.True, "a start after a stop uses the last settings again");
            Assert.That(_host.GetLobby().Slots, Is.Not.Empty, "the game and its faction port are untouched");
            Assert.That((await _client.GetStatusAsync())!.GameName, Is.Not.Null);

            var lines = status.Log.Select(l => l.Text).ToList();
            Assert.That(lines, Has.Some.StartsWith("browser UI: http://localhost:"));
            Assert.That(lines, Has.Some.EqualTo("browser UI: stopped"));
            Assert.That(status.Log.Select(l => l.Seq), Is.Ordered.Ascending);
        }

        [Test]
        public async Task ATakenPort_IsAnErrorTheConsoleSees_AndAnotherPortThenWorks()
        {
            var taken = new TcpListener(IPAddress.Loopback, 0);
            taken.Start();
            try
            {
                int port = ((IPEndPoint)taken.LocalEndpoint).Port;
                var r = await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Start, new AdminWebSettings(port, "127.0.0.1", false)));
                Assert.That(r!.Success, Is.False);
                var status = (await _client.GetWebStatusAsync())!;
                Assert.That(status.State, Is.EqualTo(AdminWebState.Error));
                Assert.That(status.Error, Does.Contain(port.ToString()));
                Assert.That(status.Log.Last().IsError, Is.True);

                r = await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Start, new AdminWebSettings(0, "127.0.0.1", false)));
                Assert.That(r!.Success, Is.True, r.Reason);
                Assert.That((await _client.GetWebStatusAsync())!.State, Is.EqualTo(AdminWebState.Running));
            }
            finally { taken.Stop(); }
        }

        [TestCase(-1, "127.0.0.1", false, "web port")]
        [TestCase(0, "everywhere", false, "bind")]
        [TestCase(0, "0.0.0.0", true, "127.0.0.1")]
        public async Task BadSettings_ChangeNothing(int port, string bind, bool localJoin, string message)
        {
            Assert.That((await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Start)))!.Success, Is.True);
            var r = await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Restart, new AdminWebSettings(port, bind, false, localJoin)));
            Assert.That(r!.Reason, Does.Contain(message));
            Assert.That((await _client.GetWebStatusAsync())!.State, Is.EqualTo(AdminWebState.Running), "the browser UI that ran still runs");
        }

        [Test]
        public async Task StartingWhileRunning_WithOtherSettings_AsksForARestart()
        {
            Assert.That((await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Start)))!.Success, Is.True);
            Assert.That((await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Start)))!.Success, Is.True, "the same: nothing to do");
            var r = await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Start, new AdminWebSettings(0, "127.0.0.1", true)));
            Assert.That(r!.Reason, Does.Contain("restart"));
        }

        [Test]
        public async Task AJoinCode_LetsABrowserPlayOnce_WithoutTheToken()
        {
            var refused = (await _client.GetJoinTicketAsync(_grey))!;
            Assert.That((refused.Success, refused.Reason), Is.EqualTo((false, "Start the browser UI first.")));

            Assert.That((await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Start)))!.Success, Is.True);
            int port = (await _client.GetWebStatusAsync())!.BoundPort!.Value;
            Assert.That((await _client.GetJoinTicketAsync(99999))!.Reason, Does.Contain("not a player slot"));

            var ticket = (await _client.GetJoinTicketAsync(_grey))!;
            Assert.That(ticket.Success, Is.True, ticket.Reason);
            Assert.That(ticket.Ticket, Does.StartWith("ticket:"));
            Assert.That(ticket.ExpiresUtc, Is.GreaterThan(DateTime.UtcNow.AddMinutes(10)), "long enough to send to someone");
            Assert.That(ticket.ToString(), Does.Not.Contain(ticket.Ticket!), "a code is as good as a token while it lasts");

            using (var tab = await BrowserTab.Open(port))
            {
                var joined = await tab.Connect(_grey, ticket.Ticket);
                Assert.That(joined.GetProperty("Success").GetBoolean(), Is.True, joined.ToString());
                var status = (await _client.GetWebStatusAsync())!;
                Assert.That(status.Browsers.Select(b => (b.FactionId, b.PlayerName)), Is.EqualTo(new[] { ((int?)_grey, (string?)"Tab") }));
                Assert.That(status.Log.Select(l => l.Text), Has.Some.Contains($"faction {_grey}"));
                Assert.That(status.Log.Select(l => l.Text), Has.None.Contains(ticket.Ticket!));
                Assert.That(status.Log.Select(l => l.Text), Has.None.Contains(_tokens.GetOrCreate(_grey)));
            }
            using (var again = await BrowserTab.Open(port))
                Assert.That((await again.Connect(_grey, ticket.Ticket)).GetProperty("Success").GetBoolean(), Is.False, "it works once");
        }

        [Test]
        public async Task StoppingTheBrowserUI_DropsItsBrowsers()
        {
            Assert.That((await _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Start)))!.Success, Is.True);
            int port = (await _client.GetWebStatusAsync())!.BoundPort!.Value;
            using var tab = await BrowserTab.Open(port);
            Assert.That((await tab.Connect(_grey, _tokens.GetOrCreate(_grey))).GetProperty("Success").GetBoolean(), Is.True);
            Assert.That(SpinWait.SpinUntil(() => _host.GetLobby().Slots.Single(s => s.FactionId == _grey).Claimed, TimeSpan.FromSeconds(5)), Is.True);

            var stop = _client.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Stop));
            Assert.That((await stop.WaitAsync(TimeSpan.FromSeconds(10)))!.Success, Is.True);
            Assert.That(SpinWait.SpinUntil(() => !_host.GetLobby().Slots.Single(s => s.FactionId == _grey).Claimed, TimeSpan.FromSeconds(10)), Is.True,
                "the browser's seat is free again");
        }

        [Test]
        public async Task AServerWithoutABrowserUI_SaysSo()
        {
            using var bare = new AdminControlHost(_server, null, 0, token: Token);
            bare.Start();
            using var c = await AdminChannelClient.ConnectAsync(bare.Port, Token);
            var status = (await c.GetWebStatusAsync())!;
            Assert.That((status.State, status.Error), Is.EqualTo((AdminWebState.Stopped, "This server has no browser UI.")));
            Assert.That((await c.ControlWebAsync(new AdminWebControlRequest(AdminWebAction.Start)))!.Success, Is.False);
            Assert.That((await c.GetJoinTicketAsync(_grey))!.Success, Is.False);
        }

        [Test]
        public async Task TheTimeRules_ChangeLive_AndTheStatusSaysSo()
        {
            var persistent = (await _client.GetStatusAsync())!.TimePolicy with { RealtimeRate = 600 };
            var r = await _client.SetTimePolicyAsync(persistent);
            Assert.That(r!.Success, Is.True, r.Reason);
            var status = (await _client.GetStatusAsync())!;
            Assert.That(status.TimePolicy.RealtimeRate, Is.EqualTo(600));
            Assert.That((_game.TimePulse.RealtimeRate, _game.TimePulse.IsRunning), Is.EqualTo((600d, true)), "the persistent clock runs at once");

            var chunks = status.TimePolicy with { RealtimeRate = null, Chunks = new ChunkSchedule { GameTime = TimeSpan.FromDays(5) }, GuestsMayPause = false };
            r = await _client.SetTimePolicyAsync(chunks);
            Assert.That(r!.Success, Is.True, r.Reason);
            status = (await _client.GetStatusAsync())!;
            Assert.That((status.TimePolicy.RealtimeRate, status.TimePolicy.Chunks?.GameTime, status.TimePolicy.GuestsMayPause),
                Is.EqualTo(((double?)null, (TimeSpan?)TimeSpan.FromDays(5), false)));
            Assert.That((_game.TimePulse.RealtimeRate, _game.TimePulse.IsRunning), Is.EqualTo((0d, false)), "held between chunks");

            r = await _client.SetTimePolicyAsync(status.TimePolicy with { Chunks = null, Trigger = HaltTrigger.Host, MaxPauseRealMinutes = 5 });
            Assert.That(r!.Success, Is.True, r.Reason);
            status = (await _client.GetStatusAsync())!;
            Assert.That((status.TimePolicy.Chunks, status.TimePolicy.Trigger, status.TimePolicy.MaxPauseRealMinutes),
                Is.EqualTo(((ChunkSchedule?)null, HaltTrigger.Host, (int?)5)));

            var bad = await _client.SetTimePolicyAsync(status.TimePolicy with { RealtimeRate = 60, Chunks = new ChunkSchedule() });
            Assert.That(bad!.Reason, Does.Contain("cannot be combined"));
        }
    }
}
