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
        [TestCase("/js/modules/ground-movers-3d.js", "text/javascript")]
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
        public void Launch_pads_waiting_hulls_and_the_true_rate_of_a_line_pass_to_the_browser()
        {
            var item = new ConstructibleItemView("d", "Tug", 1000, 1, false) { LinePointsPerDay = 100, Efficiency = 0.6, EfficiencyParts = new[] { new EfficiencyPart("Power", 0.6) } };
            var industry = new IndustryView(new[] { new ProductionLineView("l", "Yard", 0) { Constructibles = new[] { item }, IsShipyard = true, Hulls = new[] { new YardHullView("d", "Tug", "Tug 1", 50_000, "") } } })
            {
                Pads = new[] { new LaunchPadStateView(100_000, true) { Id = "p1", LaunchFuelId = "rp-1", LaunchFuel = "RP-1", NextLaunch = new DateTime(2050, 1, 2), NextShipName = "Tug 1" } },
                SpaceportFuel = new SpaceportFuelView("rp-1", "RP-1", new[] { new SpaceportFuelOption("rp-1", "RP-1", 3000, 20) }),
            };
            var seen = Trim(new GameEventEnvelope(GameEventType.EntityChanged, "s", 1, Entity: new EntitySnapshot { Id = 1, Views = new IComponentView[] { industry } }))!.Entity!.Views.OfType<IndustryView>().Single();
            Assert.That(seen.Pads.Single().NextShipName, Is.EqualTo("Tug 1"));
            Assert.That(seen.SpaceportFuel!.Options.Single().FuelId, Is.EqualTo("rp-1"));
            Assert.That(seen.ProductionLines.Single().Hulls.Single().Name, Is.EqualTo("Tug 1"));
            var built = seen.ProductionLines.Single().Constructibles.Single();
            Assert.That((built.LinePointsPerDay, built.Efficiency, built.EfficiencyParts.Count), Is.EqualTo((100, 0.6, 1)));
        }

        [Test]
        public async Task A_march_that_nobody_can_make_is_refused_in_words()
        {
            var (tab, _) = await Join(_human);
            using var h1 = tab;
            var march = await tab.Ask("previewMarch", new { ArmyId = 987654, ColonyId = 1 });
            Assert.That(march.GetProperty("Refusal").GetString(), Is.Not.Empty);
        }

        /// <summary>The page has the words of the desktop's army card in a script of its own: the two must say the same.</summary>
        [Test]
        public async Task The_page_says_of_a_march_what_the_desktop_says()
        {
            var day = new DateTime(2050, 1, 1);
            var plain = new GroundMarchForecast { Goal = "Camp", GoalIsYours = true, AsOf = day, Leaves = day, Arrives = day.AddDays(3), Km = 1234.4, RangeKm = 2000, RangeLeftKm = 765.6, TankShare = 1, RefilledAt = "Home" };
            var dry = plain with { DryAfterKm = 311, RangeKm = 311, RangeLeftKm = null, CrawlKm = 923.4, Crawl = TimeSpan.FromDays(20), Delay = TimeSpan.FromDays(18.25), Arrives = day.AddDays(21), GoalIsYours = false };
            var marches = new[]
            {
                new GroundMarchForecast { There = true, Goal = "Camp" }, new GroundMarchForecast { Refusal = "No way leads there.", Blocked = "the sea is in the way" }, new GroundMarchForecast { Refusal = "It fights." },
                plain, plain with { RangeKm = null, RangeLeftKm = null }, plain with { Arrives = day.AddMinutes(30) }, plain with { Arrives = day.AddMinutes(70) }, plain with { Leaves = day.AddDays(1) },
                plain with { SeaKm = 80, Flotilla = "2nd Flotilla" }, plain with { SeaKm = 80, Km = 0.2, Flotilla = "2nd Flotilla" },
                plain with { SuppliesEnd = day.AddDays(1), FoodEnds = day.AddDays(2) }, plain with { SuppliesEnd = day, FoodEnds = day.AddMinutes(10) },
                dry, dry with { DryAfterKm = 0 }, dry with { CrawlKm = 100 }, dry with { Delay = TimeSpan.FromMinutes(20) }, dry with { FoodEnds = day.AddDays(4) },
            };
            string dir = System.IO.Path.GetDirectoryName(Here())!;
            var psi = new System.Diagnostics.ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(System.IO.Path.Combine(dir, "BrowserMarchText.mjs"));
            psi.ArgumentList.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, "..", "..", "Pulsar4X.Server.Web", "wwwroot", "js", "modules")));
            using var process = System.Diagnostics.Process.Start(psi)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(marches, WireJson.Options));
            process.StandardInput.Close();
            Assert.That(process.WaitForExit(30_000), Is.True);
            Assert.That(process.ExitCode, Is.Zero, await error);
            using var said = JsonDocument.Parse(await output);
            for (int i = 0; i < marches.Length; i++)
            {
                var (_, line, more) = Pulsar4X.Client.MarchForecasts.Text(marches[i]);
                Assert.That((said.RootElement[i].GetProperty("line").GetString(), said.RootElement[i].GetProperty("more").GetString()), Is.EqualTo((line, more)), marches[i].ToString());
            }

            static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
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
