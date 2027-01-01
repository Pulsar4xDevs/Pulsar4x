using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Engine.Api;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// The browser's Codex and Quick Tour: <c>GET /api/codex</c> gives the running game's minerals, techs, component templates and
    /// the rules glossary, and the page serves and wires the codex module and its stylesheet.
    /// </summary>
    [TestFixture]
    public class BrowserCodexTourTests : MultiplayerTestBase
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

        [Test]
        public async Task The_codex_gives_minerals_techs_components_and_rules_from_the_game()
        {
            var response = await _http.GetAsync("/api/codex");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;

            var minerals = root.GetProperty("Minerals").EnumerateArray().ToList();
            Assert.That(minerals.Count, Is.EqualTo(_game.StartingGameData.Minerals.Count).And.GreaterThan(0));
            Assert.That(minerals.All(m => m.GetProperty("Category").GetString() == CodexView.Minerals));
            Assert.That(minerals.Select(m => m.GetProperty("Title").GetString()), Does.Contain(_game.StartingGameData.Minerals.Values.First().Name));

            var techs = root.GetProperty("Technologies").EnumerateArray().ToList();
            Assert.That(techs.Count, Is.EqualTo(_game.StartingGameData.Techs.Count).And.GreaterThan(0));
            var labels = techs.SelectMany(t => t.GetProperty("Facts").EnumerateArray().Select(f => f.GetProperty("Label").GetString())).ToList();
            Assert.That(labels, Does.Contain("Prerequisites").And.Contain("Category"));
            Assert.That(techs.Any(t => t.GetProperty("Facts").EnumerateArray()
                .Any(f => f.GetProperty("Label").GetString() == "Prerequisites" && f.GetProperty("Value").GetString() != "None")),
                "some tech is unlocked by another");

            var components = root.GetProperty("Components").EnumerateArray().ToList();
            Assert.That(components.Count, Is.GreaterThanOrEqualTo(_game.StartingGameData.ComponentTemplates.Count).And.GreaterThan(0));
            Assert.That(components.Any(c => c.GetProperty("Subtitle").GetString() == "Cargo / storage type"), "the cargo types");

            var rules = root.GetProperty("Rules").EnumerateArray().Select(r => r.GetProperty("Title").GetString() + " " + r.GetProperty("Formula").GetString()).ToList();
            foreach (var topic in new[] { "rocket equation", "Hohmann", "heat", "Mining", "Jump", "Sensors", "habitability", "Logistics" })
                Assert.That(rules.Any(r => r.Contains(topic, StringComparison.OrdinalIgnoreCase)), topic);
            Assert.That(rules.Any(r => r.Contains("ln(m_wet / m_dry)")), "Tsiolkovsky");
        }

        [TestCase("/js/modules/codex-tour.js", "text/javascript")]
        [TestCase("/css/codex-tour.css", "text/css")]
        public async Task Serves_the_codex_script_and_stylesheet_without_inline_html_or_style(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            var text = await response.Content.ReadAsStringAsync();
            Assert.That(text, Does.Not.Contain("innerHTML").And.Not.Contain("style=").And.Not.Contain(".style."));
        }

        [Test]
        public async Task The_page_wires_the_codex_button_and_the_tour()
        {
            var page = await _http.GetStringAsync("/");
            Assert.That(page, Does.Contain("/css/codex-tour.css").And.Contain("id=\"codex-open\""));
            Assert.That(await _http.GetStringAsync("/js/app.js"), Does.Contain("./modules/codex-tour.js").And.Contain("codexTour.install()"));
            var module = await _http.GetStringAsync("/js/modules/codex-tour.js");
            Assert.That(module, Does.Contain("/api/codex").And.Contain("pulsar4x.web.tourDismissed").And.Contain("Quick Tour"));
            foreach (var stop in new[] { "System map", "3D view", "Ships & Fleets", "Colonies", "Research", "Designers", "Command palette (Ctrl+K)", "Multiplayer HUD" })
                Assert.That(module, Does.Contain($"title: '{stop}'"), stop);
        }
    }
}
