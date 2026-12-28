using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Tests
{
    /// <summary>The server program itself with <c>--web-demo</c>, played from a browser's side: the Early Start scenario with real fleets.</summary>
    [TestFixture]
    public class BrowserDemoServerTests
    {
        private Task<int> _server = null!;
        private string _adminFile = null!;
        private HttpClient _http = null!;
        private int _port;

        [OneTimeSetUp]
        public async Task StartServer()
        {
            var free = new TcpListener(IPAddress.Loopback, 0);
            free.Start();
            _port = ((IPEndPoint)free.LocalEndpoint).Port;
            free.Stop();
            _adminFile = Path.Combine(Path.GetTempPath(), "p4x-admin-" + Guid.NewGuid().ToString("N") + ".json");
            _server = Task.Factory.StartNew(() => Pulsar4X.Server.Host.Program.Main(new[]
            {
                "--web-demo", "--web-port", _port.ToString(), "--admin-file", _adminFile, "--no-autosave", "--mods", Path.Combine(AppContext.BaseDirectory, "Data"),
            }), TaskCreationOptions.LongRunning);

            _http = new HttpClient { BaseAddress = new Uri($"http://localhost:{_port}") };
            var until = DateTime.UtcNow.AddMinutes(2);
            while (true)
            {
                Assert.That(_server.IsCompleted, Is.False, "the server stopped while starting");
                Assert.That(DateTime.UtcNow, Is.LessThan(until), "the server did not start");
                try { if (File.Exists(_adminFile)) { await _http.GetStringAsync("/api/lobby"); return; } }
                catch (HttpRequestException) { }
                await Task.Delay(200);
            }
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            _http.Dispose();
            var handoff = AdminChannelClient.ReadHandoff(_adminFile)!;
            using (var admin = await AdminChannelClient.ConnectAsync(handoff.Port, handoff.Token)) await admin.ShutdownAsync();
            Assert.That(await _server.WaitAsync(TimeSpan.FromSeconds(60)), Is.Zero);
        }

        private async Task<(BrowserTab Tab, JsonElement Fleets)> Join(int faction)
        {
            var response = await _http.PostAsync("/api/local-join", new StringContent(WireJson.Serialize(new LocalJoinRequest(faction)), Encoding.UTF8, "application/json"));
            var ticket = WireJson.Deserialize<LocalJoinTicket>(await response.Content.ReadAsStringAsync())!.Ticket;
            var tab = await BrowserTab.Open(_port, $"http://localhost:{_port}");
            Assert.That((await tab.Connect(faction, ticket)).GetProperty("Success").GetBoolean(), Is.True);
            await tab.Send("subscribe");
            return (tab, (await tab.Event("FleetsChanged")).GetProperty("Fleets"));
        }

        private static double Fuel(JsonElement entity)
            => entity.GetProperty("Views").EnumerateArray().Single(v => v.GetProperty("$type").GetString() == "ThrustView").GetProperty("TotalFuelKg").GetDouble();

        [Test]
        public async Task A_ship_is_ordered_to_the_moon_and_leaves_when_the_clock_runs()
        {
            var lobby = WireJson.Deserialize<WebLobby>(await _http.GetStringAsync("/api/lobby"))!;
            Assert.That(lobby.LocalJoin, Is.True);
            Assert.That(lobby.Newcomers, Is.True);
            Assert.That(lobby.Slots, Has.Count.GreaterThanOrEqualTo(3));

            var (tab, fleets) = await Join(lobby.Slots[0].FactionId);
            using var _ = tab;
            await tab.Ask("lobby", new { });
            var fleet = fleets.EnumerateArray().First(f => f.GetProperty("Ships").GetArrayLength() > 0);
            int id = fleet.GetProperty("Id").GetInt32(), ship = fleet.GetProperty("FlagshipId").GetInt32();

            var entities = tab.Raw.Select(r => JsonDocument.Parse(r).RootElement).Where(f => f.GetProperty("Op").GetString() == "event")
                .Select(f => f.GetProperty("Body")).Where(b => b.TryGetProperty("System", out var _))
                .SelectMany(b => b.GetProperty("System").GetProperty("Entities").EnumerateArray()).ToList();
            var moon = entities.First(e => e.GetProperty("Kind").GetString() == "Moon" && e.ToString().Contains("\"Luna\""));

            double fuel = Fuel(entities.First(e => e.GetProperty("Id").GetInt32() == ship));

            // The Early Start's captains' chairs are empty, so the flagship is flown by hand.
            var answer = await tab.Ask("command", new Dictionary<string, object>
            {
                ["$type"] = "GoToBodyCommand", ["TargetEntityId"] = ship, ["BodyId"] = moon.GetProperty("Id").GetInt32(), ["ArrivalPeriapsis"] = 0, ["ArrivalApoapsis"] = 0,
            });
            Assert.That(answer.GetProperty("Accepted").GetBoolean(), Is.True, answer.ToString());
            await tab.Send("time", new { Action = "Start" });
            await tab.Event("FleetsChanged", e => e.GetProperty("Fleets").EnumerateArray().Single(f => f.GetProperty("Id").GetInt32() == id)
                .GetProperty("Ships").EnumerateArray().Single(s => s.GetProperty("Id").GetInt32() == ship).GetProperty("Orders").GetArrayLength() > 0);
            await tab.Event("EntityChanged", e => e.GetProperty("EntityId").GetInt32() == ship && Fuel(e.GetProperty("Entity")) < fuel);
            await tab.Send("time", new { Action = "Pause" });
        }

        [Test]
        public async Task A_visitor_founds_a_faction_and_plays_it_with_the_token_they_are_given()
        {
            async Task<NewcomerSeat> Ask(string name)
            {
                var response = await _http.PostAsync("/api/newcomer", new StringContent(WireJson.Serialize(new NewcomerRequest(name)), Encoding.UTF8, "application/json"));
                return WireJson.Deserialize<NewcomerSeat>(await response.Content.ReadAsStringAsync())!;
            }
            var seat = await Ask("Browser Born");
            Assert.That(seat.FactionId, Is.Not.Null, seat.Refusal);
            Assert.That((await Ask("Right Behind")).FactionId, Is.Null, "one at a time");

            var text = await _http.GetStringAsync("/api/lobby");
            Assert.That(WireJson.Deserialize<WebLobby>(text)!.Slots.Single(s => s.FactionId == seat.FactionId).Name, Is.EqualTo("Browser Born"));
            Assert.That(text, Does.Not.Contain(seat.Token));

            using var tab = await BrowserTab.Open(_port, $"http://localhost:{_port}");
            Assert.That((await tab.Connect(seat.FactionId, "not it")).GetProperty("Success").GetBoolean(), Is.False);
            using var mine = await BrowserTab.Open(_port, $"http://localhost:{_port}");
            Assert.That((await mine.Connect(seat.FactionId, seat.Token)).GetProperty("Success").GetBoolean(), Is.True);
            await mine.Send("subscribe");
            var system = (await mine.Event("SystemRevealed")).GetProperty("System");
            Assert.That(system.GetProperty("Name").GetString(), Is.Not.EqualTo("Sol"));
            Assert.That(system.ToString(), Does.Contain("ColonyView"));

            var handoff = AdminChannelClient.ReadHandoff(_adminFile)!;
            using var admin = await AdminChannelClient.ConnectAsync(handoff.Port, handoff.Token);
            var second = await admin.AddNewcomerAsync("Console Born");
            Assert.That(second!.Success, Is.True, second.Reason);
            Assert.That((await admin.AddNewcomerAsync("Console Born"))!.Reason, Does.Contain("taken"));
        }

        [Test]
        public async Task TheConsole_SeesTheRunningBrowserUI_AndTheServersOutput()
        {
            var handoff = AdminChannelClient.ReadHandoff(_adminFile)!;
            using var admin = await AdminChannelClient.ConnectAsync(handoff.Port, handoff.Token);
            var web = (await admin.GetWebStatusAsync())!;
            Assert.That((web.State, web.BoundPort, web.Settings.Bind, web.Settings.LocalJoin, web.Settings.Newcomers),
                Is.EqualTo((AdminWebState.Running, (int?)_port, "127.0.0.1", true, true)));
            Assert.That(web.Log.Select(l => l.Text), Has.Some.StartsWith($"browser UI: http://localhost:{_port}/"));
            Assert.That(web.Log.Select(l => l.Text), Has.Some.StartsWith("admin channel on 127.0.0.1:"));
            Assert.That(web.Log.Select(l => l.Text), Has.None.Contains(handoff.Token));
        }

        [TestCase("--no-chunks", "--chunk-days", "5", "--scenario", "x")]
        [TestCase("--web-newcomers", "--scenario", "x")]
        [TestCase("--newcomer-jumps", "5", "--scenario", "x")]
        [TestCase("--web-local-join", "--scenario", "x")]
        [TestCase("--web-port", "0", "--web-local-join", "--web-bind", "0.0.0.0", "--scenario", "x")]
        [TestCase("--web-port", "0", "--web-bind", "everywhere", "--scenario", "x")]
        public void Unsafe_or_senseless_browser_options_stop_the_server_from_starting(params string[] args)
            => Assert.That(Pulsar4X.Server.Host.Program.Main(args), Is.EqualTo(2));
    }
}
