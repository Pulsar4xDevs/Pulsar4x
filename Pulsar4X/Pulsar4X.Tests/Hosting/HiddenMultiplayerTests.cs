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

        [Test]
        public void A_local_game_takes_no_autosaves_while_multiplayer_is_hidden()
        {
            var settings = new GameSettings();
            var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
            typeof(GlobalUIState).GetProperty("GameSettings", Hidden)!.SetValue(state, settings);
            // Skip the constructor: it reads the client's mods folder.
            var lifecycle = (GameLifecycle)RuntimeHelpers.GetUninitializedObject(typeof(GameLifecycle));
            typeof(GameLifecycle).GetField("_state", Hidden)!.SetValue(lifecycle, state);
            var game = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
            lifecycle.GetType().GetMethod("SetGame", Hidden)!.Invoke(lifecycle, new object[] { game });

            Assert.That(game.Autosaver.SuspendWhen!(), Is.True);
            settings.ShowMultiplayer = true;
            Assert.That(game.Autosaver.SuspendWhen!(), Is.False, "read live, no restart needed");
        }
    }
}
