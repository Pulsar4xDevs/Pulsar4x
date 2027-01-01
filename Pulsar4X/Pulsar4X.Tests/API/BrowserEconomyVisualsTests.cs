using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api.Net;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine.Api;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Tests
{
    /// <summary>The browser's tech tree graph, colony layout and migration card, cashflow Sankey and market extras: the files are
    /// served, and the data they draw from reaches the browser over the real WebGameHost and its WebSocket.</summary>
    [TestFixture]
    public class BrowserEconomyVisualsTests : MultiplayerTestBase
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
            // A passenger ledger, as the migration book gives a colony once people move; the Migration card reads it.
            if (!_colony.HasDataBlob<ColonyMigrationDB>()) _colony.SetDataBlob(new ColonyMigrationDB());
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

        private static JsonElement View(JsonElement entity, string type)
            => entity.GetProperty("Views").EnumerateArray().FirstOrDefault(v => v.GetProperty("$type").GetString() == type);

        private async Task<JsonElement> OurColony(BrowserTab tab)
            => (await tab.Until(f => f.GetProperty("Op").GetString() == "event"
                && f.GetProperty("Body").GetProperty("Type").GetString() == "SystemRevealed"
                && f.GetProperty("Body").GetProperty("System").GetProperty("Entities").EnumerateArray().Any(e => e.GetProperty("Id").GetInt32() == _colony.Id),
                "the colony's system")).GetProperty("System").GetProperty("Entities").EnumerateArray().First(e => e.GetProperty("Id").GetInt32() == _colony.Id);

        [TestCase("/css/economy-visuals.css", "text/css")]
        [TestCase("/js/modules/tech-graph.js", "text/javascript")]
        [TestCase("/js/modules/colony-layout.js", "text/javascript")]
        [TestCase("/js/modules/economy-visuals.js", "text/javascript")]
        public async Task Serves_the_visual_modules_and_their_stylesheet(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            Assert.That(await _http.GetStringAsync("/"), Does.Contain("/css/economy-visuals.css"));
        }

        [Test]
        public async Task The_panels_load_the_visual_modules_and_use_no_inline_style()
        {
            Assert.That(await _http.GetStringAsync("/js/modules/research.js"), Does.Contain("./tech-graph.js"));
            Assert.That(await _http.GetStringAsync("/js/modules/colonies-detail.js"), Does.Contain("./colony-layout.js"));
            Assert.That(await _http.GetStringAsync("/js/modules/markets.js"), Does.Contain("./economy-visuals.js"));
            foreach (var path in new[] { "/js/modules/tech-graph.js", "/js/modules/colony-layout.js", "/js/modules/economy-visuals.js" })
            {
                string js = await _http.GetStringAsync(path);
                // The page's policy allows no inline style and no HTML from strings.
                Assert.That(js, Does.Not.Contain("innerHTML").And.Not.Contain("style:").And.Not.Contain("'style'").And.Not.Contain(".style."), path);
            }
        }

        [Test]
        public async Task The_tech_tree_carries_its_prerequisite_edges_and_categories()
        {
            using var tab = await Join();
            var research = (await tab.Event("ResearchChanged")).GetProperty("Research");
            var tree = research.GetProperty("Tree").EnumerateArray().ToList();
            Assert.That(tree, Is.Not.Empty, "the graph needs the tree");
            var categories = research.GetProperty("Categories").EnumerateArray().Select(c => c.GetProperty("Id").GetString()).ToHashSet();
            var ids = tree.Select(e => e.GetProperty("Id").GetString()).ToHashSet();
            int edges = 0;
            foreach (var entry in tree)
            {
                // Each node has what the graph draws: a name, a level, and a category the chips can switch.
                Assert.That(entry.GetProperty("Name").GetString(), Is.Not.Empty);
                Assert.That(entry.GetProperty("MaxLevel").GetInt32(), Is.GreaterThanOrEqualTo(entry.GetProperty("Level").GetInt32()));
                Assert.That(entry.TryGetProperty("Locked", out _), Is.True);
                Assert.That(categories, Does.Contain(entry.GetProperty("CategoryId").GetString()), entry.GetProperty("Name").GetString());
                foreach (var opens in entry.GetProperty("Opens").EnumerateArray())
                    if (ids.Contains(opens.GetProperty("Id").GetString())) { edges++; Assert.That(opens.GetProperty("Level").GetInt32(), Is.GreaterThan(0)); }
            }
            Assert.That(edges, Is.GreaterThan(0), "some tech opens another, so the graph has prerequisite edges");
        }

        [Test]
        public async Task A_colony_carries_its_layout_and_passenger_ledger()
        {
            using var tab = await Join();
            var colony = await OurColony(tab);
            var layout = View(colony, "ColonyLayoutView");
            Assert.That(layout.ValueKind, Is.EqualTo(JsonValueKind.Object), "the bridge passes the colony layout");
            Assert.That(layout.TryGetProperty("Side", out var side) && side.ValueKind == JsonValueKind.Object, Is.False, "the side cut is not sent");
            var groups = View(colony, "InstallationsView");
            int installations = groups.ValueKind == JsonValueKind.Object ? groups.GetProperty("Installations").GetArrayLength() : 0;
            var lots = layout.GetProperty("Lots").EnumerateArray().ToList();
            // One lot per installation design (the test colony may have none; then the strip is empty).
            Assert.That(lots.Count, Is.LessThanOrEqualTo(installations));
            if (lots.Count > 0) Assert.That(layout.GetProperty("LengthM").GetDouble(), Is.GreaterThan(0));
            foreach (var lot in lots)
            {
                Assert.That(lot.GetProperty("Name").GetString(), Is.Not.Empty);
                Assert.That(lot.GetProperty("OperationalCount").GetInt32(), Is.LessThanOrEqualTo(lot.GetProperty("Count").GetInt32()));
                Assert.That(lot.GetProperty("LengthM").GetDouble(), Is.GreaterThan(0));
                Assert.That(lot.GetProperty("Cells").ValueKind, Is.EqualTo(JsonValueKind.Array));
            }
            var migration = View(colony, "MigrationView");
            Assert.That(migration.ValueKind, Is.EqualTo(JsonValueKind.Object), "the bridge passes the passenger ledger");
            foreach (var name in new[] { "Waiting", "Accepting", "OpenJobs", "Pull", "Status", "Routes" })
                Assert.That(migration.TryGetProperty(name, out _), Is.True, name);
            Assert.That(View(colony, "WorkforceView").TryGetProperty("Required", out _), Is.True, "the workforce balance");
        }

        [Test]
        public async Task The_ledger_and_books_carry_what_the_sankey_and_market_extras_read()
        {
            using var tab = await Join();
            var faction = (await tab.Event("FactionChanged")).GetProperty("Faction");
            foreach (var row in faction.GetProperty("Transactions").EnumerateArray())
            {
                Assert.That(row.GetProperty("Category").GetString(), Is.Not.Null);
                Assert.That(row.GetProperty("Amount").ValueKind, Is.EqualTo(JsonValueKind.Number));
            }
            var colony = await OurColony(tab);
            var market = View(colony, "MarketView");
            if (market.ValueKind == JsonValueKind.Object)
                foreach (var good in market.GetProperty("Goods").EnumerateArray())
                    foreach (var name in new[] { "CargoId", "Name", "Stock", "BuyQuantity", "Bid", "SellQuantity", "Ask" })
                        Assert.That(good.TryGetProperty(name, out _), Is.True, name);
            var storage = View(colony, "CargoStorageView");
            if (storage.ValueKind == JsonValueKind.Object)
                foreach (var store in storage.GetProperty("Stores").EnumerateArray())
                    Assert.That(store.TryGetProperty("MaxVolume", out _) && store.TryGetProperty("FreeVolume", out _), Is.True, "the shipping overview's hold space");
        }
    }
}
