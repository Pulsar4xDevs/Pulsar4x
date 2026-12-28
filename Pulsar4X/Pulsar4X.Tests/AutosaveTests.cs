using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Clients;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;

namespace Pulsar4X.Tests
{
    /// <summary>The daily rotating autosave (GameAutosaver): when it fires, which file it overwrites, and that it never hurts a save.</summary>
    [TestFixture]
    public class AutosaveTests
    {
        private static readonly DateTime Start = new(2050, 1, 1);
        private string _dir = null!;
        private Game _game = null!;
        private string SavePath => Path.Combine(_dir, "Test.sav");
        private string Auto(int slot) => Path.Combine(_dir, "Test.autosave" + slot);

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "p4x-autosave-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _game = TestingUtilities.CreateTestUniverse(1, Start);
            _game.Settings.EnforceSingleThread = true;   // TimeStep returns when the step is done
            _game.Autosaver.SaveFilePath = SavePath;
            GameAutosaver.UserSavesFolder = null;
        }

        [TearDown]
        public void TearDown()
        {
            _game.Autosaver.BeforeWrite = null;
            _game.Autosaver.WaitIdle(TimeSpan.FromSeconds(10));
            GameAutosaver.UserSavesFolder = null;
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        /// <summary>Steps the clock (one step per call to the target) and waits for any write to finish.</summary>
        private void StepTo(DateTime to, Game? game = null)
        {
            game ??= _game;
            game.TimePulse.TimeStep(to);
            Assert.That(game.Autosaver.WaitIdle(TimeSpan.FromSeconds(20)), Is.True, "the write finished");
        }

        private void RunDays(int days, Game? game = null)
        {
            game ??= _game;
            var d = game.TimePulse.GameGlobalDateTime;
            for (int i = 0; i < days; i++) { d = d.Date.AddDays(1); StepTo(d, game); }
        }

        private static DateTime GameDateOf(string file) => Game.LoadFromFile(file).TimePulse.GameGlobalDateTime;

        private string[] Files() => Directory.GetFiles(_dir).Select(Path.GetFileName).OrderBy(n => n).ToArray()!;

        [Test]
        public void TheDefaults_AreOn_EveryDay_ThreeFiles()
        {
            var s = new Game().Autosave;
            Assert.That((s.Enabled, s.IntervalDays, s.Count), Is.EqualTo((true, 1, 3)));
        }

        [Test]
        public void Rotation_WritesSlots1To3_ThenOverwritesTheOldestFirst()
        {
            RunDays(5);   // Jan 2 -> slot 1, Jan 3 -> 2, Jan 4 -> 3, Jan 5 -> 1 again, Jan 6 -> 2 again
            Assert.That(Files(), Is.EqualTo(new[] { "Test.autosave1", "Test.autosave2", "Test.autosave3" }), "nothing else: no temp files, no sav");
            Assert.That(GameDateOf(Auto(1)), Is.EqualTo(new DateTime(2050, 1, 5)));
            Assert.That(GameDateOf(Auto(2)), Is.EqualTo(new DateTime(2050, 1, 6)));
            Assert.That(GameDateOf(Auto(3)), Is.EqualTo(new DateTime(2050, 1, 4)), "the oldest of the three is the next to go");
        }

        [Test]
        public void AFileGoesInAtMidnight_NotBefore()
        {
            StepTo(Start.AddHours(23));
            Assert.That(Files(), Is.Empty, "still the first day");
            StepTo(Start.AddHours(24));
            Assert.That(Files(), Is.EqualTo(new[] { "Test.autosave1" }));
            StepTo(Start.AddHours(47));
            Assert.That(Files(), Is.EqualTo(new[] { "Test.autosave1" }), "not again before the next midnight");
            StepTo(Start.AddHours(48));
            Assert.That(Files(), Has.Length.EqualTo(2));
        }

        [Test]
        public void TheCount_CapsHowManyFilesExist_AndChangingItWraps()
        {
            _game.Autosave = _game.Autosave with { Count = 2 };
            RunDays(5);
            Assert.That(Files(), Is.EqualTo(new[] { "Test.autosave1", "Test.autosave2" }), "never a third");
            _game.Autosave = _game.Autosave with { Count = 5 };
            RunDays(4);   // the rotation index carries on: slots 2, 3, 4, 5
            Assert.That(Files(), Is.EqualTo(new[] { "Test.autosave1", "Test.autosave2", "Test.autosave3", "Test.autosave4", "Test.autosave5" }));
            var newestDay = Enumerable.Range(1, 5).Max(i => GameDateOf(Auto(i)));
            Assert.That(newestDay, Is.EqualTo(new DateTime(2050, 1, 10)));
            _game.Autosave = _game.Autosave with { Count = 1 };
            RunDays(2);
            Assert.That(GameDateOf(Auto(1)), Is.EqualTo(new DateTime(2050, 1, 12)), "a smaller count wraps to slot 1");
            Assert.That(GameDateOf(Auto(5)), Is.EqualTo(new DateTime(2050, 1, 10)), "files above the count are left alone");
        }

        [Test]
        public void TheInterval_IsHonoured()
        {
            _game.Autosave = _game.Autosave with { IntervalDays = 3 };
            RunDays(7);   // from Jan 1: Jan 4 and Jan 7
            Assert.That(Files(), Is.EqualTo(new[] { "Test.autosave1", "Test.autosave2" }));
            Assert.That(GameDateOf(Auto(1)), Is.EqualTo(new DateTime(2050, 1, 4)));
            Assert.That(GameDateOf(Auto(2)), Is.EqualTo(new DateTime(2050, 1, 7)));
        }

        [Test]
        public void ASkipOverSeveralDays_InOneStep_WritesOneSave()
        {
            StepTo(Start.AddHours(6));
            int dateEvents = 0;
            _game.TimePulse.GameGlobalDateChangedEvent += _ => dateEvents++;
            var results = new List<AutosaveResult>();
            _game.Autosaver.Completed += results.Add;
            StepTo(Start.AddDays(10).AddHours(6));
            Assert.That(dateEvents, Is.EqualTo(1), "the skip was one step");
            Assert.That(Files(), Is.EqualTo(new[] { "Test.autosave1" }));
            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(GameDateOf(Auto(1)), Is.EqualTo(Start.AddDays(10).AddHours(6)));
        }

        [Test]
        public void ADeletedFile_IsRecreatedWhenItsTurnComes()
        {
            RunDays(3);
            File.Delete(Auto(2));
            RunDays(1);   // slot 1 (Jan 5)
            Assert.That(File.Exists(Auto(2)), Is.False);
            RunDays(1);   // slot 2's turn: recreated
            Assert.That(GameDateOf(Auto(2)), Is.EqualTo(new DateTime(2050, 1, 6)));
            Assert.That(GameDateOf(Auto(3)), Is.EqualTo(new DateTime(2050, 1, 4)));
        }

        [Test]
        public void SettingsAndRotation_RoundTripWithTheGame_AndALoadedAutosaveCarriesOn()
        {
            _game.Autosave = new AutosaveSettings { Enabled = true, IntervalDays = 2, Count = 4 };
            RunDays(4);   // saves on Jan 3 (slot 1) and Jan 5 (slot 2)
            var loaded = Game.LoadFromFile(Auto(2));
            Assert.That(loaded.Autosave, Is.EqualTo(new AutosaveSettings { Enabled = true, IntervalDays = 2, Count = 4 }));
            Assert.That(loaded.Autosaver.SaveFilePath, Is.EqualTo(Auto(2)));
            Assert.That(loaded.Autosaver.BasePath(), Is.EqualTo(Path.Combine(_dir, "Test")), "an autosave loaded as a game continues the same set");
            loaded.Settings.EnforceSingleThread = true;
            StepTo(loaded.TimePulse.GameGlobalDateTime.AddHours(5), loaded);
            Assert.That(Files(), Is.EqualTo(new[] { "Test.autosave1", "Test.autosave2" }), "no save straight after a load");
            RunDays(2, loaded);   // Jan 6, Jan 7: Jan 7 is two days on
            Assert.That(GameDateOf(Auto(3)), Is.EqualTo(new DateTime(2050, 1, 7)), "the rotation index came with the file");
            var off = new AutosaveSettings { Enabled = false, IntervalDays = 9, Count = 2 };
            _game.Autosave = off;
            Assert.That(Game.Load(Game.Save(_game)).Autosave, Is.EqualTo(off));
        }

        [Test]
        public void ASaveFromBeforeAutosaveExisted_LoadsWithTheDefaults()
        {
            var json = JObject.Parse(Game.Save(_game));
            Assert.That(json.Remove("Autosave"), Is.True);
            Assert.That(json.Remove("AutosaveProgress"), Is.True);
            var old = Game.Load(json.ToString(Newtonsoft.Json.Formatting.None));
            Assert.That(old.Autosave, Is.EqualTo(new AutosaveSettings()));
            Assert.That(old.Autosave.Enabled, Is.True);
        }

        [Test]
        public void Off_WritesNothing()
        {
            _game.Autosave = _game.Autosave with { Enabled = false };
            RunDays(4);
            Assert.That(Files(), Is.Empty);
        }

        [Test]
        public void ApplyOverrides_ChangesOnlyWhatIsGiven_AndRefusesBadValues()
        {
            Assert.That(GameAutosaver.ApplyOverrides(_game, null, 4, null), Is.Null);
            Assert.That(_game.Autosave, Is.EqualTo(new AutosaveSettings { IntervalDays = 4 }));
            Assert.That(GameAutosaver.ApplyOverrides(_game, false, null, 6), Is.Null);
            Assert.That(_game.Autosave, Is.EqualTo(new AutosaveSettings { Enabled = false, IntervalDays = 4, Count = 6 }));
            foreach (var (days, count) in new (int?, int?)[] { (0, null), (-1, null), (3651, null), (null, 0), (null, 21) })
            {
                var before = _game.Autosave;
                Assert.That(GameAutosaver.ApplyOverrides(_game, null, days, count), Is.Not.Null, $"{days} {count}");
                Assert.That(_game.Autosave, Is.EqualTo(before), "nothing changed");
            }
        }

        // ---- where the files go -------------------------------------------------------------------------------------------------

        [Test]
        public void Naming_IsTheSaveNameWithoutItsExtension_AndAnAutosaveLoadedAsAGameKeepsTheSet()
        {
            Assert.That(GameAutosaver.BasePathFor("/x/y/My Game.sav"), Is.EqualTo("/x/y/My Game"));
            Assert.That(GameAutosaver.BasePathFor("/x/y/Game"), Is.EqualTo("/x/y/Game"));
            Assert.That(GameAutosaver.BasePathFor("/x/y/Game.v2.sav"), Is.EqualTo("/x/y/Game.v2"));
            Assert.That(GameAutosaver.BasePathFor("/x/y/Game.autosave2"), Is.EqualTo("/x/y/Game"));
            Assert.That(GameAutosaver.IsAutosaveFile("/x/Game.autosave12", out var b, out var s), Is.True);
            Assert.That((b, s), Is.EqualTo(("Game", 12)));
            Assert.That(GameAutosaver.IsAutosaveFile("/x/Game.sav", out _, out _), Is.False);
            Assert.That(GameAutosaver.IsAutosaveFile("/x/Game.autosave1.tmp", out _, out _), Is.False);
            Assert.That(_game.Autosaver.PathForSlot(2), Is.EqualTo(Auto(2)));
        }

        [Test]
        public void ASaveWithNoFile_GoesToTheUserSavesFolder_UnderTheGameName()
        {
            var folder = Path.Combine(_dir, "user saves");   // does not exist yet
            GameAutosaver.UserSavesFolder = folder;
            _game.Name = "My: Game/1";
            var g = TestingUtilities.CreateTestUniverse(1, Start);
            g.Settings.EnforceSingleThread = true;
            g.Name = "My: Game/1";
            Assert.That(g.Autosaver.SaveFilePath, Is.Null);
            RunDays(1, g);
            var expected = Path.Combine(folder, "My_ Game_1.autosave1");
            Assert.That(File.Exists(expected), Is.True, string.Join(", ", Directory.Exists(folder) ? Directory.GetFiles(folder) : new string[0]));
            Assert.That(g.Autosaver.PathForSlot(1), Is.EqualTo(expected));
        }

        [Test]
        public void TheFolderOverride_BeatsTheUserSavesFolder_AndASaveFileBeatsBoth()
        {
            GameAutosaver.UserSavesFolder = Path.Combine(_dir, "user");
            var g = TestingUtilities.CreateTestUniverse(1, Start);
            g.Name = "G";
            g.Autosaver.FolderOverride = Path.Combine(_dir, "server");
            Assert.That(g.Autosaver.PathForSlot(1), Is.EqualTo(Path.Combine(_dir, "server", "G.autosave1")));
            g.Autosaver.SaveFilePath = Path.Combine(_dir, "elsewhere", "Mine.sav");
            Assert.That(g.Autosaver.PathForSlot(3), Is.EqualTo(Path.Combine(_dir, "elsewhere", "Mine.autosave3")));
        }

        [Test]
        public void WithNoPlaceToSave_NothingIsWritten_AndTheGameRunsOn()
        {
            var g = TestingUtilities.CreateTestUniverse(1, Start);
            g.Settings.EnforceSingleThread = true;
            Assert.That(g.Autosaver.BasePath(), Is.Null);
            RunDays(3, g);
            Assert.That(g.TimePulse.GameGlobalDateTime, Is.EqualTo(Start.AddDays(3)));
            Assert.That(g.TimePulse.LastFault, Is.Null);
        }

        [Test]
        public void SaveToFile_AndLoadFromFile_SetTheBase_ButAServerBackupCopyDoesNot()
        {
            var g = TestingUtilities.CreateTestUniverse(1, Start);
            var a = Path.Combine(_dir, "one", "A.sav");
            Directory.CreateDirectory(Path.GetDirectoryName(a)!);
            Game.SaveToFile(g, a);
            Assert.That(g.Autosaver.SaveFilePath, Is.EqualTo(a), "Save and Save As");
            var b = Path.Combine(_dir, "two", "B.sav");
            Directory.CreateDirectory(Path.GetDirectoryName(b)!);
            Game.SaveToFile(g, b, setAutosaveBase: false);
            Assert.That(g.Autosaver.SaveFilePath, Is.EqualTo(a), "a backup copy leaves it");
            Assert.That(Game.LoadFromFile(b).Autosaver.SaveFilePath, Is.EqualTo(b), "a load");
            var saver = new HostedGameSaver(g, a);
            Assert.That(saver.Save(Path.Combine(_dir, "two", "C.sav")).Success, Is.True);
            Assert.That(g.Autosaver.SaveFilePath, Is.EqualTo(a), "the hosted saver's save to another path does not move the autosaves");
        }

        // ---- never hurting the game ---------------------------------------------------------------------------------------------

        [Test]
        public void TheWrite_IsAtomic_NoTempFileLeftBehind_AndTheFileIsAnOrdinarySave()
        {
            RunDays(2);
            Assert.That(Directory.GetFiles(_dir, "*.tmp*"), Is.Empty);
            using (var f = File.OpenRead(Auto(1))) Assert.That(Game.IsGzip(new[] { (byte)f.ReadByte(), (byte)f.ReadByte() }), Is.True, "gzip like every save");
            Assert.That(Game.LoadFromFile(Auto(2)).Systems, Has.Count.EqualTo(_game.Systems.Count));
        }

        [Test]
        public void AFailedWrite_KeepsThePreviousFile_LeavesNoTemp_ReportsIt_AndTheGameRunsOn()
        {
            RunDays(1);
            var before = File.ReadAllBytes(Auto(1));
            // slot 2's name is a directory: the move cannot succeed
            Directory.CreateDirectory(Auto(2));
            var results = new List<AutosaveResult>();
            _game.Autosaver.Completed += results.Add;
            RunDays(1);
            Assert.That(results.Single().Success, Is.False);
            Assert.That(results.Single().Error, Does.Contain("Could not write the autosave"));
            Assert.That(_game.Autosaver.LastResult, Is.SameAs(results.Single()));
            Assert.That(Directory.GetFiles(_dir, "*.tmp*"), Is.Empty);
            Assert.That(File.ReadAllBytes(Auto(1)), Is.EqualTo(before), "the other slots are untouched");
            Directory.Delete(Auto(2));
            RunDays(1);
            Assert.That(File.Exists(Auto(3)), Is.True, "the rotation went on");
            Assert.That(_game.TimePulse.LastFault, Is.Null);
        }

        [Test]
        public void ASlowWrite_DoesNotHoldUpTheStep_AndIsNotQueued()
        {
            var gate = new ManualResetEventSlim();
            _game.Autosaver.BeforeWrite = () => gate.Wait(TimeSpan.FromSeconds(20));
            _game.TimePulse.TimeStep(Start.AddDays(1));   // snapshot taken, write blocked on the worker
            Assert.That(_game.Autosaver.IsWriting, Is.True);
            var sw = Stopwatch.StartNew();
            _game.TimePulse.TimeStep(Start.AddDays(2));
            _game.TimePulse.TimeStep(Start.AddDays(3));
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(15)), "the steps ran while the write waited");
            Assert.That(_game.TimePulse.GameGlobalDateTime, Is.EqualTo(Start.AddDays(3)));
            Assert.That(Files(), Is.Empty, "nothing finished yet");
            gate.Set();
            Assert.That(_game.Autosaver.WaitIdle(TimeSpan.FromSeconds(20)), Is.True);
            Assert.That(Files(), Is.EqualTo(new[] { "Test.autosave1" }), "the days skipped meanwhile were not queued");
            _game.Autosaver.BeforeWrite = null;
            StepTo(Start.AddDays(4));
            Assert.That(GameDateOf(Auto(2)), Is.EqualTo(Start.AddDays(4)), "the next midnight saves again");
        }

        [Test]
        public void TheSnapshot_IsOfTheGameBetweenSteps_NotLaterState()
        {
            // The file holds the game as it was when the step ended, even though the game goes on while it is written.
            var gate = new ManualResetEventSlim();
            _game.Autosaver.BeforeWrite = () => gate.Wait(TimeSpan.FromSeconds(20));
            _game.TimePulse.TimeStep(Start.AddDays(1));
            _game.TimePulse.TimeStep(Start.AddDays(5));
            gate.Set();
            _game.Autosaver.WaitIdle(TimeSpan.FromSeconds(20));
            Assert.That(GameDateOf(Auto(1)), Is.EqualTo(Start.AddDays(1)));
        }

        // ---- determinism --------------------------------------------------------------------------------------------------------

        private static string StateWithoutAutosave(Game g)
        {
            var json = JObject.Parse(Game.Save(g));
            json.Remove("Autosave");
            json.Remove("AutosaveProgress");
            // Wall-clock profiling readings saved with the clock; they differ between any two runs.
            if (json["TimePulse"] is JObject pulse) { pulse.Remove("LastProcessingTime"); pulse.Remove("LastSubtickTime"); }
            // Wall-clock faction-AI pass timings (industry goals AI) saved with each faction; they differ between any two runs.
            foreach (var timing in json.SelectTokens("$..LastPassMicroseconds").Concat(json.SelectTokens("$..TotalPassMicroseconds")).ToList())
                timing.Replace(0);
            // Identity guids (a research team's UniqueID and the like) are minted fresh in every run: they are the one known difference.
            return System.Text.RegularExpressions.Regex.Replace(json.ToString(Newtonsoft.Json.Formatting.None),
                "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "GUID");
        }

        [Test]
        public void TheGameState_IsTheSame_WithAutosaveOnOrOff()
        {
            // One saved starting point, loaded twice (a load restores the id counters, which are process-wide), run the same
            // way with autosave on and off.
            var start = Game.Save(GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242).Game);
            string Run(bool on, out DateTime end)
            {
                var g = Game.Load(start);
                g.Settings.EnforceSingleThread = true;
                g.Autosave = g.Autosave with { Enabled = on };
                g.Autosaver.SaveFilePath = Path.Combine(_dir, on ? "On.sav" : "Off.sav");
                for (int i = 0; i < 72; i++) { g.TimePulse.TimeStep(g.TimePulse.GameGlobalDateTime.AddHours(1)); g.Autosaver.WaitIdle(TimeSpan.FromSeconds(30)); }
                end = g.TimePulse.GameGlobalDateTime;
                return StateWithoutAutosave(g);
            }
            var withIt = Run(true, out var endOn);
            var without = Run(false, out var endOff);
            Assert.That(Directory.GetFiles(_dir, "On.autosave*"), Has.Length.EqualTo(3), "three midnights, three files");
            Assert.That(Directory.GetFiles(_dir, "Off.autosave*"), Is.Empty);
            Assert.That(endOn, Is.EqualTo(endOff));
            Assert.That(withIt, Is.EqualTo(without), "autosave changes nothing in the simulation");
        }
    }

    /// <summary>Autosave on a hosted server: the flags, the files beside the save, and none during an SM session.</summary>
    [TestFixture]
    public class AutosaveHostedTests : MultiplayerTestBase
    {
        private string _dir = null!;

        [SetUp]
        public void Setup()
        {
            _dir = Path.Combine(Path.GetTempPath(), "p4x-autosave-sm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _game.LocalHumanFactionId = _human;
            _game.Autosaver.SaveFilePath = Path.Combine(_dir, "Hosted.sav");
        }

        [TearDown]
        public void Teardown()
        {
            _game.Autosaver.WaitIdle(TimeSpan.FromSeconds(10));
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private string[] Autosaves() => Directory.GetFiles(_dir, "*.autosave*").Select(Path.GetFileName).OrderBy(n => n).ToArray()!;

        private void Tick(DateTime to)
        {
            var start = _game.TimePulse.GameGlobalDateTime;
            _game.TimePulse.GameGlobalDateTime = to;   // the date a step would have reached
            _game.Autosaver.OnStepCompleted(start);
            Assert.That(_game.Autosaver.WaitIdle(TimeSpan.FromSeconds(20)), Is.True);
        }

        [Test]
        public void NoAutosave_WhileAPausedSmSessionIsOpen_ItIsTakenOnTheFirstStepAfterLeaving()
        {
            _game.SmConsentPolicy = SmConsentPolicy.NoVote();
            Assert.That(_server.AdminRequestSm(SmActionKind.Edit).Outcome, Is.EqualTo(SmAccessOutcome.Approved));
            Assert.That(_server.AdminEnterSm().Accepted, Is.True);
            Assert.That(_server.SmHoldsClock, Is.True);

            Tick(new DateTime(2050, 1, 2, 0, 5, 0));
            Tick(new DateTime(2050, 1, 3, 6, 0, 0));
            Assert.That(Autosaves(), Is.Empty, "never during an SM Edit session");

            Assert.That(_server.AdminLeaveSm().Accepted, Is.True);
            Tick(new DateTime(2050, 1, 3, 7, 0, 0));
            Assert.That(Autosaves(), Is.EqualTo(new[] { "Hosted.autosave1" }), "the missed midnights became one save, at the first step after");
            Assert.That(Game.LoadFromFile(Path.Combine(_dir, "Hosted.autosave1")).TimePulse.GameGlobalDateTime, Is.EqualTo(new DateTime(2050, 1, 3, 7, 0, 0)));
            Tick(new DateTime(2050, 1, 3, 8, 0, 0));
            Assert.That(Autosaves(), Has.Length.EqualTo(1), "and not again the same day");
        }

        [Test]
        public void ARevealSession_AlsoHoldsTheAutosaveBack_ButObserveDoesNot()
        {
            _game.SmConsentPolicy = SmConsentPolicy.NoVote();
            _server.AdminRequestSm(SmActionKind.Observe);
            _server.AdminEnterSm();
            Tick(new DateTime(2050, 1, 2, 1, 0, 0));
            Assert.That(Autosaves(), Has.Length.EqualTo(1), "Observe never stops the clock and does not edit");
            _server.AdminLeaveSm();

            _server.AdminRequestSm(SmActionKind.Reveal);
            _server.AdminEnterSm();
            Tick(new DateTime(2050, 1, 3, 1, 0, 0));
            Assert.That(Autosaves(), Has.Length.EqualTo(1), "Reveal holds the clock; no save during it");
            _server.AdminLeaveSm();
        }

        [Test]
        public void TheHostedSaverAndAnAutosave_CanRunTogether_WithoutTouchingEachOthersFiles()
        {
            var saver = new HostedGameSaver(_game, Path.Combine(_dir, "Hosted.sav"));
            var gate = new ManualResetEventSlim();
            _game.Autosaver.BeforeWrite = () => gate.Wait(TimeSpan.FromSeconds(20));
            _game.Settings.EnforceSingleThread = true;
            _game.TimePulse.TimeStep(new DateTime(2050, 1, 2));   // an autosave is now being written
            Assert.That(_game.Autosaver.IsWriting, Is.True);
            var r = saver.Save(resume: false);                    // the stop save, meanwhile
            Assert.That(r.Success, Is.True, r.Error);
            gate.Set();
            Assert.That(_game.Autosaver.WaitIdle(TimeSpan.FromSeconds(20)), Is.True);
            Assert.That(Directory.GetFiles(_dir).Select(Path.GetFileName).OrderBy(n => n), Is.EqualTo(new[] { "Hosted.autosave1", "Hosted.sav" }));
            Assert.That(Game.LoadFromFile(Path.Combine(_dir, "Hosted.sav")).TimePulse.GameGlobalDateTime, Is.EqualTo(new DateTime(2050, 1, 2)));
        }
    }

    /// <summary>The Server.Host autosave flags, on the real process. Needs PULSAR4X_HOST_SMOKE=1 and PULSAR4X_SERVER_HOST like ServerHostStopSavesTests.</summary>
    [TestFixture]
    public class ServerHostAutosaveTests
    {
        private string _dir = null!;
        private Process? _proc;
        private readonly StringBuilder _output = new();
        private string Output() { lock (_output) return _output.ToString(); }

        [SetUp]
        public void Setup()
        {
            if (Environment.GetEnvironmentVariable("PULSAR4X_HOST_SMOKE") != "1" || Environment.GetEnvironmentVariable("PULSAR4X_SERVER_HOST") is not { Length: > 0 })
                Assert.Ignore("Set PULSAR4X_HOST_SMOKE=1 and PULSAR4X_SERVER_HOST to run the server process tests.");
            _dir = Path.Combine(Path.GetTempPath(), "p4x-host-autosave-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (_proc is { HasExited: false }) _proc.Kill(); } catch (InvalidOperationException) { }
            _proc?.Dispose();
            try { if (_dir != null) Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private string WriteSave()
        {
            var game = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
            var human = game.Factions.Keys.Where(id => id != game.GameMasterFaction.Id).OrderBy(id => id).First();
            var known = (game.Factions[human].TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var gdb26) ? gdb26 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).KnownSystems;
            if (!known.Contains(game.Systems[0].ID)) known.Add(game.Systems[0].ID);
            game.LocalHumanFactionId = human;
            string save = Path.Combine(_dir, "game.sav");
            Game.SaveToFile(game, save);
            return save;
        }

        private ProcessStartInfo Psi(params string[] args)
        {
            string exe = Environment.GetEnvironmentVariable("PULSAR4X_SERVER_HOST")!;
            var psi = new ProcessStartInfo(exe.EndsWith(".dll") ? "dotnet" : exe) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _dir };
            if (exe.EndsWith(".dll")) psi.ArgumentList.Add(exe);
            foreach (var a in args) psi.ArgumentList.Add(a);
            return psi;
        }

        private void Launch(ProcessStartInfo psi)
        {
            _proc = Process.Start(psi)!;
            _proc.OutputDataReceived += (_, e) => { lock (_output) _output.AppendLine(e.Data); };
            _proc.ErrorDataReceived += (_, e) => { lock (_output) _output.AppendLine(e.Data); };
            _proc.BeginOutputReadLine(); _proc.BeginErrorReadLine();
        }

        private AdminHandoff Start(string save, params string[] extra) => StartFrom(new[] { "--save", save }, extra);

        private AdminHandoff StartFrom(string[] source, params string[] extra)
        {
            Launch(Psi(source.Concat(new[] { "--mods", Path.GetFullPath("Data"), "--port", "0", "--bind", "127.0.0.1",
                "--tokens", Path.Combine(_dir, "tokens.json"), "--admin-file", Path.Combine(_dir, "admin.json") }).Concat(extra).ToArray()));
            var sw = Stopwatch.StartNew();
            AdminHandoff? h = null;
            while (sw.Elapsed < TimeSpan.FromSeconds(120) && (h = AdminChannelClient.ReadHandoff(Path.Combine(_dir, "admin.json"))) == null && !_proc!.HasExited) Thread.Sleep(200);
            Assert.That(h, Is.Not.Null, "no admin handoff file; output:\n" + Output());
            return h!;
        }

        private static async Task StepDays(AdminChannelClient c, int days)
        {
            for (int i = 0; i < days; i++)
            {
                var target = (await c.GetClockAsync())!.GameTimeUtc.Date.AddDays(1);
                Assert.That((await c.ControlClockAsync(new AdminClockRequest(AdminClockAction.StepOnce, TimeSpan.FromDays(1))))!.Success, Is.True);
                var sw = Stopwatch.StartNew();
                while (true)
                {
                    var clk = await c.GetClockAsync();
                    if (clk is { Running: false } && clk.GameTimeUtc >= target) break;
                    if (sw.Elapsed > TimeSpan.FromSeconds(60)) Assert.Fail("the step did not finish");
                    await Task.Delay(100);
                }
            }
        }

        private async Task<Game> StopAndLoad(AdminHandoff h, string save)
        {
            using (var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token))
                Assert.That((await c.ShutdownAsync())!.Success, Is.True);
            Assert.That(_proc!.WaitForExit(60_000), Is.True, Output());
            Assert.That(_proc.ExitCode, Is.EqualTo(0), Output());
            return Game.LoadFromFile(save);
        }

        private string[] Autosaves() => Directory.GetFiles(_dir, "game.autosave*").Select(Path.GetFileName).OrderBy(n => n).ToArray()!;

        [Test]
        public async Task TheFlags_SetTheIntervalAndTheCount_AndAreSavedWithTheGame()
        {
            var save = WriteSave();
            var h = Start(save, "--autosave-interval-days", "2", "--autosave-count", "2");
            Assert.That(Output(), Does.Contain("autosave: every 2 game day(s) at midnight, keeping 2"));
            using (var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token)) await StepDays(c, 5);   // saves at Jan 3, Jan 5
            var loaded = await StopAndLoad(h, save);
            Assert.That(Autosaves(), Is.EqualTo(new[] { "game.autosave1", "game.autosave2" }));
            Assert.That(Game.LoadFromFile(Path.Combine(_dir, "game.autosave1")).TimePulse.GameGlobalDateTime, Is.EqualTo(new DateTime(2050, 1, 3)));
            Assert.That(Game.LoadFromFile(Path.Combine(_dir, "game.autosave2")).TimePulse.GameGlobalDateTime, Is.EqualTo(new DateTime(2050, 1, 5)));
            Assert.That(Directory.GetFiles(_dir, "*.tmp*"), Is.Empty);
            Assert.That(loaded.Autosave, Is.EqualTo(new AutosaveSettings { Enabled = true, IntervalDays = 2, Count = 2 }));
        }

        [Test]
        public async Task ByDefault_ItIsOn_EveryDay_ThreeFiles_BesideTheSave()
        {
            var save = WriteSave();
            var h = Start(save);
            Assert.That(Output(), Does.Contain("autosave: every 1 game day(s) at midnight, keeping 3"));
            using (var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token)) await StepDays(c, 4);
            await StopAndLoad(h, save);
            Assert.That(Autosaves(), Is.EqualTo(new[] { "game.autosave1", "game.autosave2", "game.autosave3" }));
        }

        [Test]
        public async Task NoAutosave_WritesNothing_AndIsSavedAsOff()
        {
            var save = WriteSave();
            var h = Start(save, "--no-autosave");
            Assert.That(Output(), Does.Contain("autosave: off"));
            using (var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token)) await StepDays(c, 3);
            var loaded = await StopAndLoad(h, save);
            Assert.That(Autosaves(), Is.Empty);
            Assert.That(loaded.Autosave.Enabled, Is.False);
        }

        [Test]
        public async Task TheAutosaves_FollowSavePath_NotTheFileTheServerStartedFrom()
        {
            var save = WriteSave();
            var dir = Path.Combine(_dir, "auto");
            // started from the save, but its path given elsewhere: the autosaves follow --save-path
            var h = Start(save, "--save-path", Path.Combine(_dir, "moved", "Elsewhere.sav"));
            Assert.That(Output(), Does.Contain(Path.Combine(_dir, "moved", "Elsewhere")));
            using (var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token)) await StepDays(c, 1);
            await StopAndLoad(h, Path.Combine(_dir, "moved", "Elsewhere.sav"));
            Assert.That(File.Exists(Path.Combine(_dir, "moved", "Elsewhere.autosave1")), Is.True, Output());
            Assert.That(Autosaves(), Is.Empty, "not beside the --save file");
            Assert.That(Directory.Exists(dir), Is.False);
        }

        [Test]
        public async Task AScenarioGameWithNoSaveFile_AutosavesToAutosaveDir_UnderTheGameName()
        {
            var dir = Path.Combine(_dir, "auto");
            var h = StartFrom(new[] { "--scenario", "Pulsar4x.Scenario.EarlyTech" }, "--autosave-dir", dir);
            Assert.That(Output(), Does.Contain("autosave: every 1 game day(s)").And.Contain(dir));
            Assert.That(Output(), Does.Contain("stopping will not save"));
            using (var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token))
            {
                await StepDays(c, 1);
                Assert.That((await c.ShutdownAsync())!.Success, Is.True);
            }
            Assert.That(_proc!.WaitForExit(60_000), Is.True, Output());
            var files = Directory.GetFiles(dir, "*.autosave1");
            Assert.That(files, Has.Length.EqualTo(1), Output());
            Assert.That(Game.LoadFromFile(files[0]).TimePulse.GameGlobalDateTime.Date, Is.GreaterThan(Game.LoadFromFile(files[0]).Settings.StartDateTime.Date));
        }

        [Test]
        public void AScenarioGameWithNeitherASaveFileNorADir_SaysItWillNotAutosave()
        {
            Launch(Psi("--scenario", "Pulsar4x.Scenario.EarlyTech", "--mods", Path.GetFullPath("Data"), "--port", "0", "--bind", "127.0.0.1",
                "--tokens", Path.Combine(_dir, "tokens.json")));
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(120) && !Output().Contains("autosave:") && !_proc!.HasExited) Thread.Sleep(200);
            Assert.That(Output(), Does.Contain("autosave: on, but there is no save file or --autosave-dir"));
        }

        [TestCase("--autosave-count", "0")]
        [TestCase("--autosave-count", "21")]
        [TestCase("--autosave-interval-days", "0")]
        [TestCase("--autosave-interval-days", "abc")]
        [TestCase("--autosave-count", "")]
        public void BadFlagValues_AreRefused_WithUsage(string flag, string value)
        {
            var save = WriteSave();
            var args = new List<string> { "--save", save, flag };
            if (value.Length > 0) args.Add(value);
            Launch(Psi(args.ToArray()));
            Assert.That(_proc!.WaitForExit(60_000), Is.True, Output());
            Assert.That(_proc.ExitCode, Is.EqualTo(2), Output());
            Assert.That(Output(), Does.Contain("usage:").Or.Contain("autosave"));
        }

        [Test]
        public void NoAutosave_CannotBeCombinedWithTheTuningFlags()
        {
            Launch(Psi("--save", WriteSave(), "--no-autosave", "--autosave-count", "2"));
            Assert.That(_proc!.WaitForExit(60_000), Is.True, Output());
            Assert.That(_proc.ExitCode, Is.EqualTo(2));
            Assert.That(Output(), Does.Contain("--no-autosave cannot be combined"));
        }
    }
}
