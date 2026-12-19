using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using NUnit.Framework;
using Pulsar4X.Api.Net;
using Pulsar4X.Client.Hosting;
using Pulsar4X.Engine.Api;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>The pure pieces of in-client hosting (docs/plans/in-client-hosting.md): settings, the Server.Host command
    /// line, tokens, the server's output, addresses, the reattach record and the host console's view.</summary>
    [TestFixture]
    public class InClientHostingTests
    {
        private string _dir = null!;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "p4x-hosting-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }

        // ----- settings -----

        [Test]
        public void Defaults_bind_every_interface_on_4200_and_auto_join()
        {
            var s = new HostSettings();
            Assert.That(s.Port, Is.EqualTo(4200));
            Assert.That(s.Bind, Is.EqualTo("0.0.0.0"));
            Assert.That(s.AutoJoin, Is.True);
            Assert.That(s.Slots, Is.Null);
            Assert.That(s.Validate(), Is.Empty);
        }

        [TestCase(0)]
        [TestCase(65536)]
        [TestCase(-1)]
        public void Port_out_of_range_is_refused(int port)
            => Assert.That(new HostSettings { Port = port }.Validate(), Has.Some.Contains("port"));

        [TestCase("0.0.0.0", true)]
        [TestCase("127.0.0.1", true)]
        [TestCase("192.168.1.20", true)]
        [TestCase("::", true)]
        [TestCase("::1", true)]
        [TestCase("localhost", false)]
        [TestCase("1", false)]
        [TestCase("", false)]
        [TestCase("300.1.1.1", false)]
        public void Bind_must_be_an_ip_literal(string bind, bool ok)
            => Assert.That(HostSettings.IsValidBind(bind), Is.EqualTo(ok));

        [Test]
        public void Slots_must_be_the_saves_human_factions()
        {
            var humans = new[] { 3, 5 };
            Assert.That(new HostSettings { Slots = new[] { 3 } }.Validate(humans), Is.Empty);
            Assert.That(new HostSettings { Slots = new[] { 3, 9 } }.Validate(humans), Has.Some.Contains("9"));
            Assert.That(new HostSettings { Slots = new[] { 3, 3 } }.Validate(humans), Has.Some.Contains("twice"));
            Assert.That(new HostSettings { Slots = Array.Empty<int>() }.Validate(humans), Is.Not.Empty);
        }

        [Test]
        public void Auto_join_needs_a_name()
        {
            Assert.That(new HostSettings { PlayerName = " " }.Validate(), Is.Not.Empty);
            Assert.That(new HostSettings { PlayerName = " ", AutoJoin = false }.Validate(), Is.Empty);
        }

        [Test]
        public void Slots_text_parses()
        {
            Assert.That(HostSettings.TryParseSlots("3, 5", out var slots, out _), Is.True);
            Assert.That(slots, Is.EqualTo(new[] { 3, 5 }));
            Assert.That(HostSettings.TryParseSlots("  ", out slots, out _), Is.True);
            Assert.That(slots, Is.Null);
            Assert.That(HostSettings.TryParseSlots("3,x", out _, out var error), Is.False);
            Assert.That(error, Does.Contain("x"));
            Assert.That(HostSettings.TryParseSlots("-2", out _, out _), Is.False);
            Assert.That(HostSettings.FormatSlots(new[] { 3, 5 }), Is.EqualTo("3, 5"));
        }

        [Test]
        public void Draft_builds_or_reports()
        {
            var draft = new HostSettingsDraft { SlotsText = "4", Port = 5000 };
            var built = draft.TryBuild(new[] { 4 }, out var errors);
            Assert.That(errors, Is.Empty);
            Assert.That(built!.Slots, Is.EqualTo(new[] { 4 }));
            Assert.That(built.Port, Is.EqualTo(5000));

            draft.SlotsText = "nope";
            Assert.That(draft.TryBuild(null, out errors), Is.Null);
            Assert.That(errors, Is.Not.Empty);
        }

        // ----- Server.Host command line -----

        private static HostLaunch Launch(HostSettings? s = null)
            => new("/saves/a.sav", "/mods", "/hosting/a.tokens.json", "/hosting/server.log", s ?? new HostSettings());

        [Test]
        public void Arguments_pass_save_mods_port_bind_and_tokens()
        {
            var args = ServerHostCommand.BuildArguments(Launch());
            Assert.That(args, Is.EqualTo(new[]
            {
                "--save", "/saves/a.sav", "--mods", "/mods", "--port", "4200", "--bind", "0.0.0.0",
                "--tokens", "/hosting/a.tokens.json", "--admin-file", "/hosting/a.tokens.admin.json",
                "--sm-consent", "75%", "--sm-timeout", "60", "--sm-empty-wait", "1h", "--require-mod-hash",
            }));
        }

        [Test]
        public void Arguments_add_slots_only_when_narrowed()
        {
            var args = ServerHostCommand.BuildArguments(Launch(new HostSettings { Slots = new[] { 3, 5 }, RequireModHash = false, Port = 4321, Bind = " 127.0.0.1 " }));
            Assert.That(args, Is.EqualTo(new[]
            {
                "--save", "/saves/a.sav", "--mods", "/mods", "--port", "4321", "--bind", "127.0.0.1",
                "--tokens", "/hosting/a.tokens.json", "--admin-file", "/hosting/a.tokens.admin.json",
                "--sm-consent", "75%", "--sm-timeout", "60", "--sm-empty-wait", "1h", "--slots", "3,5",
            }));
        }

        [Test]
        public void Unix_start_execs_through_sh_into_the_log_file()
        {
            var cmd = ServerHostCommand.BuildStartCommand(new ServerHostExecutable("/bin/srv/Pulsar4X.Server.Host", false), Launch(), isWindows: false);
            Assert.That(cmd.FileName, Is.EqualTo("/bin/sh"));
            Assert.That(cmd.Arguments[0], Is.EqualTo("-c"));
            Assert.That(cmd.Arguments[1], Does.StartWith("exec \"$0\" \"$@\""));
            Assert.That(cmd.Arguments[1], Does.Contain("$PULSAR4X_HOST_LOG"));
            Assert.That(cmd.Arguments[2], Is.EqualTo("/bin/srv/Pulsar4X.Server.Host"));
            Assert.That(cmd.Arguments.Skip(3), Is.EqualTo(ServerHostCommand.BuildArguments(Launch())));
            Assert.That(cmd.LogPath, Is.EqualTo("/hosting/server.log"));
        }

        [Test]
        public void Dll_runs_under_the_dotnet_host_and_windows_starts_directly()
        {
            var dll = new ServerHostExecutable(@"C:\p\Pulsar4X.Server.Host.dll", true);
            var cmd = ServerHostCommand.BuildStartCommand(dll, Launch(), isWindows: true, dotnetHost: @"C:\dotnet\dotnet.exe");
            Assert.That(cmd.FileName, Is.EqualTo(@"C:\dotnet\dotnet.exe"));
            Assert.That(cmd.Arguments[0], Is.EqualTo(@"C:\p\Pulsar4X.Server.Host.dll"));
            Assert.That(cmd.Arguments.Skip(1), Is.EqualTo(ServerHostCommand.BuildArguments(Launch())));
            Assert.That(cmd.LogPath, Is.Null);

            var unix = ServerHostCommand.BuildStartCommand(new ServerHostExecutable("/p/Pulsar4X.Server.Host.dll", true), Launch(), false, "/usr/bin/dotnet");
            Assert.That(unix.Arguments[2], Is.EqualTo("/usr/bin/dotnet"));
            Assert.That(unix.Arguments[3], Is.EqualTo("/p/Pulsar4X.Server.Host.dll"));
        }

        [Test]
        public void Locate_finds_the_server_beside_the_client_or_in_a_sibling_build()
        {
            // --artifacts-path layout: artifacts/bin/Pulsar4X.Client.Host/debug
            string client = Path.Combine(_dir, "artifacts", "bin", "Pulsar4X.Client.Host", "debug");
            string server = Path.Combine(_dir, "artifacts", "bin", "Pulsar4X.Server.Host", "debug", "Pulsar4X.Server.Host.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(server)!);
            File.WriteAllText(server, "");
            var found = ServerHostCommand.Locate(client, File.Exists, isWindows: false);
            Assert.That(found, Is.EqualTo(new ServerHostExecutable(server, true)));

            // Classic layout: Pulsar4X.Client.Host/bin/Debug/net10.0, apphost preferred.
            string classicClient = Path.Combine(_dir, "src", "Pulsar4X.Client.Host", "bin", "Debug", "net10.0");
            string apphost = Path.Combine(_dir, "src", "Pulsar4X.Server.Host", "bin", "Debug", "net10.0", "Pulsar4X.Server.Host");
            Directory.CreateDirectory(Path.GetDirectoryName(apphost)!);
            File.WriteAllText(apphost, "");
            File.WriteAllText(apphost + ".dll", "");
            Assert.That(ServerHostCommand.Locate(classicClient, File.Exists, false), Is.EqualTo(new ServerHostExecutable(apphost, false)));

            // Beside the client wins; the override wins over everything (and is null when missing).
            string beside = Path.Combine(classicClient, "Pulsar4X.Server.Host.dll");
            Directory.CreateDirectory(classicClient);
            File.WriteAllText(beside, "");
            Assert.That(ServerHostCommand.Locate(classicClient, File.Exists, false)!.Path, Is.EqualTo(beside));
            Assert.That(ServerHostCommand.Locate(classicClient, File.Exists, false, overridePath: server)!.Path, Is.EqualTo(server));
            Assert.That(ServerHostCommand.Locate(classicClient, File.Exists, false, overridePath: "/nope/x.dll"), Is.Null);
            Assert.That(ServerHostCommand.Locate(Path.Combine(_dir, "elsewhere"), File.Exists, false), Is.Null);
        }

        // ----- tokens -----

        [Test]
        public void Reads_the_servers_token_file()
        {
            string path = Path.Combine(_dir, "t.json");
            var store = new FactionTokenStore(path);
            string a = store.GetOrCreate(3), b = store.GetOrCreate(5);
            var read = HostTokens.Read(path, out var error);
            Assert.That(error, Is.Null);
            Assert.That(read, Is.EquivalentTo(new Dictionary<int, string> { [3] = a, [5] = b }));
            Assert.That(HostTokens.Read(Path.Combine(_dir, "missing.json"), out _), Is.Empty);
            Assert.That(HostTokens.Parse("{\"x\":\"y\"}", out error), Is.Null);
            Assert.That(error, Is.Not.Null);
            Assert.That(HostTokens.Parse("not json", out _), Is.Null);
        }

        [Test]
        public void Tokens_are_masked_unless_shown()
        {
            string token = "0123456789abcdef0123456789abcdef0123456789abcdef";
            string masked = HostTokens.Display(token, reveal: false);
            Assert.That(masked, Is.EqualTo("0123••••••••cdef"));
            Assert.That(masked, Does.Not.Contain("456789"));
            Assert.That(HostTokens.Display(token, reveal: true), Is.EqualTo(token));
            Assert.That(HostTokens.Display("short", false), Does.Not.Contain("short"));
            Assert.That(HostTokens.Display(null, false), Is.EqualTo("(no token yet)"));
        }

        [Test]
        public void Invite_line_has_address_slot_and_token_only()
        {
            Assert.That(HostTokens.Invite("192.168.1.5", 4200, 3, "Blue Corp", "tok"),
                Is.EqualTo("Pulsar4X server 192.168.1.5:4200 - slot 3 (Blue Corp) - token tok"));
            Assert.That(HostTokens.FormatEndpoint("::1", 4200), Is.EqualTo("[::1]:4200"));
        }

        // ----- server output -----

        [Test]
        public void Parses_the_servers_console_lines()
        {
            var lines = new[]
            {
                "time policy: halt trigger = Any, response = Pause, guests may pause = True, max pause = none",
                "slot faction 3: token 0123abcd  (stored in /h/t.json)",
                "slot faction 5: token 4567abcd  (stored in /h/t.json)",
                "listening on 0.0.0.0:4200. Ctrl+C to stop.",
            };
            var summary = ServerHostLog.Summarize(lines);
            Assert.That(summary.ListeningOn, Is.EqualTo("0.0.0.0"));
            Assert.That(summary.ListeningPort, Is.EqualTo(4200));
            Assert.That(summary.Slots, Is.EqualTo(new[] { 3, 5 }));
            Assert.That(summary.Problems, Is.Empty);

            Assert.That(ServerHostLog.TryParseListening("listening on :::4300. Ctrl+C to stop.", out var bind, out var port), Is.True);
            Assert.That((bind, port), Is.EqualTo(("::", 4300)));

            var failed = ServerHostLog.Summarize(new[] { "could not start: This save has no human faction.", "faction 9 cannot be a player slot." });
            Assert.That(failed.Problems, Has.Count.EqualTo(2));
            Assert.That(failed.ListeningOn, Is.Null);
        }

        [Test]
        public void Reads_the_tail_of_the_log()
        {
            string log = Path.Combine(_dir, "server.log");
            File.WriteAllLines(log, Enumerable.Range(0, 10).Select(i => "line " + i));
            Assert.That(ServerHostLog.ReadTail(log, 3), Is.EqualTo(new[] { "line 7", "line 8", "line 9" }));
            Assert.That(ServerHostLog.ReadTail(Path.Combine(_dir, "none.log")), Is.Empty);
        }

        // ----- addresses -----

        [Test]
        public void Lan_addresses_skip_loopback_link_local_down_and_ipv6()
        {
            var lan = HostAddresses.SelectLan(new[]
            {
                new LocalAddress(IPAddress.Parse("127.0.0.1"), true, true),
                new LocalAddress(IPAddress.Parse("169.254.3.4"), true, false),
                new LocalAddress(IPAddress.Parse("10.0.0.9"), false, false),
                new LocalAddress(IPAddress.Parse("fe80::1"), true, false),
                new LocalAddress(IPAddress.Parse("203.0.113.7"), true, false),
                new LocalAddress(IPAddress.Parse("192.168.1.20"), true, false),
                new LocalAddress(IPAddress.Parse("10.1.2.3"), true, false),
            });
            Assert.That(lan.Select(a => a.ToString()), Is.EqualTo(new[] { "10.1.2.3", "192.168.1.20", "203.0.113.7" }));
        }

        [Test]
        public void Address_lines_show_bind_port_lan_and_internet()
        {
            var lines = HostAddresses.Describe("0.0.0.0", 4200, new[] { IPAddress.Parse("192.168.1.20") });
            Assert.That(lines.Select(l => l.Label), Is.EqualTo(new[] { "Listening", "This computer", "LAN", "Internet" }));
            Assert.That(lines[0].Endpoint, Is.EqualTo("0.0.0.0:4200"));
            Assert.That(lines[1].Endpoint, Is.EqualTo("127.0.0.1:4200"));
            Assert.That(lines[2].Endpoint, Is.EqualTo("192.168.1.20:4200"));
            Assert.That(lines[3].Note, Does.Contain("4200"));

            var local = HostAddresses.Describe("127.0.0.1", 4300, new[] { IPAddress.Parse("192.168.1.20") });
            Assert.That(local.Select(l => l.Label), Does.Not.Contain("LAN"));
            Assert.That(local.Last().Note, Does.Contain("only this computer"));

            Assert.That(HostAddresses.Describe("0.0.0.0", 1, Array.Empty<IPAddress>()).Any(l => l.Endpoint.Contains("no network")), Is.True);
            Assert.That(HostAddresses.JoinAddress("0.0.0.0"), Is.EqualTo("127.0.0.1"));
            Assert.That(HostAddresses.JoinAddress("192.168.1.20"), Is.EqualTo("192.168.1.20"));
        }

        // ----- reattach record -----

        [Test]
        public void Running_server_record_round_trips_and_guards_pid_reuse()
        {
            var store = new HostedServerRecordStore(Path.Combine(_dir, "sub", "running-server.json"));
            Assert.That(store.Load(), Is.Null);
            var started = new DateTime(2026, 12, 5, 3, 0, 0, DateTimeKind.Utc);
            var record = new HostedServerRecord
            {
                Pid = 4242, ProcessStartUtc = started, Port = 4200, Bind = "0.0.0.0", SavePath = "/s.sav",
                TokensPath = "/t.json", LogPath = "/l.log", HostFactionId = 3, PlayerName = "Jon", AutoJoin = true, StartedUtc = started,
            };
            store.Save(record);
            Assert.That(store.Load(), Is.EqualTo(record));
            Assert.That(File.ReadAllText(store.Path), Does.Not.Contain("token\""), "the record never holds tokens");

            Assert.That(record.IsSameProcess(true, started.AddSeconds(1)), Is.True);
            Assert.That(record.IsSameProcess(true, started.AddMinutes(5)), Is.False, "same pid, different process");
            Assert.That(record.IsSameProcess(false, started), Is.False);
            Assert.That((record with { ProcessStartUtc = null }).IsSameProcess(true, started.AddDays(1)), Is.False,
                "an unknown start time is not ours without a matching command line");
            Assert.That(record.IsSameProcess(true, null), Is.False, "an unread start time is not ours without a command line");
            Assert.That((record with { ProcessStartUtc = null }).IsSameProcess(true, null), Is.False);
            const string ours = "/opt/p4x/Pulsar4X.Server.Host --save game.sav";
            const string dll = "dotnet /tmp/Pulsar4X.Server.Host.dll --port 1";
            string nulSeparated = "/opt/p4x/Pulsar4X.Server.Host" + '\0' + "--save" + '\0' + "game.sav";
            Assert.That((record with { ProcessStartUtc = null }).IsSameProcess(true, started, ours), Is.True);
            Assert.That((record with { ProcessStartUtc = null }).IsSameProcess(true, null, dll), Is.True);
            Assert.That(HostedServerRecord.CommandLineIsServerHost(nulSeparated), Is.True);
            Assert.That((record with { ProcessStartUtc = null }).IsSameProcess(true, null, "/usr/bin/bash"), Is.False);
            Assert.That(HostedServerRecord.CommandLineIsServerHost("something-Pulsar4X.Server.Host-else"), Is.False,
                "the name has to be a path segment, not a substring of another name");
            Assert.That(HostedServerRecord.CommandLineIsServerHost(""), Is.False);
            Assert.That(HostedServerRecord.CommandLineIsServerHost(null), Is.False);
            Assert.That(record.IsSameProcess(true, started.AddMinutes(5), ours), Is.False,
                "a known, different start time is not ours even if the command line looks like Server.Host");

            store.Clear();
            Assert.That(store.Load(), Is.Null);
            File.WriteAllText(store.Path, "garbage");
            Assert.That(store.Load(), Is.Null);
        }

        // ----- console view -----

        private static readonly DateTime Now = new(2026, 12, 5, 3, 0, 0, DateTimeKind.Utc);
        private static HostedServerRecord Record() => new() { Pid = 1, Port = 4200, Bind = "0.0.0.0", HostFactionId = 3, StartedUtc = Now.AddSeconds(-5) };
        private static readonly LobbyInfo Lobby = new("Galaxy", new[] { new LobbySlot(5, "Red", true), new LobbySlot(3, "Blue", false) });
        private static readonly Dictionary<int, string> Tokens = new() { [3] = "tok3", [5] = "tok5" };

        private static HostConsoleView View(bool alive, LobbyInfo? lobby, DateTime? lastLobby = null, HostedServerRecord? record = null, ServerHostLogSummary? log = null)
            => HostConsoleModel.Build(record ?? Record(), alive, lobby, lastLobby, Tokens, new[] { IPAddress.Parse("192.168.1.20") }, log,
                new UnsupportedHostAdminChannel(), Now);

        [Test]
        public void Console_status_follows_process_and_lobby()
        {
            Assert.That(View(true, null).Status, Is.EqualTo(HostServerStatus.Starting));
            Assert.That(View(true, Lobby).Status, Is.EqualTo(HostServerStatus.Running));
            Assert.That(View(true, null, lastLobby: Now.AddSeconds(-3)).Status, Is.EqualTo(HostServerStatus.NotResponding));
            Assert.That(View(true, null, record: Record() with { StartedUtc = Now.AddMinutes(-5) }).Status, Is.EqualTo(HostServerStatus.NotResponding));
            var stopped = View(false, null, log: ServerHostLog.Summarize(new[] { "could not start: bad save" }));
            Assert.That(stopped.Status, Is.EqualTo(HostServerStatus.Stopped));
            Assert.That(stopped.CanStop, Is.False);
            Assert.That(stopped.Problems, Is.EqualTo(new[] { "could not start: bad save" }));
        }

        [Test]
        public void Console_lists_lobby_slots_with_tokens_and_connections()
        {
            var view = View(true, Lobby);
            Assert.That(view.Slots.Select(s => s.FactionId), Is.EqualTo(new[] { 3, 5 }));
            Assert.That(view.Slots[0], Is.EqualTo(new HostConsoleSlot(3, "Blue", false, "tok3", true)));
            Assert.That(view.Slots[1].Claimed, Is.True);
            Assert.That(view.ConnectedPlayers, Is.EqualTo(1));
            Assert.That(view.CanJoin, Is.True);
            Assert.That(view.CanStop, Is.True);
            Assert.That(view.GameName, Is.EqualTo("Galaxy"));
            Assert.That(view.Addresses.Select(a => a.Endpoint), Does.Contain("192.168.1.20:4200"));

            // Not answering: the slots come from the server's output, nameless, and Join waits.
            var starting = View(true, null, log: new ServerHostLogSummary(null, null, new[] { 5 }, Array.Empty<string>()));
            Assert.That(starting.Slots.Select(s => (s.FactionId, s.Name)), Is.EqualTo(new[] { (5, "Faction 5") }));
            Assert.That(starting.CanJoin, Is.False);
        }

        [Test]
        public void Reveal_and_clock_wait_for_the_admin_channel()
        {
            var view = View(true, Lobby);
            Assert.That(view.RevealEnabled, Is.False);
            Assert.That(view.RevealReason, Is.EqualTo(UnavailableSmViewOpener.Missing), "a client with no SM view says so");
            Assert.That(view.TimeControlsEnabled, Is.False);
            Assert.That(view.TimeControlsReason, Does.Contain("admin channel is not connected"));

            var admin = new UnsupportedHostAdminChannel();
            Assert.That(admin.RequestSmAccessAsync("reveal").Result.Outcome, Is.EqualTo(SmConsentOutcome.NeedsServerSupport));
            Assert.That(admin.ShutdownAsync().Result.Unreachable, Is.True);
            Assert.That(HostingSeams.SmConsentFactory(null).IsSupported, Is.False);
        }

        [Test]
        public void Clock_controls_come_on_with_an_admin_channel_but_sm_stays_off_without_an_sm_view()
        {
            var view = HostConsoleModel.Build(Record(), true, Lobby, Now, Tokens, Array.Empty<IPAddress>(), null, new FakeHostAdmin(), Now);
            Assert.That(view.TimeControlsEnabled, Is.True);
            Assert.That(view.TimeControlsReason, Is.Null);
            Assert.That(view.RevealEnabled, Is.False);
            Assert.That(view.RevealReason, Does.Contain("no SM view"));

            var withView = HostConsoleModel.Build(Record(), true, Lobby, Now, Tokens, Array.Empty<IPAddress>(), null, new FakeHostAdmin(), Now,
                smView: new FakeSmView(true));
            Assert.That(withView.RevealEnabled, Is.True);
            Assert.That(withView.RevealReason, Is.Null);

            // The real opener (snapshots over the admin channel) is available exactly when the admin channel is.
            var snapshotView = new SmViewSession(new FakeHostAdmin());
            Assert.That(snapshotView.CanOpen, Is.True);
            Assert.That(HostConsoleModel.Build(Record(), true, Lobby, Now, Tokens, Array.Empty<IPAddress>(), null, new FakeHostAdmin(), Now, smView: snapshotView).RevealEnabled, Is.True);
            var noAdmin = new SmViewSession(new FakeHostAdmin { IsSupported = false });
            Assert.That(noAdmin.CanOpen, Is.False);
            Assert.That(noAdmin.MissingReason, Does.Contain("admin channel is not connected"));
        }

        [Test]
        public void Auto_join_takes_the_starting_faction_only()
        {
            var slots = View(true, Lobby).Slots;
            Assert.That(HostConsoleModel.PickAutoJoinSlot(slots, 3)!.FactionId, Is.EqualTo(3));
            Assert.That(HostConsoleModel.PickAutoJoinSlot(slots, 5)!.FactionId, Is.EqualTo(5), "claimed: rejoin replaces the old connection");
            Assert.That(HostConsoleModel.PickAutoJoinSlot(slots, 9), Is.Null, "never someone else's slot");
            Assert.That(HostConsoleModel.PickAutoJoinSlot(slots, null)!.FactionId, Is.EqualTo(3));
            Assert.That(HostConsoleModel.PickAutoJoinSlot(slots.Select(s => s with { Token = null }).ToList(), 3), Is.Null);
        }

        // ----- save header -----

        [Test]
        public void Reads_human_factions_from_save_json_without_loading_it()
        {
            string json = "{\"$id\":\"1\",\"$type\":\"Pulsar4X.Engine.Game, GameEngine\",\"Factions\":{\"a\":[1,{\"b\":2}]},"
                + "\"LocalHumanFactionId\":7,\"AdditionalHumanFactionIds\":{\"$type\":\"x\",\"$values\":[9,7,11]}}";
            var plain = SaveHumanFactionsReader.TryRead(new MemoryStream(Encoding.UTF8.GetBytes(json)), out var error);
            Assert.That(error, Is.Null);
            Assert.That(plain!.StartingFactionId, Is.EqualTo(7));
            Assert.That(plain.AllHumanFactionIds, Is.EqualTo(new[] { 7, 9, 11 }));

            var gz = new MemoryStream();
            using (var z = new GZipStream(gz, CompressionLevel.Fastest, leaveOpen: true))
                z.Write(Encoding.UTF8.GetBytes("{\"LocalHumanFactionId\":4,\"AdditionalHumanFactionIds\":[]}"));
            gz.Position = 0;
            Assert.That(SaveHumanFactionsReader.TryRead(gz, out _)!.AllHumanFactionIds, Is.EqualTo(new[] { 4 }));

            Assert.That(SaveHumanFactionsReader.TryRead(new MemoryStream(Encoding.UTF8.GetBytes("{\"LocalHumanFactionId\":-1}")), out error), Is.Null);
            Assert.That(error, Does.Contain("no human faction"));
            Assert.That(SaveHumanFactionsReader.TryRead(new MemoryStream(Encoding.UTF8.GetBytes("[1]")), out _), Is.Null);
        }

        [Test]
        public void Reads_human_factions_from_a_real_save()
        {
            var game = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
            var players = game.Factions.Keys.Where(id => id != game.GameMasterFaction.Id).OrderBy(id => id).ToList();
            game.LocalHumanFactionId = players[0];
            game.AdditionalHumanFactionIds.Add(players[1]);
            string path = Path.Combine(_dir, "real.sav");
            Pulsar4X.Engine.Game.SaveToFile(game, path);

            var read = SaveHumanFactionsReader.TryRead(path, out var error);
            Assert.That(error, Is.Null);
            Assert.That(read!.StartingFactionId, Is.EqualTo(players[0]));
            Assert.That(read.AllHumanFactionIds, Is.EqualTo(new[] { players[0], players[1] }));
        }
    }
}
