using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Comms;
using Pulsar4X.Engine;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Dev tools: every tutorial step, where the player's faction is with it, what finishes it, and an editor for the list.
    /// An edit runs in the game as soon as the field is left and the list is valid (<see cref="TutorialDirector.ApplySteps"/>);
    /// Save JSON writes it to the file. With no game running the list can still be edited and saved.
    /// </summary>
    public class TutorialEditorWindow : UniquePulsarGuiWindow<TutorialEditorWindow>
    {
        /// <summary>How often the live state is read from the game: some triggers look through every ship.</summary>
        const double LiveSeconds = 0.5;

        static readonly (string Name, string Text)[] _placeholders =
        {
            ("{colony}", "the home colony"),
            ("{planet}", "the home colony's planet"),
            ("{moon}", "that planet's moon"),
            ("{ship}", "the tutorial ship"),
            ("{item}", "the tutorial item (Plastic)"),
            ("{line}", "the line that makes the item"),
            ("{facility}", "the first job's facility (Passive Sensor S50)"),
            ("{facility-line}", "the line that makes the facility"),
            ("{prefab}", "the Prefab Warehouse, the player's own design first"),
            ("{prefab-line}", "the line that makes the prefab"),
            ("{yard-line}", "the home colony's shipyard line"),
            ("{make}", "the Make target asked for (text only)"),
            ("{faction}", "the player's faction (text only)"),
        };

        sealed record LiveState(TutorialState State, int StepIndex, string? StepId, bool MetWhenPosted, Dictionary<string, TutorialStepStatus> Status);
        sealed record LiveStep(bool Met, bool PassedOver, string Title, string Body, string? CaptainedBody, string? ActionHint, string? Targets,
            (string Text, string Id)[] Placeholders);

        List<TutorialStep> _draft = new();
        IReadOnlyList<TutorialStep> _saved = Array.Empty<TutorialStep>();
        IReadOnlyList<string> _problems = Array.Empty<string>();
        int _selected;
        bool _applyPending;
        string _message = "";
        bool _messageIsBad;

        LiveState? _live;
        LiveStep? _liveStep;
        double _liveAt = double.MinValue;
        string? _liveProblem;

        internal TutorialEditorWindow()
        {
            string? path = TutorialStepFile.FindPath();
            TakeRunningSteps();
            _saved = path != null && TutorialStepFile.Load(path, out _) is { } onDisk ? onDisk : Array.Empty<TutorialStep>();
            if (TutorialDirector.LoadProblem is { } problem)
                Say("Showing the built-in steps. " + problem, true);
        }

        internal static TutorialEditorWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<TutorialEditorWindow>(out var window))
                return window;

            return _uiState.WindowManager.AddUniqueWindow(new TutorialEditorWindow());
        }

        internal IReadOnlyList<TutorialStep> Draft => _draft;
        internal bool Dirty => !_draft.SequenceEqual(_saved);

        internal override void Display()
        {
            var game = GameLifecycle.Instance?.Game;
            // Before the active check: closing the window must not lose an edit that has not been applied yet.
            if (_applyPending && !ImGui.IsAnyItemActive())
                Apply(game);
            if (!IsActive)
                return;

            ImGui.SetNextWindowSize(new Vector2(1150, 720), ImGuiCond.FirstUseEver);
            using (var w = Window.Scope("Tutorial Steps / Editor", ref IsActive, _flags))
            {
                if (!w.Visible)
                    return;
                if (game != null && !_uiState.GameSettings.ShowTutorial)
                    PlainText.Colored(Styles.MediocreColor, "Show Tutorial Briefings is off in Settings: the client skips a running tutorial.");
                DrawContents(game, GameLifecycle.Instance?.Faction);
            }
        }

        /// <summary>The window's contents; <paramref name="game"/> and <paramref name="faction"/> are null when none is running.</summary>
        internal void DrawContents(Game? game, Entity? faction)
        {
            ReadLive(faction);
            DrawState(game, faction);
            DrawFileRow(game);
            ImGui.Separator();

            var size = ImGui.GetContentRegionAvail();
            if (ImGui.BeginChild("steps", new Vector2(size.X * 0.46f, 0), ImGuiChildFlags.Borders))
            {
                DrawListButtons();
                DrawList();
            }
            ImGui.EndChild();
            ImGui.SameLine();
            if (ImGui.BeginChild("step", Vector2.Zero, ImGuiChildFlags.Borders))
            {
                if (_draft.Count == 0)
                    ImGui.TextDisabled("No steps. Press + New Step.");
                else
                {
                    // Each step has its own widget ids, so a half-typed text never moves to another step.
                    ImGui.PushID(_selected);
                    DrawStep(faction);
                    ImGui.PopID();
                }
            }
            ImGui.EndChild();
        }

        // ----- state and file -----

        void DrawState(Game? game, Entity? faction)
        {
            if (faction == null || game == null)
            {
                PlainText.Colored(Styles.DescriptiveColor, "No game or faction: no live state. The steps can still be edited and saved.");
                return;
            }
            if (_live is { } live)
            {
                string line = "Tutorial: " + live.State;
                if (live.StepId != null)
                    line += $", step {live.StepIndex + 1} of {TutorialDirector.Steps.Count} ({live.StepId})"
                        + (live.MetWhenPosted ? ", met when posted: yes, waits for Next" : ", met when posted: no");
                ImGui.TextUnformatted(line);
            }
            if (_liveProblem != null)
                PlainText.Colored(Styles.BadColor, "Live state not read: " + _liveProblem);

            ImGui.BeginDisabled(_live?.StepId == null);
            if (ImGui.Button("Advance"))
                Act(game, faction, () => TutorialDirector.Advance(faction, _live!.StepId!, game.TimePulse.GameGlobalDateTime), "Advanced.");
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(_draft.Count == 0 || _applyPending || _problems.Count > 0);
            if (ImGui.Button("Jump to selected step"))
                Act(game, faction, () => TutorialDirector.JumpTo(faction, _draft[_selected].Id, game.TimePulse.GameGlobalDateTime), "Jumped to the step.");
            ImGui.SameLine();
            if (ImGui.Button("Restart tutorial"))
                Act(game, faction, () => TutorialDirector.JumpTo(faction, _draft[0].Id, game.TimePulse.GameGlobalDateTime), "Restarted.");
            ImGui.EndDisabled();
        }

        void DrawFileRow(Game? game)
        {
            string? path = TutorialStepFile.FindPath();
            bool dirty = Dirty;
            if (ImGui.Button("Reload JSON"))
            {
                if (dirty)
                    ImGui.OpenPopup("discard");
                else
                    Reload(game);
            }
            if (ImGui.BeginPopup("discard"))
            {
                ImGui.TextUnformatted("Discard the unsaved edits?");
                if (ImGui.Button("Discard and reload"))
                {
                    Reload(game);
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel"))
                    ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
            }
            ImGui.SameLine();
            ImGui.BeginDisabled(path == null || _problems.Count > 0);
            if (ImGui.Button("Save JSON"))
                Save(path!);
            ImGui.EndDisabled();
            ImGui.SameLine();
            PlainText.Colored(dirty ? Styles.MediocreColor : Styles.GoodColor, dirty ? "* Unsaved edits" : "Saved");

            PlainText.Wrapped(path == null
                ? $"No {TutorialStepFile.FileName} was found: showing the built-in steps, and there is nowhere to save them."
                : (TutorialStepFile.IsSource(path) ? "Source file: " : "Installed copy (not the source): ") + path);
            if (_message.Length > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, _messageIsBad ? Styles.BadColor : Styles.GoodColor);
                PlainText.Wrapped(_message);
                ImGui.PopStyleColor();
            }
            if (_problems.Count > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                PlainText.Wrapped("Not applied to the game and not saved until this is fixed:\n" + string.Join("\n", _problems));
                ImGui.PopStyleColor();
            }
        }

        void Reload(Game? game)
        {
            if (TutorialDirector.ReloadSteps(null, game) is { } problem)
            {
                Say("Not reloaded. " + problem, true);
                return;
            }
            TakeRunningSteps();
            _saved = TutorialDirector.Steps;
            GameLifecycle.Instance?.PushComms();
            Say($"Reloaded {_draft.Count} steps.", false);
        }

        internal void Save(string path)
        {
            var steps = _draft.ToArray();
            if (TutorialDirector.SaveSteps(path, steps) is { } problem)
            {
                Say("Not saved. " + problem, true);
                return;
            }
            _saved = steps;
            Say($"Saved {steps.Length} steps to {path}", false);
        }

        void TakeRunningSteps()
        {
            _draft = TutorialDirector.Steps.ToList();
            _problems = Array.Empty<string>();
            _applyPending = false;
            _selected = Math.Clamp(_selected, 0, Math.Max(0, _draft.Count - 1));
            _liveAt = double.MinValue;
        }

        internal void Apply(Game? game)
        {
            _applyPending = false;
            _liveAt = double.MinValue;
            _problems = TutorialStepFile.Validate(_draft);
            if (_problems.Count > 0)
                return;
            using (game?.EnterScope())
                TutorialDirector.ApplySteps(_draft, game);
            GameLifecycle.Instance?.PushComms();
        }

        void Act(Game game, Entity faction, Func<string?> action, string done)
        {
            string? refusal;
            using (game.EnterScope())
                refusal = action();
            Say(refusal ?? done, refusal != null);
            _liveAt = double.MinValue;
            GameLifecycle.Instance?.PushComms();
        }

        void Say(string message, bool bad)
        {
            _message = message;
            _messageIsBad = bad;
        }

        // ----- the list -----

        void DrawListButtons()
        {
            if (ImGui.Button("+ New Step"))
                Insert(new TutorialStep(FreeId("new-step"), CommsSpeakerRole.Administrator, "New step", "What the speaker says.",
                    TutorialFocus.None, TutorialTrigger.Acknowledge));
            bool none = _draft.Count == 0;
            ImGui.SameLine();
            ImGui.BeginDisabled(none);
            if (ImGui.Button("Duplicate"))
                Insert(_draft[_selected] with { Id = FreeId(_draft[_selected].Id + "-copy") });
            ImGui.SameLine();
            if (ImGui.Button("Delete"))
                Delete();
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(none || _selected == 0);
            if (ImGui.Button("Up"))
                Move(-1);
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(none || _selected >= _draft.Count - 1);
            if (ImGui.Button("Down"))
                Move(1);
            ImGui.EndDisabled();
        }

        /// <summary>Put the step in after the selected one, and select it.</summary>
        internal void Insert(TutorialStep step)
        {
            _selected = _draft.Count == 0 ? 0 : _selected + 1;
            _draft.Insert(_selected, step);
            Edited();
        }

        internal void Delete()
        {
            _draft.RemoveAt(_selected);
            _selected = Math.Clamp(_selected, 0, Math.Max(0, _draft.Count - 1));
            Edited();
        }

        internal void Move(int by)
        {
            (_draft[_selected], _draft[_selected + by]) = (_draft[_selected + by], _draft[_selected]);
            _selected += by;
            Edited();
        }

        internal void Select(int index)
        {
            _selected = index;
            _liveAt = double.MinValue;
        }

        void Edited()
        {
            _applyPending = true;
            _message = "";
            _liveAt = double.MinValue;
        }

        string FreeId(string wanted)
        {
            string id = wanted;
            for (int i = 2; _draft.Any(s => s.Id == id); i++)
                id = $"{wanted}-{i}";
            return id;
        }

        void DrawList()
        {
            if (!ImGui.BeginTable("step-list", 5, Styles.TableFlags | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable))
                return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 24);
            ImGui.TableSetupColumn("Id");
            ImGui.TableSetupColumn("Title");
            ImGui.TableSetupColumn("Trigger");
            ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Passed over").X);
            ImGui.TableHeadersRow();
            for (int i = 0; i < _draft.Count; i++)
            {
                var step = _draft[i];
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable($"{i + 1}##step", _selected == i, ImGuiSelectableFlags.SpanAllColumns))
                    Select(i);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(step.Id);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(step.Title);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(step.Trigger.ToString());
                ImGui.TableNextColumn();
                if (_live != null && _live.Status.TryGetValue(step.Id, out var status))
                    PlainText.Colored(StatusColour(status), StatusText(status));
                else
                    ImGui.TextDisabled("-");
            }
            ImGui.EndTable();
        }

        static string StatusText(TutorialStepStatus status) => status == TutorialStepStatus.PassedOver ? "Passed over" : status.ToString();

        static Vector4 StatusColour(TutorialStepStatus status)
            => status switch
            {
                TutorialStepStatus.Active => Styles.OkColor,
                TutorialStepStatus.Done => Styles.GoodColor,
                TutorialStepStatus.Met => Styles.MediocreColor,
                TutorialStepStatus.PassedOver => Styles.MediocreColor,
                _ => Styles.NeutralColor,
            };

        // ----- one step -----

        void DrawStep(Entity? faction)
        {
            var step = _draft[_selected];
            var edited = step;

            ImGui.SeparatorText("Starts");
            PlainText.Wrapped(_selected == 0
                ? "First step: posted when the tutorial starts, even when its trigger is met."
                : $"When '{_draft[_selected - 1].Id}' finishes (its trigger, or Next).");
            bool engine = TutorialTriggers.IsEngineChecked(step.Trigger);
            PlainText.Wrapped(PassOverRule(step.Trigger));

            ImGui.SeparatorText("Finishes");
            edited = edited with { Trigger = EnumCombo("Trigger", step.Trigger, TutorialTriggers.Describe) };
            PlainText.Wrapped(TutorialTriggers.Describe(step.Trigger));
            PlainText.Wrapped(engine
                ? "Engine-checked: TutorialDirector.Check, after each command and each clock advance. Next finishes it too."
                : step.Trigger == TutorialTrigger.Acknowledge
                    ? "Client-reported: the Next button sends AdvanceTutorialCommand."
                    : "Client-reported: the client sees it and sends AdvanceTutorialCommand. Next finishes it too.");
            if (_liveStep != null && engine && step.Trigger != TutorialTrigger.TimeAdvanced)
            {
                PlainText.Colored(_liveStep.Met ? Styles.GoodColor : Styles.NeutralColor, "Met in the game now (AlreadyDone): " + (_liveStep.Met ? "yes" : "no"));
                PlainText.Colored(Styles.NeutralColor, "Would be passed over now: " + (_liveStep.PassedOver ? "yes" : "no"));
            }
            else if (_liveStep != null)
                PlainText.Colored(Styles.NeutralColor, "Met in the game now: only seen while it runs (AlreadyDone: no).");

            edited = edited with { Focus = EnumCombo("Focus", step.Focus, FocusText) };
            if (step.Focus == TutorialFocus.None && step.Trigger is TutorialTrigger.FocusSelected or TutorialTrigger.CameraPinned)
                PlainText.Colored(Styles.MediocreColor, "This trigger needs a Focus. Without one only Next finishes the step.");
            edited = edited with { ActionHint = Optional(TextBox("Action hint", step.ActionHint ?? "", 1)) };
            edited = edited with { Targets = Optional(TextBox("Targets", step.Targets ?? "", 3)) };
            ImGui.TextDisabled("Outlined UI: '>' goes one level deeper, '|' is an alternative on the same level.");
            if (step.Targets == null && step.Trigger == TutorialTrigger.TargetClicked)
                PlainText.Colored(Styles.MediocreColor, "This trigger needs Targets. Without them only Next finishes the step.");
            if (_liveStep?.Targets is { } targets)
                PlainText.Wrapped("Resolved: " + targets);

            ImGui.SeparatorText("Message");
            edited = edited with { Id = TextBox("Id", step.Id, 1) };
            edited = edited with { Speaker = EnumCombo("Speaker", step.Speaker, null) };
            edited = edited with { Title = TextBox("Title", step.Title, 1) };
            edited = edited with { Body = TextBox("Body", step.Body, 8) };
            edited = edited with { CaptainedBody = Optional(TextBox("Captained body", step.CaptainedBody ?? "", 5)) };
            ImGui.TextDisabled("Captained body: said instead of Body while the tutorial ship has a captain. Optional.");

            if (edited != step)
            {
                _draft[_selected] = edited;
                Edited();
            }

            if (ImGui.CollapsingHeader("Resolved Preview", ImGuiTreeNodeFlags.DefaultOpen))
                DrawPreview(faction);
            if (ImGui.CollapsingHeader("Placeholders"))
                DrawPlaceholders();
        }

        static string PassOverRule(TutorialTrigger trigger)
            => trigger switch
            {
                TutorialTrigger.CargoDesignSaved => "Passed over only when a ship with a cargo hold or shuttle bay exists already (the CargoDesignSaved rule: "
                    + "the build step after it speaks of \"that design\"). When only a design exists, the step is posted and waits for Next.",
                TutorialTrigger.TimeAdvanced => "Never passed over: it needs the clock to move after it is posted.",
                _ when TutorialTriggers.IsEngineChecked(trigger) => "Passed over, with no message, when its trigger is met already.",
                _ => "Never passed over: only the client sees this trigger.",
            };

        static string FocusText(TutorialFocus focus)
            => focus switch
            {
                TutorialFocus.HomeColony => "The home colony's planet.",
                TutorialFocus.TutorialShip => "The tutorial ship: the first captained ship that can geo survey, else any captained ship, else the first that can geo survey.",
                _ => "No entity.",
            };

        void DrawPreview(Entity? faction)
        {
            if (_liveStep is not { } live)
            {
                PlainText.Disabled(faction == null ? "The placeholders are filled in from a running game." : "Not read yet.");
                return;
            }
            PlainText.Colored(Styles.HighlightColor, live.Title);
            PlainText.Wrapped(live.Body);
            if (live.ActionHint != null)
                PlainText.Wrapped("Hint: " + live.ActionHint);
            if (live.CaptainedBody != null)
            {
                ImGui.TextDisabled("With a captain aboard:");
                PlainText.Wrapped(live.CaptainedBody);
            }
        }

        void DrawPlaceholders()
        {
            if (!ImGui.BeginTable("placeholders", 4, Styles.TableFlags))
                return;
            ImGui.TableSetupColumn("Name");
            ImGui.TableSetupColumn("Meaning");
            ImGui.TableSetupColumn("In text");
            ImGui.TableSetupColumn("In Targets");
            ImGui.TableHeadersRow();
            for (int i = 0; i < _placeholders.Length; i++)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(_placeholders[i].Name);
                ImGui.TableNextColumn();
                PlainText.Wrapped(_placeholders[i].Text);
                ImGui.TableNextColumn();
                PlainText.Wrapped(_liveStep?.Placeholders[i].Text ?? "-");
                ImGui.TableNextColumn();
                PlainText.Wrapped(_liveStep?.Placeholders[i].Id ?? "-");
            }
            ImGui.EndTable();
        }

        static string? Optional(string text) => string.IsNullOrWhiteSpace(text) ? null : text;

        static string TextBox(string label, string text, int lines)
        {
            ImGui.TextUnformatted(label);
            ImGui.SetNextItemWidth(-1);
            // The limit is in UTF-8 bytes; ImGui cuts a text that is longer.
            uint limit = (uint)Math.Max(8000, text.Length * 4 + 1000);
            if (lines == 1)
                ImGui.InputText("##" + label, ref text, limit);
            else
                ImGui.InputTextMultiline("##" + label, ref text, limit, new Vector2(-1, ImGui.GetTextLineHeight() * lines + 8), ImGuiInputTextFlags.WordWrap);
            return text;
        }

        static T EnumCombo<T>(string label, T value, Func<T, string>? describe) where T : struct, Enum
        {
            ImGui.SetNextItemWidth(220);
            if (!ImGui.BeginCombo(label, value.ToString()))
                return value;
            foreach (var option in Enum.GetValues<T>())
            {
                if (ImGui.Selectable(option.ToString(), option.Equals(value)))
                    value = option;
                if (describe != null && ImGui.IsItemHovered())
                    PlainText.Tooltip(describe(option));
            }
            ImGui.EndCombo();
            return value;
        }

        // ----- live state -----

        void ReadLive(Entity? faction)
        {
            if (faction == null)
            {
                _live = null;
                _liveStep = null;
                _liveProblem = null;
                return;
            }
            if (ImGui.GetTime() - _liveAt < LiveSeconds)
                return;
            _liveAt = ImGui.GetTime();
            // The clock's thread may be changing what is read here: keep the last state then, and say so.
            try
            {
                var steps = TutorialDirector.Steps;
                faction.TryGetDataBlob<FactionCommsDB>(out var db);
                var status = new Dictionary<string, TutorialStepStatus>();
                for (int i = 0; i < steps.Count; i++)
                    status[steps[i].Id] = TutorialDirector.StatusOf(faction, i);
                _live = new LiveState(db?.TutorialState ?? TutorialState.NotStarted, db?.TutorialStepIndex ?? 0,
                    db == null ? null : TutorialDirector.Current(db)?.Id, db?.TutorialStepMetWhenPosted ?? false, status);
                _liveStep = _draft.Count == 0 ? null : ReadStep(faction, _draft[_selected]);
                _liveProblem = null;
            }
            catch (Exception ex)
            {
                _liveProblem = ex.Message;
            }
        }

        static LiveStep ReadStep(Entity faction, TutorialStep step)
            => new(TutorialDirector.AlreadyDone(faction, step), TutorialDirector.IsPassedOver(faction, step),
                TutorialDirector.Fill(step.Title, faction), TutorialDirector.Fill(step.Body, faction),
                step.CaptainedBody == null ? null : TutorialDirector.Fill(step.CaptainedBody, faction),
                step.ActionHint == null ? null : TutorialDirector.Fill(step.ActionHint, faction),
                TutorialDirector.TargetsFor(faction, step),
                _placeholders.Select(p => (TutorialDirector.Fill(p.Name, faction),
                    TutorialDirector.TargetsFor(faction, step with { Targets = p.Name }) is { } id && id != p.Name ? id : "-")).ToArray());
    }
}
