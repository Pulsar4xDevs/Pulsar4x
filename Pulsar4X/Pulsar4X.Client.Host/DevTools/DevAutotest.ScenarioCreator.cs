using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: screenshots of the scenario creator (backlog item 20).</summary>
        public const string ScenarioCreatorFlag = "--dev-autotest-scenario-creator";

        static bool ScenarioCreatorFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, ScenarioCreatorFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The scenario creator from the main menu: New game, the creator on a new draft (top, race and portrait, score and save),
        /// the same after Randomise all, then Save and play with the saved scenario selected in New game and its pinned seed.
        /// </summary>
        IEnumerable<int> ScenarioCreatorScript()
        {
            _window.Maximize();
            yield return 30;
            Shot("00-main-menu");
            yield return 3;

            var newGame = NewGameMenu.GetInstance();
            newGame.SetActive(true);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            Shot("01-new-game");
            yield return 3;

            var creator = ScenarioCreatorWindow.GetInstance();
            creator.OpenNew();
            yield return 40;
            creator.AutotestScroll = 0f;
            yield return 3;
            Shot("02-creator-top");
            yield return 3;
            creator.AutotestScroll = 0.45f;
            yield return 3;
            Shot("03-creator-race");
            yield return 3;
            creator.AutotestScroll = 1f;
            yield return 3;
            Shot("04-creator-bottom");
            yield return 3;

            var draft = creator.AutotestDraft ?? throw new InvalidOperationException("the creator has no draft");
            creator.AutotestSetName("Autotest Colony", "A scenario made by the scenario creator autotest.");
            creator.AutotestRandomiseAll();
            draft.PinnedMasterSeed = 424242;
            Log($"Randomised: seed {draft.RandomSeed}, race '{draft.Race.Name}', portrait '{draft.Race.PortraitPack}', gas {draft.Race.BreathableGasSymbol}, gravity {draft.Race.GravityIdeal} m/s2, system {draft.System}, body {draft.Body}");
            creator.AutotestScroll = 0.45f;
            yield return 40;
            Shot("05-creator-randomised-race");
            yield return 3;
            creator.AutotestScroll = 1f;
            yield return 240;
            Shot("06-creator-randomised-bottom");
            yield return 3;

            creator.AutotestSaveAndPlay();
            yield return 60;
            newGame.AutotestScrollToSelected = true;
            yield return 5;
            Shot("07-save-and-play-new-game");
            Log("New game selection after save and play: " + newGame.AutotestSelection);
            yield return 3;
            Log($"Creator open after save and play: {creator.GetActive()}; saved folder '{draft.FolderName}', namespace '{draft.Namespace}'");

            creator.OpenForEdit(draft.FolderName);
            yield return 40;
            creator.AutotestScroll = 0f;
            yield return 3;
            Shot("08-creator-edit-saved");
            yield return 3;
            creator.AutotestScroll = 0.6f;
            yield return 3;
            Shot("09-creator-edit-saved-start");
            yield return 3;
            Log($"Reloaded pin: {creator.AutotestDraft?.PinnedMasterSeed}");
        }
    }
}
