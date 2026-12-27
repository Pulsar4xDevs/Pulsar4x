using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Naming;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Whether a designer's Name field follows the auto-naming rule. A new design follows it; a loaded design and a name the
    /// player typed do not, until the Auto button resumes it.
    /// </summary>
    public sealed class AutoNameField
    {
        public bool Auto { get; private set; }

        /// <summary>A new design (a template picked, New Design): the name follows the rule.</summary>
        public void StartNew() => Auto = true;

        /// <summary>An existing design loaded for editing, or copied: its name is kept.</summary>
        public void KeepName() => Auto = false;

        /// <summary>The player typed in the Name field: auto-naming pauses for this design.</summary>
        public void Typed() => Auto = false;

        /// <summary>The Auto button, or a rule just applied: the name follows the rule again.</summary>
        public void Resume() => Auto = true;

        /// <summary>The name to put in the field now, or null to leave it: only while auto, and never an empty name.</summary>
        public string? NameToShow(string current, string autoName)
            => Auto && !string.IsNullOrWhiteSpace(autoName) && autoName != current ? autoName : null;

        /// <summary>A chip's token added to the end of a rule, a space between.</summary>
        public static string InsertToken(string pattern, string token)
        {
            string chip = "{" + token + "}";
            pattern = pattern.TrimEnd();
            return pattern.Length == 0 ? chip : pattern + " " + chip;
        }

        /// <summary>The popover's line under the preview for a place token: what it stands for now.</summary>
        public static string PlaceLine(string token, string value)
            => "{" + token + "} = " + (value.Length > 0 ? value : "(none: the token drops out)");
    }

    /// <summary>
    /// The small "Aa" button beside a designer's Name field and its popover: the faction's name rule (editable), token chips that
    /// add a token, a live preview, and Apply (saved on the faction by <see cref="SaveNamingRuleCommand"/>). For components a
    /// scope toggle sets the faction default or this template's own rule; Reset to default puts the built-in rule back (or, for
    /// a template, drops its own rule).
    /// </summary>
    public sealed class NameRulePopup
    {
        private readonly bool _ship;
        private byte[] _pattern = new byte[256];
        private bool _templateScope;
        private string? _status;
        private bool _statusBad;

        public NameRulePopup(bool ship) => _ship = ship;

        /// <summary>
        /// Draws the button and, while open, the popover. <paramref name="preview"/> gives the name a pattern makes for the design
        /// on screen. <paramref name="places"/> is what {Body} and {Star} stand for now, shown under the preview; null for ships,
        /// which have no such tokens. <paramref name="onApplied"/> runs when the server accepted a rule change, so the designer can resume
        /// auto-naming.
        /// </summary>
        public void Draw(NamingRules rules, string? templateId, string? templateName, IReadOnlyList<string> namedAttributeTokens,
            Func<string, string> preview, (string Body, string Star)? places, int factionId, Action<GameCommand, Action<CommandResult>>? submit, Action onApplied)
        {
            string popupId = _ship ? "###ship-name-rule" : "###component-name-rule";
            if (ImGui.Button(_ship ? "Aa###ship-rule-button" : "Aa###component-rule-button"))
            {
                // Open on the rule in use: the template's own one when it has one.
                // A template with a built-in rule of its own (the mines) counts as having its own rule.
                _templateScope = !_ship && templateId != null
                    && (rules.TemplateRules.ContainsKey(templateId) || rules.UsesBuiltInTemplateRule(templateId));
                _pattern = Utils.BytesFromString(CurrentRule(rules, templateId), 256);
                _status = null;
                ImGui.OpenPopup(popupId);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(_ship ? "Ship naming rule" : "Component naming rule");

            if (!ImGui.BeginPopup(popupId))
                return;

            ImGui.TextUnformatted(_ship ? "Ship naming rule" : "Component naming rule");
            if (!_ship)
            {
                if (ImGui.RadioButton("Faction default", !_templateScope))
                    _templateScope = false;
                ImGui.SameLine();
                bool canScope = templateId != null;
                if (!canScope) ImGui.BeginDisabled();
                if (ImGui.RadioButton("This template only" + (templateName != null ? " (" + templateName + ")" : ""), _templateScope))
                    _templateScope = true;
                if (!canScope) ImGui.EndDisabled();
            }

            ImGui.SetNextItemWidth(420f);
            ImGui.InputText("###name-rule-pattern", _pattern, (uint)_pattern.Length);
            string pattern = Utils.StringFromBytes(_pattern);

            ImGui.TextDisabled("Click a token to add it:");
            DrawChips(_ship ? AutoNaming.ShipTokens : AutoNaming.ComponentTokens);
            if (namedAttributeTokens.Count > 0)
            {
                ImGui.TextDisabled((templateName ?? "Template") + " attributes:");
                DrawChips(namedAttributeTokens);
            }

            ImGui.Separator();
            ImGui.TextUnformatted("Preview: ");
            ImGui.SameLine();
            string previewName = preview(pattern);
            if (previewName.Length > 0)
                ImGui.TextColored(new Vector4(0.6f, 0.9f, 0.6f, 1f), previewName);
            else
                ImGui.TextDisabled("(empty: the name is kept)");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Tokens are not case sensitive. A token with no value drops out with its separator.\n"
                                 + "An unknown token stays as typed, so a typo shows.\n"
                                 + "{Roman}/{Version}: I, II, III; {Mark}: Mk I, Mk II. The number is one more than the highest\n"
                                 + "version of the same name among the faction's designs.");
            if (places is { } place)
            {
                ImGui.TextUnformatted("  " + AutoNameField.PlaceLine("Body", place.Body));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("The world picked in \"Preview at\" over the statistics. Parts without that picker have no {Body} or {Star}.");
                ImGui.TextUnformatted("  " + AutoNameField.PlaceLine("Star", place.Star));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("The star of the \"Preview at\" world, or for sensors and solar panels the star picked in \"Light\".");
            }

            if (ImGui.Button("Apply"))
                Save(pattern, factionId, templateId, submit, onApplied);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(_ship ? "Save as the faction's ship naming rule and rename this design by it."
                    : _templateScope ? "Save as this template's own naming rule and rename this design by it."
                    : "Save as the faction's default component naming rule and rename this design by it.");
            ImGui.SameLine();
            if (ImGui.Button("Reset to default"))
            {
                Save(null, factionId, templateId, submit, onApplied);
                string reset = _ship ? NamingRules.DefaultShipRule
                    : _templateScope ? BuiltInOrFactionRule(rules, templateId) : NamingRules.DefaultComponentRule;
                _templateScope = false;
                _pattern = Utils.BytesFromString(reset, 256);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(_ship ? "Put back the built-in ship rule " + NamingRules.DefaultShipRule
                    : _templateScope ? "Drop this template's own rule: it uses the faction default again."
                    : "Put back the built-in component rule " + NamingRules.DefaultComponentRule);
            ImGui.SameLine();
            if (ImGui.Button("Close"))
                ImGui.CloseCurrentPopup();
            if (_status != null)
            {
                if (_statusBad)
                    ImGui.TextColored(Styles.BadColor, _status);
                else
                    ImGui.TextDisabled(_status);
            }
            ImGui.EndPopup();
        }

        /// <summary>What a template falls back to once its own rule is dropped: its built-in rule, else the faction default.</summary>
        static string BuiltInOrFactionRule(NamingRules rules, string? templateId)
            => templateId != null && rules.ComponentRule == NamingRules.DefaultComponentRule
               && NamingRules.BuiltInTemplateRules.TryGetValue(templateId, out var builtIn) ? builtIn : rules.ComponentRule;

        string CurrentRule(NamingRules rules, string? templateId)
            => _ship ? rules.ShipRule : rules.ComponentRuleFor(templateId);

        void DrawChips(IReadOnlyList<string> tokens)
        {
            float right = ImGui.GetCursorScreenPos().X + Math.Max(420f, ImGui.GetContentRegionAvail().X);
            bool first = true;
            foreach (var token in tokens)
            {
                string label = "{" + token + "}";
                float width = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;
                if (!first)
                {
                    ImGui.SameLine();
                    if (ImGui.GetCursorScreenPos().X + width > right)
                        ImGui.NewLine();
                }
                first = false;
                if (ImGui.SmallButton(label + "###chip-" + token))
                    _pattern = Utils.BytesFromString(AutoNameField.InsertToken(Utils.StringFromBytes(_pattern), token), 256);
            }
        }

        void Save(string? pattern, int factionId, string? templateId, Action<GameCommand, Action<CommandResult>>? submit, Action onApplied)
        {
            if (submit == null)
            {
                _status = "No game connection.";
                _statusBad = true;
                return;
            }
            var scope = _ship ? NamingRuleScope.Ship : _templateScope ? NamingRuleScope.ComponentTemplate : NamingRuleScope.ComponentDefault;
            submit(new SaveNamingRuleCommand(factionId, scope, templateId, pattern), result =>
            {
                _statusBad = !result.Accepted;
                _status = result.Accepted ? "Saved." : result.RejectionReason ?? "The rule was refused.";
                if (result.Accepted)
                    onApplied();
            });
        }
    }
}
