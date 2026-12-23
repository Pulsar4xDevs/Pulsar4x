using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Interface.Menus;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the loading screen over a quickstart, a save loaded back and a failed load (<see cref="LoadingScript"/>).</summary>
        public const string LoadingFlag = "--dev-autotest-loading";

        static bool LoadingFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, LoadingFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The loading screen, driven the way the menus do: a quickstart (shots while it builds, and once the game is up), the
        /// game saved and loaded back through the Load dialog's path, then a file that is not a save (the error comes back to the
        /// dialog and no game changes).
        /// </summary>
        IEnumerable<int> LoadingScript()
        {
            _window.Maximize();
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings

            // ---- Quickstart ----
            bool shown = false;
            string? failed = null;
            var started = DateTime.UtcNow;
            NewGameMenu.QuickstartGame(onShown: () => shown = true, onFailed: e => failed = e);
            Log($"quickstart started, busy {LoadingScreen.Busy}");
            yield return 3;
            Shot("ls-a-quickstart-early");
            yield return 20;
            Shot("ls-b-quickstart-later");
            int waited = 0;
            while (!shown && failed == null && waited++ < 3000)
                yield return 1;
            Log($"quickstart: shown {shown}, failed '{failed}', after {(DateTime.UtcNow - started).TotalSeconds:0.00} s and {waited} frames of waiting");
            MainMenuItems.GetInstance().SetActive(false);
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            yield return 1;
            Shot("ls-c-quickstart-revealing");
            yield return SettleFrames;
            Shot("ls-d-quickstart-up");
            yield return 2;

            // ---- Save, then load it back ----
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            string save = Path.Combine(_folder, "loading-autotest" + FileDialogLocations.SaveExtension);
            lifecycle.SaveGame(save);
            Log($"saved {save} ({new FileInfo(save).Length} bytes)");
            shown = false;
            bool loadFailed = false;
            started = DateTime.UtcNow;
            LoadGame.GetInstance().LoadFile(save, onShown: () => shown = true, onFailed: () => loadFailed = true);
            yield return 3;
            Shot("ls-e-load-early");
            waited = 0;
            while (!shown && !loadFailed && waited++ < 3000)
                yield return 1;
            Log($"load: shown {shown}, failed {loadFailed}, after {(DateTime.UtcNow - started).TotalSeconds:0.00} s");
            yield return SettleFrames;
            Shot("ls-f-load-up");
            yield return 2;

            // ---- A file that is not a save ----
            string bad = Path.Combine(_folder, "not-a-save" + FileDialogLocations.SaveExtension);
            File.WriteAllText(bad, "this is not a save");
            var gameBefore = lifecycle.Game;
            shown = false;
            loadFailed = false;
            LoadGame.GetInstance().LoadFile(bad, onShown: () => shown = true, onFailed: () => loadFailed = true);
            waited = 0;
            while (!shown && !loadFailed && waited++ < 3000)
                yield return 1;
            Log($"bad load: shown {shown}, failed {loadFailed}, same game {ReferenceEquals(gameBefore, lifecycle.Game)}, busy {LoadingScreen.Busy}");
            yield return SettleFrames;
            Shot("ls-g-bad-load");
            yield return 2;
        }
    }
}
