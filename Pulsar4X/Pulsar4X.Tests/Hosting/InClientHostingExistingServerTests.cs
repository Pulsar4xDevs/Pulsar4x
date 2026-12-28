using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Client;
using Pulsar4X.Client.Hosting;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>
    /// Hosting when a server is already running, when the port is taken, or when the start fails. Jon's report: after a
    /// client restart, Create and Host wrote a save each time and returned to the menu with no message. The save was
    /// written before the server was checked, and the refusal was cleared by the rebuilt New Game screen. GUI-free:
    /// <see cref="HostingSession.Preflight"/>, <see cref="HostNewGameFlow"/> and <see cref="NewGameErrorState"/> are the
    /// parts the screens call.
    /// </summary>
    [TestFixture]
    public class InClientHostingExistingServerTests
    {
        private string _dir = "";
        private string _savesDir = "";

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "p4x-exist-" + Guid.NewGuid().ToString("N"));
            _savesDir = Path.Combine(_dir, "saves");
            Directory.CreateDirectory(_savesDir);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        }

        private HostingSession Session(bool portFree = true, bool serverFound = true)
            => new(Path.Combine(_dir, "Hosting"), (_, _) => Task.FromResult<LobbyInfo?>(null))
            {
                PortIsFree = (_, _) => portFree,
                LocateServer = () => serverFound ? new ServerHostExecutable("/fake/Pulsar4X.Server.Host", false) : null,
            };

        private string RecordPath => Path.Combine(_dir, "Hosting", "running-server.json");

        /// <summary>A record naming this test process: alive, with its real start time, so the liveness check says "ours".</summary>
        private HostedServerRecord LiveRecord(string? adminFile = null)
        {
            var (alive, start) = ServerProcessManager.Probe(Environment.ProcessId);
            Assert.That(alive && start != null, Is.True, "this platform can read our own start time");
            return new HostedServerRecord
            {
                Pid = Environment.ProcessId, ProcessStartUtc = start, Port = 4200, Bind = "0.0.0.0",
                SavePath = Path.Combine(_savesDir, "United Earth Corp - hosted - 18-37-00.sav"),
                TokensPath = Path.Combine(_dir, "Hosting", "t.tokens.json"), AdminFilePath = adminFile,
                LogPath = Path.Combine(_dir, "Hosting", "server.log"), PlayerName = "Jon", AutoJoin = true,
                StartedUtc = DateTime.UtcNow.AddMinutes(-30),
            };
        }

        private HostedServerRecord DeadRecord(string? adminFile = null)
            => LiveRecord(adminFile) with { Pid = 2_000_000_000, ProcessStartUtc = DateTime.UtcNow.AddHours(-1) };

        private void WriteRecord(HostedServerRecord record)
        {
            Directory.CreateDirectory(Path.Combine(_dir, "Hosting"));
            new HostedServerRecordStore(RecordPath).Save(record);
        }

        private sealed class CountingLifecycle : IGameLifecycle
        {
            public int CreateForHostingCalls;
            public bool Succeed = true;
            public bool Throw;
            public IReadOnlyList<ModOption> GetAvailableMods() => Array.Empty<ModOption>();
            public IReadOnlyList<ScenarioOption> GetAvailableScenarios() => Array.Empty<ScenarioOption>();
            public NewGameCatalog LoadMods(IReadOnlyList<string> modManifestPaths, string? scenarioId = null, string? scenarioManifestPath = null) => throw new NotSupportedException();
            public GameActivation? CreateNewGame(NewGameRequest request) => throw new NotSupportedException();
            public GameActivation? Quickstart(int masterSeed, NewGameGalaxyOptions? galaxy = null, int? galaxySize = null, string? profileFolder = null, bool? profileLibraryEnabled = null) => throw new NotSupportedException();
            public PreparedGame? PrepareNewGame(NewGameRequest request) => throw new NotSupportedException();
            public PreparedGame PrepareQuickstart(int masterSeed, NewGameGalaxyOptions? galaxy = null, int? galaxySize = null, string? scenarioId = null, string? profileFolder = null, bool? profileLibraryEnabled = null) => throw new NotSupportedException();
            public PreparedGame PrepareLoad(string filePath) => throw new NotSupportedException();
            public GameActivation Activate(PreparedGame prepared) => throw new NotSupportedException();
            public GameActivation? LoadGame(string filePath) => throw new NotSupportedException();
            public void SaveGame(string filePath) { }
            public void SetGameMasterMode(bool enabled) { }
            public GameRules? GetGameRules() => null;
            public void ApplyGameRules(GameRules rules) { }
            public System.Threading.Tasks.Task<string>? AutoTuneDamageEngine() => null;

            public HostedGameResult CreateGameForHosting(NewGameRequest request, string savePath)
            {
                CreateForHostingCalls++;
                if (Throw) throw new InvalidOperationException("disk full");
                if (!Succeed) return new HostedGameResult(false, "The scenario failed to load.", null);
                File.WriteAllText(savePath, "{}");
                return new HostedGameResult(true, null, new SaveHumanFactions(3, new[] { 3 }));
            }
        }

        private static NewGameRequest Request() => new(Array.Empty<string>(), "United Earth Corp", "UEC", "human", "earth", "sol", "earth",
            Array.Empty<string>(), 10, 1, 0, false, "", "");

        private string SavePath => Path.Combine(_savesDir, "United Earth Corp - hosted - test.sav");

        private string[] Saves() => Directory.GetFiles(_savesDir, "*.sav");

        // ----- an existing server is noticed -----

        [Test]
        public void A_live_server_from_an_earlier_session_is_found_and_blocks_hosting_with_a_message()
        {
            var live = LiveRecord();
            WriteRecord(live);
            var session = Session();

            Assert.That(session.ExistingServer(), Is.EqualTo(live), "found through the record file, with no attach this run");
            var pre = session.Preflight(new HostSettings(), newGame: true);
            Assert.That(pre.Block, Is.EqualTo(HostBlock.ExistingServer));
            Assert.That(pre.Existing, Is.EqualTo(live));
            Assert.That(pre.Message, Does.Contain("already running").And.Contain("port 4200").And.Contain("United Earth Corp - hosted - 18-37-00.sav")
                .And.Contain("No game was created."));
            Assert.That(File.Exists(RecordPath), Is.True, "a live server's record is kept");

            // Host a Save words the same refusal without claiming a game was (not) created.
            Assert.That(session.Preflight(new HostSettings(), newGame: false).Message, Does.Contain("Nothing was started."));
            // Start itself refuses too (the second line of defence), and spawns nothing.
            bool spawned = false;
            session.StartProcess = (_, _, _) => { spawned = true; throw new InvalidOperationException(); };
            File.WriteAllText(SavePath, "{}");
            Assert.That(session.Start(SavePath, _dir, new HostSettings(), null), Does.Contain("already running"));
            Assert.That(spawned, Is.False);
        }

        // ----- stale files are ignored and cleared -----

        [Test]
        public void A_record_whose_server_is_gone_is_ignored_and_cleared_with_its_own_handoff_file()
        {
            string admin = Path.Combine(_dir, "Hosting", "t.tokens.admin.json");
            Directory.CreateDirectory(Path.GetDirectoryName(admin)!);
            var dead = DeadRecord(admin);
            WriteRecord(dead);
            File.WriteAllText(admin, "{\"Version\":1,\"Address\":\"127.0.0.1\",\"Port\":5000,\"Token\":\"x\",\"ProcessId\":" + dead.Pid + ",\"GamePort\":4200}");
            var session = Session();

            var pre = session.Preflight(new HostSettings(), newGame: true);

            Assert.That(pre.Ok, Is.True, pre.Message);
            Assert.That(pre.Existing, Is.Null);
            Assert.That(File.Exists(RecordPath), Is.False, "the stale record is cleared");
            Assert.That(File.Exists(admin), Is.False, "so is the dead server's handoff file");
        }

        [Test]
        public void A_handoff_file_that_names_a_different_process_is_left_alone()
        {
            string admin = Path.Combine(_dir, "Hosting", "t.tokens.admin.json");
            Directory.CreateDirectory(Path.GetDirectoryName(admin)!);
            var dead = DeadRecord(admin);
            WriteRecord(dead);
            File.WriteAllText(admin, "{\"Version\":1,\"Address\":\"127.0.0.1\",\"Port\":5000,\"Token\":\"x\",\"ProcessId\":" + Environment.ProcessId + ",\"GamePort\":4200}");

            Assert.That(Session().FindRunning(), Is.Null);
            Assert.That(File.Exists(RecordPath), Is.False);
            Assert.That(File.Exists(admin), Is.True, "it is some other live server's");
        }

        // ----- every start failure says why -----

        [Test]
        public void Port_in_use_server_missing_and_a_bad_bind_are_refused_with_a_reason()
        {
            var port = Session(portFree: false).Preflight(new HostSettings { Port = 4321 }, newGame: true);
            Assert.That(port.Block, Is.EqualTo(HostBlock.PortInUse));
            Assert.That(port.Message, Does.Contain("Port 4321 is already in use").And.Contain("No game was created.").And.Contain("Pick another port"));

            var missing = Session(serverFound: false).Preflight(new HostSettings(), newGame: true);
            Assert.That(missing.Block, Is.EqualTo(HostBlock.ServerNotFound));
            Assert.That(missing.Message, Does.Contain(ServerHostCommand.ProgramName).And.Contain(ServerHostCommand.OverrideVariable));

            var bind = Session().Preflight(new HostSettings { Bind = "not-an-ip" }, newGame: false);
            Assert.That(bind.Block, Is.EqualTo(HostBlock.InvalidSettings));
            Assert.That(bind.Message, Does.Contain("not-an-ip").And.Contain("not an IP address"));
        }

        [Test]
        public void A_server_that_cannot_be_spawned_comes_back_as_an_error_and_leaves_no_record()
        {
            var session = Session();
            session.StartProcess = (_, _, _) => throw new InvalidOperationException("no such file");
            File.WriteAllText(SavePath, "{}");

            string? error = session.Start(SavePath, _dir, new HostSettings(), null);

            Assert.That(error, Is.EqualTo("Could not start the server: no such file"));
            Assert.That(File.Exists(RecordPath), Is.False);
            Assert.That(session.Record, Is.Null);
        }

        // ----- no save is written when blocked -----

        [Test]
        public void No_save_is_written_when_hosting_is_blocked_before_the_server_starts()
        {
            var lifecycle = new CountingLifecycle();

            WriteRecord(LiveRecord());
            var existing = HostNewGameFlow.Run(lifecycle, Session(), Request(), new HostSettings(), SavePath, _dir);
            Assert.That(existing.Outcome, Is.EqualTo(HostNewGameOutcome.ExistingServer));
            Assert.That(existing.Existing, Is.Not.Null);

            File.Delete(RecordPath);
            var port = HostNewGameFlow.Run(lifecycle, Session(portFree: false), Request(), new HostSettings(), SavePath, _dir);
            Assert.That(port.Outcome, Is.EqualTo(HostNewGameOutcome.Blocked));
            Assert.That(port.Error, Does.Contain("already in use"));

            var missing = HostNewGameFlow.Run(lifecycle, Session(serverFound: false), Request(), new HostSettings(), SavePath, _dir);
            Assert.That(missing.Outcome, Is.EqualTo(HostNewGameOutcome.Blocked));

            Assert.That(lifecycle.CreateForHostingCalls, Is.EqualTo(0), "the game is not even created");
            Assert.That(Saves(), Is.Empty, "no orphan .sav");
        }

        [Test]
        public void A_failure_after_the_save_is_written_keeps_the_save_and_names_it_in_the_error()
        {
            var lifecycle = new CountingLifecycle();
            var session = Session();
            session.StartProcess = (_, _, _) => throw new System.ComponentModel.Win32Exception("exec format error");

            var result = HostNewGameFlow.Run(lifecycle, session, Request(), new HostSettings(), SavePath, _dir);

            Assert.That(result.Outcome, Is.EqualTo(HostNewGameOutcome.StartFailed));
            Assert.That(result.Error, Does.StartWith("The game was saved as United Earth Corp - hosted - test.sav, but the server did not start:")
                .And.Contain("exec format error").And.Contain("Host a Save"));
            Assert.That(Saves(), Has.Length.EqualTo(1), "a complete game is kept: the player can Host a Save later");
        }

        [Test]
        public void A_game_that_cannot_be_created_is_reported_and_never_starts_a_server()
        {
            var failing = new CountingLifecycle { Succeed = false };
            var result = HostNewGameFlow.Run(failing, Session(), Request(), new HostSettings(), SavePath, _dir);
            Assert.That(result.Outcome, Is.EqualTo(HostNewGameOutcome.CreateFailed));
            Assert.That(result.Error, Is.EqualTo("Could not create the game: The scenario failed to load."));

            var throwing = new CountingLifecycle { Throw = true };
            result = HostNewGameFlow.Run(throwing, Session(), Request(), new HostSettings(), SavePath, _dir);
            Assert.That(result.Outcome, Is.EqualTo(HostNewGameOutcome.CreateFailed));
            Assert.That(result.Error, Is.EqualTo("Could not create the game: disk full"));
            Assert.That(File.Exists(RecordPath), Is.False);
        }

        // ----- the swallowed error -----

        [Test]
        public void A_hosting_error_survives_the_catalog_check_clearing_its_own_error()
        {
            // What the rebuilt New Game screen does on its first frame: the catalog loads fine and clears its error.
            var errors = new NewGameErrorState { Host = "Port 4200 is already in use." };
            errors.Catalog = "";
            Assert.That(errors.Host, Is.EqualTo("Port 4200 is already in use."));
            Assert.That(errors.Text, Is.EqualTo("Port 4200 is already in use."));

            errors.Catalog = "Select a scenario to continue.";
            Assert.That(errors.Text, Does.Contain("Select a scenario").And.Contain("Port 4200"));
        }

        // ----- a server that exits straight away -----

        [Test]
        public void A_server_that_exits_before_it_starts_says_so_even_with_nothing_in_the_log()
        {
            var record = LiveRecord() with { StartedUtc = DateTime.UtcNow.AddSeconds(-3) };
            var view = HostConsoleModel.Build(record, processAlive: false, lobby: null, lastLobbyUtc: null,
                new Dictionary<int, string>(), Array.Empty<IPAddress>(), ServerHostLog.Summarize(Array.Empty<string>()),
                new UnsupportedHostAdminChannel(), DateTime.UtcNow);

            Assert.That(view.Status, Is.EqualTo(HostServerStatus.Stopped));
            Assert.That(view.Problems, Has.Count.EqualTo(1));
            Assert.That(view.Problems[0], Does.Contain("stopped before it finished starting").And.Contain(record.LogPath));
        }
    }
}
