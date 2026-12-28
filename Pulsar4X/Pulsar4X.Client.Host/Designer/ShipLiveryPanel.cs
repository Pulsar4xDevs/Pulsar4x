using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Damage;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The livery editor under the Ship Designer's 3D Preview: the class's own livery (part of the design, kept with its Save) or the
    /// whole faction's (saved by itself). Each part is chosen or inherited: a class's from the faction, the faction's from its id.
    /// </summary>
    public sealed class ShipLiveryPanel
    {
        static string[] EmblemNames => ShipLivery.EmblemNames;

        bool _editFaction;
        // The faction's livery being edited; null while it is as saved.
        ShipLiverySpec? _factionDraft;
        string? _error;

        ShipLiverySpec? FactionSpec(FactionInfoDB faction) => _factionDraft ?? faction.ShipLivery;

        /// <summary>The livery the design would wear with the edits on screen.</summary>
        public ShipLivery Shown(ShipDesign design, FactionInfoDB faction, int factionId)
            => ShipLivery.Of(factionId, ShipLiverySpec.Resolve(design.Livery, FactionSpec(faction)));

        /// <summary>Draws the editor. True when the design's own livery changed.</summary>
        public bool Display(ShipDesign design, FactionInfoDB faction, int factionId, Action<GameCommand, Action<CommandResult>> submit)
        {
            if (ImGui.RadioButton("This class", !_editFaction))
                _editFaction = false;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Ships of this design only. Kept when you save the design.");
            ImGui.SameLine();
            if (ImGui.RadioButton("Whole faction", _editFaction))
                _editFaction = true;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Every ship of yours whose class does not choose its own.");

            var armour = ShipMapModels.HullColourOf(design);
            if (!_editFaction)
            {
                var own = design.Livery ?? new ShipLiverySpec();
                var edited = Edit(own, ShipLivery.Of(factionId, FactionSpec(faction)), armour, "the faction's");
                ImGui.BeginDisabled(own.IsEmpty());
                if (ImGui.Button("Use the faction livery"))
                    edited = new ShipLiverySpec();
                ImGui.EndDisabled();
                if (edited == own)
                    return false;
                design.Livery = edited.IsEmpty() ? null : edited;
                return true;
            }

            var saved = faction.ShipLivery ?? new ShipLiverySpec();
            var draft = Edit(_factionDraft ?? saved, ShipLivery.Of(factionId), armour, "the default");
            if (ImGui.Button("Default livery"))
                draft = new ShipLiverySpec();
            _factionDraft = draft == saved ? null : draft;
            ImGui.SameLine();
            ImGui.BeginDisabled(_factionDraft == null);
            if (ImGui.Button("Undo"))
                _factionDraft = null;
            ImGui.SameLine();
            if (ImGui.Button("Save faction livery"))
                submit(new SetFactionLiveryCommand(factionId, draft), result =>
                {
                    _error = result.Accepted ? null : result.RejectionReason ?? "The server rejected the livery.";
                    if (result.Accepted)
                        _factionDraft = null;
                });
            ImGui.EndDisabled();
            if (_error != null)
                ImGui.TextColored(Styles.TerribleColor, _error);
            return false;
        }

        // The rows. A part not chosen shows what it inherits; `from` names where from.
        static ShipLiverySpec Edit(ShipLiverySpec spec, ShipLivery inherited, (byte r, byte g, byte b) armour, string from)
        {
            if (!ImGui.BeginTable("##livery-parts", 4, ImGuiTableFlags.SizingStretchProp))
                return spec;
            var (prim, primSpec) = ColourWithSpecular("Hull", spec.Primary, spec.PrimarySpecular, inherited.Primary ?? armour, inherited.PrimarySpecular, from);
            spec = spec with { Primary = prim, PrimarySpecular = primSpec };
            var (acc, accSpec) = ColourWithSpecular("Accent", spec.Accent, spec.AccentSpecular, inherited.AccentColour, inherited.AccentSpecular, from);
            spec = spec with { Accent = acc, AccentSpecular = accSpec };
            var (sec, secSpec) = ColourWithSpecular("Secondary", spec.Secondary, spec.SecondarySpecular, inherited.SecondColour, inherited.SecondarySpecular, from);
            spec = spec with { Secondary = sec, SecondarySpecular = secSpec };
            spec = spec with { Pattern = (LiveryPattern?)Pick("Pattern", Enum.GetNames<LiveryPattern>(), (int?)spec.Pattern, (int)inherited.Pattern, from) };
            spec = spec with { Emblem = Pick("Emblem", EmblemNames, spec.Emblem, inherited.Emblem, from) };

            Row("Hull code");
            string prefix = spec.CodePrefix ?? "";
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##livery-code", inherited.Code, ref prefix, ShipLiverySpec.MaxPrefix + 1, ImGuiInputTextFlags.CharsUppercase))
            {
                prefix = new string(prefix.ToUpperInvariant().Where(ShipLiverySpec.IsCodeCharacter).Take(ShipLiverySpec.MaxPrefix).ToArray());
                spec = spec with { CodePrefix = prefix.Length > 0 ? prefix : null };
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"What the code on the hull starts with, up to {ShipLiverySpec.MaxPrefix} of A-Z, 0-9 and -. Empty: {from}.");
            ImGui.EndTable();
            return spec;
        }

        static void Row(string label)
        {
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.Text(label);
            ImGui.TableNextColumn();
        }

        static (string? Colour, float? Specular) ColourWithSpecular(string label, string? chosen, float? chosenSpec,
            (byte r, byte g, byte b) inherited, float inheritedSpec, string from)
        {
            Row(label);
            bool own = chosen != null;
            if (ImGui.Checkbox("##own-" + label, ref own))
                chosen = own ? ShipLiverySpec.Hex(inherited) : null;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Ticked: a colour of its own. Clear: {from}.");
            ImGui.SameLine();
            var (r, g, b) = ShipLiverySpec.ColourOf(chosen) ?? inherited;
            var colour = new Vector3(r, g, b) / 255f;
            ImGui.BeginDisabled(!own);
            if (ImGui.ColorEdit3("##colour-" + label, ref colour, ImGuiColorEditFlags.NoInputs) && own)
                chosen = ShipLiverySpec.Hex((Byte(colour.X), Byte(colour.Y), Byte(colour.Z)));
            ImGui.EndDisabled();
            ImGui.SameLine();
            float specPct = (chosenSpec ?? inheritedSpec) * 100f;
            ImGui.SetNextItemWidth(76f);
            if (DotSlider.SliderFloat("##spec-" + label, ref specPct, 0f, 100f, "%.0f%%"))
                chosenSpec = MathF.Round(Math.Clamp(specPct, 0f, 100f)) / 100f;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Specular reflectivity (0% matte to 100% glossy).");
            return (chosen, chosenSpec);

            static byte Byte(float share) => (byte)Math.Clamp(MathF.Round(255 * share), 0, 255);
        }

        static int? Pick(string label, string[] names, int? chosen, int inherited, string from)
        {
            Row(label);
            ImGui.SetNextItemWidth(-1);
            string asInherited = $"{names[inherited]} ({from})";
            if (ImGui.BeginCombo("##livery-" + label, chosen is { } c && c >= 0 && c < names.Length ? names[c] : asInherited))
            {
                if (ImGui.Selectable(asInherited, chosen == null))
                    chosen = null;
                for (int i = 0; i < names.Length; i++)
                    if (ImGui.Selectable(names[i] + "##" + i, chosen == i))
                        chosen = i;
                ImGui.EndCombo();
            }
            return chosen;
        }
    }
}
