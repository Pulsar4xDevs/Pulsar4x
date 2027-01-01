using System;
using System.IO;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Hosting;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>
/// Shown when a hosted server from an earlier session is still running: at startup, and when the player tries to host
/// again. Says so, and offers to open its Host Console (and join), to stop it, or to leave it alone.
/// </summary>
public class ExistingServerWindow : UniquePulsarGuiWindow<ExistingServerWindow>
{
    private string _message = "";
    private bool _confirmStop;
    private bool _stopRequested;

    private ExistingServerWindow() { }

    internal static ExistingServerWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<ExistingServerWindow>(out var window)) return window;
        return _uiState.AddUniqueWindow(new ExistingServerWindow());
    }

    /// <summary>Open the prompt. <paramref name="message"/> is the full player-facing sentence; at startup pass
    /// <see cref="StartupMessage"/>.</summary>
    internal void Show(HostedServerRecord existing, string message)
    {
        _message = string.IsNullOrEmpty(message) ? StartupMessage(existing) : message;
        _confirmStop = false;
        _stopRequested = false;
        SetActive(true);
    }

    public static string StartupMessage(HostedServerRecord existing)
        => "A hosted server from an earlier session is still running on this computer. "
            + HostStartMessages.ExistingServer(existing, "Open its Host Console to rejoin, or stop it to host something else.");

    internal override void Display()
    {
        if (!IsActive) return;
        var session = HostingUi.Session(_uiState);

        var viewport = new Vector2(_uiState.ViewPort.Size.Width, _uiState.ViewPort.Size.Height);
        ImGui.SetNextWindowPos(viewport / 2f, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSizeConstraints(new Vector2(420f, 0f), new Vector2(Math.Max(420f, viewport.X - 40f), float.MaxValue));
        using var w = Window.Scope("Hosted server already running", ref IsActive, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse);
        if (!w.Visible) return;

        var stop = session.StopStatus;
        var record = session.ExistingServer();
        if (record == null && !stop.InProgress)
        {
            // It stopped (we stopped it, or it exited on its own).
            ImGui.PushTextWrapPos(460f);
            ImGui.TextUnformatted(_stopRequested && stop.Phase == HostStopPhase.Stopped
                ? stop.Message + " You can host now."
                : "That server is no longer running. You can host now.");
            ImGui.PopTextWrapPos();
            if (ImGui.Button("OK")) IsActive = false;
            return;
        }

        ImGui.PushTextWrapPos(460f);
        ImGui.TextUnformatted(_message);
        ImGui.PopTextWrapPos();
        ImGui.Separator();

        if (stop.InProgress)
        {
            ImGui.TextUnformatted(stop.Message);
            return;
        }
        if (stop.Phase == HostStopPhase.Failed)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.4f, 0.4f, 1f));
            ImGui.PushTextWrapPos(460f);
            ImGui.TextUnformatted(stop.Message);
            ImGui.PopTextWrapPos();
            ImGui.PopStyleColor();
        }

        if (!_confirmStop)
        {
            if (ImGui.Button("Open Host Console"))
            {
                if (HostingUi.EnsureAttached(_uiState)) HostConsole.GetInstance().SetActive(true);
                IsActive = false;
            }
            ImGui.SameLine();
            if (ImGui.Button("Stop Server...")) _confirmStop = true;
            ImGui.SameLine();
            if (ImGui.Button("Cancel")) IsActive = false;
            return;
        }

        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.85f, 0.3f, 1f));
        ImGui.PushTextWrapPos(460f);
        // Attached first, so the stop can use the admin channel (a save first) instead of a bare signal.
        HostingUi.EnsureAttached(_uiState);
        ImGui.TextUnformatted(HostStopPlan.Warning(session.Admin.IsSupported, Path.GetFileName(record!.SavePath), force: false, windows: OperatingSystem.IsWindows()));
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
        if (ImGui.Button("Stop Server"))
        {
            _stopRequested = true;
            _confirmStop = false;
            session.BeginStop();
        }
        ImGui.SameLine();
        if (ImGui.Button("Keep Running")) _confirmStop = false;
        if (stop.Phase == HostStopPhase.Failed && stop.CanForce)
        {
            ImGui.SameLine();
            if (ImGui.Button("Stop without saving")) { _stopRequested = true; _confirmStop = false; session.BeginStop(force: true); }
        }
    }
}
