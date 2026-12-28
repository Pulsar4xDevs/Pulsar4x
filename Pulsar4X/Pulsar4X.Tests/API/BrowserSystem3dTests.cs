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
    /// <summary>The browser's 3D system map: its module and stylesheet are served, the page wires the 2D | 3D toggle, and the
    /// system snapshot carries the orbit and body fields the 3D view reads, over the real WebGameHost and its WebSocket.</summary>
    [TestFixture]
    public class BrowserSystem3dTests : MultiplayerTestBase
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

        [TestCase("/js/modules/system-map-3d.js", "text/javascript")]
        [TestCase("/css/system-map-3d.css", "text/css")]
        public async Task Serves_the_3d_module_and_its_stylesheet(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
        }

        [Test]
        public async Task The_page_wires_the_2d_3d_toggle()
        {
            string page = await _http.GetStringAsync("/");
            Assert.That(page, Does.Contain("/css/system-map-3d.css"));
            Assert.That(page, Does.Contain("id=\"map-dim\"").And.Contain("data-dim=\"2d\"").And.Contain("data-dim=\"3d\""));
            Assert.That(await _http.GetStringAsync("/js/app.js"), Does.Contain("./modules/system-map-3d.js"));
            string js = await _http.GetStringAsync("/js/modules/system-map-3d.js");
            Assert.That(js, Does.Contain("getContext('webgl2'").And.Contain("export function install").And.Contain("getElementById('map-dim')"));
            // The page's policy allows no inline style and no HTML from strings.
            Assert.That(js, Does.Not.Contain("innerHTML").And.Not.Contain("style:").And.Not.Contain("'style'").And.Not.Contain(".style."));
        }

        [Test]
        public async Task The_system_snapshot_carries_what_the_3d_view_draws()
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

            var star = entities.First(e => e.GetProperty("Kind").GetString() == "Star");
            Assert.That(View(star, "StarView").ValueKind, Is.EqualTo(JsonValueKind.Object), "the star's colour comes from its spectral type");
            Assert.That(View(star, "StarView").GetProperty("SpectralType").GetString(), Is.Not.Empty);

            var planets = entities.Where(e => e.GetProperty("Kind").GetString() == "Planet").ToList();
            Assert.That(planets, Is.Not.Empty);
            foreach (var planet in planets)
            {
                var orbit = View(planet, "OrbitView");
                Assert.That(orbit.ValueKind, Is.EqualTo(JsonValueKind.Object), "a planet has an orbit to draw");
                Assert.That(orbit.GetProperty("SemiMajorAxisM").GetDouble(), Is.GreaterThan(0));
                Assert.That(orbit.GetProperty("StandardGravParameter").GetDouble(), Is.GreaterThan(0));
                foreach (var field in new[] { "Eccentricity", "InclinationRad", "LongitudeOfAscendingNodeRad", "ArgumentOfPeriapsisRad", "MeanAnomalyAtEpochRad", "MeanMotionRadPerSec", "Epoch" })
                    Assert.That(orbit.TryGetProperty(field, out _), Is.True, field);
                Assert.That(View(planet, "MassVolumeView").GetProperty("RadiusMetres").GetDouble(), Is.GreaterThan(0), "the sphere's size");
                var body = View(planet, "BodyView");
                Assert.That(body.GetProperty("BodyType").GetString(), Is.Not.Empty, "the surface look");
                Assert.That(body.TryGetProperty("AxialTiltDegrees", out _) && body.TryGetProperty("PoleAzimuthDeg", out _), Is.True, "the rings' plane");
            }

            // The colony marker sits on its body, which is in the same system.
            var colony = entities.First(e => e.GetProperty("Id").GetInt32() == _colony.Id);
            int bodyId = View(colony, "ColonyView").GetProperty("PlanetEntityId").GetInt32();
            Assert.That(entities.Any(e => e.GetProperty("Id").GetInt32() == bodyId), Is.True);
        }
    }
}
