using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Component Shape Editor: views and edits the "Shape" block (zones, placement, hardpoints) of a component template.
    /// The canvas draws the component nose to the left and port down, like the Ship Designer and the Hit Replay Viewer.
    /// Edits go to a working copy; "Apply in memory" puts it on the loaded template, "Save to TemplateFile" writes only
    /// that template's Shape into its GameData file. The logic lives in <see cref="ComponentShapeEditorLogic"/>.
    /// </summary>
    public class ComponentShapeEditorWindow : UniquePulsarGuiWindow<ComponentShapeEditorWindow>
    {
        const float ListWidth = 290;
        const float InspectorWidth = 430;
        const float CanvasMargin = 34;
        const float HandlePx = 6;
        const double SampleMassKg = 1000;
        static readonly string[] CommonContents = { "fuel", "cargo", "crew" };

        string _filter = "";
        bool _shipOnly = true;

        string? _templateId;
        /// <summary>The template's Shape as it was loaded (null: it had none).</summary>
        ComponentShapeSpec? _original;
        ComponentShapeSpec? _working;
        /// <summary>The working copy was seeded from the fallback shape: the template has no Shape block yet.</summary>
        bool _seeded;
        bool _dirty;
        /// <summary>The template is a thruster: its zones default to a Cylinder.</summary>
        bool _thruster;
        /// <summary>The part's width over the hull's diameter, for the side view's heights.</summary>
        double _sideWidth = 0.5;

        Dictionary<string, long> _cost = new();
        string _costNote = "";

        int _selected = -1;
        int _hovered = -1;
        bool _snap = true;
        float _grid = (float)ComponentShapeEditorLogic.DefaultGrid;
        bool _showHardpoints = true;

        int _dragZone = -1;
        ZoneHandle _dragHandle;
        double _grabDx, _grabDy;

        string _newResource = "";
        string _status = "";
        bool _statusBad;

        private ComponentShapeEditorWindow()
        {
        }

        internal static ComponentShapeEditorWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<ComponentShapeEditorWindow>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new ComponentShapeEditorWindow());
        }

        internal override void Display()
        {
            if (!IsActive)
                return;

            ImGui.SetNextWindowSize(new Vector2(1400, 800), ImGuiCond.FirstUseEver);
            using (var w = Window.Scope("Component Shape Editor", ref IsActive))
            {
                if (!w.Visible)
                    return;

                var game = GameLifecycle.Instance?.Game;
                var store = game?.StartingGameData;
                if (game == null || store == null)
                {
                    ImGui.TextWrapped("No game loaded. Start or load a game: the editor works on the loaded mods' component templates.");
                    return;
                }
                var template = _templateId != null && store.ComponentTemplates.TryGetValue(_templateId, out var t) ? t : null;
                if (template == null && _templateId != null)
                    Unload();

                Toolbar(game, store, template);
                ImGui.Separator();

                var avail = ImGui.GetContentRegionAvail();
                float spacing = ImGui.GetStyle().ItemSpacing.X;
                if (ImGui.BeginChild("ShapeTemplates", new Vector2(ListWidth, avail.Y), ImGuiChildFlags.Borders))
                    TemplateList(store);
                ImGui.EndChild();
                ImGui.SameLine();
                float canvasWidth = Math.Max(200, avail.X - ListWidth - InspectorWidth - 2 * spacing);
                if (ImGui.BeginChild("ShapeCanvas", new Vector2(canvasWidth, avail.Y), ImGuiChildFlags.Borders))
                {
                    if (_working == null)
                        ImGui.TextWrapped("Pick a component template on the left.");
                    else
                        CanvasPanel();
                }
                ImGui.EndChild();
                ImGui.SameLine();
                if (ImGui.BeginChild("ShapeInspector", new Vector2(0, avail.Y), ImGuiChildFlags.Borders))
                {
                    if (_working != null && template != null)
                        Inspector(store, template);
                }
                ImGui.EndChild();
            }
        }

        // ---- toolbar ----

        void Toolbar(Game game, ModDataStore store, ComponentTemplateBlueprint? template)
        {
            ImGui.BeginDisabled(_working == null || template == null);
            if (ImGui.Button("Apply in memory") && _working != null && template != null)
                ApplyInMemory(game, template);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Put the working shape on the loaded template, so the Ship Designer and new damage scenes use it.\nNothing is written to disk.");
            ImGui.SameLine();
            if (ImGui.Button("Copy Shape JSON") && _working != null)
            {
                ImGui.SetClipboardText(ComponentShapeEditorLogic.ToJson(_working));
                SetStatus("Shape JSON copied to the clipboard.", false);
            }
            ImGui.SameLine();
            if (ImGui.Button("Save to TemplateFile") && _working != null && template != null)
                SaveToFile(store, template);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Write only this template's \"Shape\" into its GameData TemplateFiles JSON; the rest of the file is kept as it is.");
            ImGui.SameLine();
            if (ImGui.Button("Revert") && template != null)
            {
                // Back to the Shape as it was when the template was picked, even after an Apply; the live template is
                // only changed by the next Apply.
                _working = _original != null ? ComponentShapeEditorLogic.DeepCopy(_original) : ComponentShapeEditorLogic.StarterShape(template, _cost);
                _seeded = _original == null;
                _dirty = false;
                _selected = _working.Zones.Count > 0 ? 0 : -1;
                _dragZone = -1;
                SetStatus(_original == null ? "Reverted to the fallback shape (the template had no Shape)." : "Reverted to the Shape as loaded.", false);
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Back to the Shape the template had when it was picked. Apply again to put that back on the live template.");
            ImGui.EndDisabled();

            if (template != null)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"{template.Name} ({template.UniqueID}){(_seeded ? "  NEW, not in the file yet" : "")}{(_dirty ? "  * edited" : "")}");
            }
            if (!string.IsNullOrEmpty(_status))
                ImGui.TextColored(_statusBad ? Styles.BadColor : Styles.GoodColor, _status);
            else
                ImGui.TextDisabled("Drag a zone to move it, its edges to resize; hold Alt to flip snapping while dragging.");
        }

        void SetStatus(string text, bool bad)
        {
            _status = text;
            _statusBad = bad;
        }

        void ApplyInMemory(Game game, ComponentTemplateBlueprint template)
        {
            template.Shape = ComponentShapeEditorLogic.DeepCopy(_working!);
            // Faction stores normally share the template object; give any separate copy the shape too.
            int others = 0;
            foreach (var faction in game.Factions.Values)
            {
                try
                {
                    if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                    var data = factionInfoDB.Data;
                    foreach (var templates in new[] { data.ComponentTemplates, data.LockedComponentTemplates })
                    {
                        if (templates.TryGetValue(template.UniqueID, out var copy) && !ReferenceEquals(copy, template))
                        {
                            copy.Shape = ComponentShapeEditorLogic.DeepCopy(_working!);
                            others++;
                        }
                    }
                }
                catch (Exception)
                {
                    // A faction entity without its info blob has no templates to update.
                }
            }
            _seeded = false;
            SetStatus($"Applied in memory to '{template.UniqueID}'{(others > 0 ? $" and {others} faction copies" : "")}. "
                      + "Ship layouts pick it up when they are next laid out. Not saved to disk.", false);
        }

        void SaveToFile(ModDataStore store, ComponentTemplateBlueprint template)
        {
            var manifest = store.ModManifests.FirstOrDefault(m => m.Namespace == template.ModNamespace);
            string modFolder = string.IsNullOrEmpty(manifest?.ModDirectory)
                ? "basemod"
                : Path.GetFileName(Path.TrimEndingDirectorySeparator(manifest.ModDirectory));
            var starts = new[] { AppContext.BaseDirectory, Environment.CurrentDirectory };
            string? path = ComponentShapeEditorLogic.FindTemplateSourceFile(starts, modFolder, template.JsonFileName, template.UniqueID);
            if (path == null)
            {
                SetStatus($"Not saved: no GameData/{modFolder} file defining '{template.UniqueID}' was found above {AppContext.BaseDirectory}.", true);
                return;
            }
            try
            {
                bool written = ComponentShapeEditorLogic.SaveShapeToFile(path, template.UniqueID, _working!);
                SetStatus(written ? $"Saved the Shape of '{template.UniqueID}' to {path}" : $"No change: {path} already has this Shape.", false);
                _dirty = false;
                _seeded = false;
            }
            catch (ShapePatchException e)
            {
                SetStatus($"Not saved ({path}): {e.Message}", true);
            }
            catch (UnauthorizedAccessException)
            {
                SetStatus($"Not saved: {path} is read-only.", true);
            }
            catch (IOException e)
            {
                SetStatus($"Not saved ({path}): {e.Message}", true);
            }
        }

        // ---- template list ----

        void TemplateList(ModDataStore store)
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##shapeFilter", "filter by id or name", ref _filter, 128);
            ImGui.Checkbox("Ship-mountable only", ref _shipOnly);
            ImGui.TextDisabled("[S] own Shape  [t] tank  [d] default");
            ImGui.Separator();

            foreach (var template in store.ComponentTemplates.Values.OrderBy(t => t.UniqueID, StringComparer.Ordinal))
            {
                if (_shipOnly && (template.MountType & (ComponentMountType.ShipComponent | ComponentMountType.ShipCargo)) == 0)
                    continue;
                if (_filter.Length > 0 && !template.UniqueID.Contains(_filter, StringComparison.OrdinalIgnoreCase)
                    && !(template.Name ?? "").Contains(_filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                bool own = template.Shape != null;
                string? storage = own ? null : ComponentShapeEditorLogic.StorageContents(template);
                string mark = own ? "[S]" : storage != null ? "[t]" : "[d]";
                if (!own)
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.NeutralColor);
                if (ImGui.Selectable($"{mark} {template.Name}##shapeTemplate-{template.UniqueID}", template.UniqueID == _templateId))
                {
                    Load(template);
                    SetStatus("", false);
                }
                if (!own)
                    ImGui.PopStyleColor();
                if (ImGui.IsItemHovered())
                {
                    string kind = own ? "has its own Shape"
                        : storage != null ? $"no Shape: falls back to ComponentShapes.Tank ({storage})" : "no Shape: falls back to ComponentShapes.Default";
                    ImGui.SetTooltip($"{template.UniqueID}\n{template.ModNamespace}: {template.JsonFileName}\n{kind}");
                }
            }
        }

        void Load(ComponentTemplateBlueprint template)
        {
            _templateId = template.UniqueID;
            _cost = CostOf(template, out _costNote);
            _original = template.Shape == null ? null : ComponentShapeEditorLogic.DeepCopy(template.Shape);
            _working = template.Shape != null ? ComponentShapeEditorLogic.DeepCopy(template.Shape) : ComponentShapeEditorLogic.StarterShape(template, _cost);
            _seeded = template.Shape == null;
            _dirty = false;
            _thruster = ComponentShapeEditorLogic.IsThruster(template);
            _selected = _working.Zones.Count > 0 ? 0 : -1;
            _dragZone = -1;
        }

        void Unload()
        {
            _templateId = null;
            _working = null;
            _original = null;
            _selected = -1;
            _dragZone = -1;
        }

        /// <summary>The cost of the player faction's default design of the template, or a sample from the formulas.</summary>
        static Dictionary<string, long> CostOf(ComponentTemplateBlueprint template, out string note)
        {
            string why = "no player faction";
            var faction = GameLifecycle.Instance?.Faction;
            if (faction != null)
            {
                try
                {
                    if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                    if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
                    var designer = DesignerInputs.Build(factionFactionInfoDB.Data, factionTechDB,
                        template, Array.Empty<DesignerInput>());
                    var cost = new Dictionary<string, long>(designer.ResourceCostValues);
                    if (cost.Count > 0)
                    {
                        note = $"Default design for the player faction: {designer.MassValue:N0} kg.";
                        return cost;
                    }
                    why = "the default design costs nothing";
                }
                catch (Exception e)
                {
                    why = $"the designer failed: {e.Message}";
                }
            }
            var sample = ComponentShapeEditorLogic.SampleCost(template, SampleMassKg, out var guessed);
            note = $"Sample design of {SampleMassKg:N0} kg from the '[Mass] * k' cost formulas ({why})."
                   + (guessed.Count > 0 ? $" Guessed 10% for: {string.Join(", ", guessed)}." : "");
            return sample;
        }

        // ---- canvas ----

        void CanvasPanel()
        {
            var spec = _working!;
            ImGui.Checkbox("Snap", ref _snap);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(140);
            DotSlider.SliderFloat("##shapeGrid", ref _grid, 0.01f, 0.25f, "grid %.3f");
            ImGui.SameLine();
            ImGui.Checkbox("Hardpoints", ref _showHardpoints);

            var size = ImGui.GetContentRegionAvail();
            // The plan above, the side view below.
            float sideHeight = Math.Clamp(size.Y * 0.3f, 90, 240);
            size = new Vector2(Math.Max(size.X, 100), Math.Max(size.Y - sideHeight - ImGui.GetFrameHeightWithSpacing(), 100));
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##shapeCanvas", size);
            bool hovered = ImGui.IsItemHovered();
            bool activated = ImGui.IsItemActivated();

            // The envelope box keeps the template's length over width: length runs across the screen.
            float aspect = (float)Math.Clamp(spec.Envelope.Aspect, 0.05, 20);
            float boxW = Math.Min(size.X - 2 * CanvasMargin, (size.Y - 2 * CanvasMargin) * aspect);
            boxW = Math.Max(boxW, 20);
            float boxH = boxW / aspect;
            var box = origin + (size - new Vector2(boxW, boxH)) / 2;
            Vector2 toScreen(double x, double y)
            {
                var (px, py) = ComponentShapeEditorLogic.ToCanvas(x, y, box.X, box.Y, boxW, boxH);
                return new Vector2((float)px, (float)py);
            }

            var io = ImGui.GetIO();
            var mouse = io.MousePos;
            var (mx, my) = ComponentShapeEditorLogic.ToNormalized(mouse.X, mouse.Y, box.X, box.Y, boxW, boxH);
            double tolX = HandlePx / boxW, tolY = HandlePx / boxH;
            double grid = _snap ^ io.KeyAlt ? _grid : 0;

            var handleUnder = ZoneHandle.None;
            if (_selected >= 0 && _selected < spec.Zones.Count && hovered)
                handleUnder = ComponentShapeEditorLogic.HandleAt(spec.Zones[_selected], mx, my, tolX, tolY);
            _hovered = hovered ? ComponentShapeEditorLogic.ZoneAt(spec, mx, my) : -1;

            if (activated && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                if (handleUnder != ZoneHandle.None)
                {
                    _dragZone = _selected;
                    _dragHandle = handleUnder;
                }
                else
                {
                    _selected = _hovered;
                    _dragZone = _hovered;
                    _dragHandle = ZoneHandle.None;
                    if (_hovered >= 0)
                    {
                        var (x0, _, y0, y1) = ComponentShapeEditorLogic.ZoneBox(spec.Zones[_hovered]);
                        _grabDx = mx - x0;
                        _grabDy = my - (y0 + y1) / 2;
                    }
                }
            }
            if (_dragZone >= 0 && _dragZone < spec.Zones.Count)
            {
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                {
                    if (ImGui.IsMouseDragging(ImGuiMouseButton.Left, 1f))
                    {
                        var zone = spec.Zones[_dragZone];
                        if (_dragHandle == ZoneHandle.None)
                            ComponentShapeEditorLogic.MoveZone(zone, _grabDx, mx, my - _grabDy, grid);
                        else
                            ComponentShapeEditorLogic.ResizeZone(zone, _dragHandle, mx, my, grid);
                        _dirty = true;
                    }
                }
                else
                {
                    _dragZone = -1;
                }
            }
            else
            {
                _dragZone = -1;
            }

            var cursorHandle = _dragZone >= 0 ? _dragHandle : handleUnder;
            if (hovered || _dragZone >= 0)
                SetCursor(cursorHandle, _dragZone >= 0 || _hovered >= 0);

            DrawCanvas(spec, origin, size, box, boxW, boxH, toScreen);

            if (hovered && _dragZone < 0 && _hovered >= 0)
                ZoneTooltip(spec, _hovered);

            SideViewPanel(spec, boxW, box.X, sideHeight);
        }

        /// <summary>
        /// The side view: each zone's length and the height its solid gets in the damage scene, in its form, for a part as wide as
        /// the box says (a share of the hull's diameter). The dashed lines are the hull's diameter, which no solid passes.
        /// </summary>
        void SideViewPanel(ComponentShapeSpec spec, float boxW, float boxX, float height)
        {
            ImGui.SetNextItemWidth(120);
            if (ImGui.InputDouble("part width / hull D##shapeSideWidth", ref _sideWidth, 0.1, 0.5, "%.2f"))
                _sideWidth = Math.Clamp(_sideWidth, 0.05, 3);
            ImGui.SameLine();
            ImGui.TextDisabled("side view (3D forms in the damage scene); dashed: the hull's diameter");
            var origin = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.GetContentRegionAvail().X, height);
            ImGui.Dummy(size);
            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + size, true);
            draw.AddRectFilled(origin, origin + size, Colour(0.07f, 0.08f, 0.10f, 1));
            float midY = origin.Y + size.Y / 2;
            // The hull's diameter fills the strip less a margin, or the part's length fits, whichever is smaller.
            float aspect = (float)Math.Max(0.05, spec.Envelope.Aspect);
            float perD = Math.Min(size.Y - 16, boxW / (aspect * (float)_sideWidth));
            float halfD = perD / 2;
            uint hull = Colour(0.75f, 0.8f, 0.9f, 0.6f);
            for (float x = origin.X; x < origin.X + size.X; x += 12)
            {
                draw.AddLine(new Vector2(x, midY - halfD), new Vector2(Math.Min(x + 6, origin.X + size.X), midY - halfD), hull);
                draw.AddLine(new Vector2(x, midY + halfD), new Vector2(Math.Min(x + 6, origin.X + size.X), midY + halfD), hull);
            }
            // Fore on the left, as in the plan above: zone X 1 at the box's left edge.
            float ScreenX(double x) => boxX + (float)((1 - x) * boxW);
            foreach (var side in ComponentShapeEditorLogic.SideView(spec, _thruster, _sideWidth))
            {
                var zone = spec.Zones[side.Index];
                var rgb = ZoneColour(zone);
                bool selected = side.Index == _selected;
                uint fill = Colour(rgb.X, rgb.Y, rgb.Z, selected ? 0.75f : 0.45f);
                uint edge = selected ? Colour(1f, 0.85f, 0.3f, 1) : Colour(rgb.X, rgb.Y, rgb.Z, 1);
                float left = ScreenX(side.X1), right = ScreenX(side.X0), half = (float)side.HeightOverDiameter * halfD;
                var min = new Vector2(left, midY - half);
                var max = new Vector2(right, midY + half);
                switch (side.Form)
                {
                    case ZoneForm.Sphere:
                    {
                        var centre = (min + max) / 2;
                        var radius = (max - min) / 2;
                        for (int pass = 0; pass < 2; pass++)
                        {
                            for (int i = 0; i < 48; i++)
                            {
                                double angle = i * Math.PI * 2 / 48;
                                draw.PathLineTo(centre + new Vector2(radius.X * (float)Math.Cos(angle), radius.Y * (float)Math.Sin(angle)));
                            }
                            if (pass == 0)
                                draw.PathFillConvex(fill);
                            else
                                draw.PathStroke(edge, ImDrawFlags.Closed, 1.2f);
                        }
                        break;
                    }
                    case ZoneForm.Bell:
                    {
                        // The nozzle's outline turned on its side: lip at the zone's aft edge (on the right).
                        for (int pass = 0; pass < 2; pass++)
                        {
                            foreach (var (along, across) in BellProfile.Outline())
                                draw.PathLineTo(new Vector2(right + (left - right) * (float)along, midY + (float)(across - 0.5) * 2 * half));
                            if (pass == 0)
                                draw.PathFillConcave(fill);
                            else
                                draw.PathStroke(edge, ImDrawFlags.Closed, 1.2f);
                        }
                        break;
                    }
                    default:
                        // A Cuboid or a Cylinder along the part's length both show as a rectangle from the side.
                        draw.AddRectFilled(min, max, fill);
                        draw.AddRect(min, max, edge);
                        if (side.Form == ZoneForm.Cylinder)
                            draw.AddLine(new Vector2(min.X, midY), new Vector2(max.X, midY), Colour(rgb.X, rgb.Y, rgb.Z, 0.5f));
                        break;
                }
            }
            draw.PopClipRect();
        }

        static void SetCursor(ZoneHandle handle, bool overZone)
        {
            bool horizontal = (handle & (ZoneHandle.Fore | ZoneHandle.Aft)) != 0;
            bool vertical = (handle & (ZoneHandle.Port | ZoneHandle.Starboard)) != 0;
            if (horizontal && vertical)
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
            else if (horizontal)
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
            else if (vertical)
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNS);
            else if (overZone)
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        void DrawCanvas(ComponentShapeSpec spec, Vector2 origin, Vector2 size, Vector2 box, float boxW, float boxH, Func<double, double, Vector2> toScreen)
        {
            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + size, true);
            draw.AddRectFilled(origin, origin + size, Colour(0.07f, 0.08f, 0.10f, 1));

            var boxEnd = box + new Vector2(boxW, boxH);
            draw.AddRectFilled(box, boxEnd, Colour(0.12f, 0.13f, 0.16f, 1));
            if (_snap && _grid >= 0.01f)
            {
                uint gridColour = Colour(1, 1, 1, 0.06f);
                for (double g = _grid; g < 1 - 1e-6; g += _grid)
                {
                    draw.AddLine(toScreen(g, 0), toScreen(g, 1), gridColour);
                    draw.AddLine(toScreen(0, g), toScreen(1, g), gridColour);
                }
            }
            // Centreline and the lane thirds a dragged zone anchors to.
            draw.AddLine(toScreen(0, 0.5), toScreen(1, 0.5), Colour(1, 1, 1, 0.15f));
            draw.AddRect(box, boxEnd, Colour(0.75f, 0.8f, 0.9f, 1), 0, ImDrawFlags.None, 1.5f);

            double minSide = Math.Min(boxW, boxH);
            for (int i = 0; i < spec.Zones.Count; i++)
                DrawZone(draw, spec.Zones[i], i, minSide, toScreen);

            if (_selected >= 0 && _selected < spec.Zones.Count)
                DrawHandles(draw, spec.Zones[_selected], toScreen);

            if (_showHardpoints)
            {
                foreach (var hardpoint in spec.Hardpoints)
                {
                    var (hx, hy) = ComponentShapeEditorLogic.HardpointPoint(hardpoint);
                    var p = toScreen(hx, hy);
                    uint c = Colour(0.3f, 0.9f, 1f, 1);
                    draw.AddQuadFilled(p + new Vector2(0, -6), p + new Vector2(6, 0), p + new Vector2(0, 6), p + new Vector2(-6, 0), c);
                    draw.AddText(p + new Vector2(7, -7), Colour(0.3f, 0.9f, 1f, 0.9f), $"{hardpoint.Id} ({hardpoint.Kind})");
                }
            }

            // Side labels: fore on the left, port at the bottom.
            uint label = Colour(0.7f, 0.7f, 0.7f, 1);
            draw.AddText(origin + new Vector2(6, 4), Colour(0.85f, 0.85f, 0.85f, 1), "<- nose   port v");
            var foreSize = ImGui.CalcTextSize("FORE");
            draw.AddText(new Vector2(box.X - foreSize.X - 4, box.Y + boxH / 2 - foreSize.Y / 2), label, "FORE");
            draw.AddText(new Vector2(boxEnd.X + 4, box.Y + boxH / 2 - foreSize.Y / 2), label, "AFT");
            var portSize = ImGui.CalcTextSize("PORT");
            draw.AddText(new Vector2(box.X + boxW / 2 - portSize.X / 2, boxEnd.Y + 2), label, "PORT");
            draw.AddText(new Vector2(box.X + boxW / 2 - ImGui.CalcTextSize("STARBOARD").X / 2, box.Y - portSize.Y - 2), label, "STARBOARD");
            draw.PopClipRect();
        }

        void DrawZone(ImDrawListPtr draw, ShapeZone zone, int index, double minSide, Func<double, double, Vector2> toScreen)
        {
            var (x0, x1, y0, y1) = ComponentShapeEditorLogic.ZoneBox(zone);
            // x1 (fore) is the left edge on screen.
            var a = toScreen(x1, y0);
            var b = toScreen(x0, y1);
            var min = Vector2.Min(a, b);
            var max = Vector2.Max(a, b);
            var fillRgb = ZoneColour(zone);
            bool selected = index == _selected, hovered = index == _hovered;
            uint fill = Colour(fillRgb.X, fillRgb.Y, fillRgb.Z, hovered || selected ? 0.75f : 0.5f);
            uint edge = selected ? Colour(1f, 0.85f, 0.3f, 1) : hovered ? Colour(1, 1, 1, 1) : Colour(fillRgb.X, fillRgb.Y, fillRgb.Z, 1);
            float thickness = (selected ? 2.5f : 1.2f) + (zone.Bond == ZoneBond.Bolted ? 1f : 0);

            switch (zone.Op)
            {
                case ZoneOp.Disc:
                {
                    var centre = (min + max) / 2;
                    var radius = (max - min) / 2;
                    for (int i = 0; i < 48; i++)
                    {
                        double angle = i * Math.PI * 2 / 48;
                        draw.PathLineTo(centre + new Vector2(radius.X * (float)Math.Cos(angle), radius.Y * (float)Math.Sin(angle)));
                    }
                    draw.PathFillConvex(fill);
                    for (int i = 0; i < 48; i++)
                    {
                        double angle = i * Math.PI * 2 / 48;
                        draw.PathLineTo(centre + new Vector2(radius.X * (float)Math.Cos(angle), radius.Y * (float)Math.Sin(angle)));
                    }
                    draw.PathStroke(edge, ImDrawFlags.Closed, thickness);
                    break;
                }
                case ZoneOp.Bell:
                {
                    var outline = BellProfile.Outline();
                    for (int pass = 0; pass < 2; pass++)
                    {
                        foreach (var (along, across) in outline)
                            draw.PathLineTo(toScreen(x0 + (x1 - x0) * along, y0 + (y1 - y0) * across));
                        if (pass == 0)
                            draw.PathFillConcave(fill);
                        else
                            draw.PathStroke(edge, ImDrawFlags.Closed, thickness);
                    }
                    break;
                }
                case ZoneOp.Shell:
                {
                    float t = (float)Math.Min(zone.Thickness * minSide, Math.Min(max.X - min.X, max.Y - min.Y) / 2);
                    t = Math.Max(t, 1);
                    draw.AddRectFilled(min, new Vector2(max.X, min.Y + t), fill);
                    draw.AddRectFilled(new Vector2(min.X, max.Y - t), max, fill);
                    draw.AddRectFilled(new Vector2(min.X, min.Y + t), new Vector2(min.X + t, max.Y - t), fill);
                    draw.AddRectFilled(new Vector2(max.X - t, min.Y + t), new Vector2(max.X, max.Y - t), fill);
                    draw.AddRect(min, max, edge, 0, ImDrawFlags.None, thickness);
                    draw.AddRect(min + new Vector2(t, t), max - new Vector2(t, t), Colour(fillRgb.X, fillRgb.Y, fillRgb.Z, 0.8f));
                    break;
                }
                default:
                    draw.AddRectFilled(min, max, fill);
                    draw.AddRect(min, max, edge, 0, ImDrawFlags.None, thickness);
                    break;
            }
            if (zone.Bond == ZoneBond.Loose)
                Dashed(draw, min, max, Colour(1, 1, 1, 0.8f));

            if (zone.ArmorLineX is double line)
            {
                var top = toScreen(line, y0);
                var bottom = toScreen(line, y1);
                draw.AddLine(top - new Vector2(0, 6), bottom + new Vector2(0, 6), Colour(0.5f, 0.75f, 1f, 1), 2f);
            }

            string text = zone.Id.Length > 0 ? zone.Id : $"#{index}";
            var textSize = ImGui.CalcTextSize(text);
            var at = (min + max) / 2 - textSize / 2;
            if (textSize.X > max.X - min.X || textSize.Y > max.Y - min.Y)
                at = new Vector2(at.X, min.Y - textSize.Y - 1);
            draw.AddText(at + new Vector2(1, 1), Colour(0, 0, 0, 0.9f), text);
            draw.AddText(at, Colour(1, 1, 1, 0.95f), text);
        }

        static void Dashed(ImDrawListPtr draw, Vector2 min, Vector2 max, uint colour)
        {
            const float dash = 5;
            for (float x = min.X; x < max.X; x += dash * 2)
            {
                draw.AddLine(new Vector2(x, min.Y), new Vector2(Math.Min(x + dash, max.X), min.Y), colour, 1.5f);
                draw.AddLine(new Vector2(x, max.Y), new Vector2(Math.Min(x + dash, max.X), max.Y), colour, 1.5f);
            }
            for (float y = min.Y; y < max.Y; y += dash * 2)
            {
                draw.AddLine(new Vector2(min.X, y), new Vector2(min.X, Math.Min(y + dash, max.Y)), colour, 1.5f);
                draw.AddLine(new Vector2(max.X, y), new Vector2(max.X, Math.Min(y + dash, max.Y)), colour, 1.5f);
            }
        }

        /// <summary>Squares on the edges the selected zone can be resized by (not the edge a Port or Starboard zone is anchored to).</summary>
        static void DrawHandles(ImDrawListPtr draw, ShapeZone zone, Func<double, double, Vector2> toScreen)
        {
            var (x0, x1, y0, y1) = ComponentShapeEditorLogic.ZoneBox(zone);
            double xm = (x0 + x1) / 2, ym = (y0 + y1) / 2;
            var points = new List<Vector2> { toScreen(x1, ym), toScreen(x0, ym) };
            if (zone.Side != ShapeSide.Starboard)
                points.AddRange(new[] { toScreen(xm, y0), toScreen(x0, y0), toScreen(x1, y0) });
            if (zone.Side != ShapeSide.Port)
                points.AddRange(new[] { toScreen(xm, y1), toScreen(x0, y1), toScreen(x1, y1) });
            foreach (var p in points)
            {
                draw.AddRectFilled(p - new Vector2(4, 4), p + new Vector2(4, 4), Colour(1f, 0.85f, 0.3f, 1));
                draw.AddRect(p - new Vector2(4, 4), p + new Vector2(4, 4), Colour(0, 0, 0, 1));
            }
        }

        /// <summary>Contents zones by what they hold; structure by its main resource, so zones of one material match.</summary>
        Vector3 ZoneColour(ShapeZone zone)
        {
            switch (zone.Contents)
            {
                case "fuel": return new Vector3(1f, 0.55f, 0.1f);
                case "cargo": return new Vector3(0.7f, 0.5f, 0.25f);
                case "crew": return new Vector3(0.35f, 0.8f, 0.45f);
                case not null: return new Vector3(0.65f, 0.4f, 0.85f);
            }
            string main = zone.Resources.Where(r => r.Value > 0).OrderByDescending(r => r.Value).ThenBy(r => r.Key, StringComparer.Ordinal)
                .Select(r => r.Key).FirstOrDefault() ?? "";
            if (main.Length == 0)
                return new Vector3(0.5f, 0.5f, 0.55f);
            // A stable hue from the resource id (string.GetHashCode changes between runs).
            uint hash = 2166136261;
            foreach (char c in main)
                hash = (hash ^ c) * 16777619;
            float hue = (hash % 360) / 360f;
            ImGui.ColorConvertHSVtoRGB(hue, 0.45f, 0.75f, out float r, out float g, out float b);
            return new Vector3(r, g, b);
        }

        void ZoneTooltip(ComponentShapeSpec spec, int index)
        {
            var zone = spec.Zones[index];
            string mass = "";
            var masses = Masses(spec);
            if (masses != null)
                mass = $"\nstructure {masses.Zones[index].Total:N0} kg";
            ImGui.SetTooltip($"{zone.Id} ({zone.Op}, {zone.Side}, {zone.Bond})\nX {zone.X:0.###}  W {zone.W:0.###}  H {zone.H:0.###}"
                             + (zone.Op == ZoneOp.Shell ? $"  T {zone.Thickness:0.###}" : "")
                             + (zone.Contents != null ? $"\nholds {zone.Contents}" : "") + mass);
        }

        ZoneMassResult? Masses(ComponentShapeSpec spec)
        {
            if (spec.Zones.Count == 0)
                return null;
            try
            {
                return ZoneMassNormalizer.Normalize(spec, _cost);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        // ---- inspector ----

        void Inspector(ModDataStore store, ComponentTemplateBlueprint template)
        {
            var spec = _working!;
            ImGui.Text(template.Name);
            ImGui.TextDisabled($"{template.UniqueID}   {template.ModNamespace}: {template.JsonFileName}");
            if (_seeded)
                ImGui.TextColored(Styles.OkColor, "No Shape in the file: this is the fallback, as a start.");

            if (ImGui.CollapsingHeader("Shape", ImGuiTreeNodeFlags.DefaultOpen))
                ShapeProperties(spec);
            if (ImGui.CollapsingHeader("Zones", ImGuiTreeNodeFlags.DefaultOpen))
            {
                ZoneList(spec);
                if (_selected >= 0 && _selected < spec.Zones.Count)
                {
                    ImGui.Separator();
                    ZoneEditor(spec.Zones[_selected], template);
                }
            }
            if (ImGui.CollapsingHeader("Hardpoints"))
                HardpointEditor(spec);
            if (ImGui.CollapsingHeader("Checks", ImGuiTreeNodeFlags.DefaultOpen))
            {
                var problems = ComponentShapeEditorLogic.Validate(spec, template.ResourceCost?.Keys);
                if (problems.Count == 0)
                    ImGui.TextColored(Styles.GoodColor, "No problems found.");
                foreach (var problem in problems)
                    ImGui.TextColored(Styles.MediocreColor, problem);
            }
            if (ImGui.CollapsingHeader("Mass split", ImGuiTreeNodeFlags.DefaultOpen))
                MassPreview(spec);
        }

        void ShapeProperties(ComponentShapeSpec spec)
        {
            double aspect = spec.Envelope.Aspect;
            ImGui.SetNextItemWidth(160);
            if (ImGui.InputDouble("Envelope.Aspect (length / width)", ref aspect, 0.1, 0.5, "%.3f"))
            {
                spec.Envelope.Aspect = Math.Clamp(aspect, 0.05, 20);
                _dirty = true;
            }
            var form = spec.Form;
            if (FormCombo("Form (3D)##shapeForm", ref form, ComponentShapeEditorLogic.InheritedForm(spec, null, _thruster)))
            {
                spec.Form = form;
                _dirty = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("How the zones stand up in the damage scene's 3D, unless a zone names its own. Default: Cuboid, a Cylinder for a thruster.");
            var exposure = spec.Placement.Exposure;
            if (EnumCombo("Placement.Exposure", ref exposure))
            {
                spec.Placement.Exposure = exposure;
                _dirty = true;
            }
            var faces = spec.Placement.Faces;
            if (FacesEditor("Placement.Faces", "placementFaces", ref faces))
            {
                spec.Placement.Faces = faces;
                _dirty = true;
            }
            float arc = (float)spec.Placement.ClearArcDeg;
            ImGui.SetNextItemWidth(200);
            if (DotSlider.SliderFloat("Placement.ClearArcDeg", ref arc, 0, 360, "%.0f deg"))
            {
                spec.Placement.ClearArcDeg = Math.Round(arc);
                _dirty = true;
            }
        }

        void ZoneList(ComponentShapeSpec spec)
        {
            if (ImGui.SmallButton("Add Zone"))
            {
                spec.Zones.Add(new ShapeZone { Id = FreeZoneId(spec, "zone"), X = 0.25, W = 0.5, H = 0.5 });
                _selected = spec.Zones.Count - 1;
                _dirty = true;
            }
            bool has = _selected >= 0 && _selected < spec.Zones.Count;
            ImGui.BeginDisabled(!has);
            ImGui.SameLine();
            if (ImGui.SmallButton("Duplicate") && has)
            {
                var copy = ComponentShapeEditorLogic.CopyZone(spec.Zones[_selected]);
                copy.Id = FreeZoneId(spec, copy.Id.Length > 0 ? copy.Id + "-copy" : "zone");
                spec.Zones.Insert(_selected + 1, copy);
                _selected++;
                _dirty = true;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Delete") && has)
            {
                spec.Zones.RemoveAt(_selected);
                _selected = Math.Min(_selected, spec.Zones.Count - 1);
                _dirty = true;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Move Up") && has && _selected > 0)
            {
                (spec.Zones[_selected - 1], spec.Zones[_selected]) = (spec.Zones[_selected], spec.Zones[_selected - 1]);
                _selected--;
                _dirty = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Earlier in paint order: drawn under the zones after it.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Move Down") && has && _selected < spec.Zones.Count - 1)
            {
                (spec.Zones[_selected + 1], spec.Zones[_selected]) = (spec.Zones[_selected], spec.Zones[_selected + 1]);
                _selected++;
                _dirty = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Later in paint order: covers the zones before it.");
            ImGui.EndDisabled();

            if (ImGui.BeginListBox("##shapeZones", new Vector2(-1, Math.Min(8, Math.Max(3, spec.Zones.Count)) * ImGui.GetTextLineHeightWithSpacing() + 6)))
            {
                for (int i = 0; i < spec.Zones.Count; i++)
                {
                    var zone = spec.Zones[i];
                    string label = $"{i}: {(zone.Id.Length > 0 ? zone.Id : "(no id)")}  {zone.Op.ToString().ToLowerInvariant()}, {zone.Side}"
                                   + (zone.Contents != null ? $", {zone.Contents}" : "") + $"##shapeZone{i}";
                    if (ImGui.Selectable(label, i == _selected))
                        _selected = i;
                }
                ImGui.EndListBox();
            }
        }

        static string FreeZoneId(ComponentShapeSpec spec, string stem)
        {
            if (spec.Zones.All(z => z.Id != stem))
                return stem;
            for (int n = 2; ; n++)
            {
                string id = $"{stem}-{n}";
                if (spec.Zones.All(z => z.Id != id))
                    return id;
            }
        }

        void ZoneEditor(ShapeZone zone, ComponentTemplateBlueprint template)
        {
            ImGui.PushID("zoneEditor");
            string id = zone.Id;
            ImGui.SetNextItemWidth(200);
            if (ImGui.InputText("Id", ref id, 64))
            {
                zone.Id = id.Trim();
                _dirty = true;
            }
            var op = zone.Op;
            if (EnumCombo("Op", ref op))
            {
                zone.Op = op;
                if (op == ZoneOp.Shell && zone.Thickness <= 0)
                    zone.Thickness = 0.05;
                _dirty = true;
            }
            var side = zone.Side;
            if (EnumCombo("Side", ref side))
            {
                zone.Side = side;
                _dirty = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Port and Starboard zones sit against that edge; Center, Fore and Aft zones on the centreline.");

            bool changed = false;
            changed |= Fraction("X (aft edge)", zone.X, v => zone.X = v);
            changed |= Fraction("W (length)", zone.W, v => zone.W = v);
            changed |= Fraction("H (width)", zone.H, v => zone.H = v);
            ImGui.BeginDisabled(zone.Op != ZoneOp.Shell);
            float thickness = (float)zone.Thickness;
            ImGui.SetNextItemWidth(200);
            if (DotSlider.SliderFloat("Thickness (shell)", ref thickness, 0, 0.5f, "%.3f"))
            {
                zone.Thickness = Math.Round(thickness, 4);
                changed = true;
            }
            ImGui.EndDisabled();
            if (changed)
            {
                ComponentShapeEditorLogic.ClampZone(zone);
                _dirty = true;
            }

            var bond = zone.Bond;
            if (EnumCombo("Bond", ref bond))
            {
                zone.Bond = bond;
                _dirty = true;
            }
            var stretch = zone.Stretch;
            if (EnumCombo("Stretch", ref stretch))
            {
                zone.Stretch = stretch;
                _dirty = true;
            }
            var form = zone.Form;
            if (FormCombo("Form (3D)##zoneForm", ref form, ComponentShapeEditorLogic.InheritedForm(_working!, zone, _thruster)))
            {
                zone.Form = form;
                _dirty = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("This zone's 3D form. Default: the shape's form; a Bell zone is a Bell.");

            ImGui.Text("Contents:");
            ImGui.SameLine();
            if (ImGui.RadioButton("none", zone.Contents == null))
            {
                zone.Contents = null;
                _dirty = true;
            }
            foreach (var contents in CommonContents)
            {
                ImGui.SameLine();
                if (ImGui.RadioButton(contents, zone.Contents == contents))
                {
                    zone.Contents = contents;
                    _dirty = true;
                }
            }
            string custom = zone.Contents ?? "";
            ImGui.SetNextItemWidth(200);
            if (ImGui.InputTextWithHint("##customContents", "custom contents", ref custom, 64))
            {
                zone.Contents = custom.Trim().Length == 0 ? null : custom.Trim();
                _dirty = true;
            }

            bool hasLine = zone.ArmorLineX != null;
            if (ImGui.Checkbox("Armour line", ref hasLine))
            {
                zone.ArmorLineX = hasLine ? Math.Round(zone.X + zone.W / 2, 4) : null;
                _dirty = true;
            }
            if (zone.ArmorLineX is double line)
            {
                ImGui.SameLine();
                float l = (float)line;
                ImGui.SetNextItemWidth(160);
                if (DotSlider.SliderFloat("ArmorLineX", ref l, (float)zone.X, (float)(zone.X + zone.W), "%.3f"))
                {
                    zone.ArmorLineX = Math.Round(l, 4);
                    _dirty = true;
                }
            }

            ResourceEditor(zone, template);
            ImGui.PopID();
        }

        bool Fraction(string label, double value, Action<double> set)
        {
            float v = (float)value;
            ImGui.SetNextItemWidth(200);
            if (!DotSlider.SliderFloat(label, ref v, 0, 1, "%.3f"))
                return false;
            set(Math.Round(v, 4));
            return true;
        }

        void ResourceEditor(ShapeZone zone, ComponentTemplateBlueprint template)
        {
            ImGui.Text("Resources (share of each template resource):");
            string? remove = null;
            foreach (var (resource, share) in zone.Resources.ToList())
            {
                ImGui.PushID(resource);
                double s = share;
                ImGui.SetNextItemWidth(130);
                if (ImGui.InputDouble(resource, ref s, 0.1, 0.5, "%.3f"))
                {
                    zone.Resources[resource] = Math.Max(0, s);
                    _dirty = true;
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("x"))
                    remove = resource;
                ImGui.PopID();
            }
            if (remove != null)
            {
                zone.Resources.Remove(remove);
                _dirty = true;
            }

            var missing = (template.ResourceCost?.Keys ?? Enumerable.Empty<string>()).Where(r => !zone.Resources.ContainsKey(r)).ToList();
            if (missing.Count > 0)
            {
                ImGui.TextDisabled("Add:");
                foreach (var resource in missing)
                {
                    ImGui.SameLine();
                    if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(resource).X + 30)
                        ImGui.NewLine();
                    if (ImGui.SmallButton($"+ {resource}"))
                    {
                        zone.Resources[resource] = 1.0;
                        _dirty = true;
                    }
                }
            }
            ImGui.SetNextItemWidth(160);
            ImGui.InputTextWithHint("##newResource", "other resource id", ref _newResource, 64);
            ImGui.SameLine();
            if (ImGui.SmallButton("Add resource") && _newResource.Trim().Length > 0)
            {
                zone.Resources[_newResource.Trim()] = 1.0;
                _newResource = "";
                _dirty = true;
            }
        }

        void HardpointEditor(ComponentShapeSpec spec)
        {
            if (ImGui.SmallButton("Add Hardpoint"))
            {
                spec.Hardpoints.Add(new ShapeHardpoint { Id = $"hardpoint-{spec.Hardpoints.Count + 1}", X = 0.5, Y = 0.5 });
                _dirty = true;
            }
            int remove = -1;
            for (int i = 0; i < spec.Hardpoints.Count; i++)
            {
                var hardpoint = spec.Hardpoints[i];
                ImGui.PushID($"hardpoint{i}");
                ImGui.Separator();
                string id = hardpoint.Id, kind = hardpoint.Kind;
                ImGui.SetNextItemWidth(140);
                if (ImGui.InputText("Id", ref id, 64))
                {
                    hardpoint.Id = id.Trim();
                    _dirty = true;
                }
                ImGui.SameLine();
                ImGui.SetNextItemWidth(100);
                if (ImGui.InputText("Kind", ref kind, 32))
                {
                    hardpoint.Kind = kind.Trim();
                    _dirty = true;
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("x"))
                    remove = i;
                _dirty |= Fraction("X (0 aft, 1 fore)", hardpoint.X, v => hardpoint.X = v);
                _dirty |= Fraction("Y (0 port, 1 starboard)", hardpoint.Y, v => hardpoint.Y = v);
                var faces = hardpoint.Faces;
                if (FacesEditor("Faces", "hardpointFaces", ref faces))
                {
                    hardpoint.Faces = faces;
                    _dirty = true;
                }
                ImGui.PopID();
            }
            if (remove >= 0)
            {
                spec.Hardpoints.RemoveAt(remove);
                _dirty = true;
            }
        }

        void MassPreview(ComponentShapeSpec spec)
        {
            ImGui.TextWrapped(_costNote);
            var masses = Masses(spec);
            if (masses == null)
            {
                ImGui.TextDisabled("No zones.");
                return;
            }
            long total = masses.Zones.Sum(z => z.Total);
            if (ImGui.BeginTable("ShapeMasses", 3, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg))
            {
                ImGui.TableSetupColumn("Zone");
                ImGui.TableSetupColumn("kg");
                ImGui.TableSetupColumn("Resources");
                ImGui.TableHeadersRow();
                foreach (var zone in masses.Zones)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.Text(zone.Zone.Id);
                    ImGui.TableNextColumn();
                    ImGui.Text(total > 0 ? $"{zone.Total:N0} ({(double)zone.Total / total:P0})" : $"{zone.Total:N0}");
                    ImGui.TableNextColumn();
                    ImGui.TextWrapped(zone.Masses.Count == 0 ? (zone.Zone.Contents != null ? $"holds {zone.Zone.Contents}" : "-")
                        : string.Join(", ", zone.Masses.Select(m => $"{m.Key} {m.Value:N0}")));
                }
                ImGui.EndTable();
            }
            ImGui.Text($"Total {total:N0} kg");
            if (masses.Unclaimed.Count > 0)
                ImGui.TextColored(Styles.MediocreColor, $"Unclaimed (went to the fallback zone): {string.Join(", ", masses.Unclaimed)}");
        }

        // ---- widgets ----

        static bool EnumCombo<T>(string label, ref T value) where T : struct, Enum
        {
            bool changed = false;
            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo(label, value.ToString()))
            {
                foreach (var option in Enum.GetValues<T>())
                {
                    if (ImGui.Selectable(option.ToString(), option.Equals(value)))
                    {
                        value = option;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            return changed;
        }

        /// <summary>A form, or "default" (null) standing for <paramref name="inherited"/>.</summary>
        static bool FormCombo(string label, ref ZoneForm? value, ZoneForm inherited)
        {
            bool changed = false;
            string Name(ZoneForm? f) => f?.ToString() ?? $"default ({inherited})";
            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo(label, Name(value)))
            {
                foreach (var option in new ZoneForm?[] { null }.Concat(Enum.GetValues<ZoneForm>().Select(f => (ZoneForm?)f)))
                {
                    if (ImGui.Selectable(Name(option), option == value))
                    {
                        value = option;
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }
            return changed;
        }

        static bool FacesEditor(string label, string id, ref ShapeFaces faces)
        {
            bool changed = false;
            ImGui.Text($"{label}:");
            foreach (var face in new[] { ShapeFaces.Fore, ShapeFaces.Aft, ShapeFaces.Port, ShapeFaces.Starboard, ShapeFaces.Dorsal })
            {
                ImGui.SameLine();
                bool on = faces.HasFlag(face);
                if (ImGui.Checkbox($"{face}##{id}", ref on))
                {
                    faces = on ? faces | face : faces & ~face;
                    changed = true;
                }
            }
            return changed;
        }

        static uint Colour(float r, float g, float b, float a) => ImGui.ColorConvertFloat4ToU32(new Vector4(r, g, b, a));
    }
}
