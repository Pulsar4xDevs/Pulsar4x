using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Ship Designer's layout rules: the design's own overrides of its layout style, each with an Inherit box (ticked: the
    /// style's value), and the ship laid out again as soon as one changes. The result can be saved as a new house style of the
    /// faction, written back over the house style the design uses, or that house style deleted. Overrides are saved with the
    /// design; house styles go to the server at once.
    /// </summary>
    public class LayoutStylePanel
    {
        static readonly HullEndShape[] Shapes = { HullEndShape.Rounded, HullEndShape.Blunt, HullEndShape.Taper, HullEndShape.Cut45 };
        static readonly HullSectionShape[] Sections = { HullSectionShape.Oval, HullSectionShape.Chamfered, HullSectionShape.Blocky };
        static readonly LayoutFace[] Faces = { LayoutFace.Fore, LayoutFace.Aft, LayoutFace.Port, LayoutFace.Starboard, LayoutFace.Both, LayoutFace.All };

        byte[] _newName = new byte[64];
        string? _status;
        bool _statusBad;
        bool _changed;

        /// <summary>
        /// A house style id for <paramref name="name"/>: "house-" and the name in lower case, letters and digits only, with a number
        /// added when <paramref name="existing"/> already has it.
        /// </summary>
        public static string HouseStyleId(string name, IEnumerable<string> existing)
        {
            var slug = new StringBuilder();
            foreach (char c in name.Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c))
                    slug.Append(c);
                else if (slug.Length > 0 && slug[^1] != '-')
                    slug.Append('-');
            }
            string stem = "house-" + (slug.Length > 0 ? slug.ToString().TrimEnd('-') : "style");
            var taken = new HashSet<string>(existing, StringComparer.Ordinal);
            string id = stem;
            for (int n = 2; taken.Contains(id); n++)
                id = stem + "-" + n;
            return id;
        }

        static string ShapeName(HullEndShape shape) => shape == HullEndShape.Cut45 ? "Cut 45°" : shape.ToString();

        /// <summary>
        /// Draws the panel for <paramref name="design"/>. <paramref name="submit"/> sends a command and reports its result; null
        /// hides the house style buttons. True when the design's layout rules changed (the design is unsaved).
        /// </summary>
        public bool Display(ShipDesign design, ModDataStore? data, FactionInfoDB? faction, int factionId,
            Action<GameCommand, Action<CommandResult>>? submit)
        {
            var houseStyles = (IReadOnlyList<LayoutStyle>?)faction?.LayoutStyles ?? Array.Empty<LayoutStyle>();
            var style = ShipDesignLayout.StyleFor(design.LayoutStyleId, houseStyles);
            var house = houseStyles.FirstOrDefault(s => s.Id == style.Id);
            var settings = LayoutSettings.Default;
            var o = design.LayoutStyleOverrides ?? new LayoutStyle { Id = style.Id, Scope = LayoutStyleScope.Design };
            _changed = false;

            DisplayHelpers.Header("Layout Rules", "This design's own rules. Ticked Inherit: the value comes from the style ("
                                                  + style.Name + "). Untick it to set the value here; the ship is laid out again at once.");
            if (ImGui.Button("Inherit all") && design.LayoutStyleOverrides != null)
            {
                o = new LayoutStyle { Id = style.Id, Scope = LayoutStyleScope.Design };
                _changed = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Clear every override: the design follows its style again.");

            ImGui.SeparatorText("Hull ends");
            o = o with { NoseShape = Choice("Nose", "Rounded: a half ellipse round the bow. Blunt: a flat front with rounded corners. "
                                                    + "Taper: a straight wedge to a point (sloped armour). Cut 45°: the old chamfer.",
                o.NoseShape, style.NoseShape, Shapes, ShapeName) };
            o = o with { NoseFineness = (o.NoseShape ?? style.NoseShape) == HullEndShape.Taper
                ? TaperAngle("Nose angle °", "The wedge's half-angle at the tip: smaller is a longer, sharper nose.", o.NoseFineness, style.NoseFineness)
                : Number("Nose fineness", "How long the nose is, as a share of the hull's width.",
                    o.NoseFineness, style.NoseFineness, ResolvedLayoutStyle.MinFineness, ResolvedLayoutStyle.MaxFineness, "%.2f") };
            o = o with { SternShape = Choice("Stern", "The same shapes for the stern. A rounded stern stops at the engine row.",
                o.SternShape, style.SternShape, Shapes, ShapeName) };
            o = o with { SternFineness = (o.SternShape ?? style.SternShape) == HullEndShape.Taper
                ? TaperAngle("Stern angle °", "The wedge's half-angle at the stern's point: smaller is longer and sharper.", o.SternFineness, style.SternFineness)
                : Number("Stern fineness", "How long the stern is, as a share of the hull's width.",
                    o.SternFineness, style.SternFineness, ResolvedLayoutStyle.MinFineness, ResolvedLayoutStyle.MaxFineness, "%.2f") };
            o = o with { SideSlopeDeg = Number("Side slope °", "The angle at which the armour falls from a wider or taller part to a narrower "
                                                               + "or lower one, along the ship and across it: 45° is the old fall-off, less is a longer, "
                                                               + "shallower slope of armour, more hugs the step.",
                o.SideSlopeDeg, style.SideSlopeDeg, ResolvedLayoutStyle.MinSideSlopeDeg, ResolvedLayoutStyle.MaxSideSlopeDeg, "%.0f") };
            o = o with { HullMoulding = Number("Moulding", "How tightly the armour moulds to each part, along the ship and across it. 1: it hugs every part, "
                                                           + "dipping into each gap between two, and seen from the bow its section follows the parts' own. "
                                                           + "Less: the shorter gaps are bridged at the lower part's height, and the section keeps that much "
                                                           + "of the plain shape, for a smoother hull (0.8 bridges a gap up to a quarter of the hull's width; "
                                                           + "0 bridges every gap and keeps the plain section).",
                o.HullMoulding, style.HullMoulding, ResolvedLayoutStyle.MinShare, ResolvedLayoutStyle.MaxShare, "%.2f") };

            ImGui.SeparatorText("Hull section");
            o = o with { CrossSection = Choice("Cross-section", "The hull's shape seen from the bow. Oval: round and sleek. Chamfered: a box "
                                                                + "with its corners cut flat (an octagon). Blocky: a box with rounded corners. A chamfered or blocky "
                                                                + "hull holds a box-shaped hold or bay snugly instead of ballooning wide round its corners.",
                o.CrossSection, style.CrossSection, Sections, s => s.ToString()) };
            bool oval = (o.CrossSection ?? style.CrossSection) == HullSectionShape.Oval;
            if (oval)
                ImGui.BeginDisabled();
            o = o with { CornerRounding = Number("Corner rounding", "How much of each corner is taken off. 0: a crisp box corner. 1: the whole "
                                                                    + "corner (Blocky rounds off to the oval; Chamfered cuts to a lozenge). The oval has no corners.",
                o.CornerRounding, style.CornerRounding, ResolvedLayoutStyle.MinShare, ResolvedLayoutStyle.MaxShare, "%.2f") };
            if (oval)
                ImGui.EndDisabled();

            // A nose or stern from a preset or the defaults that would add a layout error (a blocked arc) is laid out plainer;
            // say so, since the outline alone does not. One from the faction's house style is kept, like the design's own.
            var wanted = ShipDesignLayout.StyleFor(design.LayoutStyleId, houseStyles, design.LayoutStyleOverrides);
            if (design.Layout != null && !wanted.KeepEnds
                && (design.Layout.Ends.Nose != wanted.NoseShape || design.Layout.Ends.Stern != wanted.SternShape))
            {
                ImGui.PushTextWrapPos(0);
                ImGui.TextColored(new System.Numerics.Vector4(1f, 0.8f, 0.3f, 1f),
                    $"The {style.Name} style's {ShapeName(wanted.NoseShape)} nose and {ShapeName(wanted.SternShape)} stern would add a layout error here, "
                    + $"so this design is laid out with a {ShapeName(design.Layout.Ends.Nose)} nose and {ShapeName(design.Layout.Ends.Stern)} stern. "
                    + "Set the nose or stern above, or in a house style, to keep that choice; its error is then shown.");
                ImGui.PopTextWrapPos();
            }

            ImGui.SeparatorText("Hull");
            o = o with { TargetAspect = Number("Length / width", "The hull's length over its diameter, when the design sets no diameter.",
                o.TargetAspect, style.TargetAspect, 1, 12, "%.1f") };
            o = o with { BulkheadGapM = Number("Bulkhead gap m", "Space between internal sections, and between them and the armour.",
                o.BulkheadGapM, style.BulkheadGapM, 0, 3, "%.2f") };
            o = o with { ArmorStandoffM = Number("Armour standoff m", "Extra space between the internal parts and the inside of the armour, "
                                                                    + "on top of the bulkhead gap (which still spaces the sections). The armour, its doors and "
                                                                    + "the parts mounted on it stand that much further out, and the armour weighs more. 0: none.",
                o.ArmorStandoffM, style.ArmorStandoffM, 0, ResolvedLayoutStyle.MaxArmorStandoffM, "%.2f") };
            o = o with { Symmetric = Toggle("Symmetric", "Pairs of the same part go port and starboard as mirror images; an odd one goes on the centreline.",
                o.Symmetric, style.Symmetric) };
            o = o with { SpacedArmor = Toggle("Spaced armour", "A second, outer skin round the armour.", o.SpacedArmor, style.SpacedArmor) };
            o = o with { SpacedArmorGapM = Number("Spacing gap m", "Gap between the armour and the outer skin.",
                o.SpacedArmorGapM, style.SpacedArmorGapM, 0.1f, 5, "%.2f") };

            ImGui.SeparatorText("Parts");
            o = o with { SensorFace = Choice("Sensors face", "Which face sensors go on.", o.SensorFace, style.SensorFace, Faces, f => f.ToString()) };
            o = o with { SolarFace = Choice("Solar faces", "Which faces solar panels go on.", o.SolarFace, style.SolarFace, Faces, f => f.ToString()) };
            o = o with { StraddleInsideFraction = Number("Inside armour", "How much of a gun, launcher or engine sits inside the armour line (0 to 1).",
                o.StraddleInsideFraction, style.StraddleInsideFraction ?? settings.StraddleInsideFraction, 0, 1, "%.2f") };
            o = o with { MountSpacingM = Number("Mount spacing m", "Space between parts placed side by side on the hull.",
                o.MountSpacingM, style.MountSpacingM ?? settings.MountSpacingM, 0, 2, "%.2f") };
            o = o with { ExternalStandoffM = Number("Standoff m", "How far external parts (solar panels, antennas) stand off the hull.",
                o.ExternalStandoffM, style.ExternalStandoffM ?? settings.ExternalStandoffM, 0, 2, "%.2f") };
            o = o with { PlumeHalfAngleDeg = Number("Plume angle °", "Half-angle of the engine exhaust cone kept clear behind each engine.",
                o.PlumeHalfAngleDeg, style.PlumeHalfAngleDeg ?? settings.DefaultPlumeHalfAngleDeg, 0, 89, "%.0f") };
            o = o with { EnginesSideBySide = Toggle("Engines side by side", "Three or more of one engine stand side by side across the stern; off: in a ring round it.",
                o.EnginesSideBySide, style.EnginesSideBySide) };

            if (_changed)
            {
                design.LayoutStyleOverrides = o.IsEmpty ? null : o with { Id = style.Id };
                design.Relayout(data);
            }

            if (submit != null)
                HouseStyles(design, data, faction!, factionId, house, submit);
            return _changed;
        }

        void HouseStyles(ShipDesign design, ModDataStore? data, FactionInfoDB faction, int factionId, LayoutStyle? house,
            Action<GameCommand, Action<CommandResult>> submit)
        {
            ImGui.SeparatorText("House styles");
            var effective = ShipDesignLayout.StyleFor(design.LayoutStyleId, faction.LayoutStyles, design.LayoutStyleOverrides);

            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##new-house-style", _newName, (uint)_newName.Length);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Name for a new house style.");
            string name = Utils.StringFromBytes(_newName).Trim();
            bool named = name.Length > 0;
            if (!named)
                ImGui.BeginDisabled();
            if (ImGui.Button("Save as house style") && named)
            {
                string id = HouseStyleId(name, faction.LayoutStyles.Select(s => s.Id));
                var rules = LayoutStyleRules.ToRules(LayoutStyle.From(effective, id, name));
                submit(new SaveLayoutStyleCommand(factionId, id, name, rules), result =>
                {
                    if (Report(result, $"Saved house style {name}."))
                    {
                        // The design now follows the new style, which already holds its overrides.
                        design.LayoutStyleId = id;
                        design.LayoutStyleOverrides = null;
                        design.Relayout(data);
                        _newName = new byte[64];
                        _changed = true;
                    }
                });
            }
            if (!named)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Save these rules (the style's, with this design's overrides) as a new house style of the faction,\n" +
                                 "and switch the design to it. Other designs can then pick it from the style list.");

            if (house != null)
            {
                if (ImGui.Button("Update " + (house.Name ?? house.Id)))
                {
                    var rules = LayoutStyleRules.ToRules(LayoutStyle.From(effective, house.Id, house.Name));
                    submit(new SaveLayoutStyleCommand(factionId, house.Id, house.Name ?? house.Id, rules), result =>
                    {
                        if (Report(result, $"Updated house style {house.Name ?? house.Id}."))
                        {
                            design.LayoutStyleOverrides = null;
                            design.Relayout(data);
                            _changed = true;
                        }
                    });
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Write these rules over the house style this design uses. Other designs in it keep their\n" +
                                     "saved layouts until they are laid out again.");
                ImGui.SameLine();
                if (ImGui.Button("Delete " + (house.Name ?? house.Id)))
                {
                    submit(new DeleteLayoutStyleCommand(factionId, house.Id), result =>
                    {
                        if (Report(result, $"Deleted house style {house.Name ?? house.Id}."))
                        {
                            design.LayoutStyleId = null;
                            design.Relayout(data);
                            _changed = true;
                        }
                    });
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Delete this house style. This design goes back to the default style; other designs in it\n" +
                                     "keep their saved layouts and take the default style the next time they are laid out.");
            }

            if (_status != null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, _statusBad ? Styles.BadColor : Styles.GoodColor);
                ImGui.TextWrapped(_status);
                ImGui.PopStyleColor();
            }
        }

        bool Report(CommandResult result, string done)
        {
            _statusBad = !result.Accepted;
            _status = result.Accepted ? done : result.RejectionReason ?? "The server refused it.";
            return result.Accepted;
        }

        /// <summary>The Inherit box for one rule: ticking it clears the override, unticking it starts from the inherited value.</summary>
        bool Inherit(string label, ref bool inherit)
        {
            bool clicked = ImGui.Checkbox("##inherit-" + label, ref inherit);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Inherit from the style");
            ImGui.SameLine();
            return clicked;
        }

        double? Number(string label, string tip, double? value, double inherited, double min, double max, string format)
        {
            bool inherit = value == null;
            if (Inherit(label, ref inherit))
            {
                value = inherit ? null : inherited;
                _changed = true;
            }
            if (inherit)
                ImGui.BeginDisabled();
            float v = (float)(value ?? inherited);
            ImGui.SetNextItemWidth(Math.Max(60f, ImGui.GetContentRegionAvail().X * 0.5f));
            if (DotSlider.SliderFloat(label, ref v, (float)min, (float)max, format, ImGuiSliderFlags.AlwaysClamp) && !inherit)
            {
                value = v;
                _changed = true;
            }
            if (inherit)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(tip);
            return value;
        }

        /// <summary>A taper's fineness shown and set as its half-angle at the tip, degrees.</summary>
        double? TaperAngle(string label, string tip, double? fineness, double inherited)
        {
            double lo = HullEnds.TaperAngleDeg(ResolvedLayoutStyle.MaxFineness), hi = HullEnds.TaperAngleDeg(ResolvedLayoutStyle.MinFineness);
            double? angle = Number(label, tip, fineness is { } f ? HullEnds.TaperAngleDeg(f) : null, HullEnds.TaperAngleDeg(inherited), lo, hi, "%.0f");
            return angle is { } a ? HullEnds.TaperFineness(a) : null;
        }

        bool? Toggle(string label, string tip, bool? value, bool inherited)
        {
            bool inherit = value == null;
            if (Inherit(label, ref inherit))
            {
                value = inherit ? null : inherited;
                _changed = true;
            }
            if (inherit)
                ImGui.BeginDisabled();
            bool v = value ?? inherited;
            if (ImGui.Checkbox(label, ref v) && !inherit)
            {
                value = v;
                _changed = true;
            }
            if (inherit)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(tip);
            return value;
        }

        T? Choice<T>(string label, string tip, T? value, T inherited, T[] options, Func<T, string> nameOf) where T : struct, Enum
        {
            bool inherit = value == null;
            if (Inherit(label, ref inherit))
            {
                value = inherit ? null : inherited;
                _changed = true;
            }
            if (inherit)
                ImGui.BeginDisabled();
            var current = value ?? inherited;
            ImGui.SetNextItemWidth(Math.Max(60f, ImGui.GetContentRegionAvail().X * 0.5f));
            if (ImGui.BeginCombo(label, nameOf(current)))
            {
                foreach (var option in options)
                {
                    if (ImGui.Selectable(nameOf(option) + "##" + label + option, option.Equals(current)) && !inherit && !option.Equals(current))
                    {
                        value = option;
                        _changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            if (inherit)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(tip);
            return value;
        }
    }
}
