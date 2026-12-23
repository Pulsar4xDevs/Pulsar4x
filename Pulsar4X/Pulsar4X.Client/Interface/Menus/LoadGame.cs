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

    internal bool LoadLatest()
    {
        try
        {
            var files = Directory.EnumerateFiles(_filePath)
                .Where(f => f.EndsWith(FileDialogLocations.SaveExtension, StringComparison.OrdinalIgnoreCase));
            DateTime date = DateTime.UnixEpoch;
            string? fileToLoad = null;
            foreach (var file in files)
            {
                FileInfo fi = new FileInfo(file);
                if (fi.LastWriteTime > date)
                {
                    fileToLoad = file;
                    date = fi.LastWriteTime;
                }
            }
            if (string.IsNullOrEmpty(fileToLoad))
            {
                _error = "No save was found.";
                return false;
            }

            return LoadFile(fileToLoad);
        }
        catch (Exception ex) when (!Debugger.IsAttached)
        {
            _error = MessageFor(ex);
            return false;
        }
    }

    internal bool LoadFile(string filenamepath)
    {
        try
        {
            var activation = _uiState.Lifecycle?.LoadGame(filenamepath);
            if (activation == null)
            {
                _error = "Could not load that save.";
                return false;
            }

            _uiState.ActivateGameUI(activation);
            _error = null;
            return true;
        }
        catch (Exception ex) when (!Debugger.IsAttached)
        {
            _error = MessageFor(ex);
            return false;
        }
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

        bool accepted = FileDialog.DisplayLoad(ref _filePath, ref _fileName, ref IsActive, FileDialogLocations.GameLoad(), _error);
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

        if (LoadFile(Path.Combine(_filePath, _fileName)))
            IsActive = false;
        else
        {
            IsActive = true;
            Pulsar4X.Client.MainMenuItems.GetInstance().SetActive(true);
        }
    }
}
