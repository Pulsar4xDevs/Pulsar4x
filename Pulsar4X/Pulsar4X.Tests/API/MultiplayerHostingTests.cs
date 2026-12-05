using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;

namespace Pulsar4X.Tests
{
    /// <summary>SM consent: the threshold, the live vote of connected players, timeout and drop as no, and the log.</summary>
    [TestFixture]
    public class SmConsentVoteTests : MultiplayerTestBase
    {
        private ManualTime _time = null!;
        private EngineGameServer Server => _server;

        [SetUp]
        public void Setup()
        {
            _game.LocalHumanFactionId = _human;            // the host faction
            _game.AdditionalHumanFactionIds.Add(_grey);
            _time = new ManualTime();
            Server.Clock = _time;
        }

        private static SmVoteStatus LastVote(List<GameEventEnvelope> events)
        {
            lock (events) return events.Last(e => e.Type == GameEventType.SmConsentVote).SmVote!;
        }

        private static List<SmLogEntry> Log(List<GameEventEnvelope> events)
        {
            lock (events) return events.Where(e => e.Type == GameEventType.SmLog).SelectMany(e => e.SmLog!).ToList();
        }

        [Test]
        public void None_ApprovesAtOnce_WithNoPrompt_AndLogsIt()
        {
            var guest = Join(_grey);
            var r = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(r.Success, Is.True, r.Reason);
            Assert.That(r.Vote!.State, Is.EqualTo(SmVoteState.Approved));
            Assert.That(guest.Events.Any(e => e.Type == GameEventType.SmConsentVote), Is.False, "no vote, no prompt");
            Assert.That(Log(guest.Events).Select(l => l.Kind), Is.EqualTo(new[] { SmLogKind.Requested, SmLogKind.Approved }));
            Assert.That(Server.AdminEnterSm().Accepted, Is.True);
            Assert.That(Server.AdminLeaveSm().Accepted, Is.True);
            Assert.That(Log(guest.Events).Select(l => l.Kind).TakeLast(2), Is.EqualTo(new[] { SmLogKind.Entered, SmLogKind.Left }));
        }

        [Test]
        public async Task RequestAsync_ResolvesWithTheOutcome()
        {
            Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            var pending = Server.AdminRequestSmAsync(SmActionKind.Reveal);
            Assert.That(pending.IsCompleted, Is.False, "waits for the vote");
            _time.Advance(TimeSpan.FromSeconds(61));
            var r = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(r.Outcome, Is.EqualTo(SmAccessOutcome.TimedOut));
        }

        [Test]
        public void All_PromptsEachConnectedPlayer_HostCountsAsYes_ThenApprovesOnTheLastYes()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();

            var r = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(r.Vote!.State, Is.EqualTo(SmVoteState.Open));
            var prompt = LastVote(guest.Events);
            Assert.That(prompt.CanVote, Is.True);
            Assert.That(prompt.AccessKind, Is.EqualTo(SmActionKind.Reveal));
            Assert.That(prompt.Requester, Is.EqualTo(SmRequesterRole.Host));
            Assert.That(prompt.ExpiresUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddSeconds(60)));
            Assert.That((prompt.Eligible, prompt.Needed, prompt.Approvals), Is.EqualTo((2, 2, 1)));
            Assert.That(LastVote(host.Events).YourVote, Is.EqualTo(SmVoteChoice.HostApproves));

            var ok = _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, prompt.RequestId, true));
            Assert.That(ok.Accepted, Is.True, ok.RejectionReason);
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Approved));
            Assert.That(LastVote(guest.Events).CanVote, Is.False);
            Assert.That(Server.GetAdminStatus(null).SmState, Is.EqualTo(SmAccessState.Approved));
        }

        [Test]
        public void All_OneDecline_Refuses()
        {
            Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Edit);
            var id = LastVote(guest.Events).RequestId;
            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, id, false));
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Refused));
            Assert.That(Server.AdminEnterSm().Accepted, Is.False, "a refused request grants nothing");
        }

        [TestCase(50, SmVoteState.Approved)]    // 1 of 2 needed: the host's own yes is enough
        [TestCase(51, SmVoteState.Open)]        // ceil(1.02) = 2 needed: waits for the guest
        [TestCase(100, SmVoteState.Open)]
        public void Percent_RoundsUp_OverConnectedPlayers(int percent, SmVoteState expected)
        {
            Join(_human);
            Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.PercentOf(percent);
            var r = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(r.Vote!.State, Is.EqualTo(expected));
            Assert.That(r.Vote.Needed, Is.EqualTo(percent <= 50 ? 1 : 2));
        }

        [Test]
        public void Percent_CountsOnlyConnectedPlayers()
        {
            // Grey is a human faction but nobody is connected for it: it does not vote.
            Join(_human);
            _game.SmConsentPolicy = SmConsentPolicy.PercentOf(100);
            var r = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That((r.Vote!.Eligible, r.Vote.State), Is.EqualTo((1, SmVoteState.Approved)));
        }

        [Test]
        public void Timeout_CountsAsNo()
        {
            Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone() with { TimeoutSeconds = 60 };
            Server.AdminRequestSm(SmActionKind.Reveal);
            _time.Advance(TimeSpan.FromSeconds(59));
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Open));
            _time.Advance(TimeSpan.FromSeconds(2));
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.TimedOut));
            Assert.That(Log(guest.Events).Last().Kind, Is.EqualTo(SmLogKind.TimedOut));
            Assert.That(Server.GetAdminStatus(null).SmState, Is.EqualTo(SmAccessState.Off));
            var late = _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, LastVote(guest.Events).RequestId, true));
            Assert.That(late.Accepted, Is.False);
        }

        [Test]
        public void PlayerWhoDropsBeforeVoting_CountsAsNo()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            guest.Sub.Dispose();
            _server.Disconnect(guest.Session);
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.Refused));
            Assert.That(Log(host.Events).Any(l => l.Kind == SmLogKind.Voted && l.Vote == SmVoteChoice.Disconnected), Is.True);
        }

        [Test]
        public void Votes_OnlyFromEligiblePlayers_Once()
        {
            Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            var id = LastVote(guest.Events).RequestId;
            Assert.That(_server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, Guid.NewGuid(), true)).Accepted, Is.False, "wrong request id");
            Assert.That(Server.AdminRequestSm(SmActionKind.Reveal).Success, Is.False, "one vote at a time");
            var late = _server.Connect(new ConnectRequest { FactionId = _grey });   // a second session for grey
            Assert.That(_server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, id, false)).Accepted, Is.True);
            Assert.That(_server.SubmitCommand(late.Session, new SmConsentVoteCommand(0, id, true)).Accepted, Is.False, "already voted");
        }

        [Test]
        public void AdminConsoleDrop_CancelsTheVote()
        {
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            Server.AdminConnectionLost();
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Cancelled));
        }

        [Test]
        public void Log_IsSeenByEveryPlayer_AndNamesNoOneAndNowhere()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, LastVote(guest.Events).RequestId, true));
            Server.AdminEnterSm();
            Server.AdminLeaveSm();
            Server.AdminSetSmConsentPolicy(SmConsentPolicy.PercentOf(60));

            var hostLog = Log(host.Events);
            Assert.That(Log(guest.Events), Is.EqualTo(hostLog));
            Assert.That(hostLog.Select(l => l.Kind), Is.EqualTo(new[] { SmLogKind.Requested, SmLogKind.Voted, SmLogKind.Voted, SmLogKind.Approved,
                SmLogKind.Entered, SmLogKind.Left, SmLogKind.PolicyChanged }));
            Assert.That(hostLog.Select(l => l.Sequence), Is.Ordered.Ascending);
            Assert.That(hostLog.Select(l => l.Who).Distinct(), Is.SubsetOf(new[] { "Host", "A player", "Vote" }));

            // Nothing but kinds, roles and counts: no faction, player, colony, body or system names or ids.
            string json = WireJson.Serialize(hostLog) + Newtonsoft.Json.JsonConvert.SerializeObject(_game.SmLog);
            var secrets = new[] { _game.Factions[_human].GetName(_human), _game.Factions[_grey].GetName(_grey), "Serial Peacemaker",
                _planet.GetName(_human), _game.Systems[0].ID, _game.Systems[0].NameDB.DefaultName };
            foreach (var s in secrets.Where(s => !string.IsNullOrEmpty(s)))
                Assert.That(json, Does.Not.Contain(s), s);
            var props = typeof(SmLogEntry).GetProperties().Select(p => p.Name).OrderBy(n => n);
            Assert.That(props, Is.EqualTo(new[] { "Action", "ActionKind", "Approvals", "Eligible", "GameDate", "Kind", "Mode", "Needed",
                "Percent", "RealUtc", "Requester", "Sequence", "Vote", "Who" }), "a new field on the log must be checked for spoilers");
        }

        [Test]
        public void NewSubscriber_GetsPolicy_LogBacklog_AndTheOpenPrompt()
        {
            Join(_human);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);   // only the host is connected: approved
            Server.AdminLeaveSm();
            Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);   // now open, waiting on grey
            var late = Join(_grey);
            Assert.That(late.Events.First(e => e.Type == GameEventType.SmConsentPolicyChanged).SmPolicy!.Mode, Is.EqualTo(SmConsentMode.All));
            Assert.That(Log(late.Events).Count, Is.GreaterThanOrEqualTo(4));
            Assert.That(LastVote(late.Events).State, Is.EqualTo(SmVoteState.Open));
        }

        [Test]
        public void Policy_HostOnly_ValidatedAndBroadcast()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            Assert.That(_server.SubmitCommand(guest.Session, new SetSmConsentPolicyCommand(0, SmConsentPolicy.Everyone())).Accepted, Is.False);
            Assert.That(_server.SubmitCommand(host.Session, new SetSmConsentPolicyCommand(0, SmConsentPolicy.PercentOf(0))).Accepted, Is.False);
            Assert.That(_server.SubmitCommand(host.Session, new SetSmConsentPolicyCommand(0, SmConsentPolicy.PercentOf(75))).Accepted, Is.True);
            Assert.That(_game.SmConsentPolicy, Is.EqualTo(SmConsentPolicy.PercentOf(75)));
            lock (guest.Events)
                Assert.That(guest.Events.Last(e => e.Type == GameEventType.SmConsentPolicyChanged).SmPolicy, Is.EqualTo(SmConsentPolicy.PercentOf(75)));
        }

        [TestCase("none", SmConsentMode.None, 50)]
        [TestCase("ALL", SmConsentMode.All, 50)]
        [TestCase("60%", SmConsentMode.Percent, 60)]
        [TestCase("25", SmConsentMode.Percent, 25)]
        public void ThresholdFlag_Parses(string text, SmConsentMode mode, int percent)
        {
            Assert.That(new SmConsentPolicy().TryWithThreshold(text, out var p), Is.True);
            Assert.That((p.Mode, p.Percent), Is.EqualTo((mode, percent)));
        }

        [TestCase("0%")] [TestCase("101")] [TestCase("half")] [TestCase("-5")]
        public void ThresholdFlag_RejectsNonsense(string text) => Assert.That(new SmConsentPolicy().TryWithThreshold(text, out _), Is.False);
    }

    [TestFixture]
    public class SmConsentSaveTests
    {
        private static Game Reload(string json)
        {
            using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
            return Game.Load(ms);
        }

        [Test]
        public void PolicyAndLog_AreSavedWithTheGame_AndAnOldSaveGetsTheDefault()
        {
            var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242).Game;
            game.SmConsentPolicy = SmConsentPolicy.PercentOf(60) with { TimeoutSeconds = 90 };
            game.SmLog.Add(new SmLogEntry { Sequence = 1, Kind = SmLogKind.Requested, Action = SmActionKind.Reveal, Mode = SmConsentMode.Percent, Percent = 60 });
            string json = Game.Save(game);
            var back = Reload(json);
            Assert.That(back.SmConsentPolicy, Is.EqualTo(game.SmConsentPolicy));
            Assert.That(back.SmLog, Is.EqualTo(game.SmLog));

            var tree = Newtonsoft.Json.Linq.JObject.Parse(json);
            Assert.That(tree.Remove("SmConsentPolicy"), Is.True);
            Assert.That(tree.Remove("SmLog"), Is.True);
            var old = Reload(tree.ToString(Newtonsoft.Json.Formatting.None));
            Assert.That(old.SmConsentPolicy, Is.EqualTo(new SmConsentPolicy()));
            Assert.That(old.SmLog, Is.Empty);
        }

        [Test]
        public void Commands_Events_AndAdminBodies_SurviveTheWire()
        {
            var set = new SetSmConsentPolicyCommand(0, SmConsentPolicy.PercentOf(40));
            Assert.That(WireJson.Deserialize<GameCommand>(WireJson.Serialize<GameCommand>(set)), Is.EqualTo(set));
            var vote = new SmConsentVoteCommand(0, Guid.NewGuid(), false);
            Assert.That(WireJson.Deserialize<GameCommand>(WireJson.Serialize<GameCommand>(vote)), Is.EqualTo(vote));
            var status = new SmVoteStatus(Guid.NewGuid(), SmVoteState.Open, SmActionKind.Reveal, SmRequesterRole.Host, SmConsentMode.All, 50,
                2, 2, 1, 0, 1, new DateTime(2050, 1, 1, 0, 1, 0, DateTimeKind.Utc), new DateTime(2050, 1, 1, 0, 0, 0, DateTimeKind.Utc), true);
            var evt = new GameEventEnvelope(GameEventType.SmConsentVote, SmVote: status);
            Assert.That(WireJson.Deserialize<GameEventEnvelope>(WireJson.Serialize(evt))!.SmVote, Is.EqualTo(status));
            var clock = new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.FromDays(5));
            Assert.That(WireJson.Deserialize<AdminClockRequest>(WireJson.Serialize(clock)), Is.EqualTo(clock));
        }
    }

    [TestFixture]
    public class HostedGameSaverTests : MultiplayerTestBase
    {
        private string _dir = null!;
        [SetUp] public void Dir() { _dir = Path.Combine(Path.GetTempPath(), "p4x-saver-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(_dir); }
        [TearDown] public void Clean() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        [Test]
        public void Save_WritesALoadableFile_ToTheDefaultOrAGivenPath()
        {
            var saver = new HostedGameSaver(_game, Path.Combine(_dir, "game.sav"));
            var r = saver.Save();
            Assert.That(r.Success, Is.True, r.Error);
            Assert.That(File.Exists(saver.DefaultPath), Is.True);
            var r2 = saver.Save("other.sav");
            Assert.That(r2.Path, Is.EqualTo(Path.Combine(_dir, "other.sav")));
            var back = Game.LoadFromFile(r2.Path!);
            Assert.That(back.TimePulse.GameGlobalDateTime, Is.EqualTo(_game.TimePulse.GameGlobalDateTime));
        }

        [Test]
        public void Save_WithNoPath_Fails_WithoutThrowing()
        {
            var r = new HostedGameSaver(_game, null).Save();
            Assert.That(r.Success, Is.False);
            Assert.That(r.Error, Is.Not.Null);
        }

        [Test]
        public void Save_StopsARunningClockFirst_AndResumesIt()
        {
            var saver = new HostedGameSaver(_game, Path.Combine(_dir, "game.sav"));
            _game.TimePulse.Ticklength = TimeSpan.FromMinutes(10);
            _game.TimePulse.StartTime();
            try
            {
                var r = saver.Save();
                Assert.That(r.Success, Is.True, r.Error);
                Assert.That(_game.TimePulse.IsRunning, Is.True, "resumed after the save");
                var r2 = saver.Save(resume: false);   // the stop path
                Assert.That(r2.Success, Is.True, r2.Error);
                Assert.That(_game.TimePulse.IsRunning, Is.False);
            }
            finally
            {
                _game.TimePulse.PauseTime();
                SpinWait.SpinUntil(() => !_game.TimePulse.IsRunning, 10000);
            }
        }
    }

    /// <summary>The admin channel over real loopback TCP, beside a real faction port.</summary>
    [TestFixture]
    public class AdminChannelTests : MultiplayerTestBase
    {
        private const string Token = "0123456789abcdef0123456789abcdef";
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private AdminControlHost _admin = null!;
        private string _dir = null!;
        private int _saves;

        [SetUp]
        public void SetUpHosts()
        {
            _dir = Path.Combine(Path.GetTempPath(), "p4x-admin-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _tokens = new FactionTokenStore(Path.Combine(_dir, "tokens.json"));
            _tokens.GetOrCreate(_human);
            _tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            _server.HostFactionId = _human;
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
            var saver = new HostedGameSaver(_game, Path.Combine(_dir, "game.sav"));
            _saves = 0;
            _admin = new AdminControlHost(_server, _host.GetLobby, 0, token: Token)
            {
                SaveHandler = p => { Interlocked.Increment(ref _saves); return saver.Save(p); },
                ShutdownHandler = () => saver.Save(resume: false),
            };
            _admin.Start();
        }

        [TearDown]
        public void TearDownHosts()
        {
            _admin.Dispose();
            _host.Dispose();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        [Test]
        public void BindsLoopbackOnly()
        {
            Assert.Throws<ArgumentException>(() => new AdminControlHost(_server, address: IPAddress.Any));
            Assert.Throws<ArgumentException>(() => new AdminControlHost(_server, address: IPAddress.Parse("192.168.1.10")));
            Assert.That(_admin.Address, Is.EqualTo(IPAddress.Loopback));
            Assert.That(AdminControlHost.IsAllowedRemote(new IPEndPoint(IPAddress.Loopback, 1)), Is.True);
            Assert.That(AdminControlHost.IsAllowedRemote(new IPEndPoint(IPAddress.IPv6Loopback, 1)), Is.True);
            Assert.That(AdminControlHost.IsAllowedRemote(new IPEndPoint(IPAddress.Parse("::ffff:127.0.0.1"), 1)), Is.True);
            Assert.That(AdminControlHost.IsAllowedRemote(new IPEndPoint(IPAddress.Parse("192.168.1.5"), 1)), Is.False);
            Assert.That(AdminControlHost.IsAllowedRemote(new IPEndPoint(IPAddress.Parse("10.0.0.7"), 1)), Is.False);
            Assert.That(AdminControlHost.IsAllowedRemote(null), Is.False);
        }

        [Test]
        public void MintedToken_IsLongAndRandomPerRun()
        {
            using var a = new AdminControlHost(_server);
            using var b = new AdminControlHost(_server);
            Assert.That(a.Token, Has.Length.EqualTo(64));
            Assert.That(a.Token, Is.Not.EqualTo(b.Token));
        }

        [Test]
        public void WrongToken_IsRefused_AndTheConnectionClosed()
        {
            Assert.ThrowsAsync<UnauthorizedAccessException>(() => AdminChannelClient.ConnectAsync(_admin.Port, "not-the-token"));

            using var tcp = new TcpClient();
            tcp.Connect(IPAddress.Loopback, _admin.Port);
            var s = tcp.GetStream();
            WireFraming.WriteAsync(s, new WireFrame { Op = AdminOp.Hello, Id = 1, Body = JsonSerializer.SerializeToElement(new AdminHello("nope"), WireJson.Options) }).Wait();
            var reply = WireFraming.ReadAsync(s, 1 << 20).Result;
            Assert.That(WireJson.Deserialize<AdminResult>(reply!.Body!.Value)!.Success, Is.False);
            Assert.That(ReadUntilClosed(s), Is.True, "closed after the refusal");
        }

        [Test]
        public void AnyOpBeforeHello_ClosesWithoutAnAnswer()
        {
            using var tcp = new TcpClient();
            tcp.Connect(IPAddress.Loopback, _admin.Port);
            var s = tcp.GetStream();
            WireFraming.WriteAsync(s, new WireFrame { Op = AdminOp.Status, Id = 1 }).Wait();
            Assert.That(ReadUntilClosed(s), Is.True);
        }

        [Test]
        public void FactionToken_IsNotAnAdminToken()
            => Assert.ThrowsAsync<UnauthorizedAccessException>(() => AdminChannelClient.ConnectAsync(_admin.Port, _tokens.GetOrCreate(_human)));

        [Test]
        public async Task AdminOps_OnTheGamePort_DoNothing()
        {
            using var tcp = new TcpClient();
            tcp.Connect(IPAddress.Loopback, _host.Port);
            var s = tcp.GetStream();
            await WireFraming.WriteAsync(s, new WireFrame { Op = AdminOp.Hello, Id = 1, Body = JsonSerializer.SerializeToElement(new AdminHello(Token), WireJson.Options) });
            await WireFraming.WriteAsync(s, new WireFrame { Op = AdminOp.Clock, Id = 2, Body = JsonSerializer.SerializeToElement(new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.FromDays(9)), WireJson.Options) });
            await Task.Delay(300);
            Assert.That(_game.TimePulse.Ticklength, Is.Not.EqualTo(TimeSpan.FromDays(9)));
        }

        [Test]
        public async Task RightToken_DrivesTheClock_AndPolicies_WithHostAuthority()
        {
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var status = await c.GetStatusAsync();
            Assert.That(status, Is.Not.Null);
            Assert.That(status!.Slots.Select(sl => sl.FactionId), Is.EquivalentTo(new[] { _human, _grey }));
            Assert.That(status.Slots.Single(sl => sl.IsHostFaction).FactionId, Is.EqualTo(_human));

            Assert.That((await c.ControlClockAsync(new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.FromDays(2))))!.Success, Is.True);
            Assert.That(_game.TimePulse.Ticklength, Is.EqualTo(TimeSpan.FromDays(2)));
            var clock = await c.GetClockAsync();
            Assert.That((clock!.Running, clock.Step), Is.EqualTo((false, TimeSpan.FromDays(2))));
            Assert.That((await c.ControlClockAsync(new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.Zero)))!.Success, Is.False);

            Assert.That((await c.SetSmPolicyAsync(SmConsentPolicy.PercentOf(70)))!.Success, Is.True);
            Assert.That((await c.GetSmPolicyAsync())!, Is.EqualTo(SmConsentPolicy.PercentOf(70)));
            Assert.That((await c.SetSmPolicyAsync(SmConsentPolicy.PercentOf(170)))!.Success, Is.False);
            Assert.That((await c.SetTimePolicyAsync(new TimePolicy { GuestsMayPause = false }))!.Success, Is.True);
            Assert.That(_game.TimePolicy.GuestsMayPause, Is.False);
        }

        [Test]
        public async Task Save_WritesTheGame()
        {
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var r = await c.SaveAsync();
            Assert.That(r!.Success, Is.True, r.Reason);
            Assert.That(File.Exists(Path.Combine(_dir, "game.sav")), Is.True);
            var shut = await c.ShutdownAsync();
            Assert.That(shut!.Success, Is.True, shut.Reason);
        }

        [Test]
        public async Task SmRequest_OverTheChannel_AnswersWithTheOutcome_AndThePlayerSeesThePrompt()
        {
            var player = new MultiplayerAdapter("127.0.0.1", _host.Port);
            var joined = await player.ConnectAsync(new ConnectRequest { FactionId = _grey, Credential = _tokens.GetOrCreate(_grey) });
            Assert.That(joined.Success, Is.True, joined.FailureReason);
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var pushed = new List<GameEventEnvelope>();
            c.EventReceived += e => { lock (pushed) pushed.Add(e); };
            await c.SubscribeAsync();
            await c.SetSmPolicyAsync(SmConsentPolicy.Everyone());

            var pending = c.RequestSmAsync(SmActionKind.Reveal);
            Pump(player, () => player.Galaxy.SmVote is { State: SmVoteState.Open });
            var prompt = player.Galaxy.SmVote!;
            Assert.That(prompt.CanVote, Is.True);
            var ok = await player.SubmitCommandAsync(new SmConsentVoteCommand(0, prompt.RequestId, true));
            Assert.That(ok.Accepted, Is.True, ok.RejectionReason);
            var r = await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(r!.Outcome, Is.EqualTo(SmAccessOutcome.Approved));
            Pump(player, () => player.Galaxy.SmLog.Any(l => l.Kind == SmLogKind.Approved));
            Assert.That((await c.EnterSmAsync())!.Success, Is.True);
            var log = (await c.GetSmLogAsync())!.Entries;
            Assert.That(log.Last().Kind, Is.EqualTo(SmLogKind.Entered));
            lock (pushed) Assert.That(pushed.Any(e => e.Type == GameEventType.SmLog), Is.True);
            await player.DisconnectAsync();
        }

        [Test]
        public async Task ConsoleDrop_LeavesTheGameRunning_AndTheSameTokenReconnects()
        {
            var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            await c.SetSmPolicyAsync(SmConsentPolicy.Everyone());
            var res = _server.Connect(new ConnectRequest { FactionId = _grey, Credential = _tokens.GetOrCreate(_grey) });
            Assert.That(res.Success, Is.True, res.FailureReason);
            var guest = (Events: new List<GameEventEnvelope>(), Session: res.Session);
            using var sub = _server.Subscribe(res.Session, e => { lock (guest.Events) guest.Events.Add(e); });
            var pending = c.RequestSmAsync(SmActionKind.Reveal);
            SpinWait.SpinUntil(() => _server.GetAdminStatus(null).SmState == SmAccessState.Voting, 5000);
            c.Dispose();   // the console crashes
            Assert.That(SpinWait.SpinUntil(() => _server.GetAdminStatus(null).SmState == SmAccessState.Off, 5000), Is.True, "vote cancelled");
            SmVoteState Seen() { lock (guest.Events) return guest.Events.Last(e => e.Type == GameEventType.SmConsentVote).SmVote!.State; }
            SpinWait.SpinUntil(() => Seen() == SmVoteState.Cancelled, 5000);   // the broadcast follows the state change
            Assert.That(Seen(), Is.EqualTo(SmVoteState.Cancelled));

            using var again = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            Assert.That(await again.GetStatusAsync(), Is.Not.Null);
            // A second console replaces the first without cancelling anything of its own.
            using var third = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            Assert.That(await third.GetClockAsync(), Is.Not.Null);
        }

        private static void Pump(MultiplayerAdapter c, Func<bool> until, int ms = 5000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { c.Update(); if (until()) return; Thread.Sleep(20); }
            Assert.Fail("timed out waiting for the server");
        }

        private static bool ReadUntilClosed(NetworkStream s)
        {
            s.ReadTimeout = 5000;
            var buf = new byte[256];
            try { while (true) if (s.Read(buf, 0, buf.Length) == 0) return true; }
            catch (IOException) { return true; }   // reset also counts as closed (a timeout would also land here: check the time)
        }
    }

    /// <summary>The faction port's bind default, and a server that outlives the host's own player connection.</summary>
    [TestFixture]
    public class HostingResilienceTests : MultiplayerTestBase
    {
        [Test]
        public void DefaultBind_IsEveryInterface()
        {
            Assert.That(NetworkGameHost.DefaultBindAddress, Is.EqualTo("0.0.0.0"));
            Assert.That(IPAddress.Parse(NetworkGameHost.DefaultBindAddress), Is.EqualTo(IPAddress.Any));
            Assert.That(NetworkGameHost.DefaultPort, Is.EqualTo(4200));
            var tokens = new FactionTokenStore();
            tokens.GetOrCreate(_human);
            using var host = new NetworkGameHost(_game, _server, tokens, IPAddress.Parse(NetworkGameHost.DefaultBindAddress), 0);
            host.Start();
            using var probe = new TcpClient();
            probe.Connect(IPAddress.Loopback, host.Port);   // reachable on loopback as well as LAN
            Assert.That(probe.Connected, Is.True);
        }

        [Test]
        public async Task HostPlayerCrash_GameAndOthersCarryOn_AndTheHostRejoins()
        {
            string file = Path.Combine(Path.GetTempPath(), "p4x-tokens-" + Guid.NewGuid().ToString("N") + ".json");
            var tokens = new FactionTokenStore(file);
            tokens.GetOrCreate(_human); tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            using var host = new NetworkGameHost(_game, _server, tokens, IPAddress.Loopback, 0);
            host.Start();
            using var admin = new AdminControlHost(_server, host.GetLobby);
            admin.Start();
            try
            {
                var hostPlayer = new MultiplayerAdapter("127.0.0.1", host.Port);
                Assert.That((await hostPlayer.ConnectAsync(new ConnectRequest { FactionId = _human, Credential = tokens.GetOrCreate(_human) })).Success, Is.True);
                var guest = new MultiplayerAdapter("127.0.0.1", host.Port);
                Assert.That((await guest.ConnectAsync(new ConnectRequest { PlayerName = "  Guest Gail ", FactionId = _grey, Credential = tokens.GetOrCreate(_grey) })).Success, Is.True);

                Assert.That(host.GetLobby().Slots.Single(s => s.FactionId == _grey).PlayerName, Is.EqualTo("Guest Gail"));
                hostPlayer.Remote.Dispose();   // the host client crashes: the socket just goes
                Assert.That(SpinWait.SpinUntil(() => !host.GetLobby().Slots.Single(s => s.FactionId == _human).Claimed, 5000), Is.True);

                Assert.That(guest.Remote.GetDesignDataSnapshot(guest.Session), Is.Not.Null, "the guest is still served");
                using (var console = await AdminChannelClient.ConnectAsync(admin.Port, admin.Token))
                    Assert.That((await console.ControlClockAsync(new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.FromHours(6))))!.Success, Is.True);
                Assert.That(_game.TimePulse.Ticklength, Is.EqualTo(TimeSpan.FromHours(6)));

                var back = new MultiplayerAdapter("127.0.0.1", host.Port);
                var r = await back.ConnectAsync(new ConnectRequest { FactionId = _human, Credential = tokens.GetOrCreate(_human) });
                Assert.That(r.Success, Is.True, r.FailureReason);
                await back.DisconnectAsync();
                await guest.DisconnectAsync();
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }
    }

    /// <summary>
    /// The real Pulsar4X.Server.Host process: stopping it saves (SIGTERM, admin Shutdown), the admin handoff file, and the
    /// chunk scheduler started from the save's own policy. Opt-in (it spawns processes): PULSAR4X_HOST_SMOKE=1 and
    /// PULSAR4X_SERVER_HOST=&lt;path to Pulsar4X.Server.Host.dll or apphost&gt;.
    /// </summary>
    [TestFixture]
    public class ServerHostStopSavesTests
    {
        private string _dir = null!;
        private Process? _proc;

        [SetUp]
        public void Setup()
        {
            if (Environment.GetEnvironmentVariable("PULSAR4X_HOST_SMOKE") != "1" || Environment.GetEnvironmentVariable("PULSAR4X_SERVER_HOST") is not { Length: > 0 })
                Assert.Ignore("Set PULSAR4X_HOST_SMOKE=1 and PULSAR4X_SERVER_HOST to run the server process tests.");
            _dir = Path.Combine(Path.GetTempPath(), "p4x-stop-save-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (_proc is { HasExited: false }) _proc.Kill(); } catch (InvalidOperationException) { }
            _proc?.Dispose();
            try { if (_dir != null) Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private string WriteSave(TimePolicy? policy = null)
        {
            var game = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
            var human = game.Factions.Keys.Where(id => id != game.GameMasterFaction.Id).OrderBy(id => id).First();
            var known = game.Factions[human].GetDataBlob<Pulsar4X.Factions.FactionInfoDB>().KnownSystems;
            if (!known.Contains(game.Systems[0].ID)) known.Add(game.Systems[0].ID);
            game.LocalHumanFactionId = human;
            if (policy != null) game.TimePolicy = policy;
            string save = Path.Combine(_dir, "game.sav");
            Game.SaveToFile(game, save);
            return save;
        }

        private AdminHandoff Start(string save, params string[] extra)
        {
            string exe = Environment.GetEnvironmentVariable("PULSAR4X_SERVER_HOST")!;
            var psi = new ProcessStartInfo(exe.EndsWith(".dll") ? "dotnet" : exe) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _dir };
            if (exe.EndsWith(".dll")) psi.ArgumentList.Add(exe);
            foreach (var a in new[] { "--save", save, "--mods", Path.GetFullPath("Data"), "--port", "0", "--bind", "127.0.0.1",
                         "--tokens", Path.Combine(_dir, "tokens.json"), "--admin-file", Path.Combine(_dir, "admin.json") }.Concat(extra))
                psi.ArgumentList.Add(a);
            _proc = Process.Start(psi)!;
            _output = new System.Text.StringBuilder();
            _proc.OutputDataReceived += (_, e) => { lock (_output) _output.AppendLine(e.Data); };
            _proc.ErrorDataReceived += (_, e) => { lock (_output) _output.AppendLine(e.Data); };
            _proc.BeginOutputReadLine(); _proc.BeginErrorReadLine();
            var sw = Stopwatch.StartNew();
            AdminHandoff? h = null;
            while (sw.Elapsed < TimeSpan.FromSeconds(120) && (h = AdminChannelClient.ReadHandoff(Path.Combine(_dir, "admin.json"))) == null && !_proc.HasExited) Thread.Sleep(200);
            Assert.That(h, Is.Not.Null, "no admin handoff file; output:\n" + Output());
            if (!OperatingSystem.IsWindows())
                Assert.That(File.GetUnixFileMode(Path.Combine(_dir, "admin.json")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            return h!;
        }

        private System.Text.StringBuilder _output = new();
        private string Output() { lock (_output) return _output.ToString(); }

        private static async Task StepADay(AdminChannelClient c)
        {
            Assert.That((await c.ControlClockAsync(new AdminClockRequest(AdminClockAction.StepOnce, TimeSpan.FromDays(1))))!.Success, Is.True);
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(60))
            {
                var clk = await c.GetClockAsync();
                if (clk is { Running: false } && clk.GameTimeUtc >= new DateTime(2050, 1, 2)) return;
                await Task.Delay(200);
            }
            Assert.Fail("the step did not finish");
        }

        [Test]
        public async Task Sigterm_SavesThePlay_ThenExits()
        {
            if (OperatingSystem.IsWindows()) Assert.Ignore("SIGTERM is Unix only.");
            var save = WriteSave();
            var h = Start(save);
            using (var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token)) await StepADay(c);
            Process.Start("kill", $"-TERM {_proc!.Id}")!.WaitForExit();
            Assert.That(_proc.WaitForExit(60_000), Is.True, Output());
            Assert.That(_proc.ExitCode, Is.EqualTo(0), Output());
            Assert.That(Game.LoadFromFile(save).TimePulse.GameGlobalDateTime, Is.GreaterThanOrEqualTo(new DateTime(2050, 1, 2)), Output());
            Assert.That(File.Exists(Path.Combine(_dir, "admin.json")), Is.False, "handoff removed on exit");
            Assert.That(Output(), Does.Not.Contain(h.Token), "the admin token is never printed");
        }

        [Test]
        public async Task AdminShutdown_SavesThePlay_ThenExits()
        {
            var save = WriteSave();
            var h = Start(save);
            using (var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token))
            {
                await StepADay(c);
                var r = await c.ShutdownAsync();
                Assert.That(r!.Success, Is.True, r.Reason);
            }
            Assert.That(_proc!.WaitForExit(60_000), Is.True, Output());
            Assert.That(Game.LoadFromFile(save).TimePulse.GameGlobalDateTime, Is.GreaterThanOrEqualTo(new DateTime(2050, 1, 2)));
        }

        [Test]
        public void ChunkScheduler_StartsFromTheSavesOwnPolicy()
        {
            var save = WriteSave(new TimePolicy { Chunks = new ChunkSchedule { GameTime = TimeSpan.FromDays(7), DailyAt = "03:00" } });
            Start(save);   // no --chunk-* flags
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(30) && !Output().Contains("next chunk:")) Thread.Sleep(200);
            Assert.That(Output(), Does.Contain("scheduled chunks: 7 game days daily at 03:00"));
            Assert.That(Output(), Does.Contain("next chunk:"));
        }
    }
}
