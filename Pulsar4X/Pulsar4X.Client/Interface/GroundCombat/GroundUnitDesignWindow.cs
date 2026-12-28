using System.Numerics;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// The Design panel's Ground Units tab: the <see cref="GroundUnitDesigner"/> with the faction's ground forces and orders. A saved design can go
/// on into a group, in the Ground Forces panel.
/// </summary>
public class GroundUnitDesignWindow : UniquePulsarGuiWindow<GroundUnitDesignWindow>
{
    readonly CommandRefusalNotice _refusal = new();
    GroundUnitDesigner _designer = new();
    /// <summary>The game whose components are on the table.</summary>
    IGameClient? _client;

    GroundUnitDesignWindow() { }

    internal static GroundUnitDesignWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<GroundUnitDesignWindow>(out var window))
            return window;
        return _uiState.AddUniqueWindow(new GroundUnitDesignWindow());
    }

    /// <summary>Test hook: what is on the table.</summary>
    internal GroundUnitDesigner DesignerForTest => _designer;

    /// <summary>Puts a copy of a saved design on the table, or leaves the table as it was when the id is null.</summary>
    internal void Open(string? design)
    {
        if (design != null && Client() is { } client)
            _designer.Open(design, GroundForcesSource.Get(client));
    }

    IGameClient? Client()
    {
        if (_uiState.GameClient != _client)
            (_client, _designer) = (_uiState.GameClient, new());
        return _client;
    }

    internal override void Display()
    {
        if (!IsActive)
            return;
        ImGui.SetNextWindowSize(new Vector2(1200, 780), ImGuiCond.FirstUseEver);
        using var w = Window.Scope("Ground Unit Designer", ref IsActive, _flags);
        if (w.Visible)
            DrawEmbedded();
    }

    /// <summary>The designer inside another window (the Design panel).</summary>
    internal void DrawEmbedded()
    {
        if (Client() is not { } client)
            return;
        Kit.PushBody();
        var forces = GroundForcesSource.Get(client);
        if (forces.Reason.Length > 0)
            Kit.Empty("ground-unit-none", Kit.Glyph.Army, "No ground forces", forces.Reason);
        else
        {
            _refusal.Draw(0);
            _designer.Draw(client, forces, Watch, design => GroundForcesWindow.GetInstance().OpenGroupOf(design));
        }
        Kit.PopFont();
    }

    void Watch(Task<CommandResult> order)
    {
        _refusal.Watch(0, order);
        GroundForcesSource.Refresh();
    }
}
