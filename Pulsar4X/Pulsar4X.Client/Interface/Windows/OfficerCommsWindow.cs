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
        bool _startSent;
        bool _skipSent;
        // True while a tutorial step's targets are set; once it ends they are cleared once, and other targets (dev scripts) are left alone.
        bool _ownsTargets;
        bool _raise;
        string? _advanceSent;
        string? _lessonSent;
        readonly HashSet<int> _readSent = new();

        private OfficerCommsWindow()
        {
            _flags = ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoCollapse;
        }

        internal static OfficerCommsWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var window))
                return window;

            return _uiState.WindowManager.AddUniqueWindow(new OfficerCommsWindow());
        }

        /// <summary>Open on the newest message (for the dev autotest).</summary>
        internal void OpenInbox()
        {
            _selectedId = null;
            SetActive(true);
        }

        /// <summary>Open on this message, at the front (a NEEDS YOU entry).</summary>
        internal void OpenMessage(int messageId)
        {
            _selectedId = messageId;
            _raise = true;
            SetActive(true);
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
                _lessonSent = null;
                _readSent.Clear();
            }

            // These run every frame, open or not: they start, stop and advance the tutorial and open the window.
            DriveTutorial(comms);
            OpenOnArrival(comms);

            if (!IsActive)
                return;

            // An inbox: the list on the left, the open message on the right. Both panes scroll, so the size is set, not fitted.
            ImGui.SetNextWindowSize(new Vector2(860, 480), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSizeConstraints(new Vector2(560, 300), new Vector2(float.MaxValue, float.MaxValue));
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
            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
            using (var w = Window.Scope("Officer Comms", ref IsActive, _flags))
            {
                ImGui.PopStyleColor();
                if (w.Visible)
                {
                    Kit.PushBody();
                    ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
                    ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
                    DisplayContents(comms);
                    ImGui.PopStyleVar(2);
                    Kit.PopFont();
                }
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

            // A first-steps step's targets, else a one-off lesson's (a lesson waits for the first steps; a step comes first).
            string? targetsId = comms.TutorialStepId ?? comms.LessonId;
            if (targetsId != null || _ownsTargets)
            {
                TutorialHighlight.SetTargets(targetsId, comms.TutorialStepId != null ? comms.TutorialTargets : comms.LessonTargets);
                _ownsTargets = targetsId != null;
            }
            if (comms.LessonId != _lessonSent)
                _lessonSent = null;
            if (comms.TutorialStepId == null && comms.LessonId is { } lessonId && _lessonSent != lessonId && TutorialHighlight.FinalClicked)
            {
                _lessonSent = lessonId;
                Submit(new FinishTutorialLessonCommand(_uiState.FactionId, lessonId));
            }
            // The step moved on: a dev tool may bring this one back, and it must be reported again then.
            if (comms.TutorialStepId != _advanceSent)
                _advanceSent = null;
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

        /// <summary>An inbox: the list on the left, the open message on the right; each pane scrolls on its own.</summary>
        void DisplayContents(CommsSnapshot comms)
        {
            var message = Shown(comms);
            if (message == null)
            {
                Kit.Empty("comms-none", Kit.Glyph.Chat, "No messages",
                    "Your administrators and captains write here when something needs you: a discovery, a shortage, a ship in trouble.");
                return;
            }

            var avail = ImGui.GetContentRegionAvail();
            float listW = Math.Clamp(avail.X * 0.36f, 210f, 320f);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);

            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(6, 8));
            if (ImGui.BeginChild("##comms-list", new Vector2(listW, avail.Y), ImGuiChildFlags.AlwaysUseWindowPadding))
                DisplayList(comms, message);
            ImGui.EndChild();
            ImGui.PopStyleVar();

            ImGui.SameLine(0, 10);
            ImGui.BeginGroup();
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(18, 16));
            var paneMin = ImGui.GetCursorScreenPos();
            const float footerH = 56f;
            if (ImGui.BeginChild("##comms-letter", new Vector2(0, avail.Y), ImGuiChildFlags.AlwaysUseWindowPadding,
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            {
                // The letter scrolls; the verbs stay under it.
                float bodyH = MathF.Max(60, ImGui.GetContentRegionAvail().Y - footerH);
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                if (ImGui.BeginChild("##comms-body", new Vector2(0, bodyH)))
                    DisplayMessage(comms, message);
                ImGui.EndChild();
                ImGui.PopStyleColor();
                ImGui.GetWindowDrawList().AddLine(ImGui.GetCursorScreenPos() - new Vector2(0, 4),
                    ImGui.GetCursorScreenPos() + new Vector2(ImGui.GetContentRegionAvail().X, -4), Kit.U32(Kit.Line));
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4);
                DisplayVerbs(comms, message);
            }
            ImGui.EndChild();
            // The kind's colour down the left edge while the message waits.
            if (!message.Dismissed)
                ImGui.GetWindowDrawList().AddRectFilled(paneMin + new Vector2(0, 10), paneMin + new Vector2(3, avail.Y - 10),
                    Kit.U32(CategoryColour(message.Category)), 2f);
            ImGui.PopStyleVar();
            ImGui.EndGroup();

            ImGui.PopStyleColor();
            ImGui.PopStyleVar();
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

        /// <summary>The open message: the speaker with portrait, the kind and date, the step, the title, the body, what to do.</summary>
        void DisplayMessage(CommsSnapshot comms, CommsMessageSnapshot message)
        {
            if (!message.Read && _readSent.Add(message.Id))
                Submit(new MarkCommsReadCommand(_uiState.FactionId, message.Id));

            bool currentStep = message.TutorialStepId != null && message.TutorialStepId == comms.TutorialStepId;
            var colour = CategoryColour(message.Category);

            if (message.Category == CommsCategory.Tutorial)
            {
                // One entry holds the whole tutorial: the steps a briefing was shown for count as read, and ‹ › pages back through them.
                var briefings = comms.Messages.Where(m => m.Category == CommsCategory.Tutorial).ToList();
                int at = briefings.FindIndex(m => m.Id == message.Id);
                for (int i = 0; i < at; i++)
                    if (!briefings[i].Read && _readSent.Add(briefings[i].Id))
                        Submit(new MarkCommsReadCommand(_uiState.FactionId, briefings[i].Id));
                if (briefings.Count > 1)
                {
                    if (Kit.IconButton("brief-prev", Kit.Glyph.ChevronLeft, "The briefing before this one.", enabled: at > 0))
                        _selectedId = briefings[at - 1].Id;
                    ImGui.SameLine(0, 4);
                    Kit.Small(at < briefings.Count - 1 ? $"Earlier briefing, {at + 1} of {briefings.Count}" : "Earlier briefings", Kit.Muted);
                    ImGui.SameLine(0, 4);
                    if (Kit.IconButton("brief-next", Kit.Glyph.ChevronRight, "The briefing after this one.", enabled: at < briefings.Count - 1))
                        _selectedId = briefings[at + 1].Id;
                    if (at < briefings.Count - 1)
                    {
                        ImGui.SameLine(0, 10);
                        if (Kit.Button("Back to the current step", Kit.Tone.Ghost, Kit.Glyph.Top, height: 24, px: Kit.SmallPx))
                            _selectedId = briefings[^1].Id;
                    }
                }
            }

            float portrait = 64f;
            if (message.PortraitSeed != 0)
                PortraitRenderer.For(_uiState).Draw(new PortraitRef(message.PortraitSeed, message.PortraitRole, message.PortraitSpecies), portrait);
            else
                Kit.IconTile(CategoryGlyph(message.Category), colour, portrait);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            Kit.Label(message.SpeakerName, Kit.Text, Kit.TitlePx);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
            Kit.Small(message.SpeakerTitle, Kit.Muted);
            Kit.Pill(CategoryLabel(message.Category), colour, glyph: CategoryGlyph(message.Category));
            ImGui.SameLine(0, 8);
            Kit.Small(DateDisplay.FormatDateTime(message.PostedOn), Kit.Faint);
            ImGui.EndGroup();

            if (currentStep && comms.TutorialStepCount > 0)
            {
                Kit.Small($"Step {comms.TutorialStepNumber} of {comms.TutorialStepCount}", Kit.Muted);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                Kit.Bar((float)comms.TutorialStepNumber / comms.TutorialStepCount, Kit.Accent, -1, 4);
            }

            Kit.Title(message.Title, Kit.TitlePx + 2);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4);
            Kit.Wrapped(message.Body, Kit.Text, Kit.BodyPx);
            if (message.ActionHint != null)
                Hint(message.ActionHint);
        }

        /// <summary>The verbs, under the letter: the step's Next / Finish, or Acknowledge; a report's Show; Skip tutorial last, quiet.</summary>
        void DisplayVerbs(CommsSnapshot comms, CommsMessageSnapshot message)
        {
            bool currentStep = message.TutorialStepId != null && message.TutorialStepId == comms.TutorialStepId;
            // A running lesson finishes when the player does what it asks, so it has no Acknowledge; it can be skipped.
            bool currentLesson = !currentStep && message.TutorialStepId != null && message.TutorialStepId == comms.LessonId;
            bool any = false;
            if (currentStep)
            {
                bool last = comms.TutorialStepNumber >= comms.TutorialStepCount;
                if (Kit.Button(last ? "Finish" : "Next", Kit.Tone.Primary, last ? Kit.Glyph.Check : Kit.Glyph.ChevronRight))
                    Advance(message.TutorialStepId!);
                Kit.Tip(last ? "End the tutorial." : "Go on to the next step. Doing what the step asks moves on by itself.");
                any = true;
            }
            else if (!message.Dismissed && !currentLesson)
            {
                if (Kit.Button("Acknowledge", Kit.Tone.Primary, Kit.Glyph.Check))
                {
                    Submit(new DismissCommsCommand(_uiState.FactionId, message.Id));
                    _selectedId = null;
                }
                Kit.Tip("Mark it dealt with. It stays in the list.");
                any = true;
            }
            // A briefing teaches the player to find things with the normal controls, so it has no Show button.
            if (message.FocusEntityId is { } focusId && message.Category != CommsCategory.Tutorial)
            {
                if (any) ImGui.SameLine(0, 8);
                if (Kit.Button($"Show {message.FocusName ?? "it"}", Kit.Tone.Secondary, Kit.Glyph.Search))
                    Focus(focusId, message.FocusSystemId);
                Kit.Tip("Select it on the map and follow it with the camera.");
                any = true;
            }
            if (currentLesson)
            {
                if (Kit.Button("Skip lesson", Kit.Tone.Ghost, Kit.Glyph.Cross))
                {
                    _lessonSent = message.TutorialStepId;
                    Submit(new SkipTutorialLessonCommand(_uiState.FactionId, message.TutorialStepId!));
                    _selectedId = null;
                }
                Kit.Tip("End this lesson. It does not come back.");
                any = true;
            }
            if (currentStep)
            {
                ImGui.SameLine();
                Kit.RightAlign(Kit.Measure("Skip tutorial", Kit.BodyPx).X + Kit.BodyPx + 32);
                if (Kit.Button("Skip tutorial", Kit.Tone.Ghost, Kit.Glyph.Cross))
                {
                    _skipSent = true;
                    Submit(new SkipTutorialCommand(_uiState.FactionId));
                    _selectedId = null;
                }
                Kit.Tip("End the tutorial now. Turn it back on in Settings for a new game.");
            }
            if (!any && !currentStep)
                Kit.Small("Acknowledged. Nothing more to do here.", Kit.Faint);
        }

        /// <summary>What to do, in a sunken strip with an accent edge.</summary>
        static void Hint(string hint)
        {
            var dl = ImGui.GetWindowDrawList();
            float w = ImGui.GetContentRegionAvail().X;
            var p = ImGui.GetCursorScreenPos();
            float textW = w - 46;
            ImGui.PushFont(Styles.MediumFont, Kit.BodyPx);
            float h = MathF.Max(36, ImGui.CalcTextSize(hint, false, textW).Y + 18);
            dl.AddRectFilled(p, p + new Vector2(w, h), Kit.U32(Kit.Sunken), 8f);
            dl.AddRectFilled(p, p + new Vector2(3, h), Kit.U32(Kit.Accent), 2f);
            Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, p + new Vector2(20, 18), 12, Kit.U32(Kit.Accent));
            ImGui.SetCursorScreenPos(p + new Vector2(34, 9));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + textW);
            ImGui.PushStyleColor(ImGuiCol.Text, Kit.Accent);
            ImGui.TextUnformatted(hint);
            ImGui.PopStyleColor();
            ImGui.PopTextWrapPos();
            ImGui.PopFont();
            ImGui.SetCursorScreenPos(p);
            ImGui.Dummy(new Vector2(w, h));
        }

        /// <summary>Every message, newest first: a dot when unread, the kind's glyph in its colour, the title, the speaker, the date.</summary>
        void DisplayList(CommsSnapshot comms, CommsMessageSnapshot shown)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6);
            Kit.Label("Inbox", Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 8);
            int waiting = comms.Messages.Count(m => !m.Dismissed && m.Category != CommsCategory.Tutorial)
                + (comms.Messages.Any(m => !m.Dismissed && m.Category == CommsCategory.Tutorial) ? 1 : 0);
            Kit.Small(comms.UnreadCount > 0 ? $"{comms.UnreadCount} unread" : waiting > 0 ? $"{waiting} waiting" : "all dealt with",
                comms.UnreadCount > 0 ? Kit.Accent : Kit.Faint);

            const float rowH = 54f;
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0, 4));
            // The tutorial is one entry, where its newest step falls; every other message is its own.
            int newestTutorial = -1;
            for (int i = comms.Messages.Count - 1; i >= 0 && newestTutorial < 0; i--)
                if (comms.Messages[i].Category == CommsCategory.Tutorial)
                    newestTutorial = i;
            for (int i = comms.Messages.Count - 1; i >= 0; i--)
            {
                var m = comms.Messages[i];
                bool tutorial = m.Category == CommsCategory.Tutorial;
                if (tutorial && i != newestTutorial)
                    continue;
                var size = new Vector2(ImGui.GetContentRegionAvail().X, rowH);
                bool on = tutorial ? shown.Category == CommsCategory.Tutorial : m.Id == shown.Id;
                if (Kit.BeginTile($"comms-row-{(tutorial ? "tutorial" : m.Id.ToString())}", size, out var min, out _, on, on ? Kit.Accent : null,
                        on ? Kit.SurfaceHover : Kit.Surface))
                    _selectedId = m.Id;
                bool unread = tutorial ? comms.Messages.Any(t => t.Category == CommsCategory.Tutorial && !t.Read) : !m.Read;
                bool pending = !m.Dismissed;
                string speaker = tutorial ? "Tutorial" : m.SpeakerName;
                // The newest briefing may be a one-off lesson's, after the first steps: its row reads as that lesson.
                string title = tutorial && !TutorialLessonIds.IsLesson(m.TutorialStepId) ? TutorialLine(comms) : m.Title;
                var dl = ImGui.GetWindowDrawList();
                if (unread)
                    dl.AddCircleFilled(min + new Vector2(10, 16), 3.5f, Kit.U32(Kit.Accent));
                Kit.DrawGlyph(dl, CategoryGlyph(m.Category), min + new Vector2(28, 16), 13, Kit.U32(pending ? CategoryColour(m.Category) : Kit.Faint));
                string date = DateDisplay.FormatDate(m.PostedOn);
                float dw = Kit.Measure(date, Kit.SmallPx).X;
                Kit.TextAt(min + new Vector2(size.X - 10 - dw, 9), date, Kit.Faint, Kit.SmallPx);
                Kit.TextFit(min + new Vector2(42, 7), speaker, size.X - 60 - dw, unread ? Kit.Text : Kit.Muted, Kit.SmallPx + 1);
                Kit.TextFit(min + new Vector2(42, 28), title, size.X - 52, unread ? Kit.Text : Kit.Muted, Kit.BodyPx);
                Kit.EndTile(min, size);
                Kit.Tip(tutorial ? $"The tutorial: {title}. Every briefing so far is inside."
                    : $"{m.Title}\n{m.SpeakerName}, {m.SpeakerTitle} · {CategoryLabel(m.Category)}" + (pending ? " · waiting" : ""));
            }
            ImGui.PopStyleVar();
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

        static string TutorialLine(CommsSnapshot comms) => comms.TutorialState switch
        {
            TutorialState.Running when comms.TutorialStepCount > 0 => $"Step {comms.TutorialStepNumber} of {comms.TutorialStepCount}",
            TutorialState.Completed => "Completed",
            TutorialState.Skipped => "Skipped",
            _ => "First steps",
        };

        static string CategoryLabel(CommsCategory category) => category switch
        {
            CommsCategory.Tutorial => "Briefing",
            CommsCategory.Alert => "Alert",
            CommsCategory.Discovery => "Discovery",
            _ => "Report",
        };

        static Vector4 CategoryColour(CommsCategory category) => category switch
        {
            CommsCategory.Alert => Kit.Danger,
            CommsCategory.Discovery => Kit.Success,
            CommsCategory.Tutorial => Kit.Accent,
            _ => Kit.Muted,
        };

        static Kit.Glyph CategoryGlyph(CommsCategory category) => category switch
        {
            CommsCategory.Alert => Kit.Glyph.Warning,
            CommsCategory.Discovery => Kit.Glyph.Scan,
            CommsCategory.Tutorial => Kit.Glyph.Flag,
            _ => Kit.Glyph.Chat,
        };
    }
}
