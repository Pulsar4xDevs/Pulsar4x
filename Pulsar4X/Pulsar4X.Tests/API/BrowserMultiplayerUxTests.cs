using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine.Api;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Tests
{
    /// <summary>
    /// The browser's multiplayer HUD: the players summary, the chat (key handed over the game socket, send, history, bounds,
    /// refusals, the push to other browsers), and its script and stylesheet being served and wired into the page.
    /// </summary>
    [TestFixture]
    public class BrowserMultiplayerUxTests : MultiplayerTestBase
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

        /// <summary>Connects a tab as the faction and returns it with the chat key its hello carried.</summary>
        private async Task<(BrowserTab Tab, string Key)> Joined(int faction)
        {
            var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(faction, _tokens.GetOrCreate(faction));
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.True, result.ToString());
            var hello = await tab.Until(f => f.GetProperty("Op").GetString() == MultiplayerChatHub.HelloOp, "the chat hello");
            Assert.That(hello.GetProperty("FactionId").GetInt32(), Is.EqualTo(faction));
            return (tab, hello.GetProperty("Key").GetString()!);
        }

        private Task<HttpResponseMessage> Post(string? key, string? text)
            => _http.PostAsync("/api/mp/chat", new StringContent(JsonSerializer.Serialize(new { Key = key, Text = text }), Encoding.UTF8, "application/json"));

        private static MultiplayerPlayers Players(string json) => JsonSerializer.Deserialize<MultiplayerPlayers>(json, WireJson.Options)!;

        [Test]
        public async Task The_players_summary_names_each_slot_and_marks_a_browser_player()
        {
            var before = Players(await _http.GetStringAsync("/api/mp/players"));
            Assert.That(before.Players.Select(p => p.FactionId), Is.EquivalentTo(new[] { _human, _grey }));
            Assert.That(before.Players.All(p => p.Status == "free" && p.Client == "none"), Is.True);

            var (tab, _) = await Joined(_human);
            using (tab)
            {
                var after = Players(await _http.GetStringAsync("/api/mp/players"));
                var me = after.Players.Single(p => p.FactionId == _human);
                Assert.That((me.Client, me.Status, me.PlayerName), Is.EqualTo(("browser", "connected", "Tab")));
                Assert.That(me.FactionName, Is.Not.Empty);
                Assert.That(after.Players.Single(p => p.FactionId == _grey).Status, Is.EqualTo("free"));
            }
        }

        [Test]
        public async Task A_refused_connect_gets_no_chat_key()
        {
            using var tab = await BrowserTab.Open(_web.Port);
            var result = await tab.Connect(_human, "wrong");
            Assert.That(result.GetProperty("Success").GetBoolean(), Is.False);
            await Task.Delay(200);
            Assert.That(tab.Raw.Any(r => r.Contains(MultiplayerChatHub.HelloOp)), Is.False);
            Assert.That(_web.Chat.Players().Players.Single(p => p.FactionId == _human).Status, Is.EqualTo("free"));
        }

        [Test]
        public async Task A_message_is_sent_kept_in_history_and_pushed_to_the_other_browsers()
        {
            var (alice, aliceKey) = await Joined(_human);
            var (bob, bobKey) = await Joined(_grey);
            using (alice)
            using (bob)
            {
                var response = await Post(aliceKey, "  hello\tthere  ");
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                var sent = JsonSerializer.Deserialize<ChatMessage>(await response.Content.ReadAsStringAsync(), WireJson.Options)!;
                Assert.That((sent.Text, sent.FactionId, sent.PlayerName), Is.EqualTo(("hello there", _human, "Tab")));

                var pushed = await bob.Until(f => f.GetProperty("Op").GetString() == MultiplayerChatHub.ChatOp, "the pushed chat line");
                Assert.That(pushed.GetProperty("Text").GetString(), Is.EqualTo("hello there"));
                Assert.That(pushed.GetProperty("FactionName").GetString(), Is.Not.Empty);

                var ask = new HttpRequestMessage(HttpMethod.Get, "/api/mp/chat?since=0");
                ask.Headers.Add("X-Chat-Key", bobKey);
                var history = JsonSerializer.Deserialize<ChatHistory>(await (await _http.SendAsync(ask)).Content.ReadAsStringAsync(), WireJson.Options)!;
                Assert.That(history.Messages.Select(m => m.Text), Is.EqualTo(new[] { "hello there" }));
                Assert.That(history.LastSeq, Is.EqualTo(sent.Seq));

                // The same line can come over the game socket instead.
                await bob.Send(MultiplayerChatHub.ChatOp, new { Text = "over the socket" });
                var echoed = await alice.Until(f => f.GetProperty("Op").GetString() == MultiplayerChatHub.ChatOp
                    && f.GetProperty("Body").GetProperty("Text").GetString() == "over the socket", "the socket chat line");
                Assert.That(echoed.GetProperty("FactionId").GetInt32(), Is.EqualTo(_grey));
            }
        }

        [Test]
        public async Task Chat_refuses_strangers_empty_and_overlong_text_and_other_sites()
        {
            var (tab, key) = await Joined(_human);
            using (tab)
            {
                Assert.That((await Post("not-a-key", "hi")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await Post(null, "hi")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await Post(key, "   ")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await Post(key, new string('x', MultiplayerChatHub.MaxTextLength + 1))).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await Post(key, new string('x', MultiplayerChatHub.MaxTextLength))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await _http.PostAsync("/api/mp/chat", new StringContent("{nope", Encoding.UTF8, "application/json"))).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await _http.PostAsync("/api/mp/chat", new StringContent("hi"))).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "not JSON");

                var foreign = new HttpRequestMessage(HttpMethod.Post, "/api/mp/chat")
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { Key = key, Text = "hi" }), Encoding.UTF8, "application/json"),
                };
                foreign.Headers.Add("Origin", "http://evil.example");
                Assert.That((await _http.SendAsync(foreign)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

                Assert.That((await _http.GetAsync("/api/mp/chat")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "history wants the key");
            }
            // The key dies with its socket.
            await Task.Delay(300);
            Assert.That((await Post(key, "still here?")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        [Test]
        public async Task History_keeps_only_the_newest_lines()
        {
            var (tab, key) = await Joined(_human);
            using (tab)
            {
                int extra = 5;
                for (int i = 1; i <= MultiplayerChatHub.MaxHistory + extra; i++)
                    Assert.That((await _web.Chat.Post(key, $"line {i}")).Message, Is.Not.Null);
                var all = _web.Chat.History(0);
                Assert.That(all.Messages, Has.Count.EqualTo(MultiplayerChatHub.MaxHistory));
                Assert.That(all.Messages[0].Text, Is.EqualTo($"line {extra + 1}"));
                Assert.That(all.Messages[^1].Seq, Is.EqualTo(all.LastSeq));
                Assert.That(_web.Chat.History(all.LastSeq - 2).Messages.Select(m => m.Text),
                    Is.EqualTo(new[] { $"line {MultiplayerChatHub.MaxHistory + extra - 1}", $"line {MultiplayerChatHub.MaxHistory + extra}" }));
            }
        }

        [TestCase("/js/modules/multiplayer-hud.js", "text/javascript")]
        [TestCase("/css/multiplayer-hud.css", "text/css")]
        public async Task Serves_the_hud_script_and_stylesheet_without_inline_html(string path, string type)
        {
            var response = await _http.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(type));
            var text = await response.Content.ReadAsStringAsync();
            Assert.That(text, Does.Not.Contain("innerHTML").And.Not.Contain("style="));
        }

        [Test]
        public async Task The_page_links_the_hud_and_the_drawer_starts_at_tablet_width()
        {
            Assert.That(await _http.GetStringAsync("/"), Does.Contain("/css/multiplayer-hud.css"));
            Assert.That(await _http.GetStringAsync("/js/app.js"), Does.Contain("./modules/multiplayer-hud.js"));
            Assert.That(await _http.GetStringAsync("/js/wire.js"), Does.Contain("onMp"));
            Assert.That(await _http.GetStringAsync("/css/multiplayer-hud.css"), Does.Contain("@media (max-width: 1100px)").And.Contain("mp-side-open"));
            var hud = await _http.GetStringAsync("/js/modules/multiplayer-hud.js");
            Assert.That(hud, Does.Contain("/api/mp/chat").And.Contain("/api/mp/players").And.Contain("localStorage"));
        }
    }
}
