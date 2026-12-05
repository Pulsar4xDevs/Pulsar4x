using System;
using System.IO;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Client.Hosting;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>
/// "Host a Save...": pick a save, set up hosting, start the server. The save is never loaded into this client: its
/// human factions are read from the file's header fields, and the server child process loads it.
/// </summary>
public class HostSaveWindow : UniquePulsarGuiWindow<HostSaveWindow>
{
    private string _filePath = Path.Combine(PulsarMainWindow.GetAppDataPath() ?? "", PulsarMainWindow.SavesPath);
    private string _fileName = "";
    private string? _savePath;
    private SaveHumanFactions? _factions;
    private string? _error;
    // A saved game keeps its own SM consent setting unless the host picks another.
    private readonly HostSettingsDraft _draft = new() { SmChoice = SmConsentChoice.FromSave, AutosaveOverride = false };

    private HostSaveWindow() { }

    internal static HostSaveWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<HostSaveWindow>(out var window)) return window;
        return _uiState.AddUniqueWindow(new HostSaveWindow());
    }

    internal void Open()
    {
        _savePath = null; _factions = null; _error = null;
        SetActive(true);
    }

    internal override void Display()
    {
        if (!IsActive) return;

        if (_savePath == null)
        {
            bool accepted = FileDialog.DisplayLoad(ref _filePath, ref _fileName, ref IsActive, FileDialogLocations.GameLoadWithAutosaves(_uiState.Lifecycle), _error);
            if (!IsActive) { BackToMenu(); return; }
            if (!accepted || string.IsNullOrEmpty(_fileName)) return;
            string path = Path.Combine(_filePath, _fileName);
            var factions = SaveHumanFactionsReader.TryRead(path, out var error);
            if (factions == null) { _error = error ?? "Could not read that save."; return; }
            _savePath = path; _factions = factions; _error = null;
        }

        using var w = Window.Scope("Host a Save", ref IsActive, ImGuiWindowFlags.AlwaysAutoResize);
        if (!IsActive) { BackToMenu(); return; }
        if (!w.Visible) return;

        ImGui.TextUnformatted("Save: " + Path.GetFileName(_savePath));
        ImGui.TextUnformatted($"Starting faction: {_factions!.StartingFactionId}    Human factions: {string.Join(", ", _factions.AllHumanFactionIds)}");
        ImGui.TextDisabled("The save is not opened here: the server loads it.");
        ImGui.Separator();

        var problems = HostSettingsPanel.Draw(_draft, _factions.AllHumanFactionIds, allowKeepSaveSm: true);

        if (_error != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new System.Numerics.Vector4(1f, 0.4f, 0.4f, 1f));
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(_error);
            ImGui.PopTextWrapPos();
            ImGui.PopStyleColor();
        }

        ImGui.Separator();
        if (problems.Count > 0) ImGui.BeginDisabled();
        bool start = ImGui.Button("Start Server");
        if (problems.Count > 0) ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Pick Another Save")) { _savePath = null; _error = null; }
        ImGui.SameLine();
        if (ImGui.Button("Cancel")) { IsActive = false; BackToMenu(); return; }

        if (start) StartServer();
    }

    private void StartServer()
    {
        var settings = _draft.TryBuild(_factions!.AllHumanFactionIds, out _);
        if (settings == null || _savePath == null) return;
        var session = HostingUi.Session(_uiState);
        var pre = session.Preflight(settings, newGame: false);
        if (pre.Block == HostBlock.ExistingServer)
        {
            _error = pre.Message;
            ExistingServerWindow.GetInstance().Show(pre.Existing!, pre.Message ?? "");
            return;
        }
        _error = session.Start(_savePath, PulsarMainWindow.ModsPath, settings, _factions);
        if (_error != null) return;
        IsActive = false;
        HostConsole.GetInstance().SetActive(true);
    }

    private static void BackToMenu() => MainMenuItems.GetInstance().SetActive(true);
}
