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
    /// The browser's command palette, themes, officer comms, distance rulers, point defence, threat board and sensor triangle:
    /// their files are served CSP-clean, what they read reaches the page through <c>BrowserView</c>, and their orders work over
    /// the real bridge.
    /// </summary>
    [TestFixture]
    public class BrowserCombatUxTests : MultiplayerTestBase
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

        private static GameEventEnvelope? Trim(GameEventEnvelope e)
            => (GameEventEnvelope?)typeof(WebGameHost).Assembly.GetType("Pulsar4X.Server.Web.BrowserView")!
                .GetMethod("Trim", BindingFlags.Public | BindingFlags.Static, new[] { typeof(GameEventEnvelope) })!.Invoke(null, new object[] { e });

        [TestCase("/js/modules/combat-extra.js", "text/javascript")]
        [TestCase("/js/modules/ux-tools.js", "text/javascript")]
        [TestCase("/css/ux-tools.css", "text/css")]
        public async Task Serves_the_tool_scripts_and_their_stylesheet_without_inline_html_or_style(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            var text = await response.Content.ReadAsStringAsync();
            Assert.That(text, Does.Not.Contain("innerHTML").And.Not.Contain("style=").And.Not.Contain(".style."));
        }

        [Test]
        public async Task The_page_links_the_stylesheet_and_the_modules_are_wired_in()
        {
            Assert.That(await _http.GetStringAsync("/"), Does.Contain("/css/ux-tools.css"));
            Assert.That(await _http.GetStringAsync("/js/app.js"), Does.Contain("./modules/ux-tools.js"));
            Assert.That(await _http.GetStringAsync("/js/modules/combat.js"), Does.Contain("../modules/combat-extra.js"));
            Assert.That(await _http.GetStringAsync("/js/map.js"), Does.Contain("this.overlay"));
            var galaxyMap = await _http.GetStringAsync("/js/modules/galaxy-map.js");
            Assert.That(galaxyMap, Does.Contain("placeSystems").And.Contain("jumpsBetween"));
            var css = await _http.GetStringAsync("/css/ux-tools.css");
            Assert.That(css, Does.Contain("data-theme=\"midnight\"").And.Contain("data-theme=\"contrast\"").And.Contain("data-scale=\"125\""));
        }

        /// <summary>
        /// The galaxy map places systems from what <c>SystemRevealed</c> carries: the id and name, the stars, and the jump points
        /// with where they lead (the jump-count ruler). The engine keeps no galactic position for a system yet, so the map falls
        /// back to rings by jumps; galaxy.js reads a <c>GalacticPosition</c> when the server sends one.
        /// </summary>
        [Test]
        public async Task A_revealed_system_reaches_the_browser_with_its_stars_and_our_colony()
        {
            using var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(_human, _tokens.GetOrCreate(_human));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            await tab.Send("subscribe");
            var revealed = await tab.Event("SystemRevealed");
            var system = revealed.GetProperty("System");
            Assert.That(system.GetProperty("SystemId").GetString(), Is.Not.Empty);
            Assert.That(system.GetProperty("Name").GetString(), Is.Not.Empty);
            var entities = system.GetProperty("Entities").EnumerateArray().ToList();
            Assert.That(entities.Any(e => e.GetProperty("Kind").GetString() == "Star"), Is.True, "the star the system is drawn by");
            Assert.That(entities.Any(e => e.GetProperty("Id").GetInt32() == _colony.Id), Is.True, "our colony, for the palette and threat board");
        }

        [Test]
        public void Point_defence_emissions_tracking_and_range_alerts_pass_to_the_browser()
        {
            var fc = new FireControlView(new[] { new FireControlSnapshot("fc1", "Fire control", 42, "Raider", true) })
            {
                PointDefence = new PointDefenceSnapshot(PointDefenceModeChoice.AreaDefence, TargetingPriorityChoice.Closest, InterceptorDoctrineChoice.Tight, 2, 3, 1),
            };
            var emcon = new EmconView(EmconSetting.Active)
            {
                LastPaintedBy = "Raider",
                ActiveSensors = new[] { new ActiveSensorPointingRow("s1", "Search radar", 2e6, SensorPointingSetting.Sweep, -1, "", true, 4, 1) },
            };
            var contact = new ContactView(ContactIdLevelView.Class, "Raider", 0.8, 12, 3, true, 0.1, 0.2)
            {
                Tracked = true,
                RangeAlert = new ContactRangeAlertView(7, "Earth colony", 1e10, false),
                Spectrum = new[] { new SpectrumTriangle(8000, 10000, 12000, 1e-12) },
                BestSensor = new SensorV(7000, 10000, 14000, 1e-14, 1e-11, "Thermal"),
                SpeedEstimate_ms = 5000,
            };
            var warp = new WarpAbilityView(3e7);
            var e = new GameEventEnvelope(GameEventType.EntityChanged, "s", 1,
                Entity: new EntitySnapshot { Id = 1, Views = new IComponentView[] { fc, emcon, contact, warp } });

            var views = Trim(e)!.Entity!.Views;
            var pd = views.OfType<FireControlView>().Single().PointDefence!;
            Assert.That((pd.Mode, pd.Priority, pd.Doctrine, pd.ShotsPerIncoming, pd.Mounts), Is.EqualTo((PointDefenceModeChoice.AreaDefence, TargetingPriorityChoice.Closest, InterceptorDoctrineChoice.Tight, 2, 3)));
            Assert.That(views.OfType<EmconView>().Single().ActiveSensors.Single().Name, Is.EqualTo("Search radar"));
            var c = views.OfType<ContactView>().Single();
            Assert.That(c.Tracked, Is.True);
            Assert.That(c.RangeAlert!.TargetName, Is.EqualTo("Earth colony"));
            Assert.That(c.BestSensor!.Name, Is.EqualTo("Thermal"));
            Assert.That(c.SpeedEstimate_ms, Is.EqualTo(5000));
            Assert.That(views.OfType<WarpAbilityView>().Single().MaxSpeedMps, Is.EqualTo(3e7), "the ruler's transit time");
        }

        [Test]
        public void Officer_comms_pass_to_the_browser_newest_kept()
        {
            var messages = Enumerable.Range(1, 60).Select(i => new CommsMessageSnapshot(i, new DateTime(2050, 1, 1).AddDays(i), CommsCategory.Alert,
                $"Message {i}", "Body", CommsSpeakerRole.Captain, "Captain Vance", "Captain") { FocusEntityId = 5, FocusSystemId = "sol" }).ToList();
            var e = new GameEventEnvelope(GameEventType.CommsChanged, null, 1, Comms: new CommsSnapshot(messages, TutorialState.NotStarted));

            var kept = Trim(e)!.Comms!.Messages;
            Assert.That(kept, Is.Not.Empty);
            Assert.That(kept.Last().Title, Is.EqualTo("Message 60"), "the feed shows the newest");
            Assert.That(kept.Last().FocusSystemId, Is.EqualTo("sol"), "the Show button's target");
        }

        [Test]
        public async Task Point_defence_and_contact_orders_from_the_page_are_answered_not_dropped()
        {
            using var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(_human, _tokens.GetOrCreate(_human));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            await tab.Send("subscribe");

            var pd = await tab.Ask("command", new Dictionary<string, object>
            {
                ["$type"] = "SetPointDefenceSettingsCommand", ["TargetEntityId"] = 987654, ["Mode"] = "AreaDefence",
                ["Priority"] = "Closest", ["Doctrine"] = "Tight", ["ShotsPerIncoming"] = 2,
            });
            Assert.That(pd.GetProperty("Accepted").GetBoolean(), Is.False, "no such ship");

            var track = await tab.Ask("command", new Dictionary<string, object>
            {
                ["$type"] = "SetContactTrackCommand", ["TargetEntityId"] = _human, ["ContactEntityId"] = 987654, ["Tracked"] = true,
            });
            Assert.That(track.TryGetProperty("Accepted", out _), Is.True, track.ToString());
        }
    }
}
