using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Clients;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Tests
{
    /// <summary>Starting a new empire on joining, from a browser (<c>/api/newcomer</c>) and over the TCP lobby the desktop client uses.</summary>
    [TestFixture]
    [NonParallelizable]
    public class BrowserNewEmpireTests
    {
        private Game _game = null!;
        private EngineGameServer _server = null!;
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private WebGameHost _web = null!;
        private HttpClient _http = null!;

        [SetUp]
        public void SetUp()
        {
            var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTechMultiplayer3", 12345);
            _game = created.Game;
            _game.Settings.EnforceSingleThread = true;
            _server = new EngineGameServer(_game) { HostFactionId = created.Faction.Id };
            _tokens = new FactionTokenStore(null);
            foreach (var id in _game.Factions.Keys.Where(_game.IsHumanFaction)) _tokens.GetOrCreate(id);
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
            _web = new WebGameHost(_host, _server, _tokens, IPAddress.Loopback, 0);
            _web.Start();
            _http = new HttpClient { BaseAddress = new Uri($"http://localhost:{_web.Port}") };
        }

        [TearDown]
        public void TearDown()
        {
            _http.Dispose();
            _host.Dispose();
            _web.Dispose();
            _server.Dispose();
        }

        private async Task<WebLobby> Lobby() => WireJson.Deserialize<WebLobby>(await _http.GetStringAsync("/api/lobby"))!;

        private async Task<NewcomerSeat> Ask(NewcomerRequest request)
        {
            var response = await _http.PostAsync("/api/newcomer", new StringContent(WireJson.Serialize(request), Encoding.UTF8, "application/json"));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            return WireJson.Deserialize<NewcomerSeat>(await response.Content.ReadAsStringAsync())!;
        }

        [Test]
        public async Task The_lobby_says_whether_new_empires_may_start_and_with_what()
        {
            var off = await Lobby();
            Assert.That((off.Newcomers, off.NewEmpires), Is.EqualTo((false, (NewEmpireOffer?)null)));
            Assert.That((await _http.PostAsync("/api/newcomer", new StringContent("{}", Encoding.UTF8, "application/json"))).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));

            _server.SetNewEmpirePolicy(new NewEmpirePolicy { Enabled = true, HostOnly = true });
            var on = await Lobby();
            Assert.That(on.Newcomers, Is.True);
            Assert.That(on.NewEmpires!.Allowed, Is.True);
            Assert.That(on.NewEmpires.HostOnly, Is.True);
            Assert.That(on.NewEmpires.Species.Select(s => s.Id), Is.EqualTo(new[] { "species-human" }));

            _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime.AddHours(1));
            var later = await Lobby();
            Assert.That((later.Newcomers, later.NewEmpires!.Allowed), Is.EqualTo((false, false)));
            Assert.That(later.NewEmpires.Reason, Does.Contain("before"));
            var refused = await Ask(new NewcomerRequest("Too Late"));
            Assert.That((refused.FactionId, refused.Token), Is.EqualTo(((int?)null, (string?)null)));
        }

        [Test]
        public async Task A_browser_founds_an_empire_with_its_species_and_gets_its_token()
        {
            _server.SetNewEmpirePolicy(new NewEmpirePolicy { Enabled = true });
            Assert.That((await Ask(new NewcomerRequest("Bad Species", SpeciesId: "species-xenos"))).Refusal, Does.Contain("species"));

            var seat = await Ask(new NewcomerRequest("Web Founders", "WEB", "species-human", PlayerName: "Ana"));
            Assert.That(seat.FactionId, Is.Not.Null, seat.Refusal);
            Assert.That(seat.Token, Is.EqualTo(_tokens.GetOrCreate(seat.FactionId!.Value)));
            Assert.That(seat.SystemName, Is.Not.Empty);
            Assert.That((await Lobby()).Slots.Single(s => s.FactionId == seat.FactionId).Name, Is.EqualTo("Web Founders"));

            Assert.That((await Ask(new NewcomerRequest("Right After"))).Refusal, Does.Contain("only just"), "spaced out, as newcomers were");
        }

        [Test]
        public async Task The_desktop_lobby_offers_it_and_the_new_token_connects()
        {
            _server.SetNewEmpirePolicy(new NewEmpirePolicy { Enabled = true });
            var remote = new RemoteGameServer("127.0.0.1", _host.Port);
            using var cts = new CancellationTokenSource(30_000);
            Assert.That((await remote.GetLobbyAsync(cts.Token))!.NewEmpires!.Allowed, Is.True);

            var result = await remote.StartNewEmpireAsync(new NewEmpireRequest("Desk Top"), cts.Token);
            Assert.That(result!.FactionId, Is.Not.Null, result.Refusal);
            Assert.That((await remote.GetLobbyAsync(cts.Token))!.Slots.Any(s => s.FactionId == result.FactionId), Is.True);
            var connected = remote.Connect(new ConnectRequest { FactionId = result.FactionId, Credential = result.Token, PlayerName = "Desk" });
            Assert.That(connected.Success, Is.True, connected.FailureReason);
            remote.Disconnect(connected.Session);
        }
    }
}
