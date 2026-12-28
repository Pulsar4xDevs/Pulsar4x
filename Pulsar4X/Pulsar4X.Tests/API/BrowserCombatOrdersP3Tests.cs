using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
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
    /// The browser's tactical combat windows (combat-tactical.js): the fire-control summary and timeline read what reaches the
    /// page through <c>BrowserView</c>, quick fleet orders are planned by <see cref="CombatAndStandingOrdersView"/> and given
    /// over the socket, and the ground unit breakdown reads the <c>groundForces</c> answer.
    /// </summary>
    [TestFixture]
    public class BrowserCombatOrdersP3Tests : MultiplayerTestBase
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

        private static GameEventEnvelope? Trim(GameEventEnvelope e)
            => (GameEventEnvelope?)typeof(WebGameHost).Assembly.GetType("Pulsar4X.Server.Web.BrowserView")!
                .GetMethod("Trim", BindingFlags.Public | BindingFlags.Static, new[] { typeof(GameEventEnvelope) })!.Invoke(null, new object[] { e });

        private Task<HttpResponseMessage> PostPlan(object request)
            => _http.PostAsync("/api/quick-orders/plan", new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json"));

        [TestCase("/js/modules/combat-tactical.js", "text/javascript")]
        [TestCase("/css/combat-tactical.css", "text/css")]
        public async Task Serves_the_script_and_stylesheet_without_inline_html_or_styles(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("innerHTML").And.Not.Contain("style="));
        }

        [Test]
        public async Task The_page_links_the_stylesheet_and_installs_the_module()
        {
            Assert.That(await _http.GetStringAsync("/"), Does.Contain("/css/combat-tactical.css"));
            Assert.That(await _http.GetStringAsync("/js/app.js"), Does.Contain("./modules/combat-tactical.js").And.Contain("combatTactical.install("));
        }

        [Test]
        public void The_fire_control_summary_gets_its_weapons_ammunition_ordnance_and_ground_targets()
        {
            var fc = new FireControlView(new[] { new FireControlSnapshot("fc1", "Main battery", 42, "Raider", true) { Locked = true, LockRange_m = 3e8 } })
            {
                Weapons = new[]
                {
                    new WeaponSnapshot("w1", "Railgun", "fc1", 3, 10, null, null, 0),
                    new WeaponSnapshot("w2", "Launcher", null, 1, 1, "m1", "Harpoon", 6),
                },
                Ordnance = new[] { new OrdnanceStoreItem("m1", "Harpoon", 6) },
                PointDefence = new PointDefenceSnapshot(default, default, default, 1, 2, 0),
                GroundTargets = new[] { new GroundTargetSnapshot(7, "Their colony", true, Array.Empty<InstallationTargetSnapshot>()) },
            };
            var log = new ShipLogView(Enumerable.Range(0, 30).Select(i => new ShipLogLine(new DateTime(2050, 1, 1).AddMinutes(i), ShipLogKind.Action, $"Missile launched {i}")).ToList());
            var e = new GameEventEnvelope(GameEventType.EntityChanged, "s", 1, Entity: new EntitySnapshot { Id = 1, Views = new IComponentView[] { fc, log } });

            var views = Trim(e)!.Entity!.Views;
            var got = views.OfType<FireControlView>().Single();
            Assert.That(got.FireControls.Single().LockRange_m, Is.EqualTo(3e8));
            Assert.That(got.Weapons.Select(w => (w.MagazineCurrent, w.MagazineSize)), Is.EqualTo(new[] { (3, 10), (1, 1) }));
            Assert.That(got.Weapons[1].OrdnanceStored, Is.EqualTo(6));
            Assert.That(got.Ordnance.Single().Stored, Is.EqualTo(6));
            Assert.That(got.PointDefence!.Mounts, Is.EqualTo(2));
            Assert.That(got.GroundTargets.Single().InStrikeRange, Is.True);
            // The timeline reads the newest lines of each ship's log.
            Assert.That(views.OfType<ShipLogView>().Single().Lines.Last().Text, Is.EqualTo("Missile launched 29"));
        }

        [Test]
        public async Task The_quick_order_list_names_every_template_and_its_target()
        {
            var list = await _http.GetFromJsonAsync<JsonElement>("/api/quick-orders");
            var ids = list.EnumerateArray().Select(t => t.GetProperty("Id").GetString()).ToList();
            Assert.That(ids, Is.SupersetOf(new[] { "survey-system", "patrol-orbit", "escort-fleet", "refuel-at-colony", "guard-colony" }));
            Assert.That(list.EnumerateArray().All(t => t.GetProperty("Target").GetString() is "none" or "optional-body" or "body" or "colony" or "ship"), Is.True);
        }

        [TestCase("survey-system", 5, -1, typeof(SurveySystemCommand))]
        [TestCase("patrol-orbit", 5, 9, typeof(MoveToBodyCommand))]
        [TestCase("escort-fleet", 5, 11, typeof(MoveToBodyCommand))]
        [TestCase("refuel-at-colony", 5, 9, typeof(RefuelAtCommand))]
        [TestCase("guard-colony", 5, 9, typeof(MoveToBodyCommand))]
        public void A_quick_order_is_the_game_commands_for_that_fleet(string template, int fleet, int target, Type first)
        {
            var plan = CombatAndStandingOrdersView.Plan(new QuickOrderRequest(template, fleet, target));
            Assert.That(plan.Refusal, Is.Empty);
            Assert.That(plan.Status, Is.Not.Empty);
            Assert.That(plan.Commands[0], Is.TypeOf(first));
            Assert.That(plan.Commands.All(c => c.TargetEntityId == fleet), Is.True);
        }

        [TestCase("no-such-order", 5, 9, "no quick order")]
        [TestCase("patrol-orbit", 0, 9, "fleet")]
        [TestCase("patrol-orbit", 5, -1, "needs a body")]
        [TestCase("refuel-at-colony", 5, -1, "needs a colony")]
        [TestCase("escort-fleet", 5, 5, "itself")]
        public void A_quick_order_without_what_it_needs_is_refused_with_why(string template, int fleet, int target, string why)
        {
            var plan = CombatAndStandingOrdersView.Plan(new QuickOrderRequest(template, fleet, target));
            Assert.That(plan.Commands, Is.Empty);
            Assert.That(plan.Refusal, Does.Contain(why));
        }

        [Test]
        public void A_quick_standing_order_replaces_its_namesake_keeps_the_players_own_and_is_cleared_alone()
        {
            var own = new StandingOrder("Mine", new[] { new StandingOrderCondition(StandingOrderTypes.FuelCondition, StandingOrderComparison.LessThan, 10) },
                new[] { StandingOrderTypes.Refuel });
            var old = new StandingOrder(CombatAndStandingOrdersView.RefuelWhenLow, Array.Empty<StandingOrderCondition>(), Array.Empty<string>());

            var set = (SetStandingOrdersCommand)CombatAndStandingOrdersView.Plan(new QuickOrderRequest("auto-refuel", 5, -1, new[] { own, old })).Commands.Single();
            Assert.That(set.Orders.Select(o => o.Name), Is.EqualTo(new[] { "Mine", CombatAndStandingOrdersView.RefuelWhenLow }));
            Assert.That(set.Orders[1].Actions, Is.EqualTo(new[] { StandingOrderTypes.MoveToNearestColony, StandingOrderTypes.Refuel }));

            var cleared = (SetStandingOrdersCommand)CombatAndStandingOrdersView.Plan(new QuickOrderRequest("clear-quick", 5, -1, set.Orders)).Commands.Single();
            Assert.That(cleared.Orders.Select(o => o.Name), Is.EqualTo(new[] { "Mine" }));
        }

        [Test]
        public async Task The_plan_endpoint_refuses_another_sites_page_and_a_body_that_is_not_json()
        {
            var foreign = new HttpRequestMessage(HttpMethod.Post, "/api/quick-orders/plan")
            {
                Content = new StringContent("{\"Template\":\"auto-refuel\",\"FleetId\":5}", Encoding.UTF8, "application/json"),
            };
            foreign.Headers.Add("Origin", "http://evil.example");
            Assert.That((await _http.SendAsync(foreign)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await _http.PostAsync("/api/quick-orders/plan", new StringContent("not json", Encoding.UTF8, "application/json"))).StatusCode,
                Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task A_planned_quick_order_is_given_over_the_socket_and_shows_on_the_fleet()
        {
            using var tab = await BrowserTab.Open(_web.Port);
            var connected = await tab.Connect(_human, _tokens.GetOrCreate(_human));
            Assert.That(connected.GetProperty("Success").GetBoolean(), Is.True, connected.ToString());
            await tab.Send("subscribe");
            var made = await tab.Ask("command", new Dictionary<string, object> { ["$type"] = "CreateFleetCommand", ["TargetEntityId"] = _human, ["SystemId"] = _game.Systems[0].ID });
            Assert.That(made.GetProperty("Accepted").GetBoolean(), Is.True, made.ToString());
            await tab.Send("time", new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(1)));
            var fleets = (await tab.Event("FleetsChanged", e => e.GetProperty("Fleets").GetArrayLength() > 0)).GetProperty("Fleets");
            int fleet = fleets[fleets.GetArrayLength() - 1].GetProperty("Id").GetInt32();

            var response = await PostPlan(new { Template = "auto-refuel", FleetId = fleet });
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var plan = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.That(plan.GetProperty("Refusal").GetString(), Is.Empty);
            foreach (var command in plan.GetProperty("Commands").EnumerateArray())
            {
                Assert.That(command.GetProperty("$type").GetString(), Is.EqualTo("SetStandingOrdersCommand"));
                var answer = await tab.Ask("command", command);
                Assert.That(answer.GetProperty("Accepted").GetBoolean(), Is.True, answer.ToString());
            }
            await tab.Send("time", new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromHours(1)));
            await tab.Event("FleetsChanged", e => e.GetProperty("Fleets").EnumerateArray().Any(f => f.GetProperty("Id").GetInt32() == fleet
                && f.GetProperty("StandingOrders").EnumerateArray().Any(s => s.GetProperty("Name").GetString() == CombatAndStandingOrdersView.RefuelWhenLow)));
        }

        [Test]
        public async Task The_ground_breakdown_reads_each_armys_units_and_the_fleets_support_readiness()
        {
            using var tab = await BrowserTab.Open(_web.Port);
            Assert.That((await tab.Connect(_human, _tokens.GetOrCreate(_human))).GetProperty("Success").GetBoolean(), Is.True);
            var forces = await tab.Ask("groundForces", new { });
            Assert.That(forces.GetProperty("Armies").ValueKind, Is.EqualTo(JsonValueKind.Array));
            Assert.That(forces.GetProperty("Fleets").ValueKind, Is.EqualTo(JsonValueKind.Array));
            Assert.That(forces.GetProperty("Battles").ValueKind, Is.EqualTo(JsonValueKind.Array));

            // What the breakdown reads of an army and a fleet, as the wire writes them.
            var army = JsonSerializer.SerializeToElement(new GroundArmyView(1, "First", 2, "Earth", 0, 0, -1, GroundPosture.Defend, "Holding",
                new[] { new GroundCountView("Rifle section", 3) }, 30, 120), WireJson.Options);
            Assert.That(army.GetProperty("Groups")[0].GetProperty("Count").GetInt32(), Is.EqualTo(3));
            Assert.That(army.GetProperty("Fit").GetInt32(), Is.EqualTo(30));
            Assert.That(army.GetProperty("Strength").GetInt32(), Is.EqualTo(120));
            var fleet = JsonSerializer.SerializeToElement(new GroundFleetView(4, "Home Fleet", "sol", 9, true) { HasMissiles = true }, WireJson.Options);
            Assert.That(fleet.GetProperty("SupportsBattleId").GetInt32(), Is.EqualTo(9));
            Assert.That(fleet.GetProperty("HasMissiles").GetBoolean(), Is.True);
        }
    }
}
