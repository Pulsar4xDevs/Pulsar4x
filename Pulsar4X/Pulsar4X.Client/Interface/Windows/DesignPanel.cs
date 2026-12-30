using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Design function, drawn with <see cref="Kit"/>: the faction's designs of ships, their kit, facilities, ground units,
    /// their kit and groups, and missiles, as tiles, one kind at a time. A tile says the design's state in words and opens its designer in one click; the New button opens a designer on a
    /// fresh one. With a designer open, the panel goes wide and shows the designer alone. The tabs on top (<see cref="DesignTabs"/>)
    /// go between the designs and the designers, each kept as it was left.
    /// </summary>
    public class DesignPanel : UniquePulsarGuiWindow<DesignPanel>
    {
        internal const string Title = "Design";

        enum Kind { Ships, Parts, Facilities, GroundUnits, GroundKit, GroundGroups, Missiles }
        Kind _kind = Kind.Ships;
        string _filter = "";
        bool _hideObsolete;
        string _partType = "";
        string? _confirmDelete;
        /// <summary>Why a design could not be deleted.</summary>
        readonly CommandRefusalNotice _refusal = new();
        // The dev tool key of the designer shown, or null for the designs.
        string? _designerKey;

        private DesignPanel() { }

        internal static DesignPanel GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<DesignPanel>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new DesignPanel());
        }

        internal override void Display()
        {
            if (!IsActive) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            ImGui.SetNextWindowSize(new Vector2(980, 760), ImGuiCond.FirstUseEver);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
            using (var w = Window.Scope(Title, ref IsActive, _flags))
            {
                ImGui.PopStyleColor();
                if (!w.Visible) return;
                Kit.PushBody();
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
                ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);

                var designs = galaxy.ComponentDesigns;
                if (designs != null)
                    Tabs();
                var designer = _designerKey == null ? null : _uiState.DevTools.FirstOrDefault(t => t.Key == _designerKey && t.DrawDesigner != null);
                if (designs == null)
                    Kit.Empty("design-none", Kit.Glyph.Wrench, "No designs yet", "Start or load a game to see its designs.");
                else if (designer == null)
                {
                    _designerKey = null;
                    Library(galaxy, designs);
                }
                else
                    Designer(designer);

                ImGui.PopStyleVar(2);
                Kit.PopFont();
            }
        }

        // ---- The tabs, over the designs and every designer --------------------------------------------------------------

        static readonly Kit.Glyph[] TabGlyphs = { Kit.Glyph.Grid, Kit.Glyph.Rocket, Kit.Glyph.Globe, Kit.Glyph.Wrench, Kit.Glyph.Factory, Kit.Glyph.Army, Kit.Glyph.Shield, Kit.Glyph.Person };
        static readonly Kit.Glyph[] KindGlyphs = { Kit.Glyph.Rocket, Kit.Glyph.Wrench, Kit.Glyph.Factory, Kit.Glyph.Army, Kit.Glyph.Shield, Kit.Glyph.Person, Kit.Glyph.Up };

        private void Tabs()
        {
            float rowY = ImGui.GetCursorPosY();
            int tab = DesignTabs.IndexOf(_designerKey);
            if (Switch("design-tab", ref tab, DesignTabs.Labels, TabGlyphs))
                ShowTab(DesignTabs.KeyAt(tab));
            float rowH = ImGui.GetItemRectSize().Y;
            Kit.Tip("Each designer keeps its unsaved changes until you open another design in it.");
            if (_designerKey != DesignTabs.Missile)
                return;

            // The missile designer has no tab, so it is named beside them.
            const string name = "Missile designer";
            const float iconPx = 16;
            float iconH = MathF.Max(iconPx, ImGui.GetTextLineHeight());
            float titlePx = Kit.TitlePx + 2;
            float titleH = Kit.Measure(name, titlePx).Y;
            ImGui.SameLine(0, 14);
            ImGui.SetCursorPosY(rowY + (rowH - iconH) * 0.5f);
            Kit.Icon(Kit.Glyph.Up, Kit.Muted, iconPx);
            ImGui.SameLine(0, 8);
            ImGui.SetCursorPosY(rowY + (rowH - titleH) * 0.5f);
            Kit.Title(name, titlePx);
        }

        static float SwitchWidth(IEnumerable<string> labels, bool glyphs) => 6 + labels.Sum(l => Kit.Measure(l, Kit.BodyPx).X + 28 + (glyphs ? Kit.BodyPx + 6 : 0));

        /// <summary>A row of joined buttons that in a narrow panel goes without its glyphs, and in a narrower one takes two rows.</summary>
        static bool Switch(string id, ref int index, string[] labels, Kit.Glyph[] glyphs)
        {
            float room = ImGui.GetContentRegionAvail().X;
            if (SwitchWidth(labels, true) <= room)
                return Kit.Segmented(id, ref index, labels, glyphs);
            if (SwitchWidth(labels, false) <= room)
                return Kit.Segmented(id, ref index, labels);
            // Of an odd number the first row, whose labels are shorter, has one more.
            int half = (labels.Length + 1) / 2, second = index - half;
            bool changed = Kit.Segmented(id, ref index, labels[..half]);
            if (Kit.Segmented(id + "-more", ref second, labels[half..]))
            {
                index = second + half;
                changed = true;
            }
            return changed;
        }

        /// <summary>Shows a designer as it was left, or the designs when <paramref name="key"/> is null.</summary>
        private void ShowTab(string? key)
        {
            _confirmDelete = null;
            _designerKey = key;
            if (key == null)
                return;
            _uiState.DevTools.FirstOrDefault(t => t.Key == key)?.ResumeDesign?.Invoke();
            _kind = KindOf(key);
        }

        // ---- A designer, alone under the tabs ---------------------------------------------------------------------------

        private void Designer(DevToolRegistration designer)
        {
            Kit.PushInherited();
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);
            ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
            if (ImGui.BeginChild("##designer", Vector2.Zero, ImGuiChildFlags.None))
            {
                ImGui.PopStyleColor(2);
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);
                ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
                designer.DrawDesigner!();
            }
            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(2);
            Kit.PopInherited();
        }

        // ---- The designs ------------------------------------------------------------------------------------------------

        private void Library(IClientGalaxy galaxy, ComponentDesignsSnapshot designs)
        {
            var ships = designs.ShipDesigns;
            var facilityTemplates = designs.Templates.Where(DesignTabs.IsFacility).Select(t => t.Id).ToHashSet();
            var parts = designs.Designs.Where(d => !facilityTemplates.Contains(d.TemplateId)).ToList();
            var facilities = designs.Designs.Where(d => facilityTemplates.Contains(d.TemplateId)).ToList();
            var missiles = designs.MissileDesigns;
            var forces = _uiState.GameClient is { } client ? GroundForcesSource.Get(client) : GroundForcesView.None("");
            var units = forces.Designs.Where(GroundDesignUi.Shown).ToList();
            // Its rounds come with a weapon, and are not designed on their own.
            var kit = forces.Components.Where(c => c.Template.Length > 0 && GroundDesignUi.Shown(c) && (c.Yours || c.Kind is not (GroundPartKind.Engine or GroundPartKind.FuelTank or GroundPartKind.PowerSupply))).ToList();
            var groups = forces.GroupDesigns.Where(GroundDesignUi.Shown).ToList();

            // The tutorial asking for a new design: show its kind, so its New button is on screen. A facility is asked for by its template.
            if (TutorialHighlight.Targets("design-new:component-design"))
                _kind = facilityTemplates.Any(t => TutorialHighlight.Targets("componentdesign-template:" + t)) ? Kind.Facilities : Kind.Parts;
            else if (TutorialHighlight.Targets("design-new:ship-design")) _kind = Kind.Ships;

            Kit.Title(Title, Kit.HeroPx);
            string[] kinds = { $"Ships  {ships.Count}", $"Ship Parts  {parts.Count}", $"Facilities  {facilities.Count}", $"Ground Units  {units.Count}", $"Ground Parts  {kit.Count}", $"Ground Groups  {groups.Count}",$"Missiles  {missiles.Count}" };
            float segW = SwitchWidth(kinds, true);
            if (ImGui.GetItemRectSize().X + 20 + segW <= ImGui.GetContentRegionAvail().X)
            {
                ImGui.SameLine();
                Kit.RightAlign(segW);
            }
            int kind = (int)_kind;
            if (Switch("design-kind", ref kind, kinds, KindGlyphs))
            {
                _kind = (Kind)kind;
                _confirmDelete = null;
            }

            Toolbar(designs);
            _refusal.Draw(0);

            // Ship designs that can't fly: said first, with the design to open.
            var grounded = ships.Where(s => !s.IsValid && !s.IsObsolete).ToList();
            if (_kind == Kind.Ships && grounded.Count > 0)
            {
                string title = grounded.Count == 1 ? $"{grounded[0].Name} can't fly as drawn" : $"{grounded.Count} ship designs can't fly as drawn";
                if (Kit.Callout("design-grounded", Kit.Glyph.Warning, Kit.Danger, title,
                        "No ship can be built from a design that can't fly. The designer says what is missing.", $"Open {grounded[0].Name}"))
                    OpenDesigner("ship-design", grounded[0].Id);
            }

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##design-tiles", Vector2.Zero))
            {
                switch (_kind)
                {
                    case Kind.Ships: ShipTiles(galaxy, ships); break;
                    case Kind.Parts: PartTiles(designs, parts, "New ship part", DesignTabs.Component); break;
                    case Kind.Facilities: PartTiles(designs, facilities, "New facility", DesignTabs.Facility); break;
                    case Kind.GroundUnits: GroundUnitTiles(forces, units); break;
                    case Kind.GroundKit: GroundKitTiles(forces, kit); break;
                    case Kind.GroundGroups: GroundGroupTiles(forces, groups); break;
                    case Kind.Missiles: MissileTiles(missiles); break;
                }
                ImGui.Dummy(new Vector2(0, 6));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        /// <summary>Search, hiding obsolete and stock designs, and the New button for the kind shown.</summary>
        private void Toolbar(ComponentDesignsSnapshot designs)
        {
            float searchW = MathF.Min(260, ImGui.GetContentRegionAvail().X * 0.4f);
            ImGui.SetNextItemWidth(searchW);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 7));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 9f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            ImGui.InputTextWithHint("##design-filter", _kind is Kind.Ships or Kind.Missiles ? "Search by name" : "Search by name or type", ref _filter, 64);
            ImGui.PopStyleVar(3);
            ImGui.PopStyleColor(2);
            float rowY = ImGui.GetItemRectMin().Y;
            // The next switch, on a new row in a narrow panel.
            void Beside(string switchLabel)
            {
                Kit.SameLineIfFits(44 + Kit.Measure(switchLabel, Kit.BodyPx).X, 14);
                var at = ImGui.GetCursorScreenPos();
                if (at.Y > rowY + 20)
                    rowY = at.Y - 5;
                ImGui.SetCursorScreenPos(new Vector2(at.X, rowY + 5));
            }
            Beside(ObsoleteDesignUi.HideLabel);
            Kit.Toggle("##design-hide-obsolete", ObsoleteDesignUi.HideLabel, ref _hideObsolete);
            if (_kind is Kind.GroundUnits or Kind.GroundKit or Kind.GroundGroups)
            {
                Beside(GroundDesignUi.HideStockLabel);
                Kit.Toggle("##design-hide-stock", GroundDesignUi.HideStockLabel, ref GroundDesignUi.HideStock);
                GroundUnitDesigner.ItemDrawn?.Invoke("overview-hide-stock");
                Kit.Tip(GroundDesignUi.HideStockTip);
            }

            if (!string.IsNullOrEmpty(designs.ActiveProfileName) && _uiState.GameClient is { } profileClient)
            {
                bool libOn = designs.ProfileLibraryEnabled;
                string profileLabel = designs.PendingProfileDesignCount > 0 && libOn
                    ? $"Profile ({designs.PendingProfileDesignCount} locked)"
                    : "Profile library";
                Beside(profileLabel);
                if (Kit.Toggle("##design-profile-library", profileLabel, ref libOn))
                    _ = profileClient.SubmitCommandAsync(new SetFactionProfileLibraryEnabledCommand(profileClient.Session.FactionId, libOn));
                Kit.Tip($"Active profile: {designs.ActiveProfileName}. When enabled, saved designs unlock as prerequisite techs are researched and new/edited designs auto-save to disk.");
            }

            var (label, key, tutorial) = _kind switch
            {
                Kind.Ships => ("New ship design", "ship-design", "design-new:ship-design"),
                Kind.Parts => ("New ship part", DesignTabs.Component, "design-new:component-design"),
                Kind.Facilities => ("New facility", DesignTabs.Facility, "design-new:component-design"),
                Kind.GroundUnits => ("New ground unit", DesignTabs.GroundUnit, null),
                Kind.GroundKit => ("New ground part", DesignTabs.GroundKit, null),
                Kind.GroundGroups => ("New ground group", DesignTabs.GroundGroup, null),
                _ => ("New missile design", "missile-design", (string?)null),
            };
            float bw = Kit.Measure(label, Kit.BodyPx).X + Kit.BodyPx + 32;
            // On a line of its own in the narrowest panel.
            if (ImGui.GetItemRectMax().X + 10 + bw <= ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X)
            {
                ImGui.SameLine();
                Kit.RightAlign(bw);
                ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, rowY));
            }
            if (Kit.Button(label + "##design-new", Kit.Tone.Primary, Kit.Glyph.Plus))
                OpenDesigner(key, null);
            if (TutorialHighlight.On && tutorial != null)
                TutorialHighlight.Item(tutorial);
            Kit.Tip(_kind switch
            {
                Kind.Parts => "Pick a template in the designer: an engine, a tank, a bridge.",
                Kind.Facilities => "Pick a template in the designer: a mine, a warehouse, a power plant.",
                Kind.GroundUnits => "Put a soldier's or a vehicle's kit together.",
                Kind.GroundKit => "Pick a template in the designer: a slugthrower, a railgun, a bomb rack.",
                Kind.GroundGroups => "Put soldiers and vehicles together that stay together on the battlefield.",
                _ => "",
            });
        }

        private bool Shown(string name, string type, bool obsolete)
        {
            if (_hideObsolete && obsolete)
                return false;
            string f = _filter.Trim();
            return f.Length == 0
                || name.Contains(f, StringComparison.CurrentCultureIgnoreCase)
                || type.Contains(f, StringComparison.CurrentCultureIgnoreCase);
        }

        /// <summary>Columns for tiles at least <paramref name="min"/> wide.</summary>
        private static (int Columns, float Width) Grid(float min)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = Math.Max(1, (int)((avail + 10) / (min + 10)));
            return (columns, (avail - (columns - 1) * 10) / columns);
        }

        // ---- Ships ------------------------------------------------------------------------------------------------------

        private void ShipTiles(IClientGalaxy galaxy, IReadOnlyList<ShipDesignSummary> all)
        {
            var inService = InService(galaxy);
            var ships = all.Where(d => Shown(d.Name, "ship", d.IsObsolete))
                .OrderBy(d => d.IsObsolete).ThenByDescending(d => inService.GetValueOrDefault(d.Id)).ThenBy(d => d.Name, StringComparer.CurrentCulture)
                .ToList();
            if (ships.Count == 0)
            {
                if (Kit.Empty("design-no-ships", Kit.Glyph.Rocket, all.Count == 0 ? "No ship designs yet" : "No ship design matches",
                        all.Count == 0 ? "A ship design is a hull with parts: engines, tanks, a bridge. Draw one to build it at a shipyard." : "Clear the search, or show obsolete designs.",
                        all.Count == 0 ? "New ship design" : null))
                    OpenDesigner("ship-design", null);
                return;
            }
            var (columns, w) = Grid(300);
            var size = new Vector2(w, 118);
            for (int i = 0; i < ships.Count; i++)
            {
                var s = ships[i];
                if (i % columns != 0) ImGui.SameLine(0, 10);
                int count = inService.GetValueOrDefault(s.Id);
                bool clicked = Kit.BeginTile("ship-" + s.Id, size, out var min, out bool hovered, accent: !s.IsValid && !s.IsObsolete ? Kit.Danger : null);
                var dl = ImGui.GetWindowDrawList();
                var ink = s.IsObsolete ? Kit.Muted : Kit.Text;
                dl.AddCircleFilled(min + new Vector2(30, 32), 17, Kit.U32(Kit.Alpha(Kit.Accent, s.IsObsolete ? 0.06f : 0.12f)));
                Kit.DrawGlyph(dl, Kit.Glyph.Rocket, min + new Vector2(30, 32), 17, Kit.U32(s.IsObsolete ? Kit.Faint : Kit.Accent));

                var (pill, pillColour) = !s.IsValid ? ("Can't fly", Kit.Danger)
                    : s.IsObsolete ? ("Obsolete", Kit.Faint)
                    : s.Version == 0 ? ("Never built", Kit.Muted)
                    : ((string?)null, Kit.Muted);
                float pillW = pill != null ? Kit.Measure(pill, Kit.SmallPx).X + 16 : 0;
                Kit.TextFit(min + new Vector2(58, 14), s.Name, w - 58 - pillW - 22, ink, Kit.TitlePx);
                if (pill != null)
                {
                    var pm = new Vector2(min.X + w - 14 - pillW, min.Y + 15);
                    dl.AddRectFilled(pm, pm + new Vector2(pillW, Kit.SmallPx + 6), Kit.U32(Kit.Alpha(pillColour, 0.14f)), 9f);
                    Kit.TextAt(pm + new Vector2(8, 3), pill, pillColour, Kit.SmallPx);
                }
                Kit.TextFit(min + new Vector2(58, 37), $"{(s.Version > 0 ? $"Version {s.Version}" : "Prototype")}  ·  {Stringify.Mass(s.MassPerUnit)}  ·  {s.ComponentCount} parts",
                    w - 72, Kit.Muted, Kit.SmallPx);

                Kit.TextAt(min + new Vector2(16, 66), count == 0 ? "none in service" : count == 1 ? "1 in service" : $"{count:N0} in service", count > 0 ? Kit.Text : Kit.Faint);
                string crew = s.CrewRequired == 0 ? "no crew" : $"crew {s.CrewRequired:N0}";
                Kit.TextAt(min + new Vector2(16, 90), $"{crew}  ·  {s.IndustryPoints:N0} industry points", Kit.Faint, Kit.SmallPx);
                Kit.Tip($"{s.Name}\n{(s.IsValid ? "" : "Can't fly as drawn: open it to see why.\n")}Click to open it in the ship designer.");

                bool acted = (hovered || _confirmDelete == s.Id) && ShipActions(s, count, min, size);
                Kit.EndTile(min, size);
                if (clicked && !acted)
                    OpenDesigner("ship-design", s.Id);
            }
        }

        /// <summary>Obsolete and delete, on a hovered tile's corner. True when one of them took the click.</summary>
        private bool ShipActions(ShipDesignSummary ship, int inService, Vector2 min, Vector2 size)
        {
            if (_uiState.GameClient is not { } client)
                return false;
            bool took = false;
            var save = ImGui.GetCursorScreenPos();
            if (_confirmDelete == ship.Id)
            {
                string yes = "Yes, delete", no = "Keep";
                float yw = Kit.Measure(yes, Kit.SmallPx).X + 22, nw = Kit.Measure(no, Kit.SmallPx).X + 22;
                ImGui.SetCursorScreenPos(new Vector2(min.X + size.X - 12 - yw - nw - 6, min.Y + size.Y - 36));
                if (Kit.Button(no + "##ship-keep-" + ship.Id, Kit.Tone.Secondary, null, nw, 26, px: Kit.SmallPx))
                {
                    _confirmDelete = null;
                    took = true;
                }
                ImGui.SameLine(0, 6);
                if (Kit.Button(yes + "##ship-delete-yes-" + ship.Id, Kit.Tone.Danger, null, yw, 26, px: Kit.SmallPx))
                {
                    client.SubmitCommandAsync(new DeleteShipDesignCommand(client.Session.FactionId, ship.Id));
                    _confirmDelete = null;
                    took = true;
                }
                Kit.Tip(inService > 0 ? $"Delete {ship.Name}? The {inService:N0} ships built from it keep flying." : $"Delete {ship.Name}?");
            }
            else
            {
                ImGui.SetCursorScreenPos(new Vector2(min.X + size.X - 12 - 26 - 4 - 26, min.Y + size.Y - 36));
                if (Kit.IconButton("##ship-obsolete-" + ship.Id, ship.IsObsolete ? Kit.Glyph.Recycle : Kit.Glyph.Box,
                        ship.IsObsolete ? "Bring back into use" : "Mark obsolete: hidden from build lists, ships keep flying", null, 26))
                {
                    client.SubmitCommandAsync(ObsoleteDesignUi.ToggleShip(client.Session.FactionId, ship.Id, ship.IsObsolete));
                    took = true;
                }
                ImGui.SameLine(0, 4);
                if (Kit.IconButton("##ship-delete-" + ship.Id, Kit.Glyph.Cross, "Delete this design", Kit.Danger, 26))
                {
                    _confirmDelete = ship.Id;
                    took = true;
                }
            }
            // A click on the corner's buttons is theirs, not the tile's.
            float areaW = _confirmDelete == ship.Id ? 200 : 70;
            took |= ImGui.IsMouseHoveringRect(new Vector2(min.X + size.X - areaW, min.Y + size.Y - 40), min + size);
            ImGui.SetCursorScreenPos(save);
            return took;
        }

        // ---- Ship kit and facilities ------------------------------------------------------------------------------------

        private void PartTiles(ComponentDesignsSnapshot designs, IReadOnlyList<ComponentDesignSummary> all, string add, string designer)
        {
            var templates = designs.Templates.ToDictionary(t => t.Id);
            string TypeOf(ComponentDesignSummary d)
                => templates.TryGetValue(d.TemplateId, out var t) && !string.IsNullOrEmpty(t.ComponentType) ? t.ComponentType : "Other";

            var matching = all.Where(d => Shown(d.Name, TypeOf(d), d.IsObsolete)).ToList();
            var types = matching.GroupBy(TypeOf).OrderBy(g => g.Key, StringComparer.CurrentCulture).ToList();
            if (_partType.Length > 0 && types.All(t => t.Key != _partType))
                _partType = "";

            // One chip per kind of part: every part is two clicks away, never behind a closed group.
            if (Kit.Chip("All##part-all", _partType.Length == 0, matching.Count))
                _partType = "";
            foreach (var type in types)
            {
                Kit.SameLineIfFits(Kit.Measure(type.Key, Kit.SmallPx).X + 56);
                if (Kit.Chip(type.Key + "##part-type-" + type.Key, _partType == type.Key, type.Count()))
                    _partType = _partType == type.Key ? "" : type.Key;
            }

            var parts = matching.Where(d => _partType.Length == 0 || TypeOf(d) == _partType)
                .OrderBy(d => d.IsObsolete).ThenBy(d => TypeOf(d), StringComparer.CurrentCulture).ThenBy(d => d.Name, StringComparer.CurrentCulture).ToList();
            if (parts.Count == 0)
            {
                if (Kit.Empty("design-no-parts", Kit.Glyph.Wrench, all.Count == 0 ? "No designs yet" : "No design matches",
                        all.Count == 0 ? "Start from a template and set it up as you like." : "Clear the search, pick another kind, or show obsolete designs.", all.Count == 0 ? add : null))
                    OpenDesigner(designer, null);
                return;
            }
            var (columns, w) = Grid(240);
            var size = new Vector2(w, 84);
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                if (i % columns != 0) ImGui.SameLine(0, 10);
                bool clicked = Kit.BeginTile("part-" + p.Id, size, out var min, out bool hovered);
                var dl = ImGui.GetWindowDrawList();
                bool asked = _confirmDelete == p.Id;
                float right = hovered && !asked ? 68 : 14;
                Kit.TextFit(min + new Vector2(14, 12), p.Name, w - 14 - right, p.IsObsolete ? Kit.Muted : Kit.Text);
                string type = TypeOf(p);
                Kit.TextFit(min + new Vector2(14, 34), p.IsObsolete ? $"{type}  ·  obsolete" : $"{type}  ·  {p.TemplateName}", w - 28, Kit.Faint, Kit.SmallPx);
                var facts = new List<string> { Stringify.Mass(p.MassPerUnit) };
                if (p.CrewRequired > 0) facts.Add($"crew {p.CrewRequired}");
                if (p.Berths > 0) facts.Add($"{p.Berths} berths");
                if (p.IsPrefab) facts.Add("prefab");
                else if (p.IsCrate) facts.Add("ships as a crate");
                else if (p.IsSiteOnly) facts.Add("built on site");
                if (!asked)
                    Kit.TextFit(min + new Vector2(14, 56), string.Join("  ·  ", facts), w - 28, Kit.Muted, Kit.SmallPx);
                Kit.Tip($"{p.Name}: {p.TemplateName}\nClick to open it in the designer.");
                bool took = false;
                if ((hovered || asked) && _uiState.GameClient is { } client)
                {
                    if (!asked)
                    {
                        var save = ImGui.GetCursorScreenPos();
                        ImGui.SetCursorScreenPos(min + new Vector2(w - 62, 8));
                        if (Kit.IconButton("##part-obsolete-" + p.Id, p.IsObsolete ? Kit.Glyph.Recycle : Kit.Glyph.Box,
                                p.IsObsolete ? "Bring back into use" : "Mark obsolete: hidden from build and design lists", null, 24))
                        {
                            client.SubmitCommandAsync(ObsoleteDesignUi.ToggleComponent(client.Session.FactionId, p.Id, p.IsObsolete));
                            took = true;
                        }
                        took |= ImGui.IsItemHovered();
                        ImGui.SetCursorScreenPos(save);
                    }
                    string library = client.Galaxy?.ComponentDesigns is { ProfileLibraryEnabled: true, ActiveProfileName: { Length: > 0 } profile }
                        ? $"\nIt leaves the design library of {profile} too, unless another design saved there has it." : "";
                    took |= DeleteAction(client, p.Id, $"Delete {p.Name}? Those already built, and the ships and facilities that have it, keep working.{library}",
                        new DeleteComponentDesignCommand(client.Session.FactionId, p.Id), min, size);
                }
                Kit.EndTile(min, size);
                if (clicked && !took)
                    OpenDesigner("component-design", p.Id);
            }
        }

        /// <summary>Delete, in the top corner of a small tile, and then the question whether it is meant. True when it took the click.</summary>
        /// <param name="question">In full, for its tooltip.</param>
        private bool DeleteAction(IGameClient client, string id, string question, GameCommand delete, Vector2 min, Vector2 size)
        {
            bool took = false, asked = _confirmDelete == id;
            var save = ImGui.GetCursorScreenPos();
            if (asked)
            {
                string yes = "Yes, delete", no = "Keep";
                float yw = Kit.Measure(yes, Kit.SmallPx).X + 22, nw = Kit.Measure(no, Kit.SmallPx).X + 22;
                ImGui.SetCursorScreenPos(new Vector2(min.X + size.X - 12 - yw - nw - 6, min.Y + size.Y - 34));
                if (Kit.Button(no + "##design-keep-" + id, Kit.Tone.Secondary, null, nw, 26, px: Kit.SmallPx))
                {
                    _confirmDelete = null;
                    took = true;
                }
                ImGui.SameLine(0, 6);
                if (Kit.Button(yes + "##design-delete-yes-" + id, Kit.Tone.Danger, null, yw, 26, px: Kit.SmallPx))
                {
                    var sent = client.SubmitCommandAsync(delete);
                    _refusal.Watch(0, sent);
                    sent.ContinueWith(_ => GroundForcesSource.Refresh(), TaskContinuationOptions.ExecuteSynchronously);
                    _confirmDelete = null;
                    took = true;
                }
                Kit.Tip(question);
            }
            else
            {
                ImGui.SetCursorScreenPos(min + new Vector2(size.X - 34, 8));
                if (Kit.IconButton("##design-delete-" + id, Kit.Glyph.Cross, "Delete this design", Kit.Danger, 24))
                {
                    _confirmDelete = id;
                    took = true;
                }
            }
            // A click on the corner's buttons is theirs, not the tile's.
            took |= asked ? ImGui.IsMouseHoveringRect(new Vector2(min.X + size.X - 200, min.Y + size.Y - 38), min + size)
                : ImGui.IsMouseHoveringRect(new Vector2(min.X + size.X - 38, min.Y), new Vector2(min.X + size.X, min.Y + 36));
            ImGui.SetCursorScreenPos(save);
            return took;
        }

        // ---- Ground units and their kit ---------------------------------------------------------------------------------

        private void GroundUnitTiles(GroundForcesView forces, IReadOnlyList<GroundDesignView> all)
        {
            var medics = forces.Components.Where(c => c.MedicalCare > 0).Select(c => c.Id).ToHashSet();
            var mechanics = forces.Components.Where(c => c.RepairSkill > 0).Select(c => c.Id).ToHashSet();
            string TypeOf(GroundDesignView d) => (d.Yours ? "" : "Stock  ·  ") + GroundUnitDesigner.KindOf(d) + (d.Components.Any(medics.Contains) ? ", medic" : "") + (d.Components.Any(mechanics.Contains) ? ", mechanic" : "");
            // One's own first, then those of the game data to begin one from.
            var units = all.Where(d => Shown(d.Name, TypeOf(d), d.Obsolete)).OrderBy(d => !d.Yours).ThenBy(d => d.Obsolete).ThenBy(TypeOf, StringComparer.CurrentCulture).ThenBy(d => d.Name, StringComparer.CurrentCulture).ToList();
            if (units.Count == 0)
            {
                if (Kit.Empty("design-no-ground-units", Kit.Glyph.Army, all.Count == 0 ? "No ground units of your own yet" : "No ground unit matches",
                        all.Count > 0 ? "Clear the search." : forces.Reason.Length > 0 ? forces.Reason : "A ground unit is a soldier or a vehicle and what is on it: weapons, armour, equipment. Armies are raised from them.",
                        all.Count == 0 && forces.Reason.Length == 0 ? "New ground unit" : null))
                    OpenDesigner(DesignTabs.GroundUnit, null);
                return;
            }
            var names = forces.Components.Where(c => !c.ComesWithGun).ToDictionary(c => c.Id, c => c.Name);
            GroundTiles(forces, GroundDesignKind.Unit, DesignTabs.GroundUnit, units.Select(u => new GroundTile(u.Id, u.Name, TypeOf(u),
                string.Join(", ", u.Components.Distinct().Where(names.ContainsKey).Select(c => names[c])), u.Yours, u.Obsolete, u.Locked)).ToList());
        }

        private void GroundKitTiles(GroundForcesView forces, IReadOnlyList<GroundComponentView> all)
        {
            var templates = forces.KitTemplates.ToDictionary(t => t.Id, t => t.Name);
            string TypeOf(GroundComponentView c) => (c.Stock ? "Stock  ·  " : "") + templates.GetValueOrDefault(c.Template, c.Kind == GroundPartKind.Engine ? "Engine" : "Weapon");
            // One's own first, then those of the game data to compare them with.
            var kit = all.Where(c => Shown(c.Name, TypeOf(c), c.Obsolete)).OrderBy(c => c.Stock).ThenBy(c => c.Obsolete).ThenBy(TypeOf, StringComparer.CurrentCulture).ThenBy(c => c.MassKg).ToList();
            if (kit.Count == 0)
            {
                if (Kit.Empty("design-no-ground-kit", Kit.Glyph.Shield, all.Count == 0 ? "No ground parts of your own yet" : "No ground part matches",
                        all.Count > 0 ? "Clear the search." : forces.Reason.Length > 0 ? forces.Reason : "Weapons for your ground units, from a rifle to a howitzer. The designer also shows all the kit there is. Engines, fuel tanks and power supplies are set up on the unit itself.",
                        all.Count == 0 && forces.Reason.Length == 0 ? "New ground part" : null))
                    OpenDesigner(DesignTabs.GroundKit, null);
                return;
            }
            GroundTiles(forces, GroundDesignKind.Part, DesignTabs.GroundKit, kit.Select(c => new GroundTile(c.Id, c.Name, TypeOf(c),
                $"{Stringify.Mass(c.MassKg)}  ·  {(c.ForSoldiers ? "carried by a soldier" : c.Kind == GroundPartKind.Engine ? "in a vehicle" : "in a vehicle or on a carriage")}", c.Yours, c.Obsolete, c.Locked)).ToList());
        }

        private void GroundGroupTiles(GroundForcesView forces, IReadOnlyList<GroundGroupDesignView> all)
        {
            var soldiers = forces.Designs.Where(d => d.Species.Length > 0).Select(d => d.Id).ToHashSet();
            string TypeOf(GroundGroupDesignView g)
            {
                int people = g.Units.Where(u => soldiers.Contains(u.Key)).Sum(u => u.Value);
                return (g.Yours ? "" : "Stock  ·  ") + (people == g.Members ? "Soldiers" : people == 0 ? "Vehicles or guns" : "Soldiers and vehicles");
            }
            // One's own first, then those of the game data to begin one from.
            var groups = all.Where(g => Shown(g.Name, TypeOf(g), g.Obsolete)).OrderBy(g => !g.Yours).ThenBy(g => g.Obsolete).ThenBy(g => g.Name, StringComparer.CurrentCulture).ToList();
            if (groups.Count == 0)
            {
                if (Kit.Empty("design-no-ground-groups", Kit.Glyph.Person, all.Count == 0 ? "No ground groups yet" : "No ground group matches",
                        all.Count > 0 ? "Clear the search." : forces.Reason.Length > 0 ? forces.Reason : "A group is soldiers and vehicles that stay together on the battlefield. Armies are raised from them.",
                        all.Count == 0 && forces.Reason.Length == 0 ? "New ground group" : null))
                    OpenDesigner(DesignTabs.GroundGroup, null);
                return;
            }
            GroundTiles(forces, GroundDesignKind.Group, DesignTabs.GroundGroup, groups.Select(g => new GroundTile(g.Id, g.Name, TypeOf(g),
                GroundFormationBuilder.WithSpeed(GroundFormationBuilder.SpeedsOf(forces, g), GroundFormationBuilder.Contents(forces, g)), g.Yours, g.Obsolete, g.Locked)).ToList());
        }

        /// <param name="Locked">The research that it waits for; empty for none.</param>
        private sealed record GroundTile(string Id, string Name, string Type, string Text, bool Yours, bool Obsolete, string Locked);

        private void GroundTiles(GroundForcesView forces, GroundDesignKind kind, string designer, List<GroundTile> items)
        {
            var (columns, w) = Grid(240);
            var size = new Vector2(w, 84);
            for (int i = 0; i < items.Count; i++)
            {
                if (i % columns != 0) ImGui.SameLine(0, 10);
                var t = items[i];
                bool clicked = Kit.BeginTile($"ground-{kind}-{t.Id}", size, out var min, out bool hovered), asked = _confirmDelete == t.Id;
                Kit.TextFit(min + new Vector2(14, 12), t.Name, w - (hovered && !asked ? 84 : 28), t.Obsolete ? Kit.Muted : Kit.Text);
                if (asked)
                    Kit.TextFit(min + new Vector2(14, 34), GroundDesignUi.InProfile(_uiState.GameClient?.Galaxy?.ComponentDesigns) ? "Also leaves the saved profile" : "Delete this design?", w - 28, Kit.Danger, Kit.SmallPx);
                else
                {
                    Kit.TextFit(min + new Vector2(14, 34), t.Type + (t.Obsolete ? "  ·  obsolete" : ""), w - 28, Kit.Faint, Kit.SmallPx);
                    Kit.TextFit(min + new Vector2(14, 56), t.Locked.Length > 0 ? GroundDesignUi.TechOf(t.Locked) : t.Text, w - 28, t.Locked.Length > 0 ? Kit.Warning : Kit.Muted, Kit.SmallPx);
                }
                Kit.Tip($"{t.Name}: {t.Text}\n{(t.Locked.Length > 0 ? t.Locked + "\n" : "")}Click to open it in the designer.");
                bool took = false;
                if (t.Yours && (hovered || asked) && _uiState.GameClient is { } client)
                {
                    if (!asked)
                    {
                        var save = ImGui.GetCursorScreenPos();
                        ImGui.SetCursorScreenPos(min + new Vector2(w - 62, 8));
                        if (Kit.IconButton("##ground-obsolete-" + t.Id, t.Obsolete ? Kit.Glyph.Recycle : Kit.Glyph.Box,
                                t.Obsolete ? "Bring back into use" : "Mark obsolete. " + GroundDesignUi.ObsoleteTip(kind, false), null, 24))
                        {
                            var sent = client.SubmitCommandAsync(GroundDesignUi.ToggleObsolete(kind, client.Session.FactionId, t.Id, t.Obsolete));
                            _refusal.Watch(0, sent);
                            sent.ContinueWith(_ => GroundForcesSource.Refresh(), TaskContinuationOptions.ExecuteSynchronously);
                            took = true;
                        }
                        took |= ImGui.IsItemHovered();
                        ImGui.SetCursorScreenPos(save);
                    }
                    string question = asked ? GroundDesignUi.DeleteQuestion(kind, t.Id, t.Name, forces, client.Galaxy?.ComponentDesigns) : "";
                    took |= DeleteAction(client, t.Id, question, GroundDesignUi.Delete(kind, client.Session.FactionId, t.Id), min, size);
                }
                Kit.EndTile(min, size);
                if (clicked && !took)
                    OpenDesigner(designer, t.Id);
            }
        }

        // ---- Missiles ---------------------------------------------------------------------------------------------------

        private void MissileTiles(IReadOnlyList<MissileDesignSummary> all)
        {
            var missiles = all.Where(d => Shown(d.Name, "missile", d.IsObsolete)).OrderBy(d => d.IsObsolete).ThenBy(d => d.Name, StringComparer.CurrentCulture).ToList();
            if (missiles.Count == 0)
            {
                if (Kit.Empty("design-no-missiles", Kit.Glyph.Up, all.Count == 0 ? "No missile designs yet" : "No missile design matches",
                        all.Count == 0 ? "A missile is a stack of parts: a motor, fuel and a payload. Launchers on a ship fire them." : "Clear the search, or show obsolete designs.",
                        all.Count == 0 ? "New missile design" : null))
                    OpenDesigner("missile-design", null);
                return;
            }
            var (columns, w) = Grid(240);
            var size = new Vector2(w, 70);
            for (int i = 0; i < missiles.Count; i++)
            {
                var m = missiles[i];
                if (i % columns != 0) ImGui.SameLine(0, 10);
                bool clicked = Kit.BeginTile("missile-" + m.Id, size, out var min, out _);
                Kit.TextFit(min + new Vector2(14, 12), m.Name, w - 28, m.IsObsolete ? Kit.Muted : Kit.Text);
                Kit.TextFit(min + new Vector2(14, 38), $"{(m.Version > 0 ? $"Version {m.Version}" : "Prototype")}  ·  {Stringify.Mass(m.MassPerUnit)}{(m.IsObsolete ? "  ·  obsolete" : "")}",
                    w - 28, Kit.Faint, Kit.SmallPx);
                Kit.Tip("Click to open it in the missile designer.");
                Kit.EndTile(min, size);
                if (clicked)
                    OpenDesigner("missile-design", m.Id);
            }
        }

        // ---- Shared -----------------------------------------------------------------------------------------------------

        /// <summary>Ships of the faction, by design id, across every known system.</summary>
        private static Dictionary<string, int> InService(IClientGalaxy galaxy)
        {
            var counts = new Dictionary<string, int>();
            foreach (var summary in galaxy.KnownSystems)
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation != OwnerRelation.Owned || e.GetView<ShipView>() is not { DesignId.Length: > 0 } ship)
                        continue;
                    counts[ship.DesignId] = counts.TryGetValue(ship.DesignId, out int n) ? n + 1 : 1;
                }
            }
            return counts;
        }

        /// <summary>Opens this panel on a designer, on a design or on a new one when the id is null.</summary>
        internal void OpenDesigner(string key, string? designId)
        {
            key = DesignTabs.DesignerFor(key, designId, _uiState.GameClient?.Galaxy?.ComponentDesigns);
            foreach (var tool in _uiState.DevTools)
            {
                if (tool.Key == key && tool.OpenDesign != null)
                {
                    tool.OpenDesign(designId);
                    _designerKey = key;
                }
            }
            _kind = KindOf(key);
            SetActive(true);
        }

        private static Kind KindOf(string key) => key switch
        {
            DesignTabs.Component => Kind.Parts,
            DesignTabs.Facility => Kind.Facilities,
            DesignTabs.GroundUnit => Kind.GroundUnits,
            DesignTabs.GroundKit => Kind.GroundKit,
            DesignTabs.GroundGroup => Kind.GroundGroups,
            DesignTabs.Missile => Kind.Missiles,
            _ => Kind.Ships,
        };

        internal void CloseDesigner() => _designerKey = null;

        /// <summary>Test hook: which kind of design shows (0 ships, 1 ship kit, 2 facilities, 3 ground units, 4 ground kit, 5 ground groups, 6 missiles).</summary>
        internal void SetKindForTest(int kind) => _kind = (Kind)kind;

        /// <summary>A designer is showing: the panel opens wide, over the map.</summary>
        internal bool DesignerShown => IsActive && _designerKey != null;
    }
}
