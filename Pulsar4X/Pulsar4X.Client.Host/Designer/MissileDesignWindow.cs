using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Weapons;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Missile Designer: pick a warhead, fuze, guidance and engine from the faction's missile parts, set the fuel, and
    /// see the missile as an axial stack with its performance and which launchers can take it. Existing designs can be
    /// loaded to inspect or to start from. Parts are designed in the Component Designer (the missile-warhead-* templates
    /// (HE, shaped, laser, submunitions, APHE, HESH), missile-srb (a solid booster that burns to empty once lit),
    /// missile-liquid-engine (throttleable and restartable), and missile-electronics-suite, which carries the
    /// missile's fuze: Trigger Type and Proximity Standoff). Reads the faction's design data through <see cref="IDesignDataProvider"/>.
    /// Saving is not offered yet: there is no command to create an ordnance design (see the notes file).
    /// </summary>
    public class MissileDesignWindow : UniquePulsarGuiWindow<MissileDesignWindow>
    {
        MissileDraft _draft = new();
        byte[] _nameBuffer = Utils.BytesFromString("New Missile", 64);
        string? _loadedDesignId;

        // Faction parts, rebuilt when the counts of designs change.
        int _seenComponentCount = -1;
        int _seenMissileCount = -1;
        List<ComponentDesign> _payloads = new();
        List<ComponentDesign> _guidance = new();
        List<ComponentDesign> _engines = new();
        List<MissileLauncherSpec> _launchers = new();
        List<OrdnanceDesign> _missiles = new();
        FactionInfoDB? _info;

        double _delayInput = MissileFuzeSettings.Default.Delay_s;
        double _armorMass_kg;
        bool _hideObsoleteLaunchers = true;

        private MissileDesignWindow() { }

        internal static MissileDesignWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<MissileDesignWindow>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new MissileDesignWindow());
        }

        internal override void Display()
        {
            if (!IsActive)
                return;

            ImGui.SetNextWindowSize(new Vector2(1200, 760), ImGuiCond.FirstUseEver);
            using (var w = Window.Scope("Missile Designer", ref IsActive, _flags))
            {
                if (w.Visible)
                    DrawContent(true);
            }
        }

        /// <summary>The designer inside another window (the Design panel), without its own list of designs.</summary>
        internal void DrawEmbedded() => DrawContent(false);

        void DrawContent(bool withList)
        {
            if (_uiState.Lifecycle is not IDesignDataProvider provider || !provider.TryGetDesignData(out var info, out _))
            {
                ImGui.TextDisabled("No faction design data (start or load a game).");
                return;
            }
            RefreshParts(info);
            _draft.Clamp();

            var components = _draft.Components();
            string? fuelType = _draft.Engine != null && _draft.Engine.TryGetAttribute<NewtonionThrustAtb>(out var thrust) ? thrust.FuelType : null;
            double fuelDensity = MissileBody.FuelDensity_kgm3(info.Data, fuelType);
            var body = MissileBody.Compute(components, _draft.Fuel_kg, fuelDensity);
            // The armour skin over that body (MissileArmor), as OrdnanceDesign adds it.
            double armorMass = _draft.Armor != null
                ? MissileArmor.Mass_kg(body.Diameter_m, body.Length_m, _draft.ArmorThickness_m, MissileArmor.Density_kgm3(_draft.Armor, info.Data, Ships.ShipDesignLayout.DataFor(info)))
                : 0;
            var performance = MissilePerformance.From(components, _draft.Fuel_kg, armorMass);
            _armorMass_kg = armorMass;
            var stack = MissileStackView.Build(_draft.Name, components, _draft.Fuel_kg, FindOrdnance, 0, fuelDensity, ShapeOf);
            var geometry = MissileStackView.Layout(stack);
            var fuze = MissileFuzeCheck.Validate(_draft.Fuze, PayloadTriggers(components));

            var avail = ImGui.GetContentRegionAvail();
            float listWidth = withList ? Math.Clamp(avail.X * 0.17f, 160f, 260f) : 0f;
            float controlsWidth = Math.Clamp(avail.X * 0.3f, 300f, 440f);
            float viewWidth = Math.Max(200f, avail.X - listWidth - controlsWidth - (withList ? 2 : 1) * ImGui.GetStyle().ItemSpacing.X);

            if (withList)
            {
                if (ImGui.BeginChild("##missile-designs", new Vector2(listWidth, avail.Y), ImGuiChildFlags.Borders))
                    DesignList();
                ImGui.EndChild();
                ImGui.SameLine();
            }
            if (ImGui.BeginChild("##missile-controls", new Vector2(controlsWidth, avail.Y), ImGuiChildFlags.Borders))
                Controls(fuze);
            ImGui.EndChild();
            ImGui.SameLine();
            if (ImGui.BeginChild("##missile-view", new Vector2(viewWidth, avail.Y), ImGuiChildFlags.None))
            {
                DisplayHelpers.Header("Missile Stack", "Side view to scale, nose to the left. The engine's diameter is the missile's calibre.\n" +
                                                       "Warheads keep the diameter and length they were designed to; the electronics suite\n" +
                                                       "and the fuel tank fill the calibre, so more fuel makes the missile longer, not wider.\nHover a section for details.");
                float canvasHeight = Math.Clamp(ImGui.GetContentRegionAvail().Y * 0.4f, 160f, 340f);
                MissileStackCanvas.Display("##missile-stack", geometry, new Vector2(ImGui.GetContentRegionAvail().X, canvasHeight), _draft);
                if (ImGui.BeginChild("##missile-readouts", ImGui.GetContentRegionAvail(), ImGuiChildFlags.None))
                {
                    Readouts(performance, body, components, fuelDensity);
                    LauncherFit(performance, body);
                }
                ImGui.EndChild();
            }
            ImGui.EndChild();
        }

        OrdnanceDesign? FindOrdnance(string id)
            => _info != null && _info.MissileDesigns.TryGetValue(id, out var design) ? design : null;

        /// <summary>A part's template Shape, resolved against the part's own property values, or null without one.</summary>
        ComponentShapeSpec? ShapeOf(ComponentDesign design)
            => _info != null && design.TemplateID != null && _info.Data.ComponentTemplates.TryGetValue(design.TemplateID, out var template) && template.Shape != null
                ? ShapeDrives.Resolve(template.Shape, ShapeDrives.LookupOf(design))
                : null;

        /// <summary>The triggers the payloads fly with: the electronics suite's fuze, or each payload's own without one.</summary>
        static List<TriggerTypes> PayloadTriggers(List<(ComponentDesign design, int count)> components)
            => MissileWarheadSpec.FromComponents(components).Select(s => s.Trigger).ToList();

        void RefreshParts(FactionInfoDB info)
        {
            var designs = info.ComponentDesigns.Values.Where(d => !d.IsDeleted).ToList();
            if (ReferenceEquals(info, _info) && designs.Count == _seenComponentCount && info.MissileDesigns.Count == _seenMissileCount)
                return;
            _info = info;
            _seenComponentCount = designs.Count;
            _seenMissileCount = info.MissileDesigns.Count;

            var missileParts = designs.Where(MissileStackView.IsMissilePart).OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
            _payloads = missileParts.Where(d => MissileStackView.PayloadOf(d) != null).ToList();
            _guidance = missileParts.Where(d => MissileStackView.KindOf(d) == MissileSectionKind.Guidance).ToList();
            _engines = missileParts.Where(d => MissileStackView.KindOf(d) == MissileSectionKind.Engine).ToList();
            _launchers = designs.Select(MissileLauncherSpec.FromDesign).Where(l => l != null).Select(l => l!).ToList();
            _missiles = info.MissileDesigns.Values.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();

            // A fresh draft starts from the first part of each kind.
            if (_loadedDesignId == null && _draft.Payload == null && _draft.Engine == null)
            {
                _draft.Payload = _payloads.FirstOrDefault();
                _draft.Engine = _engines.FirstOrDefault();
                _draft.Guidance = _guidance.FirstOrDefault();
                _draft.SyncFuze();
            }
        }

        void DesignList()
        {
            DisplayHelpers.Header("Missile Designs", "Click a design to load it into the designer.\nNew starts a fresh missile.");
            if (ImGui.Button("New", new Vector2(ImGui.GetContentRegionAvail().X, 0)))
            {
                _draft = new MissileDraft
                {
                    Payload = _payloads.FirstOrDefault(),
                    Engine = _engines.FirstOrDefault(),
                    Guidance = _guidance.FirstOrDefault(),
                };
                _loadedDesignId = null;
                _draft.SyncFuze();
                SyncInputs();
            }
            if (_missiles.Count == 0)
                ImGui.TextDisabled("No missile designs yet.");
            foreach (var missile in _missiles)
            {
                string label = missile.IsObsolete ? ObsoleteDesignUi.Label(missile.Name, true) : missile.Name;
                if (ImGui.Selectable(label + "###missile-" + missile.UniqueID, missile.UniqueID == _loadedDesignId))
                {
                    _draft = MissileDraft.FromDesign(missile);
                    _loadedDesignId = missile.UniqueID;
                    SyncInputs();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{missile.Name}\nWet {missile.WetMass:0.#} kg, dry {missile.DryMass:0.#} kg\n{missile.Components.Count} part row(s)");
            }
        }

        /// <summary>Opens the designer on the missile design <paramref name="designId"/>, or on a new missile when it is null.</summary>
        internal void Open(string? designId)
        {
            if (_uiState.Lifecycle is not IDesignDataProvider provider || !provider.TryGetDesignData(out var info, out _))
                return;
            RefreshParts(info);
            if (designId == null)
            {
                _draft = new MissileDraft
                {
                    Payload = _payloads.FirstOrDefault(),
                    Engine = _engines.FirstOrDefault(),
                    Guidance = _guidance.FirstOrDefault(),
                };
                _loadedDesignId = null;
                _draft.SyncFuze();
            }
            else if (info.MissileDesigns.TryGetValue(designId, out var missile))
            {
                _draft = MissileDraft.FromDesign(missile);
                _loadedDesignId = missile.UniqueID;
            }
            SyncInputs();
        }

        void SyncInputs()
        {
            _nameBuffer = Utils.BytesFromString(_draft.Name, 64);
            _delayInput = _draft.Fuze.Delay_s;
        }

        void Controls(FuzeValidation fuze)
        {
            DisplayHelpers.Header("Design", "Missile parts are designed in the Component Designer\n(the warhead templates, Missile SRB, Missile Liquid Engine, Missile Electronics Suite).");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputText("##missile-name", _nameBuffer, (uint)_nameBuffer.Length))
                _draft.Name = Utils.StringFromBytes(_nameBuffer);
            if (ImGui.SmallButton("Open Component Designer"))
                DesignPanel.GetInstance().OpenDesigner("component-design", null);

            ImGui.Separator();
            PayloadSection();
            ImGui.Separator();
            FuzeSection(fuze);
            ImGui.Separator();
            GuidanceSection();
            ImGui.Separator();
            EngineSection();
            ImGui.Separator();
            ArmorSection();
            if (_draft.Others.Count > 0)
            {
                ImGui.Separator();
                DisplayHelpers.Header("Other parts", "Parts of the loaded design that fill no slot above. Kept as they are.");
                foreach (var (design, count) in _draft.Others)
                    ImGui.BulletText(count > 1 ? $"{design.Name} x{count}" : design.Name);
            }

            ImGui.Separator();
            ImGui.BeginDisabled();
            ImGui.Button("Create Design", new Vector2(ImGui.GetContentRegionAvail().X, 0));
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Not available yet: the game has no command to create a missile design from the UI.\n" +
                                 "The designer previews and checks missiles; existing designs can be loaded and inspected.");
        }

        bool PartCombo(string id, List<ComponentDesign> parts, ComponentDesign? current, bool allowNone, out ComponentDesign? picked)
        {
            picked = current;
            bool changed = false;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo(id, current?.Name ?? "(none)"))
            {
                if (allowNone && ImGui.Selectable("(none)", current == null) && current != null)
                {
                    picked = null;
                    changed = true;
                }
                foreach (var part in parts)
                {
                    string label = part.IsObsolete ? ObsoleteDesignUi.Label(part.Name, true) : part.Name;
                    if (ImGui.Selectable(label + "##" + part.UniqueID, ReferenceEquals(part, current)) && !ReferenceEquals(part, current))
                    {
                        picked = part;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            return changed;
        }

        void PayloadSection()
        {
            DisplayHelpers.Header("Warhead / Payload", "The payload component sets the warhead. Its fuze comes from the electronics suite.");
            if (_payloads.Count == 0)
                ImGui.TextDisabled("No payload designs: design one in the Component Designer.");
            if (PartCombo("##payload", _payloads, _draft.Payload, true, out var picked))
            {
                _draft.Payload = picked;
                _draft.SyncFuze();
            }
            if (_draft.Payload == null)
                return;
            ImGui.SetNextItemWidth(120);
            ImGui.InputInt("Count##payload-count", ref _draft.PayloadCount);
            _draft.PayloadCount = Math.Clamp(_draft.PayloadCount, 1, MissileDraft.MaxCount);

            var payload = MissileStackView.PayloadOf(_draft.Payload);
            if (payload == null)
                return;
            if (ImGui.BeginTable("##warhead-stats", 2, ImGuiTableFlags.SizingStretchProp))
            {
                foreach (var (label, value) in MissileWarheadSummary.Lines(payload, FindOrdnance, ElectronicsSuite.FuzeOf(_draft.Components())))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextColored(Styles.DescriptiveColor, label);
                    ImGui.TableNextColumn();
                    ImGui.TextWrapped(value);
                }
                ImGui.EndTable();
            }
        }

        void FuzeSection(FuzeValidation fuze)
        {
            DisplayHelpers.Header("Fuze", "Contact: goes off on hitting the target.\nProximity: goes off inside the standoff range.\n" +
                                          "Timer: goes off after the delay.\nIn flight the electronics suite's Trigger Type decides (a design from before\n" +
                                          "it moved there: the warhead's own); a mismatch is flagged.");
            var modes = Enum.GetValues<MissileFuzeMode>();
            var current = _draft.Fuze.Mode;
            for (int i = 0; i < modes.Length; i++)
            {
                if (i > 0)
                    ImGui.SameLine();
                if (ImGui.RadioButton(modes[i].ToString(), current == modes[i]))
                    _draft.Fuze = _draft.Fuze with { Mode = modes[i] };
            }

            var suiteFuze = ElectronicsSuite.FuzeOf(_draft.Components());
            var payloadAtb = _draft.Payload != null ? MissileStackView.PayloadOf(_draft.Payload) : null;
            if (_draft.Fuze.Mode == MissileFuzeMode.Proximity)
            {
                // The standoff is a property of the electronics suite (Proximity Standoff), set in the Component Designer.
                if (payloadAtb != null)
                    ImGui.TextColored(Styles.DescriptiveColor, $"Standoff {MissileFuzeCheck.StandoffOf(payloadAtb, suiteFuze):0.#} m (the electronics suite's Proximity Standoff, set in the Component Designer)");
            }
            else if (_draft.Fuze.Mode == MissileFuzeMode.Timer)
            {
                ImGui.SetNextItemWidth(160);
                if (ImGui.InputDouble("Delay (s)##fuze-delay", ref _delayInput, 0.5, 10, "%.1f"))
                    _draft.Fuze = _draft.Fuze with { Delay_s = _delayInput };
            }
            if (!ImGui.IsAnyItemActive())
            {
                // Keep the clamped values once the player stops typing.
                _draft.Fuze = fuze.Settings with { Mode = _draft.Fuze.Mode };
                _delayInput = _draft.Fuze.Delay_s;
            }

            // Offer an electronics suite built with the chosen trigger.
            var wanted = MissileFuzeCheck.ToTrigger(_draft.Fuze.Mode);
            if (payloadAtb != null && suiteFuze?.Trigger != wanted)
            {
                var match = _guidance.FirstOrDefault(g => g.TryGetAttribute<ElectronicsSuite>(out var other) && other.Trigger == wanted);
                if (match != null && ImGui.SmallButton($"Use {match.Name} ({wanted})"))
                {
                    _draft.Guidance = match;
                    _draft.SyncFuze();
                }
            }

            var payloads = payloadAtb != null ? new[] { payloadAtb } : Array.Empty<OrdnancePayloadAtb>();
            foreach (var message in fuze.Messages.Concat(MissileFuzeCheck.Conflicts(payloads, suiteFuze)))
            {
                var colour = message.Level switch
                {
                    FuzeMessageLevel.Error => Styles.BadColor,
                    FuzeMessageLevel.Warning => Styles.OkColor,
                    _ => Styles.DescriptiveColor,
                };
                ImGui.PushStyleColor(ImGuiCol.Text, colour);
                ImGui.TextWrapped(message.Text);
                ImGui.PopStyleColor();
            }
        }

        void GuidanceSection()
        {
            DisplayHelpers.Header("Guidance / Sensor", "The electronics suite: any of a data link to the launcher, a passive seeker and an active seeker; none is dumbfire.");
            if (PartCombo("##guidance", _guidance, _draft.Guidance, true, out var picked))
            {
                _draft.Guidance = picked;
                _draft.SyncFuze();
            }
            if (_draft.Guidance != null && _draft.Guidance.TryGetAttribute<ElectronicsSuite>(out var suite))
            {
                string guidanceText = suite.IsDumbfire ? "dumbfire" : string.Join(" + ", new[]
                {
                    suite.ParentLink ? $"data link {suite.LinkRange_m / 1000:N0} km" : null,
                    suite.PassiveSeeker ? "passive seeker" : null,
                    suite.ActiveSeeker ? "active seeker" : null,
                }.Where(s => s != null));
                ImGui.TextColored(Styles.DescriptiveColor, $"Guidance: {guidanceText}, targets {suite.TargetClass}, {_draft.Guidance.MassPerUnit} kg");
                string fuzeText = suite.Trigger switch
                {
                    null => "none set (an older suite): the warheads use their own triggers",
                    TriggerTypes.Prox => $"Prox at {suite.ProximityStandoff_m:0.#} m",
                    { } trigger => trigger.ToString(),
                };
                ImGui.TextColored(Styles.DescriptiveColor, $"Fuze: {fuzeText}");
            }
        }

        void EngineSection()
        {
            DisplayHelpers.Header("Engine & Fuel", "A solid booster burns all its fuel at full thrust once lit.\nA liquid engine throttles, coasts and relights for guidance.");
            if (_engines.Count == 0)
                ImGui.TextDisabled("No missile engine designs: design one in the Component Designer.");
            if (PartCombo("##engine", _engines, _draft.Engine, true, out var picked))
                _draft.Engine = picked;
            if (_draft.Engine != null)
            {
                // One engine per missile; its diameter is the missile's calibre. A loaded design with more is flagged.
                if (_draft.EngineCount > 1)
                {
                    ImGui.TextColored(Styles.BadColor, $"x{_draft.EngineCount}: a missile takes one engine.");
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Use one##engine-count"))
                        _draft.EngineCount = 1;
                }
                if (MissileBody.DesignedDiameter_m(_draft.Engine) is double calibre)
                    ImGui.TextColored(Styles.DescriptiveColor, $"Calibre {calibre * 1000:0} mm (the engine's diameter)");
                ImGui.TextWrapped(MissileStackView.ThrottleNote(_draft.Engine));
            }
            ImGui.SetNextItemWidth(160);
            if (ImGui.InputDouble("Fuel (kg)##fuel", ref _draft.Fuel_kg, 1, 10, "%.1f"))
                _draft.Clamp();
        }

        /// <summary>The armour skin: an armour the faction has (armor.json) and its thickness. It costs mass, so delta-v; it stops light fragments and carries the warhead through a planet's air.</summary>
        void ArmorSection()
        {
            DisplayHelpers.Header("Armour", "A skin of ship armour over the missile's sides and nose (the tail is open for the nozzle).\n" +
                                            "It adds its mass, so the missile has less delta-v, and twice its thickness to the calibre.\n" +
                                            "It stops light fragments, and it is what a planet's air burns away on the way down:\n" +
                                            "2 mm of titanium carries a Dart's warhead to the ground from low orbit.");
            var armours = _info?.Data.Armor.Values.OrderBy(a => a.UniqueID, StringComparer.Ordinal).ToList() ?? new();
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##missile-armour", _draft.Armor?.UniqueID ?? "(none)"))
            {
                if (ImGui.Selectable("(none)", _draft.Armor == null))
                    _draft.Armor = null;
                foreach (var armour in armours)
                {
                    if (ImGui.Selectable(armour.UniqueID, ReferenceEquals(armour, _draft.Armor)) && !ReferenceEquals(armour, _draft.Armor))
                    {
                        _draft.Armor = armour;
                        if (_draft.ArmorThickness_mm <= 0)
                            _draft.ArmorThickness_mm = 2;
                    }
                }
                ImGui.EndCombo();
            }
            if (_draft.Armor == null)
                return;
            ImGui.SetNextItemWidth(160);
            if (ImGui.InputFloat("Thickness (mm)##armour-mm", ref _draft.ArmorThickness_mm, 0.5f, 5f, "%.1f"))
                _draft.Clamp();
            ImGui.TextColored(Styles.DescriptiveColor, $"Skin {_armorMass_kg:0.0} kg");
        }

        void Readouts(MissilePerformance p, MissileBodyGeometry body, List<(ComponentDesign design, int count)> components, double fuelDensity)
        {
            foreach (var error in MissileBody.Validate(components))
                ImGui.TextColored(Styles.BadColor, error);
            DisplayHelpers.Header("Performance", "Numbers as the launched missile will have them.");
            if (!ImGui.BeginTable("##missile-performance", 4, ImGuiTableFlags.SizingStretchProp))
                return;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Wet mass");
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Mass(p.WetMass_kg));
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Dry mass");
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Mass(p.DryMass_kg));

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Length");
            ImGui.TableNextColumn();
            ImGui.Text($"{body.Length_m:0.###} m");
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Diameter");
            ImGui.TableNextColumn();
            ImGui.Text(_draft.ArmorThickness_m > 0 ? $"{(body.Diameter_m + 2 * _draft.ArmorThickness_m) * 1000:0} mm (with armour)" : $"{body.Diameter_m * 1000:0} mm");

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Volume");
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Volume(MissileBody.ComputeVolume_m3(components, p.WetMass_kg) + p.Fuel_kg / fuelDensity));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The parts' volume plus the fuel's.");
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Delta-V");
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Velocity(p.DeltaV_ms));

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Thrust");
            ImGui.TableNextColumn();
            ImGui.Text(Stringify.Thrust(p.Thrust_N));
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Burn time");
            ImGui.TableNextColumn();
            ImGui.Text(double.IsInfinity(p.BurnTime_s) ? "no engine" : $"{p.BurnTime_s:0.#} s");

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Accel. (launch)");
            ImGui.TableNextColumn();
            ImGui.Text($"{p.AccelerationWet_ms2:0.##} m/s² ({p.AccelerationWet_ms2 / 9.80665:0.#} g)");
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Accel. (burnout)");
            ImGui.TableNextColumn();
            ImGui.Text($"{p.AccelerationDry_ms2:0.##} m/s² ({p.AccelerationDry_ms2 / 9.80665:0.#} g)");

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Body hit (kinetic)");
            ImGui.TableNextColumn();
            ImGui.Text($"{p.BodyKineticEnergy_J / 1e6:0.#} MJ");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Kinetic energy of the dry body at full delta-V, before the target's own motion.\nA contact detonation also strikes with the body.");
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Fuel fraction");
            ImGui.TableNextColumn();
            // Unformatted: the percent sign would be read as a printf format.
            ImGui.TextUnformatted(p.WetMass_kg > 0 ? $"{p.Fuel_kg / p.WetMass_kg:P0}" : "-");
            ImGui.EndTable();

            if (p.EngineCount == 0)
                ImGui.TextColored(Styles.OkColor, "No engine: the missile only flies on the launcher's kick.");
            else if (p.Fuel_kg <= 0)
                ImGui.TextColored(Styles.OkColor, "No fuel: the engine cannot burn.");
            int skipped = components.Count(c => !MissileStackView.IsMissilePart(c.design));
            if (skipped > 0)
                ImGui.TextColored(Styles.OkColor, $"{skipped} part row(s) cannot mount on a missile and are left out.");
        }

        void LauncherFit(MissilePerformance p, MissileBodyGeometry body)
        {
            ImGui.Spacing();
            DisplayHelpers.Header("Launcher Fit", "Which of the faction's missile launcher designs take this missile:\n" +
                                                  "diameter against Max Calibre, length against Max Length. Mass is not a limit,\n" +
                                                  "but a missile heavier than a launcher's reference missile leaves slower than its launch velocity.\n" +
                                                  "A launcher does not load or fire a missile that does not fit.");
            ImGui.SameLine();
            ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-launchers", ref _hideObsoleteLaunchers);
            var launchers = _launchers.Where(l => !_hideObsoleteLaunchers || !l.IsObsolete);
            // The armour skin is outside the body: a launcher sees it (OrdnanceDesign.BodyDiameter_m).
            var results = MissileLauncherFit.CheckAll(launchers, body.Diameter_m + 2 * _draft.ArmorThickness_m, body.Length_m + _draft.ArmorThickness_m);
            if (results.Count == 0)
            {
                ImGui.TextDisabled("The faction has no missile launcher designs.");
                return;
            }
            int fits = results.Count(r => r.Fits);
            ImGui.TextColored(fits > 0 ? Styles.GoodColor : Styles.BadColor, fits > 0 ? $"Fits {fits} of {results.Count} launcher design(s)." : "Fits no launcher design.");
            if (!ImGui.BeginTable("##launcher-fit", 5, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg))
                return;
            ImGui.TableSetupColumn("Launcher");
            ImGui.TableSetupColumn("Launch velocity");
            ImGui.TableSetupColumn("Max calibre");
            ImGui.TableSetupColumn("Max length");
            ImGui.TableSetupColumn("Fit");
            ImGui.TableHeadersRow();
            foreach (var result in results)
            {
                var l = result.Launcher;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Text(l.IsObsolete ? ObsoleteDesignUi.Label(l.Name, true) : l.Name);
                ImGui.TableNextColumn();
                ImGui.Text(double.IsFinite(l.LaunchVelocity_ms) ? $"{l.LaunchVelocity_ms:0} m/s" : "-");
                ImGui.TableNextColumn();
                ImGui.Text(double.IsFinite(l.MaxCalibre_mm) ? $"{l.MaxCalibre_mm:0} mm" : "-");
                ImGui.TableNextColumn();
                ImGui.Text(double.IsFinite(l.MaxLength_m) ? $"{l.MaxLength_m:0.##} m" : "-");
                ImGui.TableNextColumn();
                if (result.Fits)
                {
                    ImGui.TextColored(Styles.GoodColor, "Fits");
                }
                else
                {
                    ImGui.TextColored(Styles.BadColor, "No");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(string.Join("\n", result.Problems));
                    ImGui.SameLine();
                    ImGui.TextColored(Styles.DescriptiveColor, result.Problems[0]);
                }
            }
            ImGui.EndTable();
        }
    }
}
