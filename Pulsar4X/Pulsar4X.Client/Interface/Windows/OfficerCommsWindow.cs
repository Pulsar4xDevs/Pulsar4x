using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Officer comms: messages from the faction's administrators and captains, and the first-steps tutorial.
    /// Reads <see cref="IClientGalaxy.Comms"/>; every change goes to the server as a command
    /// (<see cref="MarkCommsReadCommand"/>, <see cref="DismissCommsCommand"/>, <see cref="AdvanceTutorialCommand"/>,
    /// <see cref="SkipTutorialCommand"/>, <see cref="StartTutorialCommand"/>).
    /// <para>The window opens itself when a new tutorial or alert message arrives. An alert does not take keyboard focus;
    /// a tutorial step does, so the briefing comes to the front over the window the last step opened.
    /// Closing it leaves it closed until the next such message. Older messages stay in the inbox.</para>
    /// </summary>
    public class OfficerCommsWindow : UniquePulsarGuiWindow<OfficerCommsWindow>
    {
        Guid _sessionId;
        int? _selectedId;
        int _lastSeenId;
        bool _showInbox;
        bool _startSent;
        bool _skipSent;
        // True while a tutorial step's targets are set; once it ends they are cleared once, and other targets (dev scripts) are left alone.
        bool _ownsTargets;
        bool _raise;
        string? _advanceSent;
        readonly HashSet<int> _readSent = new();

        private OfficerCommsWindow()
        {
            _flags = ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoCollapse;
        }

        internal static OfficerCommsWindow GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<OfficerCommsWindow>(out var window))
                return window;

            return _uiState.AddUniqueWindow(new OfficerCommsWindow());
        }

        internal override void Display()
        {
            var client = _uiState.GameClient;
            if (client == null || !client.IsConnected)
                return;
            var comms = client.Galaxy.Comms;

            // A new or loaded game is a new session: forget what was seen and sent in the last one.
            if (client.Session.SessionId != _sessionId)
            {
                _sessionId = client.Session.SessionId;
                _selectedId = null;
                _lastSeenId = 0;
                _startSent = false;
                _skipSent = false;
                _advanceSent = null;
                _readSent.Clear();
            }

            // These run every frame, open or not: they start, stop and advance the tutorial and open the window.
            DriveTutorial(comms);
            OpenOnArrival(comms);

            if (!IsActive)
                return;

            ImGui.SetNextWindowSize(new Vector2(560, 0), ImGuiCond.FirstUseEver);
            // Bottom right of the map, clear of the function bar and its docked panel on the left and of the Navigator and
            // detail pane on the right: the tutorial points at all of them.
            var work = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(new Vector2(DockLayout.RightEdge - 20, work.WorkPos.Y + work.WorkSize.Y - 20), ImGuiCond.FirstUseEver, new Vector2(1, 1));
            // A new briefing comes to the front, over the window the last step opened.
            if (_raise)
            {
                ImGui.SetNextWindowFocus();
                _raise = false;
            }
            using (var w = Window.Scope("Officer Comms", ref IsActive, _flags))
            {
                if (w.Visible)
                    DisplayContents(comms);
            }
        }

        void DriveTutorial(CommsSnapshot comms)
        {
            bool wanted = _uiState.GameSettings.ShowTutorial && !_uiState.SMenabled;
            if (comms.TutorialOffered && wanted && !_startSent)
            {
                _startSent = true;
                Submit(new StartTutorialCommand(_uiState.FactionId));
            }
            // The setting can be turned off at any time; that ends a running tutorial.
            if (comms.TutorialState == TutorialState.Running && !_uiState.GameSettings.ShowTutorial && !_skipSent)
            {
                _skipSent = true;
                Submit(new SkipTutorialCommand(_uiState.FactionId));
            }

            if (comms.TutorialStepId != null || _ownsTargets)
            {
                TutorialHighlight.SetTargets(comms.TutorialStepId, comms.TutorialTargets);
                _ownsTargets = comms.TutorialStepId != null;
            }
            if (comms.TutorialStepId is not { } stepId || _advanceSent == stepId)
                return;
            bool done = comms.TutorialStepTrigger switch
            {
                TutorialTrigger.ColonyWindowOpened => _uiState.LastClickedEntity is { StarSystemId: { } clickedSystem } clicked
                    && _uiState.GameClient?.Galaxy?.GetSystem(clickedSystem)?.GetEntity(clicked.Id)?.Kind == BodyKind.Colony,
                TutorialTrigger.FocusSelected => StepFocus(comms, stepId) is { } focusId && _uiState.LastClickedEntity?.Id == focusId,
                TutorialTrigger.CameraPinned => StepFocus(comms, stepId) is { } pinId
                    && _uiState.Camera.IsPinnedToEntity && _uiState.Camera.PinnedEntityGuid == pinId,
                TutorialTrigger.TargetClicked => TutorialHighlight.FinalClicked,
                _ => false,
            };
            if (done)
                Advance(stepId);
        }

        static int? StepFocus(CommsSnapshot comms, string stepId)
        {
            for (int i = comms.Messages.Count - 1; i >= 0; i--)
            {
                if (comms.Messages[i].TutorialStepId == stepId)
                    return comms.Messages[i].FocusEntityId;
            }
            return null;
        }

        void OpenOnArrival(CommsSnapshot comms)
        {
            int newest = _lastSeenId;
            foreach (var message in comms.Messages)
            {
                if (message.Id <= _lastSeenId)
                    continue;
                newest = Math.Max(newest, message.Id);
                if (!message.Dismissed && message.Category is CommsCategory.Tutorial or CommsCategory.Alert)
                {
                    IsActive = true;
                    _selectedId = message.Id;
                    _raise |= message.Category == CommsCategory.Tutorial;
                }
            }
            _lastSeenId = newest;
        }

        void DisplayContents(CommsSnapshot comms)
        {
            var message = Shown(comms);
            if (message == null)
            {
                ImGui.TextColored(Styles.DescriptiveColor, "No messages.");
            }
            else
            {
                DisplayMessage(comms, message);
            }

            ImGui.Separator();
            string inboxLabel = comms.UnreadCount > 0 ? $"Inbox ({comms.UnreadCount} unread)" : "Inbox";
            if (ImGui.Button(_showInbox ? "Hide inbox" : inboxLabel))
                _showInbox = !_showInbox;
            int pending = 0;
            foreach (var m in comms.Messages)
            {
                if (!m.Dismissed)
                    pending++;
            }
            if (pending > 1)
            {
                ImGui.SameLine();
                ImGui.TextColored(Styles.DescriptiveColor, $"{pending} messages waiting");
            }
            if (_showInbox)
                DisplayInbox(comms);
        }

        // The chosen message; else the oldest waiting one; else the newest.
        CommsMessageSnapshot? Shown(CommsSnapshot comms)
        {
            CommsMessageSnapshot? firstPending = null;
            foreach (var m in comms.Messages)
            {
                if (m.Id == _selectedId)
                    return m;
                if (firstPending == null && !m.Dismissed)
                    firstPending = m;
            }
            return firstPending ?? (comms.Messages.Count > 0 ? comms.Messages[^1] : null);
        }

        void DisplayMessage(CommsSnapshot comms, CommsMessageSnapshot message)
        {
            if (!message.Read && _readSent.Add(message.Id))
                Submit(new MarkCommsReadCommand(_uiState.FactionId, message.Id));

            float portraitSize = PortraitRenderer.LargeSize;
            if (ImGui.BeginTable("##comms-message", 2, ImGuiTableFlags.SizingFixedFit))
            {
                ImGui.TableSetupColumn("portrait", ImGuiTableColumnFlags.WidthFixed, portraitSize + ImGui.GetStyle().CellPadding.X * 2f);
                ImGui.TableSetupColumn("text", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableNextColumn();
                PortraitRenderer.For(_uiState).Draw(
                    new PortraitRef(message.PortraitSeed, message.PortraitRole, message.PortraitSpecies), portraitSize);

                ImGui.TableNextColumn();
                ImGui.Text(message.SpeakerName);
                ImGui.TextColored(Styles.NeutralColor, message.SpeakerTitle);
                ImGui.TextColored(CategoryColour(message.Category), CategoryLabel(message.Category));
                ImGui.SameLine();
                ImGui.TextColored(Styles.DescriptiveColor, DateDisplay.FormatDateTime(message.PostedOn));
                if (message.TutorialStepId != null && message.TutorialStepId == comms.TutorialStepId)
                    ImGui.TextColored(Styles.DescriptiveColor, $"Step {comms.TutorialStepNumber} of {comms.TutorialStepCount}");

                ImGui.Spacing();
                ImGui.TextColored(Styles.OkColor, message.Title);
                ImGui.PushTextWrapPos(0f);
                ImGui.TextUnformatted(message.Body);
                if (message.ActionHint != null)
                {
                    ImGui.Spacing();
                    ImGui.TextColored(Styles.GoodColor, "> " + message.ActionHint);
                }
                ImGui.PopTextWrapPos();
                ImGui.EndTable();
            }

            ImGui.Spacing();
            bool currentStep = message.TutorialStepId != null && message.TutorialStepId == comms.TutorialStepId;
            if (currentStep)
            {
                bool last = comms.TutorialStepNumber >= comms.TutorialStepCount;
                if (ImGui.Button(last ? "Finish" : "Next"))
                    Advance(message.TutorialStepId!);
                ImGui.SameLine();
                if (ImGui.Button("Skip Tutorial"))
                {
                    _skipSent = true;
                    Submit(new SkipTutorialCommand(_uiState.FactionId));
                    _selectedId = null;
                }
            }
            else if (!message.Dismissed)
            {
                if (ImGui.Button("Acknowledge"))
                {
                    Submit(new DismissCommsCommand(_uiState.FactionId, message.Id));
                    _selectedId = null;
                }
            }

            // A briefing teaches the player to find things with the normal controls, so it has no Focus button.
            if (message.FocusEntityId is { } focusId && message.Category != CommsCategory.Tutorial)
            {
                if (currentStep || !message.Dismissed)
                    ImGui.SameLine();
                if (ImGui.Button($"Focus: {message.FocusName ?? "target"}"))
                    Focus(focusId, message.FocusSystemId);
            }
        }

        void DisplayInbox(CommsSnapshot comms)
        {
            if (!ImGui.BeginChild("##comms-inbox", new Vector2(0, 180), ImGuiChildFlags.Borders))
            {
                ImGui.EndChild();
                return;
            }
            if (comms.Messages.Count == 0)
                ImGui.TextColored(Styles.DescriptiveColor, "Empty.");
            for (int i = comms.Messages.Count - 1; i >= 0; i--)
            {
                var m = comms.Messages[i];
                string mark = m.Read ? "  " : "* ";
                string label = $"{mark}{DateDisplay.FormatDate(m.PostedOn)}  {m.SpeakerName}: {m.Title}##comms-{m.Id}";
                if (!m.Read)
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.OkColor);
                if (ImGui.Selectable(label, m.Id == Shown(comms)?.Id))
                    _selectedId = m.Id;
                if (!m.Read)
                    ImGui.PopStyleColor();
            }
            ImGui.EndChild();
        }

        void Advance(string stepId)
        {
            _advanceSent = stepId;
            Submit(new AdvanceTutorialCommand(_uiState.FactionId, stepId));
            _selectedId = null;
        }

        static void Focus(int entityId, string? systemId)
        {
            if (systemId == null)
                return;
            if (_uiState.SelectedStarSystemId != systemId)
                _uiState.SetActiveSystem(systemId);
            if (_uiState.SelectedSysMapRender == null)
                return;
            _uiState.EntityClicked(entityId, systemId, MouseButtons.Primary);
            _uiState.Camera.PinToEntity(entityId, systemId, _uiState);
        }

        static void Submit(GameCommand command) => _uiState.GameClient?.SubmitCommandAsync(command);

        static string CategoryLabel(CommsCategory category) => category switch
        {
            CommsCategory.Tutorial => "[Briefing]",
            CommsCategory.Alert => "[Alert]",
            CommsCategory.Discovery => "[Discovery]",
            _ => "[Report]",
        };

        static Vector4 CategoryColour(CommsCategory category) => category switch
        {
            CommsCategory.Alert => Styles.BadColor,
            CommsCategory.Discovery => Styles.GoodColor,
            CommsCategory.Tutorial => Styles.HighlightColor,
            _ => Styles.NeutralColor,
        };
    }
}
