using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

public class LoadGame : UniquePulsarGuiWindow<LoadGame>
{
    private string _filePath = Path.Combine(PulsarMainWindow.GetAppDataPath() ?? "", PulsarMainWindow.SavesPath);
    private string _fileName = "savegame";
    private string? _error;

    private LoadGame() {}

    internal static LoadGame GetInstance()
    {
        if(_uiState.WindowManager.TryGetUniqueWindow<LoadGame>(out var window))
        {
            return window;
        }
        return _uiState.WindowManager.AddUniqueWindow(new LoadGame());
    }

    /// <summary>Loads the newest save under the loading screen (the main menu's Continue). <paramref name="onFailed"/> runs
    /// after the error is set for this dialog to show.</summary>
    internal void LoadLatest(Action? onShown, Action? onFailed)
    {
        string? fileToLoad = null;
        try
        {
            var files = Directory.EnumerateFiles(_filePath)
                .Where(f => f.EndsWith(FileDialogLocations.SaveExtension, StringComparison.OrdinalIgnoreCase));
            DateTime date = DateTime.UnixEpoch;
            foreach (var file in files)
            {
                FileInfo fi = new FileInfo(file);
                if (fi.LastWriteTime > date)
                {
                    fileToLoad = file;
                    date = fi.LastWriteTime;
                }
            }
        }
        catch (Exception ex)
        {
            _error = MessageFor(ex);
            onFailed?.Invoke();
            return;
        }
        if (string.IsNullOrEmpty(fileToLoad))
        {
            _error = "No save was found.";
            onFailed?.Invoke();
            return;
        }

        LoadFile(fileToLoad, onShown, onFailed);
    }

    /// <summary>Reads a save off the UI thread under the loading screen, then brings it up. On failure the error is set for
    /// this dialog and <paramref name="onFailed"/> runs.</summary>
    internal void LoadFile(string filenamepath, Action? onShown, Action? onFailed)
    {
        var lifecycle = _uiState.Lifecycle;
        if (lifecycle == null)
        {
            _error = "Could not load that save.";
            onFailed?.Invoke();
            return;
        }
        LoadingScreen.Start("Loading save", Path.GetFileNameWithoutExtension(filenamepath),
            () => lifecycle.PrepareLoad(filenamepath),
            onShown: () =>
            {
                _error = null;
                onShown?.Invoke();
            },
            onFailed: message =>
            {
                _error = message;
                onFailed?.Invoke();
            },
            nullMessage: "Could not load that save.",
            messageFor: MessageFor);
    }

    /// <summary>
    /// A short line for the load dialog: never a stack trace. The engine already writes those messages for the player;
    /// other failures use the exception message, or a generic line when that is empty.
    /// </summary>
    internal static string MessageFor(Exception ex)
    {
        string message = ex.GetBaseException().Message;
        return string.IsNullOrWhiteSpace(message) ? "Could not load that save." : message;
    }

    internal override void Display()
    {
        if (!IsActive)
            return;

        bool accepted = FileDialog.DisplayLoad(ref _filePath, ref _fileName, ref IsActive, FileDialogLocations.GameLoadWithAutosaves(_uiState.Lifecycle), _error);
        if (!accepted)
        {
            if (!IsActive)
                _error = null;
            return;
        }

        if (String.IsNullOrEmpty(_fileName) || String.IsNullOrEmpty(_filePath))
        {
            IsActive = false;
            _error = null;
            return;
        }

        // The dialog stays up under the loading screen; it closes once the game is shown, or stays to show the error.
        LoadFile(Path.Combine(_filePath, _fileName),
            onShown: () => IsActive = false,
            onFailed: () =>
            {
                IsActive = true;
                Pulsar4X.Client.MainMenuItems.GetInstance().SetActive(true);
            });
    }
}
