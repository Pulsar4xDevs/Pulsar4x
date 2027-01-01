using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using GameSettings = Pulsar4X.Client.GameSettings;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>Multiplayer is hidden unless <see cref="GameSettings.ShowMultiplayer"/> is switched on.</summary>
    [TestFixture]
    public class HiddenMultiplayerTests
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

        [Test]
        public void Multiplayer_is_hidden_by_default_and_for_older_settings_files()
        {
            Assert.That(new GameSettings().ShowMultiplayer, Is.False);
            Assert.That(JsonConvert.DeserializeObject<GameSettings>("{}")!.ShowMultiplayer, Is.False);
            var saved = JsonConvert.SerializeObject(new GameSettings { ShowMultiplayer = true });
            Assert.That(JsonConvert.DeserializeObject<GameSettings>(saved)!.ShowMultiplayer, Is.True);
        }

        [Test]
        public void Only_scenarios_with_additional_players_are_marked_multiplayer()
        {
            string mod = Path.Combine(TestContext.CurrentContext.TestDirectory, "Data", "basemod", "modInfo.json");
            var scenarios = GameLifecycle.ListScenarios(new[] { mod }, null);
            Assert.That(scenarios, Has.Count.GreaterThan(1));
            Assert.That(scenarios.Where(s => s.IsMultiplayer).Select(s => Path.GetFileName(Path.GetDirectoryName(s.ManifestPath))),
                Is.EqualTo(new[] { "early-tech-mp3" }));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void A_local_game_rotates_daily_autosaves_whether_or_not_multiplayer_is_shown(bool showMultiplayer)
        {
            var dir = Path.Combine(Path.GetTempPath(), "p4x-local-autosave-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var settings = new GameSettings { ShowMultiplayer = showMultiplayer };
            var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
            typeof(GlobalUIState).GetProperty("GameSettings", Hidden)!.SetValue(state, settings);
            // Skip the constructor: it reads the client's mods folder.
            var lifecycle = (GameLifecycle)RuntimeHelpers.GetUninitializedObject(typeof(GameLifecycle));
            typeof(GameLifecycle).GetField("_state", Hidden)!.SetValue(lifecycle, state);
            var start = new DateTime(2050, 1, 1);
            var game = TestingUtilities.CreateTestUniverse(1, start);
            game.Settings.EnforceSingleThread = true;
            game.Autosaver.SaveFilePath = Path.Combine(dir, "Local.sav");
            try
            {
                lifecycle.GetType().GetMethod("SetGame", Hidden)!.Invoke(lifecycle, new object[] { game });
                Assert.That((game.Autosave.Enabled, game.Autosave.IntervalDays, game.Autosave.Count), Is.EqualTo((true, 1, 3)));
                Assert.That(game.Autosaver.SuspendWhen?.Invoke() ?? false, Is.False);
                for (int day = 1; day <= 4; day++)
                {
                    game.TimePulse.TimeStep(start.AddDays(day));
                    Assert.That(game.Autosaver.WaitIdle(TimeSpan.FromSeconds(20)), Is.True);
                }
                Assert.That(Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n),
                    Is.EqualTo(new[] { "Local.autosave1", "Local.autosave2", "Local.autosave3" }));
                Assert.That(Game.LoadFromFile(Path.Combine(dir, "Local.autosave1")).TimePulse.GameGlobalDateTime,
                    Is.EqualTo(start.AddDays(4)), "the fourth day writes over the first slot");

                Assert.That(lifecycle.ApplyAutosaveSettings(game.Autosave with { Enabled = false }), Is.Null);
                game.TimePulse.TimeStep(start.AddDays(5));
                Assert.That(game.Autosaver.WaitIdle(TimeSpan.FromSeconds(20)), Is.True);
                Assert.That(Game.LoadFromFile(Path.Combine(dir, "Local.autosave2")).TimePulse.GameGlobalDateTime,
                    Is.EqualTo(start.AddDays(2)), "turned off in the game's own settings, it writes nothing");
            }
            finally
            {
                (typeof(GameLifecycle).GetField("_server", Hidden)!.GetValue(lifecycle) as IDisposable)?.Dispose();
                game.Autosaver.WaitIdle(TimeSpan.FromSeconds(10));
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }
    }
}
