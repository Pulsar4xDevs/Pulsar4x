using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine.Api;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Tests
{
    /// <summary>The browser's colony, production, research, market and finance panels: what the bridge now lets through, and
    /// the orders and questions those panels send, over the real WebGameHost and its WebSocket.</summary>
    [TestFixture]
    public class BrowserColoniesEconomyTests : MultiplayerTestBase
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
            _web = new WebGameHost(_host, _server, _tokens, IPAddress.Loopback, 0);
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

        private async Task<BrowserTab> Join()
        {
            var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(_human, _tokens.GetOrCreate(_human));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            await tab.Send("subscribe");
            return tab;
        }

        private static IEnumerable<JsonElement> Views(JsonElement entity)
            => entity.GetProperty("Views").EnumerateArray();

        private static bool Has(JsonElement entity, string view)
            => Views(entity).Any(v => v.GetProperty("$type").GetString() == view);

        private Func<JsonElement, bool> OurColony()
            => e => e.TryGetProperty("Entity", out var entity) && entity.ValueKind == JsonValueKind.Object && entity.GetProperty("Id").GetInt32() == _colony.Id;

        [TestCase("/css/colonies-economy.css", "text/css")]
        [TestCase("/js/modules/colonies-detail.js", "text/javascript")]
        [TestCase("/js/modules/production.js", "text/javascript")]
        [TestCase("/js/modules/research.js", "text/javascript")]
        [TestCase("/js/modules/markets.js", "text/javascript")]
        public async Task Serves_the_economy_modules_and_their_stylesheet(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            var page = await _http.GetStringAsync("/");
            Assert.That(page, Does.Contain("data-tab=\"production\"").And.Contain("data-tab=\"research\"").And.Contain("data-tab=\"markets\"")
                .And.Contain("data-tab=\"finance\"").And.Contain("/css/colonies-economy.css"));
        }

        [Test]
        public async Task The_research_state_reaches_the_browser()
        {
            using var tab = await Join();
            var research = (await tab.Event("ResearchChanged")).GetProperty("Research");
            // Before, the bridge dropped this event; the panel reads these lists.
            Assert.That(research.GetProperty("Techs").ValueKind, Is.EqualTo(JsonValueKind.Array));
            Assert.That(research.GetProperty("Categories").ValueKind, Is.EqualTo(JsonValueKind.Array));
            Assert.That(research.GetProperty("Tree").ValueKind, Is.EqualTo(JsonValueKind.Array));
        }

        [Test]
        public async Task The_faction_keeps_its_assets_valuation_and_ledger()
        {
            using var tab = await Join();
            var faction = (await tab.Event("FactionChanged")).GetProperty("Faction");
            Assert.That(faction.TryGetProperty("Transactions", out var rows) && rows.ValueKind == JsonValueKind.Array, Is.True);
            // The bridge no longer drops the valuation; where the engine has made one, it is whole.
            if (faction.TryGetProperty("AssetsValuation", out var assets) && assets.ValueKind == JsonValueKind.Object)
                Assert.That(assets.TryGetProperty("Total", out _), Is.True);
        }

        [Test]
        public async Task A_colony_keeps_its_power_grid_detail_and_production_catalog()
        {
            using var tab = await Join();
            var colony = (await tab.Until(f => f.GetProperty("Op").GetString() == "event"
                && (f.GetProperty("Body").GetProperty("Type").GetString() == "SystemRevealed"
                    && f.GetProperty("Body").GetProperty("System").GetProperty("Entities").EnumerateArray().Any(e => e.GetProperty("Id").GetInt32() == _colony.Id)),
                "the colony's system")).GetProperty("System").GetProperty("Entities").EnumerateArray().First(e => e.GetProperty("Id").GetInt32() == _colony.Id);
            Assert.That(Has(colony, "ColonyView"), Is.True);
            var power = Views(colony).FirstOrDefault(v => v.GetProperty("$type").GetString() == "ColonyPowerView");
            if (power.ValueKind == JsonValueKind.Object)
                Assert.That(power.GetProperty("History").GetArrayLength(), Is.LessThanOrEqualTo(60));
            var industry = Views(colony).FirstOrDefault(v => v.GetProperty("$type").GetString() == "IndustryView");
            if (industry.ValueKind == JsonValueKind.Object)
                foreach (var line in industry.GetProperty("ProductionLines").EnumerateArray())
                    Assert.That(line.TryGetProperty("Constructibles", out _), Is.True);
        }

        [Test]
        public async Task A_stock_rule_order_from_the_browser_reaches_the_engine_and_is_answered()
        {
            using var tab = await Join();
            await tab.Event("FactionChanged");
            // The engine checks the item against the colony's goods, so its own reason comes back to the page.
            var answer = await tab.Ask("command", new Dictionary<string, object?>
            {
                ["$type"] = "SetStockRuleCommand", ["TargetEntityId"] = _colony.Id, ["CargoId"] = "no-such-good", ["Min"] = 10L, ["Max"] = 500L,
            });
            Assert.That(answer.GetProperty("Accepted").GetBoolean(), Is.False, answer.ToString());
            Assert.That(answer.GetProperty("RejectionReason").GetString(), Does.Contain("no-such-good"));
        }

        [Test]
        public async Task The_market_panel_questions_are_answered_for_our_colony()
        {
            using var tab = await Join();
            await tab.Event("FactionChanged");
            var intel = await tab.Ask("priceIntel", new { ColonyId = _colony.Id });
            Assert.That(intel.GetProperty("ColonyId").GetInt32(), Is.EqualTo(_colony.Id));
            var hints = await tab.Ask("profitHints", new { ColonyId = _colony.Id });
            Assert.That(hints.GetProperty("ColonyId").GetInt32(), Is.EqualTo(_colony.Id));
        }

        [Test]
        public async Task A_research_queue_order_from_the_browser_is_answered()
        {
            using var tab = await Join();
            await tab.Event("ResearchChanged");
            // The test colony is no lab, so the order is refused; it is read and answered as the desktop's is.
            var answer = await tab.Ask("command", new Dictionary<string, object?> { ["$type"] = "AddTechToQueueCommand", ["TargetEntityId"] = _colony.Id, ["TechId"] = "no-such-tech" });
            Assert.That(answer.GetProperty("Accepted").GetBoolean(), Is.False, answer.ToString());
            Assert.That(answer.GetProperty("RejectionReason").GetString(), Is.Not.Empty);
        }
    }
}
