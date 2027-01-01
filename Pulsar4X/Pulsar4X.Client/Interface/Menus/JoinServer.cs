using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>
/// Join a multiplayer server: address, then the lobby's slot and the token its host gave you, or, where the server takes
/// them (<see cref="LobbyInfo.NewEmpires"/>), a new empire of one's own. The client sends its mod-manifest hash on connect
/// and the server refuses a mismatch. Opened from the main menu; local play never touches it.
/// </summary>
public class JoinServer : UniquePulsarGuiWindow<JoinServer>
{
    private string _address = "127.0.0.1:4200";
    private string _playerName = "Player";
    private string _token = "";
    private int _slot = -1;
    private LobbyInfo? _lobby;
    private string? _error;
    private string? _status;

    // Starting a new empire instead of taking an existing one.
    private bool _newEmpire;
    private string _empireName = "";
    private string _empireAbbreviation = "";
    private int _species, _premade;
    private Task<NewEmpireResult?>? _founding;
    private string? _foundedToken;

    private JoinServer() { }

    internal static JoinServer GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<JoinServer>(out var window)) return window;
        return _uiState.AddUniqueWindow(new JoinServer());
    }

    /// <summary>Splits "host:port" (port optional, default 4200). Null when it isn't a valid address.</summary>
    internal static (string Host, int Port)? ParseAddress(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        int colon = text.LastIndexOf(':');
        if (colon < 0) return (text, 4200);
        if (colon == 0 || !int.TryParse(text[(colon + 1)..], out int port) || port is < 1 or > 65535) return null;
        return (text[..colon], port);
    }

    internal override void Display()
    {
        if (!IsActive) return;

        using var w = Window.Scope("Join Server", ref IsActive, ImGuiWindowFlags.AlwaysAutoResize);
        if (!w.Visible) return;

        ImGui.InputText("Server address", ref _address, 128);
        ImGui.InputText("Player name", ref _playerName, 64);

        if (ImGui.Button("Check server"))
            CheckServer();

        if (_lobby != null)
        {
            ImGui.Separator();
            ImGui.TextUnformatted(_lobby.GameName);
            if (_lobby.NewEmpires is { } offer)
            {
                if (ImGui.RadioButton("Take an existing empire", !_newEmpire)) _newEmpire = false;
                ImGui.SameLine();
                if (!offer.Allowed) ImGui.BeginDisabled();
                if (ImGui.RadioButton("Start a new empire", _newEmpire)) _newEmpire = true;
                if (!offer.Allowed) ImGui.EndDisabled();
                if (!offer.Allowed) PlainText.Disabled(offer.Reason ?? "New empires are closed.");
                if (_newEmpire && offer.Allowed)
                {
                    NewEmpireForm(offer);
                    return;
                }
            }
            foreach (var slot in _lobby.Slots)
            {
                // A claimed slot can still be rejoined with its token.
                string label = slot.Claimed ? $"{slot.Name} (taken)" : slot.Name;
                if (ImGui.RadioButton(label + "##slot" + slot.FactionId, _slot == slot.FactionId))
                    _slot = slot.FactionId;
            }
        }

        ImGui.InputText("Token", ref _token, 128, ImGuiInputTextFlags.Password);

        if (_status != null) PlainText.Disabled(_status);
        if (_error != null) PlainText.Wrapped(_error);

        ImGui.Separator();
        bool canJoin = ParseAddress(_address) != null && _slot >= 0 && _token.Length > 0;
        if (!canJoin) ImGui.BeginDisabled();
        if (ImGui.Button("Join"))
            Join();
        if (!canJoin) ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
            IsActive = false;
    }

    private void NewEmpireForm(NewEmpireOffer offer)
    {
        ImGui.InputText("Empire name", ref _empireName, (uint)NewEmpirePolicy.MaxNameLength);
        ImGui.InputText("Abbreviation (optional)", ref _empireAbbreviation, (uint)NewEmpirePolicy.MaxAbbreviationLength);
        var species = offer.Species.Select(s => s.Name).ToArray();
        if (species.Length > 0)
        {
            _species = Math.Clamp(_species, 0, species.Length - 1);
            ImGui.Combo("Species", ref _species, species, species.Length);
        }
        if (offer.Premades.Count > 0)
        {
            var starts = new[] { "Any" }.Concat(offer.Premades.Select(p => p.Name)).ToArray();
            _premade = Math.Clamp(_premade, 0, starts.Length - 1);
            ImGui.Combo("Start in", ref _premade, starts, starts.Length);
        }
        PlainText.Disabled(offer.Spawn switch
        {
            NewEmpireSpawn.Premades => "You start in one of the starts the host set aside, with the same start as every other empire.",
            NewEmpireSpawn.Host => "The host picks your star system; that can take a minute or two.",
            _ => "You start in a star system nobody holds, with the same start as every other empire.",
        });

        if (_founding is { IsCompleted: true } done)
        {
            _founding = null;
            var result = done.IsCompletedSuccessfully ? done.Result : null;
            if (result?.FactionId is { } id && result.Token != null)
            {
                _slot = id; _token = result.Token; _foundedToken = result.Token;
                _status = $"Your empire is founded in {result.SystemName ?? "its own system"}. Keep the token below: it is the only way back to it.";
                _error = null;
            }
            else _error = result?.Refusal ?? "The server did not found the empire.";
        }

        if (_status != null) PlainText.Disabled(_status);
        if (_error != null) PlainText.Wrapped(_error);
        if (_foundedToken != null)
        {
            ImGui.InputText("Your token", ref _foundedToken, 128, ImGuiInputTextFlags.ReadOnly);
            ImGui.SameLine();
            if (ImGui.SmallButton("Copy")) ImGui.SetClipboardText(_foundedToken);
        }

        ImGui.Separator();
        if (_foundedToken == null)
        {
            bool canFound = ParseAddress(_address) != null && _empireName.Trim().Length > 0 && _founding == null;
            if (!canFound) ImGui.BeginDisabled();
            if (ImGui.Button(_founding == null ? "Start empire" : "Founding...")) StartEmpire(offer);
            if (!canFound) ImGui.EndDisabled();
        }
        else if (ImGui.Button("Play")) Join();
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
            IsActive = false;
    }

    private void StartEmpire(NewEmpireOffer offer)
    {
        _error = null; _status = offer.Spawn == NewEmpireSpawn.Host ? "Waiting for the host to pick your star system..." : "Founding your empire...";
        if (ParseAddress(_address) is not { } address || _uiState.Lifecycle == null) return;
        var request = new NewEmpireRequest(_empireName.Trim(),
            string.IsNullOrWhiteSpace(_empireAbbreviation) ? null : _empireAbbreviation.Trim(),
            offer.Species.Count > 0 ? offer.Species[Math.Clamp(_species, 0, offer.Species.Count - 1)].Id : null,
            _premade > 0 && _premade <= offer.Premades.Count ? offer.Premades[_premade - 1].SystemId : null,
            string.IsNullOrWhiteSpace(_playerName) ? null : _playerName.Trim());
        _founding = _uiState.Lifecycle.StartNewEmpireAsync(address.Host, address.Port, request);
    }

    private void CheckServer()
    {
        _error = null; _lobby = null; _slot = -1; _newEmpire = false; _foundedToken = null;
        if (ParseAddress(_address) is not { } address) { _error = "Enter the address as host:port."; return; }
        if (_uiState.Lifecycle == null) { _error = "Not available."; return; }
        try
        {
            // Bounded to 10 s inside the lifecycle; the UI waits for it (it is a one-off click).
            _lobby = _uiState.Lifecycle.GetLobbyAsync(address.Host, address.Port).GetAwaiter().GetResult();
            if (_lobby == null) _error = "Could not reach that server.";
            else _status = $"{_lobby.Slots.Count} slot(s).";
        }
        catch (Exception ex)
        {
            _error = ex.InnerException?.Message ?? ex.Message;
        }
    }

    private void Join()
    {
        _error = null; _status = null;
        if (ParseAddress(_address) is not { } address || _uiState.Lifecycle == null) return;

        var result = _uiState.Lifecycle.JoinServer(new JoinServerRequest(
            address.Host, address.Port, _slot, _token, string.IsNullOrWhiteSpace(_playerName) ? "Player" : _playerName.Trim()));
        if (!result.Success || result.Activation == null)
        {
            _error = result.Error ?? "Could not join.";
            return;
        }

        _token = "";   // not kept around once used
        _foundedToken = null;
        _uiState.ActivateGameUI(result.Activation);
        IsActive = false;
    }
}
