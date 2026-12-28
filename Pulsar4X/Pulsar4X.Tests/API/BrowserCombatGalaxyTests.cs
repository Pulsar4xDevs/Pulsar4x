using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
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
    /// The browser's defence, ground forces, diplomacy and galaxy-map windows: their files are served, what they read reaches the
    /// page through <c>BrowserView</c>, and their questions and orders work over the real bridge.
    /// </summary>
    [TestFixture]
    public class BrowserCombatGalaxyTests : MultiplayerTestBase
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
            _game.LocalHumanFactionId = _human;
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
            _web = new WebGameHost(_host, _server, _tokens, IPAddress.Loopback, 0, false, false);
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

        private async Task<(BrowserTab Tab, JsonElement Faction)> Join(int faction)
        {
            var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(faction, _tokens.GetOrCreate(faction));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            await tab.Send("subscribe");
            return (tab, await tab.Event("FactionChanged"));
        }

        private static GameEventEnvelope? Trim(GameEventEnvelope e)
            => (GameEventEnvelope?)typeof(WebGameHost).Assembly.GetType("Pulsar4X.Server.Web.BrowserView")!
                .GetMethod("Trim", BindingFlags.Public | BindingFlags.Static, new[] { typeof(GameEventEnvelope) })!.Invoke(null, new object[] { e });

        [TestCase("/js/modules/combat.js", "text/javascript")]
        [TestCase("/js/modules/ground.js", "text/javascript")]
        [TestCase("/js/modules/diplomacy.js", "text/javascript")]
        [TestCase("/js/modules/galaxy-map.js", "text/javascript")]
        [TestCase("/css/combat-galaxy.css", "text/css")]
        public async Task Serves_the_window_scripts_and_their_stylesheet(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            var text = await response.Content.ReadAsStringAsync();
            Assert.That(text, Does.Not.Contain("innerHTML").And.Not.Contain("style="));
        }

        [Test]
        public async Task The_page_links_the_stylesheet_and_has_the_window_hosts()
        {
            var page = await _http.GetStringAsync("/");
            Assert.That(page, Does.Contain("/css/combat-galaxy.css").And.Contain("id=\"b4-tools\"").And.Contain("id=\"b4-windows\""));
            Assert.That(await _http.GetStringAsync("/js/app.js"), Does.Contain("./modules/combat.js").And.Contain("./modules/galaxy-map.js"));
        }

        [Test]
        public void Fire_controls_ship_logs_and_contact_spectra_pass_to_the_browser()
        {
            var fc = new FireControlView(new[] { new FireControlSnapshot("fc1", "Fire control", 42, "Raider", true) })
            {
                Weapons = new[] { new WeaponSnapshot("w1", "Railgun", "fc1", 3, 10, null, null, 0) },
            };
            var log = new ShipLogView(new[] { new ShipLogLine(new DateTime(2050, 1, 2), ShipLogKind.Action, "Hit by a railgun") });
            var contact = new ContactView(ContactIdLevelView.Class, "Raider", 0.8, 12, 3, true, 0.1, 0.2)
            {
                Spectrum = new[] { new SpectrumTriangle(400, 500, 600, 1e-9) },
                BestSensor = new SensorV(300, 500, 700, 1e-12, 1e-10, "Eye"),
            };
            var e = new GameEventEnvelope(GameEventType.EntityChanged, "s", 1,
                Entity: new EntitySnapshot { Id = 1, Views = new IComponentView[] { fc, log, contact } });

            var views = Trim(e)!.Entity!.Views;
            Assert.That(views.OfType<FireControlView>().Single().FireControls.Single().TargetName, Is.EqualTo("Raider"));
            Assert.That(views.OfType<FireControlView>().Single().Weapons.Single().MagazineCurrent, Is.EqualTo(3));
            Assert.That(views.OfType<ShipLogView>().Single().Lines.Single().Text, Is.EqualTo("Hit by a railgun"));
            Assert.That(views.OfType<ContactView>().Single().Spectrum, Has.Count.EqualTo(1));
            Assert.That(views.OfType<ContactView>().Single().BestSensor!.Name, Is.EqualTo("Eye"));
        }

        [Test]
        public async Task The_faction_event_carries_the_event_halt_toggles_and_one_can_be_changed()
        {
            var (tab, faction) = await Join(_human);
            using var _ = tab;
            var halts = faction.GetProperty("Faction").GetProperty("EventHaltSettings");
            Assert.That(halts.ValueKind, Is.EqualTo(JsonValueKind.Object));
            var type = halts.EnumerateObject().First();

            var answer = await tab.Ask("command", new Dictionary<string, object>
            {
                ["$type"] = "SetEventHaltCommand", ["TargetEntityId"] = _human, ["EventType"] = type.Name, ["Halt"] = !type.Value.GetBoolean(),
            });
            Assert.That(answer.GetProperty("Accepted").GetBoolean(), Is.True, answer.ToString());
        }

        [Test]
        public async Task A_stance_change_is_accepted_for_our_faction_and_refused_for_another()
        {
            var (human, _) = await Join(_human);
            var (grey, _) = await Join(_grey);
            using var h1 = human;
            using var g1 = grey;

            var accepted = await human.Ask("command", new Dictionary<string, object>
            {
                ["$type"] = "SetFactionStanceCommand", ["TargetEntityId"] = _human, ["OtherFactionId"] = _grey, ["Stance"] = "Allied",
            });
            Assert.That(accepted.GetProperty("Accepted").GetBoolean(), Is.True, accepted.ToString());
            await human.Send("time", new TimeControlRequest(TimeControlAction.StepOnce));
            await human.Event("StancesChanged", e => e.GetProperty("Stances").EnumerateArray()
                .Any(s => s.GetProperty("FactionId").GetInt32() == _grey && s.GetProperty("Stance").GetString() == "Allied"));

            var refused = await grey.Ask("command", new Dictionary<string, object>
            {
                ["$type"] = "SetFactionStanceCommand", ["TargetEntityId"] = _human, ["OtherFactionId"] = _grey, ["Stance"] = "Hostile",
            });
            Assert.That(refused.GetProperty("Accepted").GetBoolean(), Is.False);
        }

        [Test]
        public async Task Ground_forces_and_a_clash_are_answered_over_the_socket()
        {
            var (tab, _) = await Join(_human);
            using var _t = tab;
            var forces = await tab.Ask("groundForces", new { });
            Assert.That(forces.GetProperty("Armies").ValueKind, Is.EqualTo(JsonValueKind.Array));
            Assert.That(forces.GetProperty("Sites").EnumerateArray().Any(s => s.GetProperty("ColonyId").GetInt32() == _colony.Id && s.GetProperty("Yours").GetBoolean()),
                Is.True, "our colony is a site to raise an army at");

            var clash = await tab.Ask("groundClash", new { BattleId = 12345, Clash = 0 });
            Assert.That(clash.GetProperty("Reason").GetString(), Is.Not.Empty, "no such battle: the answer says why");
        }

        [Test]
        public async Task An_army_order_for_an_unknown_army_is_refused_not_dropped()
        {
            var (tab, _) = await Join(_human);
            using var _t = tab;
            var answer = await tab.Ask("command", new Dictionary<string, object> { ["$type"] = "SetArmyPostureCommand", ["TargetEntityId"] = 987654, ["Posture"] = "Defend" });
            Assert.That(answer.GetProperty("Accepted").GetBoolean(), Is.False);
        }
    }
}
