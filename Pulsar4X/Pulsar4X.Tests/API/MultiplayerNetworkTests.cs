using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Clients;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine.Api;

namespace Pulsar4X.Tests
{
    /// <summary>Two real TCP clients against one Game, through <see cref="NetworkGameHost"/>.</summary>
    [TestFixture]
    public class MultiplayerNetworkTests : MultiplayerTestBase
    {
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private string _tokenFile = null!;

        [SetUp]
        public void SetUpHost()
        {
            _tokenFile = Path.Combine(Path.GetTempPath(), "p4x-tokens-" + Guid.NewGuid().ToString("N") + ".json");
            _tokens = new FactionTokenStore(_tokenFile);
            _tokens.GetOrCreate(_human);
            _tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;   // the host's faction controls the clock
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
        }

        [TearDown]
        public void TearDownHost()
        {
            _host.Dispose();
            if (File.Exists(_tokenFile)) File.Delete(_tokenFile);
        }

        private MultiplayerAdapter NewClient() => new("127.0.0.1", _host.Port);

        private static void Pump(MultiplayerAdapter c, Func<bool> until, int ms = 5000)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                c.Update();
                if (until()) return;
                Thread.Sleep(20);
            }
            Assert.Fail("timed out waiting for the server's state to arrive");
        }

        private async Task<MultiplayerAdapter> Join(int faction, string? token = null)
        {
            var c = NewClient();
            var r = await c.ConnectAsync(new ConnectRequest { FactionId = faction, Credential = token ?? _tokens.GetOrCreate(faction) });
            Assert.That(r.Success, Is.True, r.FailureReason);
            Pump(c, () => c.Galaxy.Faction != null);
            return c;
        }

        /// <summary>A member with a default body in the interface answers nothing for a remote player until it is sent over the wire.</summary>
        [TestCase(typeof(MultiplayerAdapter), typeof(IGameClient))]
        [TestCase(typeof(RemoteGameServer), typeof(IGameServer))]
        public void TheRemoteClient_AnswersEveryMember_NotTheInterfacesDefault(Type type, Type contract)
        {
            Assert.That(type.GetInterfaceMap(contract).TargetMethods.Where(m => m.DeclaringType != type).Select(m => m.Name), Is.Empty);
        }

        [Test]
        public async Task DesignData_OverTheWire_IsTheCallersOwnProjection()
        {
            var a = await Join(_human);
            var snap = a.Remote.GetDesignDataSnapshot(a.Session);
            Assert.That(snap, Is.Not.Null);
            var (info, techs) = DesignDataProjection.Materialize(snap!);
            var mine = (_game.Factions[_human].TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var gdb46) ? gdb46 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB)));
            Assert.That(info.Data.Techs.Count, Is.EqualTo(mine.Data.Techs.Count));
            Assert.That(info.Data.LockedTechs.Count, Is.Zero);
            Assert.That(info.KnownSystems, Is.Empty);

            var other = await Join(_grey);
            var theirs = other.Remote.GetDesignDataSnapshot(other.Session)!;
            Assert.That(theirs.Json, Is.Not.EqualTo(snap!.Json));
            await a.DisconnectAsync();
            await other.DisconnectAsync();
        }

        [Test]
        public async Task ProfitHints_and_DeltaVMap_OverTheWire_AnswerOnlyTheCallersOwn()
        {
            var a = await Join(_human);
            var b = await Join(_grey);
            var sol = _game.Systems[0].ID;

            var map = a.PreviewDeltaVMap(sol);
            var local = _server.PreviewDeltaVMap(a.Session, sol);
            Assert.That(map.Reason, Is.EqualTo(local.Reason));
            Assert.That(map.OriginId, Is.EqualTo(local.OriginId));
            Assert.That(map.Bodies.Count, Is.EqualTo(local.Bodies.Count));
            Assert.That(map.Bodies, Is.Not.Empty);
            Assert.That(b.PreviewDeltaVMap(sol).Bodies, Is.Empty, "Grey does not know Sol");

            var hints = a.GetProfitHints(_colony.Id);
            Assert.That(hints.Reason, Is.EqualTo(_server.GetProfitHints(a.Session, _colony.Id).Reason));
            Assert.That(hints.Reason, Is.Not.EqualTo("colony not found"));
            var theirs = b.GetProfitHints(_colony.Id);
            Assert.That(theirs.Unlocked, Is.False);
            Assert.That(theirs.Reason, Is.EqualTo("colony not found"));

            await a.DisconnectAsync();
            await b.DisconnectAsync();
        }

        [Test]
        public async Task TheGroundOfAColony_IsSentOnce_AndStaysWithIt()
        {
            // The ground of its site is large, and the colony is pushed again whenever something about it changes.
            var a = await Join(_human);
            ColonyGroundView? Ground() => a.Galaxy.GetSystem(_game.Systems[0].ID)?.GetEntity(_colony.Id)?.GetView<ColonyGroundView>();
            Pump(a, () => Ground() != null);
            var map = Ground()!.Map;
            Assert.That(map.HeightM, Has.Length.EqualTo(map.Columns * map.Rows).And.Length.GreaterThan(0));

            Assert.That((await a.SubmitCommandAsync(new RenameCommand(_colony.Id, "Renamed"))).Accepted, Is.True);
            Pump(a, () => a.Galaxy.GetSystem(_game.Systems[0].ID)!.GetEntity(_colony.Id)!.GetView<NameView>()!.Name == "Renamed");
            Assert.That(Ground()?.Map, Is.SameAs(map), "put back from what it had, not sent again");

            var again = await Join(_human);
            Pump(again, () => again.Galaxy.GetSystem(_game.Systems[0].ID)?.GetEntity(_colony.Id)?.GetView<ColonyGroundView>()?.Map.Columns == map.Columns);
            await again.DisconnectAsync();
        }

        [Test]
        public async Task PreviewMarch_OverTheWire_AnswersOnlyForOnesOwnArmies()
        {
            var site = Pulsar4X.GroundCombat.GroundArmies.SiteOf(_colony)!.Value;
            var army = Pulsar4X.GroundCombat.GroundArmies.Place(_human, _planet, site, "First", new System.Collections.Generic.Dictionary<string, int> { ["rifle-section"] = 1 }, Pulsar4X.GroundCombat.ArmyPosture.Defend);
            var a = await Join(_human);
            var b = await Join(_grey);

            var march = a.PreviewMarch(army.Id, _colony.Id);
            Assert.That(march, Is.EqualTo(_server.PreviewMarch(a.Session, army.Id, _colony.Id)));
            Assert.That((march.Refusal, march.Goal, march.There), Is.EqualTo(("", "Serial Peacemaker", true)));
            Assert.That(b.PreviewMarch(army.Id, _colony.Id).Refusal, Is.Not.Empty);
            await a.DisconnectAsync();
            await b.DisconnectAsync();
        }

        [Test]
        public async Task TwoClients_EachGetOnlyTheirOwnFactionState()
        {
            var a = await Join(_human);
            var b = await Join(_grey);

            Assert.That(a.Galaxy.Faction!.Name, Is.EqualTo("New Terran Utopian Empire"));
            Assert.That(b.Galaxy.Faction!.Name, Is.EqualTo("The Grey Empire"));
            Assert.That(a.Session.FactionId, Is.EqualTo(_human));
            Assert.That(b.Session.FactionId, Is.EqualTo(_grey));
            // Faction state is pushed before known systems, so Join's wait for the faction can return first.
            Pump(a, () => a.Galaxy.KnownSystems.Count > 0);
            Assert.That(a.Galaxy.KnownSystems, Is.Not.Empty);
            Assert.That(b.Galaxy.KnownSystems, Is.Empty, "Grey knows no systems");

            await a.DisconnectAsync();
            await b.DisconnectAsync();
        }

        [Test]
        public async Task Commands_AreSessionBound_NotClientNamed()
        {
            var a = await Join(_human);
            var b = await Join(_grey);

            var ok = await a.SubmitCommandAsync(new RenameCommand(_colony.Id, "Renamed Over TCP"));
            Assert.That(ok.Accepted, Is.True, ok.RejectionReason);

            var denied = await b.SubmitCommandAsync(new RenameCommand(_colony.Id, "Hijacked"));
            Assert.That(denied.Accepted, Is.False);

            await a.DisconnectAsync();
            await b.DisconnectAsync();
        }

        [Test]
        public async Task TimeControl_OnlyTheHostCanStart_AnyoneCanPause()
        {
            var host = await Join(_human);
            var guest = await Join(_grey);
            var before = _game.TimePulse.Ticklength;

            await guest.SetTimeControlAsync(new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromMinutes(9)));
            await host.SetTimeControlAsync(new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromMinutes(11)));
            SpinWait.SpinUntil(() => _game.TimePulse.Ticklength == TimeSpan.FromMinutes(11), 3000);
            Assert.That(_game.TimePulse.Ticklength, Is.EqualTo(TimeSpan.FromMinutes(11)));
            Assert.That(_game.TimePulse.Ticklength, Is.Not.EqualTo(before));

            await host.DisconnectAsync();
            await guest.DisconnectAsync();
        }

        [Test]
        public async Task WrongOrMissingToken_IsRefused_AndGameMasterIsUnreachable()
        {
            var c = NewClient();
            Assert.That((await c.ConnectAsync(new ConnectRequest { FactionId = _human })).Success, Is.False);
            Assert.That((await c.ConnectAsync(new ConnectRequest { FactionId = _human, Credential = "nope" })).Success, Is.False);
            Assert.That((await c.ConnectAsync(new ConnectRequest { FactionId = _human, Credential = _tokens.GetOrCreate(_grey) })).Success, Is.False,
                "another faction's token does not bind this one");
            Assert.That((await c.ConnectAsync(new ConnectRequest
            {
                FactionId = _game.GameMasterFaction.Id,
                Credential = ConnectRequest.SpaceMasterCredential,
            })).Success, Is.False);
            Assert.That((await c.ConnectAsync(new ConnectRequest { Credential = _tokens.GetOrCreate(_human) })).Success, Is.False,
                "no faction named: the server never picks one for a network client");
        }

        [Test]
        public async Task Reconnect_WithTheToken_ReplacesTheOldConnection()
        {
            var first = await Join(_human);
            var oldSession = first.Session;
            var second = await Join(_human);

            Assert.That(second.Session.SessionId, Is.Not.EqualTo(oldSession.SessionId));
            SpinWait.SpinUntil(() => !_server.IsValidSession(oldSession), 3000);
            Assert.That(_server.IsValidSession(oldSession), Is.False, "the old session is dead");
            Assert.That(_server.IsValidSession(second.Session), Is.True);
            await second.DisconnectAsync();
        }

        [Test]
        public async Task Lobby_ListsClaimableSlots_AndNothingElse()
        {
            var remote = new RemoteGameServer("127.0.0.1", _host.Port);
            var lobby = await remote.GetLobbyAsync();
            Assert.That(lobby, Is.Not.Null);
            Assert.That(lobby!.Slots.Select(s => s.FactionId), Is.EquivalentTo(new[] { _human, _grey }));
            Assert.That(lobby.Slots.All(s => !s.Claimed), Is.True);

            var a = await Join(_human);
            lobby = await remote.GetLobbyAsync();
            Assert.That(lobby!.Slots.Single(s => s.FactionId == _human).Claimed, Is.True);
            Assert.That(WireJson.Serialize(lobby), Does.Not.Contain(_tokens.GetOrCreate(_human)));
            await a.DisconnectAsync();
        }

        [Test]
        public async Task DroppedConnection_FreesTheSlot()
        {
            var a = await Join(_human);
            var session = a.Session;
            await a.DisconnectAsync();
            SpinWait.SpinUntil(() => !_server.IsValidSession(session), 3000);
            Assert.That(_server.IsValidSession(session), Is.False);
            var again = await Join(_human);
            Assert.That(again.IsConnected, Is.True);
        }

        [Test]
        public async Task OversizedAndGarbageFrames_DropTheConnection_NotTheServer()
        {
            using (var tcp = new TcpClient())
            {
                await tcp.ConnectAsync("127.0.0.1", _host.Port);
                var s = tcp.GetStream();
                await s.WriteAsync(new byte[] { 0x7f, 0xff, 0xff, 0xff, 1, 2, 3 });   // claims a ~2 GB frame
                var buf = new byte[16];
                int n = await s.ReadAsync(buf, new CancellationTokenSource(3000).Token);
                Assert.That(n, Is.EqualTo(0), "server closes the connection");
            }
            using (var tcp = new TcpClient())
            {
                await tcp.ConnectAsync("127.0.0.1", _host.Port);
                var s = tcp.GetStream();
                var junk = System.Text.Encoding.UTF8.GetBytes("not json at all");
                await s.WriteAsync(new byte[] { 0, 0, 0, (byte)junk.Length }.Concat(junk).ToArray());
                var n = await s.ReadAsync(new byte[16], new CancellationTokenSource(3000).Token);
                Assert.That(n, Is.EqualTo(0));
            }
            // And a commands frame before connecting is ignored (no session yet).
            using (var tcp = new TcpClient())
            {
                await tcp.ConnectAsync("127.0.0.1", _host.Port);
                var s = tcp.GetStream();
                await WireFraming.WriteAsync(s, new WireFrame
                {
                    Op = WireOp.Command, Id = 1,
                    Body = JsonSerializer.SerializeToElement(new RenameCommand(_colony.Id, "pre-auth"), typeof(GameCommand), WireJson.Options),
                });
                await Task.Delay(200);
            }
            Assert.That(Pulsar4X.Extensions.EntityExtensions.GetName(_colony, _human), Is.Not.EqualTo("pre-auth"));
            var ok = await Join(_human);
            Assert.That(ok.IsConnected, Is.True, "the server still serves");
        }

        [Test]
        public async Task PerSessionFocus_OnlyWatchersGetThatSystemsClock()
        {
            var a = await Join(_human);
            var b = await Join(_grey);
            string sol = _game.Systems[0].ID;

            await a.SetSystemFocusAsync(sol);
            await b.SetSystemFocusAsync(sol);   // Grey does not know Sol: refused
            // The host reads the focus only after it has sent the whole initial state, so wait for it.
            Assert.That(() => SubsFocus(a.Session), Is.EqualTo(sol).After(10000, 50));
            await Task.Delay(300);
            Assert.That(SubsFocus(b.Session), Is.Null);

            await a.SetSystemFocusAsync(null);
            Assert.That(() => SubsFocus(a.Session), Is.Null.After(10000, 50));
        }

        private string? SubsFocus(PlayerSession s)
        {
            var field = typeof(EngineGameServer).GetField("_focusBySession", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var dict = (System.Collections.Generic.Dictionary<Guid, string>)field.GetValue(_server)!;
            lock (typeof(EngineGameServer)) { }
            return dict.TryGetValue(s.SessionId, out var id) ? id : null;
        }
    }
}
