using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>
/// Join a multiplayer server: address, then the lobby's slot and the token its host gave you. The client sends
/// its mod-manifest hash on connect and the server refuses a mismatch. Opened from the main menu; local play
/// never touches it.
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

    private void CheckServer()
    {
        _error = null; _lobby = null; _slot = -1;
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
        _uiState.ActivateGameUI(result.Activation);
        IsActive = false;
    }
}
