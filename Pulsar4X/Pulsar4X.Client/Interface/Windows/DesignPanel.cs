using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Design function, drawn with <see cref="Kit"/>: the faction's ship, part and missile designs as tiles, one kind at a
    /// time. A tile says the design's state in words and opens its designer in one click; the New button opens a designer on a
    /// fresh one. With a designer open, the panel goes wide and shows the designer alone. The tabs on top (<see cref="DesignTabs"/>)
    /// go between the designs and the ship, component and facility designers, each kept as it was left.
    /// </summary>
    public class DesignPanel : UniquePulsarGuiWindow<DesignPanel>
    {
        internal const string Title = "Design";

        enum Kind { Ships, Parts, Missiles }
        Kind _kind = Kind.Ships;
        string _filter = "";
        bool _hideObsolete;
        string _partType = "";
        string? _confirmDelete;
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

        static readonly Kit.Glyph[] TabGlyphs = { Kit.Glyph.Grid, Kit.Glyph.Rocket, Kit.Glyph.Wrench, Kit.Glyph.Factory };

        private void Tabs()
        {
            // In the narrowest panel the four tabs fit only without their glyphs.
            float width = 6 + DesignTabs.Labels.Sum(l => Kit.Measure(l, Kit.BodyPx).X + 28 + Kit.BodyPx + 6);
            var glyphs = width <= ImGui.GetContentRegionAvail().X ? TabGlyphs : null;
            float rowY = ImGui.GetCursorPosY();
            int tab = DesignTabs.IndexOf(_designerKey);
            if (Kit.Segmented("design-tab", ref tab, DesignTabs.Labels, glyphs))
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
            var parts = designs.Designs;
            var missiles = designs.MissileDesigns;

            // The tutorial asking for a new ship or part design: show that kind, so its New button is on screen.
            if (TutorialHighlight.Targets("design-new:component-design")) _kind = Kind.Parts;
            else if (TutorialHighlight.Targets("design-new:ship-design")) _kind = Kind.Ships;

            Kit.Title(Title, Kit.HeroPx);
            string[] kinds = { $"Ships  {ships.Count}", $"Parts  {parts.Count}", $"Missiles  {missiles.Count}" };
            var glyphs = new[] { Kit.Glyph.Rocket, Kit.Glyph.Wrench, Kit.Glyph.Up };
            float segW = 6 + kinds.Sum(k => Kit.Measure(k, Kit.BodyPx).X + 28 + Kit.BodyPx + 6);
            ImGui.SameLine();
            Kit.RightAlign(segW);
            int kind = (int)_kind;
            if (Kit.Segmented("design-kind", ref kind, kinds, glyphs))
            {
                _kind = (Kind)kind;
                _confirmDelete = null;
            }

            Toolbar(designs);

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
                    case Kind.Parts: PartTiles(designs); break;
                    case Kind.Missiles: MissileTiles(missiles); break;
                }
                ImGui.Dummy(new Vector2(0, 6));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        /// <summary>Search, hiding obsolete designs, and the New button for the kind shown.</summary>
        private void Toolbar(ComponentDesignsSnapshot designs)
        {
            float searchW = MathF.Min(260, ImGui.GetContentRegionAvail().X * 0.4f);
            ImGui.SetNextItemWidth(searchW);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 7));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 9f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            ImGui.InputTextWithHint("##design-filter", _kind == Kind.Parts ? "Search parts by name or type" : "Search by name", ref _filter, 64);
            ImGui.PopStyleVar(3);
            ImGui.PopStyleColor(2);
            ImGui.SameLine(0, 14);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 5);
            Kit.Toggle("##design-hide-obsolete", "Hide obsolete", ref _hideObsolete);

            var (label, key, tutorial) = _kind switch
            {
                Kind.Ships => ("New ship design", "ship-design", "design-new:ship-design"),
                Kind.Parts => ("New part design", "component-design", "design-new:component-design"),
                _ => ("New missile design", "missile-design", (string?)null),
            };
            float bw = Kit.Measure(label, Kit.BodyPx).X + Kit.BodyPx + 32;
            ImGui.SameLine();
            Kit.RightAlign(bw);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 5);
            if (Kit.Button(label + "##design-new", Kit.Tone.Primary, Kit.Glyph.Plus))
            {
                // The tutorial asking for a facility: its template is under the Facility tab.
                bool facility = _kind == Kind.Parts && designs.Templates.Any(t => DesignTabs.IsFacility(t) && TutorialHighlight.Targets("componentdesign-template:" + t.Id));
                OpenDesigner(facility ? DesignTabs.Facility : key, null);
            }
            if (TutorialHighlight.On && tutorial != null)
                TutorialHighlight.Item(tutorial);
            if (_kind == Kind.Parts)
                Kit.Tip("Pick a template in the component designer: an engine, a tank, a bridge. Colony facilities have their own tab.");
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

        // ---- Parts ------------------------------------------------------------------------------------------------------

        private void PartTiles(ComponentDesignsSnapshot designs)
        {
            var templates = designs.Templates.ToDictionary(t => t.Id);
            string TypeOf(ComponentDesignSummary d)
                => templates.TryGetValue(d.TemplateId, out var t) && !string.IsNullOrEmpty(t.ComponentType) ? t.ComponentType : "Other";

            var matching = designs.Designs.Where(d => Shown(d.Name, TypeOf(d), d.IsObsolete)).ToList();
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
                Kit.Empty("design-no-parts", Kit.Glyph.Wrench, "No part design matches", "Clear the search, pick another kind, or show obsolete designs.");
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
                float right = hovered ? 40 : 14;
                Kit.TextFit(min + new Vector2(14, 12), p.Name, w - 14 - right, p.IsObsolete ? Kit.Muted : Kit.Text);
                string type = TypeOf(p);
                Kit.TextFit(min + new Vector2(14, 34), p.IsObsolete ? $"{type}  ·  obsolete" : $"{type}  ·  {p.TemplateName}", w - 28, Kit.Faint, Kit.SmallPx);
                var facts = new List<string> { Stringify.Mass(p.MassPerUnit) };
                if (p.CrewRequired > 0) facts.Add($"crew {p.CrewRequired}");
                if (p.Berths > 0) facts.Add($"{p.Berths} berths");
                if (p.IsPrefab) facts.Add("prefab");
                else if (p.IsCrate) facts.Add("ships as a crate");
                else if (p.IsSiteOnly) facts.Add("built on site");
                Kit.TextFit(min + new Vector2(14, 56), string.Join("  ·  ", facts), w - 28, Kit.Muted, Kit.SmallPx);
                Kit.Tip($"{p.Name}: {p.TemplateName}\nClick to open it in the part designer.");
                bool took = false;
                if (hovered && _uiState.GameClient is { } client)
                {
                    var save = ImGui.GetCursorScreenPos();
                    ImGui.SetCursorScreenPos(min + new Vector2(w - 34, 8));
                    if (Kit.IconButton("##part-obsolete-" + p.Id, p.IsObsolete ? Kit.Glyph.Recycle : Kit.Glyph.Box,
                            p.IsObsolete ? "Bring back into use" : "Mark obsolete: hidden from build and design lists", null, 24))
                    {
                        client.SubmitCommandAsync(ObsoleteDesignUi.ToggleComponent(client.Session.FactionId, p.Id, p.IsObsolete));
                        took = true;
                    }
                    took |= ImGui.IsItemHovered();
                    ImGui.SetCursorScreenPos(save);
                }
                Kit.EndTile(min, size);
                if (clicked && !took)
                    OpenDesigner("component-design", p.Id);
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
            DesignTabs.Component or DesignTabs.Facility => Kind.Parts,
            DesignTabs.Missile => Kind.Missiles,
            _ => Kind.Ships,
        };

        internal void CloseDesigner() => _designerKey = null;

        /// <summary>Test hook: which kind of design shows (0 ships, 1 parts, 2 missiles).</summary>
        internal void SetKindForTest(int kind) => _kind = (Kind)kind;

        /// <summary>A designer is showing: the panel opens wide, over the map.</summary>
        internal bool DesignerShown => IsActive && _designerKey != null;
    }
}
