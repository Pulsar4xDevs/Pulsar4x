using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Jon (30 Dec 2026): "On discovering, pop up with an autoname already filled in." When our first ship enters a
    /// generated system, this offers its generated name to keep or change; one system at a time, oldest first, and not
    /// while a tutorial step or lesson is running. Closing it keeps the name. The galaxy view opens it to rename a known
    /// system at any time (<see cref="Rename"/>).
    /// </summary>
    public class SystemNamingWindow : UniquePulsarGuiWindow<SystemNamingWindow>
    {
        /// <summary>Systems we answered that the server has not yet taken off the queue.</summary>
        readonly HashSet<string> _answered = new();
        /// <summary>The system the galaxy view asked to rename, or null for the discovery prompt.</summary>
        string? _renameId;
        /// <summary>The system the text box was filled for.</summary>
        string? _shownId;
        string _typed = "";
        bool _focus;
        Guid _sessionId;

        private SystemNamingWindow()
        {
            _flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings;
        }

        internal static SystemNamingWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<SystemNamingWindow>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new SystemNamingWindow());
        }

        /// <summary>Open the box for one of our known systems, filled with our name for it.</summary>
        internal void Rename(string systemId)
        {
            _renameId = systemId;
            _shownId = null;
        }

        internal override void Display()
        {
            var client = _uiState.GameClient;
            if (client == null || !client.IsConnected || _uiState.SMenabled)
                return;
            if (client.Session.SessionId != _sessionId)
            {
                _sessionId = client.Session.SessionId;
                _answered.Clear();
                _renameId = null;
                _shownId = null;
            }
            var galaxy = client.Galaxy;
            var waiting = galaxy.Faction?.SystemsToName ?? Array.Empty<SystemSummary>();
            _answered.RemoveWhere(id => waiting.All(s => s.SystemId != id));

            bool prompt = _renameId == null;
            var system = prompt
                ? SystemNamingUi.Next(galaxy.Faction, galaxy.Comms, _answered)
                : galaxy.KnownSystems.FirstOrDefault(s => s.SystemId == _renameId);
            if (system == null)
            {
                _renameId = null;
                return;
            }
            if (_shownId != system.SystemId)
            {
                _shownId = system.SystemId;
                _typed = system.Name;
                _focus = true;
            }

            var work = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(work.WorkPos + work.WorkSize * 0.5f, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
            bool open = true;
            string title = (prompt ? "New system discovered" : "Rename system") + "###system-naming";
            using (var w = Window.Scope(title, ref open, _flags))
            {
                if (w.Visible)
                {
                    if (prompt)
                    {
                        PlainText.Wrapped("Our ship has entered a star system nobody has charted. Keep the name it was given, or give it one of ours.");
                        int more = waiting.Count(s => s.SystemId != system.SystemId && !_answered.Contains(s.SystemId));
                        if (more > 0)
                            Kit.Small(more == 1 ? "One more new system after this one." : $"{more} more new systems after this one.", Kit.Muted);
                    }
                    else
                    {
                        PlainText.Wrapped("Our name for this system. Other factions keep their own.");
                    }
                    if (_focus)
                    {
                        ImGui.SetKeyboardFocusHere();
                        _focus = false;
                    }
                    ImGui.SetNextItemWidth(280);
                    bool entered = ImGui.InputText("##system-name", ref _typed, NameSystemCommand.MaxNameLength,
                        ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
                    if (Kit.Button((prompt ? "Name it" : "Rename") + "##system-naming-ok", Kit.Tone.Primary) || entered)
                        Answer(system, SystemNamingUi.NameToSend(_typed, system.Name), prompt);
                    ImGui.SameLine();
                    if (Kit.Button((prompt ? "Keep this name" : "Cancel") + "##system-naming-keep", Kit.Tone.Secondary))
                        Answer(system, null, prompt);
                }
            }
            // Closed with the cross: the prompt keeps the name it was given.
            if (!open && _shownId == system.SystemId)
                Answer(system, null, prompt);
        }

        void Answer(SystemSummary system, string? name, bool prompt)
        {
            // The prompt is always answered (null keeps the name); a cancelled rename sends nothing.
            if (prompt || name != null)
                _uiState.GameClient?.SubmitCommandAsync(new NameSystemCommand(_uiState.FactionId, system.SystemId, name));
            if (prompt)
                _answered.Add(system.SystemId);
            _renameId = null;
            _shownId = null;
        }
    }
}
