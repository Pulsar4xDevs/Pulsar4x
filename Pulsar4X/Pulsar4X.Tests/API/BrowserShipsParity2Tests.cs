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
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Salvage;
using Pulsar4X.Server.Web;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// The browser's second ships pass: the heat and powered-part figures of a ship reach the page, wrecks, crates and lifeboats pass
    /// <c>BrowserView</c>, the cargo trip, tow and salvage orders the page sends reach the engine, and the astrogation window's files
    /// are served and linked.
    /// </summary>
    [TestFixture]
    public class BrowserShipsParity2Tests : MultiplayerTestBase
    {
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private WebGameHost _web = null!;
        private Entity _ship = null!;
        private int _designs;

        [SetUp]
        public void SetUpHost()
        {
            _ship = BuildShip();
            _tokens = new FactionTokenStore(null);
            _tokens.GetOrCreate(_human);
            _tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
            _web = new WebGameHost(_host, _server, _tokens, IPAddress.Loopback, 0);
            _web.Start();
        }

        [TearDown]
        public void TearDownHost()
        {
            _host.Dispose();
            _web.Dispose();
        }

        private FactionInfoDB Info => _game.Factions[_human].TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

        private ComponentDesign Design(string templateId)
        {
            Info.Data.Unlock(templateId);
            var blueprint = new ComponentDesignBlueprint { UniqueID = templateId + "-web2-" + (++_designs), Name = templateId, TemplateId = templateId };
            ComponentDesigner.StartResearched = true;
            try { return ComponentDesignFromJson.Create(_game.Factions[_human], Info.Data, blueprint); }
            finally { ComponentDesigner.StartResearched = false; }
        }

        /// <summary>A hull with a reactor, a bridge and a sensor (a powered load) at the colony's planet.</summary>
        private Entity BuildShip()
        {
            Info.Data.Unlock("plastic-armor");
            var components = new List<(ComponentDesign, int)> { (Design("steam-turbine-reactor"), 1), (Design("ship-command"), 1), (Design("passive-sensor"), 1) };
            var design = new ShipDesign(Info, "Web Parity Class", components, (Info.Data.Armor["plastic-armor"], 0f));
            design.Initialise(Info);
            return ShipFactory.CreateShip(design, _game.Factions[_human], _planet, "Parity");
        }

        private async Task<BrowserTab> Join(int faction)
        {
            var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(faction, _tokens.GetOrCreate(faction));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            await tab.Send("subscribe");
            await tab.Event("FactionChanged");
            await tab.Ask("lobby", new { });
            return tab;
        }

        private static Dictionary<string, JsonElement> Views(BrowserTab tab, int id)
        {
            JsonElement? last = null;
            foreach (var frame in tab.Raw.Select(r => JsonDocument.Parse(r).RootElement).Where(f => f.GetProperty("Op").GetString() == "event"))
            {
                var body = frame.GetProperty("Body");
                if (body.TryGetProperty("System", out var system) && system.ValueKind == JsonValueKind.Object)
                    foreach (var e in system.GetProperty("Entities").EnumerateArray()) if (e.GetProperty("Id").GetInt32() == id) last = e;
                if (body.TryGetProperty("Entity", out var entity) && entity.ValueKind == JsonValueKind.Object && entity.GetProperty("Id").GetInt32() == id) last = entity;
            }
            Assert.That(last, Is.Not.Null, "the page never received the ship");
            return last!.Value.GetProperty("Views").EnumerateArray().ToDictionary(v => v.GetProperty("$type").GetString()!, v => v);
        }

        private static Task<JsonElement> Command(BrowserTab tab, string type, Dictionary<string, object?> fields)
        {
            fields["$type"] = type;
            return tab.Ask("command", fields);
        }

        private static GameEventEnvelope? Trim(GameEventEnvelope e)
            => (GameEventEnvelope?)typeof(WebGameHost).Assembly.GetType("Pulsar4X.Server.Web.BrowserView")!
                .GetMethod("Trim", BindingFlags.Public | BindingFlags.Static, new[] { typeof(GameEventEnvelope) })!.Invoke(null, new object[] { e });

        [TestCase("/js/modules/ships-extra.js", "text/javascript")]
        [TestCase("/js/modules/astrogation.js", "text/javascript")]
        [TestCase("/css/astrogation.css", "text/css")]
        public async Task Serves_the_new_scripts_and_stylesheet_without_inline_markup(string path, string type)
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{_web.Port}") };
            var response = await http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("innerHTML").And.Not.Contain("style="));
        }

        [Test]
        public async Task The_page_links_the_stylesheet_and_the_panels_load_the_new_modules()
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{_web.Port}") };
            Assert.That(await http.GetStringAsync("/"), Does.Contain("/css/astrogation.css"));
            Assert.That(await http.GetStringAsync("/js/app.js"), Does.Contain("./modules/astrogation.js"));
            Assert.That(await http.GetStringAsync("/js/modules/ships-detail.js"), Does.Contain("ships-extra.js").And.Contain("thermalSection").And.Contain("wreckSection"));
            Assert.That(await http.GetStringAsync("/js/modules/fleets-manage.js"), Does.Contain("cargoTrips"));
        }

        [Test]
        public async Task The_ship_reaches_the_page_with_its_heat_and_powered_parts()
        {
            using var human = await Join(_human);
            var views = Views(human, _ship.Id);

            Assert.That(views["ShipView"].TryGetProperty("ReentryHeat", out var heat), Is.True, "the aerobraking heat the heat section shows");
            Assert.That(heat.GetDouble(), Is.EqualTo(0), "a ship in orbit is not in the air");
            var power = views["ShipPowerView"];
            Assert.That(power.GetProperty("Generation_kW").GetDouble(), Is.GreaterThan(0), "the reactor's output, used and idle");
            Assert.That(power.GetProperty("LoadGroups").EnumerateArray().SelectMany(g => g.GetProperty("Loads").EnumerateArray()).Count(), Is.GreaterThan(0), "the powered parts list");
            Assert.That(power.GetProperty("PriorityOrder").GetArrayLength(), Is.GreaterThan(0), "where each group stands in the power order");
        }

        [Test]
        public void Wrecks_crates_and_lifeboats_pass_to_the_browser()
        {
            var wreck = new WreckView("Ajax", "Raptor", 1, new DateTime(2050, 1, 2), 1000, 0.7, 3, 2, 50, 4, 0.2, false);
            var crate = new CrateView(120, new DateTime(2050, 3, 1));
            var boat = new LifeboatView(12, 1, "Ajax", new DateTime(2050, 1, 2));
            var e = new GameEventEnvelope(GameEventType.EntityChanged, "s", 1,
                Entity: new EntitySnapshot { Id = 9, Views = new IComponentView[] { new NameView("Wreck of Ajax"), wreck, crate, boat } });

            var views = Trim(e)!.Entity!.Views;

            Assert.That(views.OfType<WreckView>().Single(), Is.EqualTo(wreck));
            Assert.That(views.OfType<WreckView>().Single().HullClaimable, Is.True);
            Assert.That(views.OfType<CrateView>().Single(), Is.EqualTo(crate));
            Assert.That(views.OfType<LifeboatView>().Single(), Is.EqualTo(boat));
        }

        [Test]
        public async Task Salvage_and_tow_orders_reach_the_engine_and_say_why_they_are_refused()
        {
            using var human = await Join(_human);

            var salvage = await Command(human, "SalvageCommand", new() { ["TargetEntityId"] = _ship.Id, ["Action"] = "Salvage", ["ObjectId"] = _planet.Id });
            Assert.That(salvage.GetProperty("Accepted").GetBoolean(), Is.False, salvage.ToString());
            Assert.That(salvage.ToString(), Does.Contain(SalvageOps.NotAWreck), "the engine's own reason, so the command was read");

            var tow = await Command(human, "TowShipCommand", new() { ["TargetEntityId"] = _ship.Id, ["ObjectId"] = _planet.Id });
            Assert.That(tow.GetProperty("Accepted").GetBoolean(), Is.False, "a planet cannot be taken in tow");
        }

        [Test]
        public async Task Cargo_trip_orders_reach_the_engine_and_another_faction_cannot_give_them()
        {
            using var human = await Join(_human);
            using var grey = await Join(_grey);
            var items = new[] { new Dictionary<string, object?> { ["CargoItemId"] = 1, ["Units"] = 1 } };

            foreach (var type in new[] { "LoadGoodsCommand", "UnloadGoodsCommand" })
            {
                var answer = await Command(human, type, new() { ["TargetEntityId"] = _ship.Id, ["ColonyId"] = _colony.Id, ["Items"] = items });
                Assert.That(answer.TryGetProperty("Accepted", out _), Is.True, $"{type} is answered: {answer}");
            }
            var trip = await Command(human, "QueueMoveGoodsCommand", new() { ["TargetEntityId"] = _ship.Id, ["SourceId"] = _colony.Id, ["DestId"] = _colony.Id, ["Items"] = items });
            Assert.That(trip.TryGetProperty("Accepted", out _), Is.True, trip.ToString());

            var theirs = await Command(grey, "QueueMoveGoodsCommand", new() { ["TargetEntityId"] = _ship.Id, ["SourceId"] = _colony.Id, ["DestId"] = _colony.Id, ["Items"] = items });
            Assert.That(theirs.GetProperty("Accepted").GetBoolean(), Is.False, "not their ship");
        }
    }
}
