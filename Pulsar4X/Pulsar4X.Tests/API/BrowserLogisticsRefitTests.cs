using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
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
    /// <summary>The browser's Logistics & Refit window: the depletion forecast, the faction balance sheet, the planned freight
    /// routes and the shipyard refit estimate (LogisticsAndRefitView), as sums and over the real WebGameHost's endpoints.</summary>
    [TestFixture]
    public class BrowserLogisticsRefitTests : MultiplayerTestBase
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

        private async Task<T> Post<T>(string path, object body)
        {
            var response = await _http.PostAsync(path, new StringContent(JsonSerializer.Serialize(body, WireJson.Options), Encoding.UTF8, "application/json"));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
            return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(), WireJson.Options)!;
        }

        private static FreightRoute Route(int fleet = 7, int source = 1, int dest = 2, string cargo = "iron", long quantity = 500)
            => new("", source, "Earth", dest, "Mars", fleet, "Haulers", cargo, "Iron", quantity, DistanceM: 8.64e9, SpeedMps: 1e5);

        // ---- Depletion forecast ----

        [TestCase(500L, 1000L, 0.5, "critical")]
        [TestCase(3000L, 1000L, 3.0, "low")]
        [TestCase(5000L, 1000L, 5.0, "healthy")]
        public void A_deposit_lasts_what_is_left_over_the_yearly_rate(long left, long perYear, double years, string status)
        {
            var row = LogisticsAndRefitView.Depletion(new[] { new MiningInput(1, "Iron", left, perYear, 0) }).Single();
            Assert.That(row.Years, Is.EqualTo(years).Within(1e-9));
            Assert.That(row.Days, Is.EqualTo(years * 365.25).Within(1e-6));
            Assert.That(row.Status, Is.EqualTo(status));
        }

        [Test]
        public void An_unmined_or_unsurveyed_deposit_has_no_end_date_and_the_soonest_gone_comes_first()
        {
            var rows = LogisticsAndRefitView.Depletion(new[]
            {
                new MiningInput(1, "Iron", 50_000, 1000, 0),
                new MiningInput(2, "Gold", 10_000, 0, 0),
                new MiningInput(3, "Neutronium", null, 200, 0),
                new MiningInput(4, "Copper", 400, 800, 0),
                new MiningInput(5, "Tin", 0, 0, 30),   // neither mined nor minable: left out
            });
            Assert.That(rows.Select(r => r.Mineral), Is.EqualTo(new[] { "Copper", "Iron", "Gold", "Neutronium" }));
            Assert.That(rows.Single(r => r.Mineral == "Gold").Status, Is.EqualTo("idle"));
            Assert.That(rows.Single(r => r.Mineral == "Neutronium").Status, Is.EqualTo("unknown"));
            Assert.That(rows.Single(r => r.Mineral == "Neutronium").Years, Is.Null);
        }

        // ---- Balance sheet ----

        [Test]
        public void The_balance_sheet_sets_every_colonys_mining_against_its_head_jobs()
        {
            var colonies = new[]
            {
                new ForecastColonyInput(1, "Earth", new[] { new MiningInput(1, "Iron", 1_000_000, 1000, 50) },
                    // 10 points a day on a 5-point item: 2 units a day, each taking 1 iron and 3 of a refined good.
                    new[] { new LineInput("Steel Beam", 10, 5, new[] { new CostInput("Iron", 1), new CostInput("Alloy", 3) }) }),
                new ForecastColonyInput(2, "Mars", new[] { new MiningInput(1, "Iron", 1_000_000, 200, 25), new MiningInput(2, "Gold", 1000, 10, 0) }),
            };
            var balance = LogisticsAndRefitView.Balance(colonies);
            var iron = balance.Single(r => r.Resource == "Iron");
            Assert.That(iron.ProducedPerYear, Is.EqualTo(1200));
            Assert.That(iron.ConsumedPerYear, Is.EqualTo(2 * 365.25).Within(1e-9));
            Assert.That(iron.NetPerYear, Is.EqualTo(1200 - 2 * 365.25).Within(1e-9));
            Assert.That(iron.Stockpile, Is.EqualTo(75));
            Assert.That(balance.Select(r => r.Resource), Is.EqualTo(new[] { "Gold", "Iron" }), "minerals only (no Alloy), the smallest net first");
        }

        [Test]
        public void An_idle_line_uses_nothing()
        {
            Assert.That(LogisticsAndRefitView.Consumption(new LineInput("x", 0, 5, new[] { new CostInput("Iron", 1) })), Is.Empty);
            Assert.That(LogisticsAndRefitView.Consumption(new LineInput("x", 5, 0, new[] { new CostInput("Iron", 1) })), Is.Empty);
        }

        [Test]
        public async Task The_forecast_endpoint_answers_with_both_parts()
        {
            var payload = await Post<ForecastPayload>("/api/logistics/forecast", new ForecastRequest(new[]
            {
                new ForecastColonyInput(1, "Earth", new[] { new MiningInput(1, "Iron", 500, 1000, 0) }),
            }));
            Assert.That(payload.Colonies.Single().Minerals.Single().Status, Is.EqualTo("critical"));
            Assert.That(payload.Balance.Single().NetPerYear, Is.EqualTo(1000));
        }

        // ---- Freight routes ----

        [Test]
        public void A_route_is_added_toggled_and_removed()
        {
            var added = LogisticsAndRefitView.Routes(new RouteRequest("add", Array.Empty<FreightRoute>(), Route()));
            Assert.That(added.Error, Is.Null);
            var route = added.Routes.Single();
            Assert.That(route.Id, Is.EqualTo("r1"));
            Assert.That(route.Active, Is.True);
            Assert.That(route.EtaDays, Is.EqualTo(2.0).Within(1e-9), "8.64e9 m at 1e5 m/s is a day each way");

            var second = LogisticsAndRefitView.Routes(new RouteRequest("add", added.Routes, Route(cargo: "fuel")));
            Assert.That(second.Routes.Select(r => r.Id), Is.EqualTo(new[] { "r1", "r2" }));

            var paused = LogisticsAndRefitView.Routes(new RouteRequest("toggle", second.Routes, RouteId: "r1"));
            Assert.That(paused.Routes.Single(r => r.Id == "r1").Active, Is.False);
            Assert.That(LogisticsAndRefitView.Routes(new RouteRequest("toggle", paused.Routes, RouteId: "r1")).Routes[0].Active, Is.True);

            var removed = LogisticsAndRefitView.Routes(new RouteRequest("remove", paused.Routes, RouteId: "r1"));
            Assert.That(removed.Routes.Select(r => r.Id), Is.EqualTo(new[] { "r2" }));
            Assert.That(LogisticsAndRefitView.Routes(new RouteRequest("add", removed.Routes, Route())).Routes.Last().Id, Is.EqualTo("r1"), "a freed id is used again");
        }

        [Test]
        public void A_bad_route_is_refused_and_the_list_kept()
        {
            var one = LogisticsAndRefitView.Routes(new RouteRequest("add", null, Route())).Routes;
            foreach (var bad in new[] { Route(dest: 1), Route(source: 0), Route(fleet: 0), Route(cargo: " "), Route(quantity: 0), Route(), Route(cargo: "fuel") with { SpeedMps = -1 } })
            {
                var result = LogisticsAndRefitView.Routes(new RouteRequest("add", one, bad));
                Assert.That(result.Error, Is.Not.Null, bad.ToString());
                Assert.That(result.Routes, Has.Count.EqualTo(1));
            }
            Assert.That(LogisticsAndRefitView.Routes(new RouteRequest("remove", one, RouteId: "r9")).Error, Is.Not.Null);
            Assert.That(LogisticsAndRefitView.Routes(new RouteRequest("rename", one)).Error, Is.Not.Null);
            Assert.That(LogisticsAndRefitView.Routes(new RouteRequest("add", one, Route(cargo: "fuel") with { SpeedMps = 0 })).Routes.Last().EtaDays, Is.Null);
        }

        [Test]
        public void No_more_than_the_limit_of_routes_are_planned()
        {
            var routes = Enumerable.Range(1, LogisticsAndRefitView.MaxRoutes).Select(i => Route(fleet: i) with { Id = $"r{i}" }).ToList();
            Assert.That(LogisticsAndRefitView.Routes(new RouteRequest("add", routes, Route(fleet: 999))).Error, Does.Contain("At most"));
        }

        [Test]
        public async Task The_routes_endpoint_plans_a_route_and_refuses_a_foreign_page()
        {
            var result = await Post<RouteResult>("/api/logistics/routes", new RouteRequest("add", Array.Empty<FreightRoute>(), Route()));
            Assert.That(result.Error, Is.Null);
            Assert.That(result.Routes.Single().EtaDays, Is.EqualTo(2.0).Within(1e-9));

            var foreign = new HttpRequestMessage(HttpMethod.Post, "/api/logistics/routes")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            foreign.Headers.Add("Origin", "http://evil.example");
            Assert.That((await _http.SendAsync(foreign)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            var plain = await _http.PostAsync("/api/logistics/routes", new StringContent("{}", Encoding.UTF8, "text/plain"));
            Assert.That(plain.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            var broken = await _http.PostAsync("/api/logistics/routes", new StringContent("{not json", Encoding.UTF8, "application/json"));
            Assert.That(broken.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        // ---- Shipyard refit & retool ----

        private static RefitRequest Refit(string practised = "Scout", double rate = 100, double slip = 5000)
            => new(new YardInput("Yard 1", rate, slip, practised, 0.25),
                new ClassInput("Scout", 2_000_000, 1000, new[] { new CostInput("Iron", 500), new CostInput("Gold", 20) },
                    new[] { new RefitTargetPartView("eng", "Engine", 2) { Cost = 50 } }),
                new ClassInput("Frigate", 4_500_000, 2500, new[] { new CostInput("Iron", 900), new CostInput("Duranium", 100) },
                    new[] { new RefitTargetPartView("eng", "Engine", 3) { Cost = 50 }, new RefitTargetPartView("las", "Laser", 2) { Cost = 100 } }));

        [Test]
        public void The_refit_estimate_compares_the_two_classes()
        {
            var e = LogisticsAndRefitView.Refit(Refit());
            Assert.That(e.TonnageDelta, Is.EqualTo(2500).Within(1e-9));
            Assert.That(e.FitsSlip, Is.True);
            Assert.That(e.Costs.Select(c => (c.Resource, c.Delta)), Is.EqualTo(new[] { ("Iron", 400L), ("Duranium", 100L), ("Gold", -20L) }));
            Assert.That(e.MineralDelta, Is.EqualTo(480));
            Assert.That(e.RefitPoints, Is.EqualTo(50 + 200), "one more engine and two lasers");
            Assert.That(e.RefitDays, Is.EqualTo(2.5).Within(1e-9));
            Assert.That(e.CurrentBuildDays, Is.EqualTo(1000 / 125.0).Within(1e-9), "the practised class is built a quarter faster");
            Assert.That(e.TargetBuildDays, Is.EqualTo(25).Within(1e-9));
            Assert.That(e.Retool, Is.True);
            Assert.That(e.RetoolDays, Is.EqualTo(25 - 20).Within(1e-9));
        }

        [Test]
        public void A_yard_practised_on_the_target_needs_no_retool_and_a_big_target_does_not_fit()
        {
            var e = LogisticsAndRefitView.Refit(Refit(practised: "Frigate", slip: 4000));
            Assert.That(e.Retool, Is.False);
            Assert.That(e.RetoolDays, Is.EqualTo(0));
            Assert.That(e.TargetBuildDays, Is.EqualTo(20).Within(1e-9));
            Assert.That(e.FitsSlip, Is.False);
            var idle = LogisticsAndRefitView.Refit(Refit(rate: 0));
            Assert.That(idle.RefitDays, Is.Null);
            Assert.That(idle.RetoolDays, Is.Null);
        }

        [Test]
        public async Task The_refit_endpoint_answers_the_estimate()
        {
            var e = await Post<RefitEstimate>("/api/logistics/refit", Refit());
            Assert.That(e.Target, Is.EqualTo("Frigate"));
            Assert.That(e.RefitPoints, Is.EqualTo(250));
        }

        // ---- What the bridge sends ----

        [Test]
        public void A_shipyard_and_a_head_job_keep_their_costs_for_the_browser()
        {
            var costs = new[] { new IndustryCostItem("Iron", 5, 0, true) };
            var item = new ConstructibleItemView("d1", "Frigate", 100, 1, false) { Costs = costs };
            var other = item with { Name = "Scout" };
            var yard = new ProductionLineView("l1", "Yard", 0) { IsShipyard = true };
            var factory = new ProductionLineView("l2", "Factory", 10) { Jobs = new[] { new IndustryJobView("j", "Frigate", 0, 1, false, "", false, 0, 100) } };
            Assert.That(LogisticsAndRefitView.KeptCosts(yard, other), Is.EqualTo(costs));
            Assert.That(LogisticsAndRefitView.KeptCosts(factory, item), Is.EqualTo(costs));
            Assert.That(LogisticsAndRefitView.KeptCosts(factory, other), Is.Empty);
        }

        [TestCase("/css/logistics-refit.css", "text/css")]
        [TestCase("/js/modules/logistics-refit.js", "text/javascript")]
        public async Task Serves_the_logistics_module_and_its_stylesheet(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            Assert.That(await _http.GetStringAsync("/"), Does.Contain("/css/logistics-refit.css"));
            Assert.That(await _http.GetStringAsync("/js/app.js"), Does.Contain("./modules/logistics-refit.js"));
        }
    }
}
