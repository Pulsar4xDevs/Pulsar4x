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
    /// <summary>The browser's 3D galaxy map: its module and stylesheet are served, the galaxy window wires the 2D | 3D toggle, and
    /// the revealed systems carry the ids, names, stars and jump links the 3D view draws, over the real WebGameHost and its WebSocket.</summary>
    [TestFixture]
    public class BrowserGalaxy3dTests : MultiplayerTestBase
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

        [TestCase("/js/modules/galaxy-map-3d.js", "text/javascript")]
        [TestCase("/css/galaxy-map-3d.css", "text/css")]
        public async Task Serves_the_3d_galaxy_module_and_its_stylesheet(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
        }

        [Test]
        public async Task The_galaxy_window_wires_the_2d_3d_toggle()
        {
            Assert.That(await _http.GetStringAsync("/"), Does.Contain("/css/galaxy-map-3d.css"));
            string map = await _http.GetStringAsync("/js/modules/galaxy-map.js");
            Assert.That(map, Does.Contain("./galaxy-map-3d.js").And.Contain("createGalaxy3D").And.Contain("'data-dim'").And.Contain("release()"));
            string css = await _http.GetStringAsync("/css/galaxy-map-3d.css");
            Assert.That(css, Does.Contain(".g3d-toggle").And.Contain(".g3d-hud").And.Contain(".g3d-stage"));
        }

        [Test]
        public async Task The_3d_module_has_its_api_shaders_controls_and_fallback()
        {
            string js = await _http.GetStringAsync("/js/modules/galaxy-map-3d.js");
            Assert.That(js, Does.Contain("export function createGalaxy3D").And.Contain("export class GalaxyMap3D")
                .And.Contain("export function heightOf").And.Contain("export function spectralColour"));
            Assert.That(js, Does.Contain("getContext('webgl2'").And.Contain("#version 300 es").And.Contain("gl_PointSize"));
            Assert.That(js, Does.Contain("'Reset camera'").And.Contain("'Auto-rotate'").And.Contain("'Flatten Z'").And.Contain("'Labels'"));
            Assert.That(js, Does.Contain("'dblclick'").And.Contain("this.onOpen(").And.Contain("this.onSelect("));
            Assert.That(js, Does.Contain("dispose()").And.Contain("WEBGL_lose_context").And.Contain("ResizeObserver")
                .And.Contain("visibilitychange").And.Contain("cancelAnimationFrame").And.Contain("stays in 2D"));
            // The page's policy allows no inline style and no HTML from strings.
            Assert.That(js, Does.Not.Contain("innerHTML").And.Not.Contain("style:").And.Not.Contain("'style'").And.Not.Contain(".style."));
        }

        [Test]
        public async Task Revealed_systems_carry_what_the_3d_galaxy_draws()
        {
            using var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(_human, _tokens.GetOrCreate(_human));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            await tab.Send("subscribe");
            var system = (await tab.Until(f => f.GetProperty("Op").GetString() == "event"
                && f.GetProperty("Body").GetProperty("Type").GetString() == "SystemRevealed"
                && f.GetProperty("Body").GetProperty("System").GetProperty("Entities").EnumerateArray().Any(e => e.GetProperty("Id").GetInt32() == _colony.Id),
                "the colony's system")).GetProperty("System");

            Assert.That(system.GetProperty("SystemId").GetString(), Is.Not.Empty, "the id the made-up height comes from");
            Assert.That(system.GetProperty("Name").GetString(), Is.Not.Empty, "the label");
            var entities = system.GetProperty("Entities").EnumerateArray().ToList();
            var star = entities.First(e => e.GetProperty("Kind").GetString() == "Star");
            Assert.That(View(star, "StarView").GetProperty("SpectralType").GetString(), Is.Not.Empty, "the star's colour");

            // The territory halo: our colony is in this system and is ours.
            var colony = entities.First(e => e.GetProperty("Id").GetInt32() == _colony.Id);
            Assert.That(View(colony, "ColonyView").ValueKind, Is.EqualTo(JsonValueKind.Object));
            Assert.That(colony.GetProperty("Relation").GetString(), Is.EqualTo("Owned"));

            // Lanes: each jump point says where it leads (an unexplored one carries an empty destination).
            foreach (var jump in entities.Select(e => View(e, "JumpPointView")).Where(v => v.ValueKind == JsonValueKind.Object))
                Assert.That(jump.TryGetProperty("DestinationSystemId", out _), Is.True);
        }
    }
}
