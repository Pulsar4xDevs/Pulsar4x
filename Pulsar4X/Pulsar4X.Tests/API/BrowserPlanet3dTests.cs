using System;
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
    /// <summary>The browser's 3D globe of a body: its module and stylesheet are served, the page links the stylesheet, the
    /// colony detail and the inspector show the toggle, and the snapshots carry the body and colony fields the globe reads.</summary>
    [TestFixture]
    public class BrowserPlanet3dTests : MultiplayerTestBase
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

        private static JsonElement View(JsonElement entity, string type)
            => entity.GetProperty("Views").EnumerateArray().FirstOrDefault(v => v.GetProperty("$type").GetString() == type);

        [TestCase("/js/modules/planet-globe-3d.js", "text/javascript")]
        [TestCase("/css/planet-globe-3d.css", "text/css")]
        public async Task Serves_the_globe_module_and_its_stylesheet(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
        }

        [Test]
        public async Task The_page_links_the_stylesheet_and_both_panels_show_the_toggle()
        {
            Assert.That(await _http.GetStringAsync("/"), Does.Contain("/css/planet-globe-3d.css"));
            foreach (var path in new[] { "/js/panels.js", "/js/modules/colonies-detail.js" })
                Assert.That(await _http.GetStringAsync(path), Does.Contain("planet-globe-3d.js").And.Contain("globeWidget("), path);
        }

        [Test]
        public async Task The_module_draws_a_procedural_lit_globe_with_pins_and_a_2d_fallback()
        {
            string js = await _http.GetStringAsync("/js/modules/planet-globe-3d.js");
            Assert.That(js, Does.Contain("getContext('webgl2'").And.Contain("getContext('2d')").And.Contain("drawFlat"), "WebGL2 with a Canvas2D fallback");
            foreach (var uniform in new[] { "uClass", "uSeed", "uOcean", "uIceLine", "uCloud", "uAtmos", "uAtmosColour", "uCity", "uRings", "uLight" })
                Assert.That(js, Does.Contain($"uniform float {uniform};").Or.Contain($"uniform vec3 {uniform};").Or.Contain($"uniform int {uniform};"), uniform);
            foreach (var kind in new[] { "terrestrial", "desert", "ice", "giant", "rocky" })
                Assert.That(js, Does.Contain($"{kind}:"), kind);
            Assert.That(js, Does.Contain("fresnel").And.Contain("terminator").And.Contain("craters("), "rim glow, day/night line, craters");
            Assert.That(js, Does.Contain("drawPins").And.Contain("behind the limb"), "surface pins, hidden on the far side");
            Assert.That(js, Does.Contain("dispose()").And.Contain("ResizeObserver").And.Contain("loseContext"), "the WebGL lifecycle");
            Assert.That(js, Does.Contain("'wheel'").And.Contain("pointermove").And.Contain("Reset view").And.Contain("Auto-rotate"), "the controls");
            // The page's policy allows no inline style and no HTML from strings.
            Assert.That(js, Does.Not.Contain("innerHTML").And.Not.Contain("style:").And.Not.Contain("'style'").And.Not.Contain(".style."));
        }

        [Test]
        public async Task The_snapshot_carries_what_the_globe_reads()
        {
            using var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(_human, _tokens.GetOrCreate(_human));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            await tab.Send("subscribe");
            var system = (await tab.Until(f => f.GetProperty("Op").GetString() == "event"
                && f.GetProperty("Body").GetProperty("Type").GetString() == "SystemRevealed"
                && f.GetProperty("Body").GetProperty("System").GetProperty("Entities").EnumerateArray().Any(e => e.GetProperty("Id").GetInt32() == _colony.Id),
                "the colony's system")).GetProperty("System");
            var entities = system.GetProperty("Entities").EnumerateArray().ToList();

            var colony = entities.First(e => e.GetProperty("Id").GetInt32() == _colony.Id);
            var colonyView = View(colony, "ColonyView");
            Assert.That(colonyView.GetProperty("Population").GetDouble(), Is.GreaterThan(0), "the pin's population and the city lights");
            var planet = entities.First(e => e.GetProperty("Id").GetInt32() == colonyView.GetProperty("PlanetEntityId").GetInt32());
            Assert.That(View(planet, "NameView").GetProperty("Name").GetString(), Is.Not.Empty, "half the seed");

            var body = View(planet, "BodyView");
            Assert.That(body.GetProperty("BodyType").GetString(), Is.Not.Empty, "the planet class");
            foreach (var field in new[] { "SurfaceTemperatureC", "GravityMetresPerSec2", "AxialTiltDegrees" })
                Assert.That(body.TryGetProperty(field, out _), Is.True, field);
            Assert.That(View(planet, "MassVolumeView").GetProperty("RadiusMetres").GetDouble(), Is.GreaterThan(0));

            var air = entities.Select(e => View(e, "AtmosphereView")).Where(a => a.ValueKind == JsonValueKind.Object).ToList();
            Assert.That(air, Is.Not.Empty, "some body has air");
            foreach (var a in air)
                foreach (var field in new[] { "PressureAtm", "Hydrosphere", "HydrosphereExtentPercent", "Composition" })
                    Assert.That(a.TryGetProperty(field, out _), Is.True, field);
        }
    }
}
