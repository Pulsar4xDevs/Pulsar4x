using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Client
{
    /// <summary>The groups the layout canvas colours slots by.</summary>
    public enum LayoutColourGroup
    {
        Engine,
        Weapon,
        Magazine,
        FuelTank,
        Sensor,
        Crew,
        Power,
        Cargo,
        Other,
    }

    /// <summary>
    /// Metres in the plan view (+X nose, +Y port) to pixels on screen, and back. The plan is turned half a turn: the nose points
    /// left and port is down (starboard up), still seen from above, so nothing is mirrored. <see cref="MaxX"/> (the nose end)
    /// sits at <see cref="Origin"/>.X and <see cref="MinY"/> (the starboard edge) at <see cref="Origin"/>.Y.
    /// </summary>
    public readonly record struct PlanTransform(Vector2 Origin, double MaxX, double MinY, float Scale)
    {
        public Vector2 ToScreen(double x, double y)
            => new(Origin.X + (float)((MaxX - x) * Scale), Origin.Y + (float)((y - MinY) * Scale));

        public Vector2 ToScreen(Vec2 p) => ToScreen(p.X, p.Y);

        public Vec2 ToPlan(Vector2 screen)
            => new(MaxX - (screen.X - Origin.X) / Scale, MinY + (screen.Y - Origin.Y) / Scale);

        /// <summary>The screen box of <paramref name="rect"/>: top-left and bottom-right corners.</summary>
        public (Vector2 Min, Vector2 Max) ToScreen(RectM rect)
        {
            var a = ToScreen(rect.MinX, rect.MinY);
            var b = ToScreen(rect.MaxX, rect.MaxY);
            return (Vector2.Min(a, b), Vector2.Max(a, b));
        }
    }

    /// <summary>The pure parts of the ship layout canvas: colours, fitting the plan to the canvas, hit tests.</summary>
    public static class ShipLayoutView
    {
        /// <summary>Snap step for dragged slot centres, in metres.</summary>
        public const double SnapM = 0.1;

        public static LayoutColourGroup GroupOf(CoreCategory category) => category switch
        {
            CoreCategory.Engines => LayoutColourGroup.Engine,
            CoreCategory.Weapons => LayoutColourGroup.Weapon,
            CoreCategory.Fuel => LayoutColourGroup.FuelTank,
            CoreCategory.Sensors => LayoutColourGroup.Sensor,
            CoreCategory.Crew or CoreCategory.Bridge => LayoutColourGroup.Crew,
            CoreCategory.Reactor or CoreCategory.Solar => LayoutColourGroup.Power,
            CoreCategory.Cargo => LayoutColourGroup.Cargo,
            _ => LayoutColourGroup.Other,
        };

        /// <summary>
        /// Designer-fixes-1218 item 2: the group of a part with damage role <paramref name="role"/>, as the 3D view colours it
        /// (<see cref="DesignModel3D.CategoryOf"/>), so a part has the same colour on the plan and in 3D.
        /// </summary>
        public static LayoutColourGroup GroupOf(ModuleRole role) => DesignModel3D.CategoryOf(role) switch
        {
            "Engine" => LayoutColourGroup.Engine,
            "Weapon" => LayoutColourGroup.Weapon,
            "Magazine" => LayoutColourGroup.Magazine,
            "FuelTank" => LayoutColourGroup.FuelTank,
            "Sensor" => LayoutColourGroup.Sensor,
            "Bridge" => LayoutColourGroup.Crew,
            "Reactor" => LayoutColourGroup.Power,
            "Cargo" => LayoutColourGroup.Cargo,
            _ => LayoutColourGroup.Other,
        };

        public static string LabelOf(LayoutColourGroup group) => group switch
        {
            LayoutColourGroup.Engine => "Engine",
            LayoutColourGroup.Weapon => "Weapon",
            LayoutColourGroup.Magazine => "Magazine",
            LayoutColourGroup.FuelTank => "Fuel / tank",
            LayoutColourGroup.Sensor => "Sensor",
            LayoutColourGroup.Crew => "Crew / bridge",
            LayoutColourGroup.Power => "Reactor / power",
            LayoutColourGroup.Cargo => "Cargo",
            _ => "Other",
        };

        /// <summary>A group's colour: the 3D view's for the same parts (<see cref="PartColours"/>, designer-fixes-1218 item 2).</summary>
        public static Vector4 ColourOf(LayoutColourGroup group) => new(PartColours.Of(PartColours.CategoryOf(group))!.Value, 1f);

        /// <summary>
        /// The strokes the plan draws <paramref name="outline"/> with (job bay-doors-1218): one closed loop where no bay door opens
        /// through it, else the open runs between the doors, each door's span on its side left out (as the armour plates leave it,
        /// <see cref="BayDoorSpans.Stretches"/>), however the edges run there. The spaced-armour skin is broken the same way.
        /// </summary>
        public static List<(List<Vec2> Points, bool Closed)> OutlineStrokes(Polygon2 outline, IReadOnlyList<BayDoorSpan> doors)
        {
            var v = outline.Vertices;
            var strokes = new List<(List<Vec2> Points, bool Closed)>();
            if (v.Count < 2)
                return strokes;
            List<Vec2>? run = null;
            bool brokenAtStart = false;
            for (int i = 0; i < v.Count; i++)
            {
                var p = v[i];
                var q = v[(i + 1) % v.Count];
                var stretches = BayDoorSpans.Stretches(p, q, doors);
                for (int k = 0; k < stretches.Count; k++)
                {
                    var (from, to) = stretches[k];
                    var a = p + (q - p) * from;
                    var b = p + (q - p) * to;
                    if (from > 1e-9)
                    {
                        if (i == 0 && k == 0)
                            brokenAtStart = true;
                        if (run != null)
                            strokes.Add((run, false));
                        run = null;
                    }
                    run ??= new List<Vec2> { a };
                    run.Add(b);
                    if (to < 1 - 1e-9)
                    {
                        strokes.Add((run, false));
                        run = null;
                    }
                }
                if (stretches.Count == 0)
                {
                    if (i == 0)
                        brokenAtStart = true;
                    if (run != null)
                        strokes.Add((run, false));
                    run = null;
                }
            }
            if (run != null)
            {
                if (strokes.Count == 0 && !brokenAtStart)
                {
                    // Never broken: the closed outline (its last point is its first again).
                    run.RemoveAt(run.Count - 1);
                    strokes.Add((run, true));
                }
                else if (!brokenAtStart && strokes.Count > 0)
                {
                    // The run over vertex 0 goes on into the first one.
                    var first = strokes[0].Points;
                    run.AddRange(first.Skip(1));
                    strokes[0] = (run, false);
                }
                else
                    strokes.Add((run, false));
            }
            return strokes;
        }

        /// <summary>Everything the canvas draws: the armour outline, the spaced-armour skin and every slot.</summary>
        public static RectM PlanBounds(ShipLayout layout)
        {
            var bounds = layout.ArmorOutlineM.Bounds;
            if (layout.SpacedArmorOutlineM != null)
                bounds = bounds.Union(layout.SpacedArmorOutlineM.Bounds);
            foreach (var slot in layout.Slots)
                bounds = bounds.Union(slot.RectM);
            return bounds;
        }

        /// <summary>
        /// Fits <paramref name="bounds"/> into the canvas at <paramref name="origin"/> of <paramref name="size"/> pixels, keeping
        /// <paramref name="margin"/> pixels clear on every side, same scale on both axes, centred.
        /// </summary>
        public static PlanTransform Fit(RectM bounds, Vector2 origin, Vector2 size, float margin)
        {
            double w = Math.Max(bounds.Length, 1e-3);
            double h = Math.Max(bounds.Width, 1e-3);
            float innerW = Math.Max(1f, size.X - 2 * margin);
            float innerH = Math.Max(1f, size.Y - 2 * margin);
            float scale = (float)Math.Min(innerW / w, innerH / h);
            return Centre(bounds, origin, size, scale);
        }

        /// <summary>
        /// <paramref name="bounds"/> centred in the canvas at <paramref name="origin"/> of <paramref name="size"/> pixels at
        /// <paramref name="scale"/> pixels per metre (a scale other than the fitted one, such as one easing toward it, may overflow).
        /// </summary>
        public static PlanTransform Centre(RectM bounds, Vector2 origin, Vector2 size, float scale)
        {
            double w = Math.Max(bounds.Length, 1e-3);
            double h = Math.Max(bounds.Width, 1e-3);
            float padX = (size.X - (float)(w * scale)) / 2;
            float padY = (size.Y - (float)(h * scale)) / 2;
            return new PlanTransform(origin + new Vector2(padX, padY), bounds.MaxX, bounds.MinY, scale);
        }

        static bool Contains(RectM rect, Vec2 p)
            => p.X >= rect.MinX && p.X <= rect.MaxX && p.Y >= rect.MinY && p.Y <= rect.MaxY;

        /// <summary>The slot under <paramref name="point"/>; where slots overlap (a mount on its target) the smallest wins.</summary>
        /// <summary>Job solar-mounts-layout-1219: how wide (px) a spine panel's strip is drawn at least, either side of the centreline.</summary>
        public const float SpineStripPx = 8f;

        /// <summary>
        /// Job solar-mounts-layout-1219: the screen box a solar panel on the hull's spine is drawn in and picked by: its strip along
        /// the ship, at least <see cref="SpineStripPx"/> wide, the dorsal one just above the centreline on screen (toward the top of
        /// the plan) and the ventral one just below it, so a pair at one spot shows (and picks) as two strips side by side. Job
        /// mount-roll-thirds-1220: a panel of a ring at an angle covers a wide box seen from above; it is drawn in the half of it
        /// toward the top of the screen when above the plan (or level with it) and the half toward the bottom when below, so the
        /// upper and lower panels of a ring that cover one box show (and pick) side by side.
        /// </summary>
        public static (Vector2 Min, Vector2 Max) SpineStrip(PlanTransform t, SlotPlacement slot)
        {
            var (a, b) = t.ToScreen(slot.RectM);
            float w = Math.Max(SpineStripPx, slot.RadialDeg != null ? (b.Y - a.Y) / 2 : b.Y - a.Y);
            float y = t.ToScreen(slot.RectM.Centre).Y;
            return slot.Spine == SpineMount.Ventral ? (new Vector2(a.X, y), new Vector2(b.X, y + w)) : (new Vector2(a.X, y - w), new Vector2(b.X, y));
        }

        /// <summary>The spine panel whose strip (<see cref="SpineStrip"/>) holds <paramref name="screen"/>, or null.</summary>
        public static SlotPlacement? SpineSlotAt(ShipLayout layout, PlanTransform t, Vector2 screen)
            => layout.Slots.Where(s => s.OnSpine).OrderBy(s => s.SlotId, StringComparer.Ordinal).FirstOrDefault(s =>
            {
                var (a, b) = SpineStrip(t, s);
                return screen.X >= a.X && screen.X <= b.X && screen.Y >= a.Y && screen.Y <= b.Y;
            });

        public static SlotPlacement? SlotAt(ShipLayout layout, Vec2 point)
            => layout.Slots.Where(s => Contains(s.RectM, point)).OrderBy(s => s.RectM.Area).ThenBy(s => s.SlotId, StringComparer.Ordinal).FirstOrDefault();

        public static double Snap(double value) => Math.Round(value / SnapM) * SnapM;

        /// <summary>
        /// Height of the Ship Designer's layout band: 45% of the window's content, at least 180 px (less only when the window is
        /// that small). Expanded, it takes most of the window and leaves the panels above it a strip.
        /// </summary>
        public static float BandHeight(float contentHeight, bool expanded)
        {
            float normal = Math.Min(contentHeight * 0.6f, Math.Max(180f, contentHeight * 0.45f));
            if (!expanded)
                return normal;
            return Math.Max(normal, Math.Min(contentHeight * 0.88f, contentHeight - 110f));
        }

        /// <summary>Arrow-key nudge step for the selected slot, in metres.</summary>
        public const double NudgeM = 0.25;

        /// <summary>Arrow-key nudge step with Ctrl held, in metres.</summary>
        public const double FineNudgeM = 0.05;

        /// <summary>
        /// The plan-view move for the arrow keys pressed this frame, matching what the slot does on screen with the nose left and
        /// port down: Left moves it fore (+X), Right aft (-X), Up toward starboard (-Y), Down toward port (+Y). Each key is one
        /// <see cref="NudgeM"/> step, or <see cref="FineNudgeM"/> when <paramref name="fine"/>.
        /// </summary>
        public static Vec2 NudgeDelta(bool left, bool right, bool up, bool down, bool fine)
        {
            double step = fine ? FineNudgeM : NudgeM;
            return new Vec2((left ? step : 0) - (right ? step : 0), (down ? step : 0) - (up ? step : 0));
        }
    }

    /// <summary>
    /// The Ship Designer's top-down layout editor: style choice, Auto-Layout, Reset Pins, the plan canvas (nose left; drag a slot
    /// to move and pin it, and on release it snaps against the slot it is next to, a weapon onto the armour; right-click to pin,
    /// unpin or turn it) and the live layout check beside it. A slot with a mirror twin drags its twin along at the mirror image;
    /// a lone slot moves alone. Shift places freely: no twin, no snap. A clicked slot stays selected, and the arrow keys nudge it
    /// (and its twin, mirrored). The contoured armour follows a dragged slot. Rules opens the <see cref="LayoutStylePanel"/> beside
    /// the canvas. Edits the working <see cref="ShipDesign"/> in place; the designer sends the style, rules and pins with the save.
    /// </summary>
    public class ShipLayoutEditor
    {
        const float CanvasMargin = 34f;

        string? _dragSlotId;
        Vec2 _dragOffset;
        PlanTransform _dragTransform;
        bool _dragMoved;
        // The dragged slot's mirror twin, where it was when the drag began, and whether Shift (free placement) was held last frame.
        string? _dragTwinId;
        SlotPlacement? _dragTwinStart;
        // The layout when the drag began: the drop settles the rest against it (designer-fixes-1218), as the armour followed the drag.
        ShipLayout? _dragStartLayout;
        bool _dragFree;
        string? _selectedSlotId;
        string? _menuSlotId;
        readonly LayoutStylePanel _rules = new();
        bool _showRules;

        // The 3D view (select only): the design's damage scene as a model, made again when the layout or the armour changes.
        bool _show3D;
        readonly Model3DView _view3D = new();
        readonly Model3DSelection _selection3D = new();
        ReplayModel3D? _model3D;
        ShipLayout? _model3DLayout;
        (string? ArmorId, float Thickness, float TopBottomMm) _model3DArmor;
        string? _model3DDesignId;

        // Zoom and pan of the plan on top of the fit; panning is under way from a drag of empty space or the middle button.
        PlanViewport _view = PlanViewport.Fit;
        bool _panning;
        // Shapes of the design's components by design id, so a frame does not rebuild them.
        readonly Dictionary<string, ComponentShapeSpec> _shapes = new();
        ShipDesign? _shapesDesign;

        /// <summary>Whether the layout view has been expanded to take most of the designer window.</summary>
        public bool Expanded { get; private set; }

        // Recomputed when the design's layout object changes.
        ShipLayout? _checkedLayout;
        LayoutValidationResult? _check;
        List<string> _checkLines = new();
        Dictionary<string, string> _names = new();
        HashSet<string> _errorSlots = new();
        // The structural supports (ShipSupports), drawn over the parts; recomputed with the check, or when the support material changes.
        List<SupportStrut> _supports = new();
        string? _supportsMaterial;
        // ADA-341: the shuttle docking zones outside each shuttlebay's doors, and the parts standing in them; recomputed with the check.
        bool _showBayZones = true;
        List<ClearanceZone> _bayZones = new();
        List<string> _bayBlocking = new();

        /// <summary>
        /// Draws the editor in <paramref name="size"/> pixels. True when the layout was edited (the design is unsaved).
        /// <paramref name="faction"/> gives the house styles; <paramref name="submit"/> sends house style commands for
        /// <paramref name="factionId"/> (null: the rules panel edits the design only).
        /// </summary>
        public bool Display(ShipDesign design, ModDataStore? data, Vector2 size, FactionInfoDB? faction = null, int factionId = 0,
            Action<GameCommand, Action<CommandResult>>? submit = null)
        {
            if (design.Layout == null)
            {
                ImGui.TextDisabled("Add components to lay the ship out.");
                return false;
            }

            float toolbarTop = ImGui.GetCursorPosY();
            bool edited = DisplayToolbar(design, data, faction, compact: false);

            var style = ImGui.GetStyle();
            float top = ImGui.GetCursorPosY() - toolbarTop;
            var avail = new Vector2(size.X, Math.Max(40f, size.Y - top));
            float checkWidth = _showRules ? Math.Clamp(avail.X * 0.4f, 260f, 440f) : Math.Clamp(avail.X * 0.3f, 160f, 360f);
            var canvasSize = new Vector2(Math.Max(80f, avail.X - checkWidth - style.ItemSpacing.X), avail.Y);

            edited |= DisplayView(design, data, canvasSize);
            ImGui.SameLine();
            if (ImGui.BeginChild("##ship-layout-check", new Vector2(checkWidth, avail.Y), ImGuiChildFlags.Borders))
            {
                if (_showRules)
                {
                    edited |= _rules.Display(design, data, faction, factionId, submit);
                    ImGui.Spacing();
                }
                edited |= SnapPanel(design, data);
                edited |= CheckPanel(design, data);
            }
            ImGui.EndChild();
            return edited;
        }

        // The pieces of the editor, for the Ship Design window's layout (view in the middle, tabs at the sides). DisplayToolbar comes
        // first each frame: it refreshes the check. The rest draw only when the design has a layout.

        /// <summary>
        /// The view's toolbar (2D/3D, style, Auto-Layout, Reset Pins, zoom), wrapping to a new line when the width runs out.
        /// <paramref name="compact"/> leaves out Rules and Expand, for the Ship Design window, which shows the rules in a tab and gives
        /// the view its room already. True when the layout was edited.
        /// </summary>
        public bool DisplayToolbar(ShipDesign design, ModDataStore? data, FactionInfoDB? faction, bool compact)
        {
            if (design.Layout == null)
            {
                ImGui.TextDisabled("Add components to lay the ship out.");
                return false;
            }
            bool edited = Toolbar(design, data, faction, compact);
            Refresh(design, data, design.Layout!, faction);
            return edited;
        }

        /// <summary>The plan, or the ship in 3D, in <paramref name="size"/> pixels. True when the layout was edited.</summary>
        public bool DisplayView(ShipDesign design, ModDataStore? data, Vector2 size)
        {
            var layout = design.Layout;
            if (layout == null)
                return false;
            DesignerUiHooks.Box("canvas", ImGui.GetCursorScreenPos(), ImGui.GetCursorScreenPos() + size);
            if (!_show3D)
                return Canvas(design, data, layout, size);
            if (ImGui.BeginChild("##ship-layout-3d", size))
                Canvas3D(design, data, layout, size);
            ImGui.EndChild();
            return false;
        }

        /// <summary>The selected part's controls (Fore, Aft, In, Out, turn, angle, pin), or the last move's message. True when it moved.</summary>
        public bool DisplaySelected(ShipDesign design, ModDataStore? data) => design.Layout != null && SnapPanel(design, data);

        /// <summary>The layout rules: nose, stern, gaps, faces. True when the layout was edited.</summary>
        public bool DisplayRules(ShipDesign design, ModDataStore? data, FactionInfoDB? faction, int factionId,
            Action<GameCommand, Action<CommandResult>>? submit)
            => design.Layout != null && _rules.Display(design, data, faction, factionId, submit);

        /// <summary>The layout check's errors and warnings, with Fix and Fix all. True when a fix moved a part.</summary>
        public bool DisplayCheck(ShipDesign design, ModDataStore? data) => design.Layout != null && CheckPanel(design, data);

        /// <summary>Errors and warnings in the last check, for a tab's label.</summary>
        public int CheckCount => _check == null ? 0 : _check.Errors.Count + _check.Warnings.Count + _bayBlocking.Count;

        /// <summary>Whether a part is selected or a move has left a message: the selected-part strip has something to show.</summary>
        public bool HasSelection => _selectedSlotId != null || _status != null;

        bool Toolbar(ShipDesign design, ModDataStore? data, FactionInfoDB? faction, bool compact)
        {
            bool edited = false;
            // Starts the next button on this line when it fits, else on a new line.
            void Next(string label)
            {
                float width = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;
                ImGui.SameLine();
                if (ImGui.GetContentRegionAvail().X < width)
                    ImGui.NewLine();
            }
            if (ImGui.Button(_show3D ? "3D##layout-view" : "2D##layout-view"))
                _show3D = !_show3D;
            DesignerUiHooks.Item("view-toggle");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(_show3D ? "Showing the ship in 3D (click a part to select it). Click for the 2D plan, where parts can be dragged."
                                         : "Showing the 2D plan. Click for the ship in 3D (hull, armour and every part's solids; click a part to select it).");
            ImGui.SameLine();
            if (ImGui.GetContentRegionAvail().X < 170f)
                ImGui.NewLine();
            var choices = ShipDesignLayout.StyleChoices(faction?.LayoutStyles);
            string current = ShipDesignLayout.StyleFor(design.LayoutStyleId, faction?.LayoutStyles).Id;
            int index = Math.Max(0, choices.ToList().FindIndex(c => c.Id == current));
            ImGui.SetNextItemWidth(170f);
            bool styleOpen = ImGui.BeginCombo("##layout-style", choices[index].Name);
            DesignerUiHooks.Item("style-combo");
            if (styleOpen)
            {
                for (int i = 0; i < choices.Count; i++)
                {
                    if (ImGui.Selectable(choices[i].Name + "##style-" + choices[i].Id, i == index) && i != index)
                    {
                        design.SetLayoutStyle(choices[i].Id, data);
                        edited = true;
                    }
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Layout style: the house style the auto-layout follows (shape, nose, spine order, spaced armour).\n" +
                                 "Rules sets this design's own rules on top, and saves house styles.");

            if (!compact)
            {
                Next("Rules >");
                bool overridden = design.LayoutStyleOverrides != null;
                if (overridden)
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.HighlightColor);
                if (ImGui.Button(_showRules ? "Rules <" : "Rules >"))
                    _showRules = !_showRules;
                DesignerUiHooks.Item("rules");
                if (overridden)
                    ImGui.PopStyleColor();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Show or hide the layout rules: nose and stern shape, gaps, spacing, faces; each inherits from\n" +
                                     "the style unless set here. Highlighted when this design sets any of its own.");
            }

            Next("Auto-Layout");
            if (ImGui.Button("Auto-Layout"))
            {
                var before = design.Layout!;
                var after = design.Relayout(data);
                edited |= !ShipDesignLayout.SamePlan(before, after);
            }
            DesignerUiHooks.Item("auto-layout");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Lay the ship out again. Pinned slots stay where they are; the rest flow around them.");

            Next("Reset Pins");
            bool anyPinned = design.Layout!.Slots.Any(s => s.Pinned);
            if (!anyPinned)
                ImGui.BeginDisabled();
            if (ImGui.Button("Reset Pins") && anyPinned)
            {
                design.UnpinAllSlots();
                design.RefreshLayout(data);
                edited = true;
            }
            if (!anyPinned)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Unpin every slot and lay the ship out again.");

            Next("(?)");
            ImGui.TextDisabled("(?)");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Top-down plan, nose to the left, port down.\nDrag a slot to move it; a moved slot is pinned (click its pin to unpin).\n" +
                                 "The other parts stay where they are; only a part the move overlaps is pushed aside along the ship.\n" +
                                 "Its mirror twin, if it has one, follows on the other side; a lone slot moves alone.\n" +
                                 "On release it snaps flush against the slot it is next to; a weapon snaps onto the armour, and goes on to\n" +
                                 "the nearest valid spot if it would have an error there (Layout Check: Fix, Fix all).\n" +
                                 "Hold Shift to place it freely: no twin, no snap.\n" +
                                 "Click a slot to select it; the arrow keys nudge it " + ShipLayoutView.NudgeM + " m (Ctrl: " +
                                 ShipLayoutView.FineNudgeM + " m), its twin mirrored (Shift: alone).\n" +
                                 "The armour follows the slots it holds.\n" +
                                 "Right-click a slot to pin, unpin or turn it.\n" +
                                 "Mouse wheel zooms at the cursor; drag empty space (or the middle button) to pan; Fit resets the view.\n" +
                                 "Each component shows its zones (walls, tanks, cores, barrels) tinted by what they hold; hover for the zone.");

            if (_bayZones.Count > 0)
            {
                Next("Bay zones");
                ImGui.Checkbox("Bay zones##layout-bay-zones", ref _showBayZones);
                DesignerUiHooks.Item("bay-zones");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Show the shuttle docking zones: the space outside each shuttlebay's doors its shuttles fly through,\n" +
                                     "and the side spots where shuttles dock at each cargo hold or fuel tank (two per ring of radial tanks).\n" +
                                     "Keep solar panels and other outer parts out of them; a part in one is outlined and listed under Check.");
            }

            Next("Fit - + 100%");
            if (ImGui.Button("Fit"))
                _view = PlanViewport.Fit;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Fit the whole ship in the view (zoom 100%%).");
            ImGui.SameLine();
            if (ImGui.Button("-##layout-zoom-out"))
                _view = _view.Zoomed(1f / 1.5f);
            ImGui.SameLine();
            if (ImGui.Button("+##layout-zoom-in"))
                _view = _view.Zoomed(1.5f);
            ImGui.SameLine();
            // "%%": ImGui reads the text as a format string; a lone % printed whatever memory followed.
            ImGui.TextDisabled($"{_view.Percent}%%");
            if (!compact)
            {
                Next("Expand");
                if (ImGui.Button(Expanded ? "Shrink" : "Expand"))
                    Expanded = !Expanded;
                DesignerUiHooks.Item("expand");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(Expanded ? "Give the layout view back its normal height." : "Give the layout view most of the designer window.");
            }
            return edited;
        }

        /// <summary>Developer-only (autotests): shows the 3D view, expanded.</summary>
        internal void AutotestShow3D()
        {
            _show3D = true;
            Expanded = true;
        }

        /// <summary>Developer-only (autotests): shows the plan (2D), expanded.</summary>
        internal void AutotestShow2D()
        {
            _show3D = false;
            Expanded = true;
        }

        internal Model3DView AutotestView3D => _view3D;

        /// <summary>Developer-only (designer play test): the plan canvas's last transform, the selected slot, and whether 3D shows.</summary>
        internal PlanTransform? AutotestTransform { get; private set; }

        internal string? AutotestSelectedSlotId => _selectedSlotId;

        internal bool AutotestShowing3D => _show3D;

        /// <summary>Developer-only (designer play test): the selected part's last message (what a snap, turn or pin did), or null.</summary>
        internal string? AutotestStatus => _status;

        /// <summary>The ship in 3D: its damage scene (<see cref="ShipSceneBuilder.BuildForDesign"/>) as a model, where a click selects a part as on the plan.</summary>
        void Canvas3D(ShipDesign design, ModDataStore? data, ShipLayout layout, Vector2 size)
        {
            if (data == null)
            {
                ImGui.TextDisabled("No game data: the 3D view needs the component shapes.");
                return;
            }
            var armor = (design.Armor.type?.UniqueID, design.Armor.thickness, design.ArmorTopBottomMm);
            bool otherDesign = _model3DDesignId != design.UniqueID;
            if (_model3D == null || !ReferenceEquals(_model3DLayout, layout) || armor != _model3DArmor || otherDesign)
            {
                long stage = System.Diagnostics.Stopwatch.GetTimestamp();
                var scene = ShipSceneBuilder.BuildForDesign(design, data);
                _model3D = scene != null ? DesignModel3D.From(scene) : null;
                _view3D.ShuttleBays = Pulsar4X.Storage.CargoShuttles.BaysOf(design);
                _view3D.DockingPoints = scene != null ? Pulsar4X.Storage.CargoShuttles.DockingPointsOf(design, scene, data) : Array.Empty<DockingPoint>();
                FrameStages.Add("designer.scene-build", stage);
                _model3DLayout = layout;
                _model3DArmor = armor;
                _model3DDesignId = design.UniqueID;
                _selection3D.NameOf = id => layout.Find(id) is { } slot ? NameOf(slot) : null;
                _view3D.Selection = _selection3D;
            }
            if (_model3D == null)
            {
                ImGui.TextDisabled("Add components to lay the ship out.");
                return;
            }
            _view3D.ClearanceZones = _showBayZones ? _bayZones : Array.Empty<ClearanceZone>();
            string hull = design.IsUnarmoured ? "no armour: bare truss" : FormattableString.Invariant($"hull diameter {_model3D.HeightM:0.#} m");
            if (_selectedSlotId != null && layout.Find(_selectedSlotId) == null)
                _selectedSlotId = null;
            _selection3D.Selected = _selectedSlotId;
            _view3D.Display("ship-design", _model3D, size,
                FormattableString.Invariant($"{design.Name}: {_model3D.LengthM:0.#} x {_model3D.BeamM:0.#} m, {hull}, {_model3D.Modules.Count} parts"),
                otherDesign);
            SelectedSlotId = _selection3D.Selected;
        }

        void Refresh(ShipDesign design, ModDataStore? data, ShipLayout layout, FactionInfoDB? faction)
        {
            if (ReferenceEquals(layout, _checkedLayout) && design.SupportMaterialId == _supportsMaterial)
                return;
            _supports = ShipSupports.Of(design, layout, faction?.Data, data);
            _supportsMaterial = design.SupportMaterialId;
            _check = design.ValidateLayout(data);
            _names = ShipDesignLayout.SlotNames(design);
            _checkLines = ShipDesignLayout.Describe(_check, _names);
            _errorSlots = _check.Errors.Select(e => e.SlotId).ToHashSet(StringComparer.Ordinal);
            _bayZones = ShuttleClearance.Zones(Pulsar4X.Storage.CargoShuttles.BaysOf(design));
            // Ship designer 1222b: the cargo holds' and fuel tanks' docking zones too (two side spots per hold or tank group).
            _bayZones.AddRange(ShuttleClearance.DockZones(design));
            _bayBlocking = ShuttleClearance.Blocking(layout, _bayZones);
            _cones = ShipLayoutShapes.Cones(layout, ShipDesignLayout.SlotInputs(design, data), ShipDesignLayout.StyleFor(design), _check);
            _checkedLayout = design.Layout;
        }

        /// <summary>
        /// The selected part's snap buttons: Fore and Aft jump it to the next obvious spot along the ship (against the other parts:
        /// just in front, front edges in line, centres in line, back edges in line, just behind; the hull's middle), In and Out to the
        /// next obvious distance from the centreline (on it, touching it, outer edges in line with a part alongside, against a part
        /// alongside, on the armour line the rest would have). Its mirror twin follows, and Fore and Aft move a stack (copies at one
        /// station) as one; Shift moves it alone. True when it moved.
        /// </summary>
        bool SnapPanel(ShipDesign design, ModDataStore? data)
        {
            var slot = _selectedSlotId != null ? design.Layout?.Find(_selectedSlotId) : null;
            if (slot == null)
            {
                if (_status != null)
                    StatusLine();
                return false;
            }
            DisplayHelpers.Header("Selected: " + NameOf(slot), "Snap the selected part to an obvious spot. Its mirror twin follows, and Fore/Aft move its stack (copies at one station) with it; hold Shift to leave its twin and the copies beside it. The copies on its decks always go with it. The other parts stay where they are unless the move overlaps them.");
            var io = ImGui.GetIO();
            bool mirror = !io.KeyShift;
            bool moved = false;
            string message;
            double endStep = io.KeyCtrl ? ShipDesignLayout.FineEndStepM : ShipDesignLayout.EndStepM;
            if (ImGui.Button("< Fore##snap"))
            {
                moved |= ShipDesignLayout.SnapAlong(design, slot.SlotId, true, data, mirror, endStep, out message);
                // Designer overhaul phase 4: a part moved past another inside the armour moves its row in the list too.
                if (ShipDesignLayout.ReorderRowByPlan(design, slot.SlotId, data))
                    message += " Its row moved up the list.";
                SetStatus("Fore: " + message, moved);
            }
            DesignerUiHooks.Item("snap-fore");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Jump toward the nose, to the next spot against a part: just behind it, back edges in line,\n" +
                                 "centres in line, front edges in line, just in front of it; or the middle of the hull.\n" +
                                 $"With no part further fore it steps {ShipDesignLayout.EndStepM} m past the end (Ctrl: {ShipDesignLayout.FineEndStepM} m); the armour follows.");
            ImGui.SameLine();
            if (ImGui.Button("Aft >##snap"))
            {
                moved |= ShipDesignLayout.SnapAlong(design, slot.SlotId, false, data, mirror, endStep, out message);
                if (ShipDesignLayout.ReorderRowByPlan(design, slot.SlotId, data))
                    message += " Its row moved down the list.";
                SetStatus("Aft: " + message, moved);
            }
            DesignerUiHooks.Item("snap-aft");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Jump toward the stern, to the next spot against a part (the same spots as Fore).\n" +
                                 $"With no part further aft it steps {ShipDesignLayout.EndStepM} m past the end (Ctrl: {ShipDesignLayout.FineEndStepM} m).");
            ImGui.SameLine();
            if (ImGui.Button("In##snap"))
            {
                bool done = ShipDesignLayout.SnapAcross(design, slot.SlotId, false, data, mirror, out message);
                moved |= done;
                SetStatus("In: " + message, done);
            }
            DesignerUiHooks.Item("snap-in");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Jump toward the centreline: our inner edge on a part's outer edge, our outer edge in line with\n" +
                                 "a part's outer edge, the armour line the other parts give, touching the centreline, on it.\n" +
                                 "Copies side by side stand in decks again once they are as close in as they go.");
            ImGui.SameLine();
            if (ImGui.Button("Out##snap"))
            {
                bool done = ShipDesignLayout.SnapAcross(design, slot.SlotId, true, data, mirror, out message);
                moved |= done;
                SetStatus("Out: " + message, done);
            }
            DesignerUiHooks.Item("snap-out");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Jump away from the centreline, to the next of the same spots as In.\n" +
                                 "Copies in decks on the centreline split into a pair, port and starboard (Shift: the decks move as one).\n" +
                                 "An engine of a ring (Radial) widens the whole ring instead, and In tightens it: it stays even round its axis.");
            // Designer-fixes item 2: an engine cluster at the stern stands in a ring round it (the default) or side by side; the
            // button sets this design's layout rule and lays it out again.
            var component = design.Components.FirstOrDefault(c => c.design.UniqueID == slot.ComponentDesignId).design;
            if (component != null && ShipDesignLayout.CategoryOf(component) == CoreCategory.Engines)
            {
                var style = ShipDesignLayout.StyleFor(design);
                ImGui.SameLine();
                if (ImGui.Button((style.EnginesSideBySide ? "Side-by-side" : "Radial") + "##engine-cluster"))
                {
                    var o = design.LayoutStyleOverrides ?? new LayoutStyle { Id = style.Id, Scope = LayoutStyleScope.Design };
                    design.LayoutStyleOverrides = o with { EnginesSideBySide = !style.EnginesSideBySide };
                    design.Relayout(data);
                    moved = true;
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Engine cluster: three or more of one engine stand in a ring round the stern (Radial, the default)\n" +
                                     "or side by side across it (Side-by-side). Click to switch; the ship is laid out again.");
            }
            // Job solar-mounts-layout-1219: a solar panel stands upright on the hull's spine (the default) or mounts on a side.
            if (CanMountOnSpine(design, data, slot))
            {
                ImGui.SameLine();
                if (ImGui.Button((slot.SpineMounted ? "Mount: Dorsal/Ventral" : "Mount: Side") + "##spine"))
                {
                    bool done = ShipDesignLayout.MountOnSpine(design, slot.SlotId, !slot.SpineMounted, data, mirror);
                    moved |= done;
                    SetStatus(slot.SpineMounted
                        ? "Mounted on the side: one or two out to port and starboard, three or more in a ring starting at port."
                        : "Mounted dorsal/ventral: a ring round the hull starting straight up (a pair above and below the hull).", done);
                }
                DesignerUiHooks.Item("mount-spine");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Solar panel mount. The panels of one design stand in a ring round the hull, evenly spaced and each pointing\n" +
                                     "straight out: one alone, a pair, thirds (120° apart), quarters, and so on. Dorsal/Ventral (the default)\n" +
                                     "starts the ring straight up: a pair is one above the hull and one below it. Side turns the ring a quarter\n" +
                                     "turn about the ship's axis, starting out to port: a pair is port and starboard, three are port and two\n" +
                                     "to starboard above and below. On the plan a panel above the hull is solid with a D badge, one below it\n" +
                                     "dashed with a V badge; one at an angle is drawn by the box it covers from above, its angle in its label.\n" +
                                     "Click to switch: every panel of this design mounted the same way follows (Shift: this one alone).");
            }
            // Job dorsal-ventral-sensors-1219: a sensor or scanner outside the armour keeps its usual mount (the default), or sits on
            // top of the hull (dorsal) or under it (ventral). The button steps through the three.
            else if (CanMountScannerOnSpine(design, data, slot))
            {
                ImGui.SameLine();
                if (ImGui.Button("Mount: " + ScannerMountName(slot.Spine) + "##spine"))
                {
                    var next = ShipDesignLayout.NextScannerMount(slot.Spine);
                    if (next == SpineMount.Ventral && !CanMountVentral(design, data, slot))
                        next = SpineMount.None;
                    bool done = ShipDesignLayout.SetSpineMount(design, slot.SlotId, next, data, mirror);
                    moved |= done;
                    SetStatus(next switch
                    {
                        SpineMount.Dorsal => "Mounted dorsal: on top of the hull, looking straight up.",
                        SpineMount.Ventral => "Mounted ventral: under the hull, looking straight down.",
                        _ => "Mounted on its usual face of the hull.",
                    }, done);
                }
                DesignerUiHooks.Item("mount-spine");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Sensor or scanner mount: on its usual face of the hull (Face, the default), on top of the hull\n" +
                                     "on the centreline looking straight up (Dorsal) or under it looking straight down (Ventral), its sensing\n" +
                                     "face turned away from the hull. On the plan a dorsal one is a solid box with a D badge\n" +
                                     "just above the centreline, a ventral one a dashed box with a V badge just below it.\n" +
                                     "Click to step Face, Dorsal, Ventral; its mirror twin takes the other side of the hull (Shift: alone).\n" +
                                     "A Command Room steps Face and Dorsal only: on top of the hull it lies flat, its tower up.");
            }

            // Ship designer 1224: copies of an inside part at one station stand in decks on the centreline or side by side.
            if (ShipDesignLayout.IsSideBySide(design, slot.SlotId, data) is { } abreast)
            {
                ImGui.SameLine();
                if (ImGui.Button("Arrangement: " + (abreast ? "Side-by-side" : "Deck-stacked") + "##arrangement"))
                {
                    bool done = ShipDesignLayout.SetSideBySide(design, slot.SlotId, !abreast, data, out message);
                    moved |= done;
                    SetStatus(message, done);
                }
                DesignerUiHooks.Item("arrangement");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("How the copies of this part stand here: one above another on the centreline (Deck-stacked), or half of them\n" +
                                     "each side of it (Side-by-side), mirrored, an odd one in the middle. Click to switch. In and Out then move\n" +
                                     "the two sides together (Shift: one side alone).");
            }

            // Turning (designer overhaul point 5, Q5): quarter turns for every part; free angles for outer parts only.
            bool outer = IsOuter(design, data, slot);
            if (ImGui.Button("Turn left##rotate"))
            {
                moved |= ShipDesignLayout.TurnSlot(design, slot.SlotId, (outer ? slot.AngleDeg : slot.RotationDeg) + 90, data, mirror);
                SetStatus(FormattableString.Invariant($"Turned left to {Normalised(design.Layout?.Find(slot.SlotId)?.AngleDeg ?? 0):0}°."), true);
            }
            DesignerUiHooks.Item("rotate-ccw");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Turn the part a quarter turn counter-clockwise (as seen on the plan); its mirror twin takes the mirror turn.");
            ImGui.SameLine();
            if (ImGui.Button("Turn right##rotate"))
            {
                moved |= ShipDesignLayout.TurnSlot(design, slot.SlotId, (outer ? slot.AngleDeg : slot.RotationDeg) - 90, data, mirror);
                SetStatus(FormattableString.Invariant($"Turned right to {Normalised(design.Layout?.Find(slot.SlotId)?.AngleDeg ?? 0):0}°."), true);
            }
            DesignerUiHooks.Item("rotate-cw");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Turn the part a quarter turn clockwise; its mirror twin takes the mirror turn.");
            if (outer)
            {
                ImGui.SameLine();
                float angle = (float)Normalised(slot.AngleDeg);
                ImGui.SetNextItemWidth(70f);
                if (ImGui.DragFloat("##angle", ref angle, 0.5f, -720f, 720f, "%.0f°"))
                {
                    moved |= ShipDesignLayout.TurnSlot(design, slot.SlotId, Math.Round(angle), data, mirror);
                    SetStatus(FormattableString.Invariant($"Angle {Normalised(Math.Round(angle)):0}°."), true);
                }
                DesignerUiHooks.Item("angle");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Free angle (outer parts only: guns, launchers, sensors, panels): drag, or Ctrl-click to type.\n" +
                                     "Inside parts keep quarter turns.");
                ImGui.SameLine();
                if (ImGui.SmallButton("-15°"))
                    moved |= ShipDesignLayout.TurnSlot(design, slot.SlotId, slot.AngleDeg - 15, data, mirror);
                DesignerUiHooks.Item("angle-minus");
                ImGui.SameLine();
                if (ImGui.SmallButton("+15°"))
                    moved |= ShipDesignLayout.TurnSlot(design, slot.SlotId, slot.AngleDeg + 15, data, mirror);
                DesignerUiHooks.Item("angle-plus");
            }

            // The pin: a moved part is pinned (Auto-Layout keeps it); one click lets it go.
            slot = design.Layout?.Find(slot.SlotId) ?? slot;
            if (slot.Pinned)
            {
                ImGui.TextColored(PinColour, "Pinned");
                ImGui.SameLine();
                if (ImGui.SmallButton("Unpin##selected"))
                {
                    design.UnpinSlot(slot.SlotId);
                    design.RefreshLayout(data);
                    SetStatus("Unpinned: Auto-Layout may move it now.", true);
                    moved = true;
                }
                DesignerUiHooks.Item("unpin");
            }
            else
            {
                ImGui.TextDisabled(slot.Held ? "Not pinned (stays put while you move others)" : "Not pinned");
                ImGui.SameLine();
                if (ImGui.SmallButton("Pin##selected"))
                {
                    design.PinSlot(slot.SlotId, slot.RectM.Centre.X, slot.RectM.Centre.Y, slot.RotationDeg);
                    SetStatus("Pinned: Auto-Layout keeps it here.", true);
                    moved = true;
                }
                DesignerUiHooks.Item("pin");
            }
            StatusLine();
            ImGui.Spacing();
            return moved;
        }

        /// <summary>The last snap, turn or pin action's result, kept until the next one: what moved, or why nothing did.</summary>
        string? _status;
        bool _statusMoved;

        internal void SetStatus(string text, bool moved)
        {
            _status = text;
            _statusMoved = moved;
        }

        void StatusLine()
        {
            if (_status == null)
                return;
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(_statusMoved ? Styles.DescriptiveColor : Styles.OkColor, (_statusMoved ? "" : "Nothing moved. ") + _status);
            ImGui.PopTextWrapPos();
        }

        static double Normalised(double angle)
        {
            double a = angle % 360;
            return a < 0 ? a + 360 : a;
        }

        /// <summary>An outer part (surface, external or straddling: guns, launchers, sensors, panels, engines), which may take a free angle.</summary>
        static bool IsOuter(ShipDesign design, ModDataStore? data, SlotPlacement slot)
        {
            var component = ComponentOf(design, slot);
            if (component == null)
                return false;
            return LayoutRules.ClassifyKind(ShipDesignLayout.SlotInput(slot.SlotId, component, data)) != LayoutMountKind.Internal;
        }

        /// <summary>Job solar-mounts-layout-1219: a solar panel, which may stand on the hull's spine (<see cref="LayoutRules.CanMountOnSpine"/>).</summary>
        static bool CanMountOnSpine(ShipDesign design, ModDataStore? data, SlotPlacement slot)
        {
            var component = ComponentOf(design, slot);
            if (component == null)
                return false;
            var input = ShipDesignLayout.SlotInput(slot.SlotId, component, data);
            return LayoutRules.CanMountOnSpine(input) && LayoutRules.SpineByDefault(input);
        }

        /// <summary>Job dorsal-ventral-sensors-1219: a sensor or scanner outside the armour, which the player may mount dorsal or ventral.</summary>
        static bool CanMountScannerOnSpine(ShipDesign design, ModDataStore? data, SlotPlacement slot)
        {
            var component = ComponentOf(design, slot);
            if (component == null)
                return false;
            var input = ShipDesignLayout.SlotInput(slot.SlotId, component, data);
            return LayoutRules.CanMountOnSpine(input) && !LayoutRules.SpineByDefault(input);
        }

        // Item 47 R3: a Command Room may sit on top of the hull but not under it.
        static bool CanMountVentral(ShipDesign design, ModDataStore? data, SlotPlacement slot)
        {
            var component = ComponentOf(design, slot);
            return component != null && LayoutRules.CanMountVentral(ShipDesignLayout.SlotInput(slot.SlotId, component, data));
        }

        /// <summary>Job dorsal-ventral-sensors-1219: a scanner's mount as the mount button names it.</summary>
        static string ScannerMountName(SpineMount mount) => mount switch
        {
            SpineMount.Dorsal => "Dorsal",
            SpineMount.Ventral => "Ventral",
            _ => "Face",
        };

        static readonly Vector4 PinColour = new(1f, 0.85f, 0.3f, 1f);

        /// <summary>
        /// The layout check: errors and warnings. Each error has Fix, which moves its part (an outer one) to the nearest valid spot and
        /// selects it, and Fix all does that for every error (designer overhaul point 6). True when a fix moved a part.
        /// </summary>
        bool CheckPanel(ShipDesign design, ModDataStore? data)
        {
            DisplayHelpers.Header("Layout Check", "Hard errors (red) make the layout unusable; warnings (yellow) say it goes against the style.\n" +
                                                  "Fix moves the part to the nearest spot where it has no error (along the armour, on a face it may use, " +
                                                  "turned up to 45° if need be); the other parts stay put. Fix all does every error.");
            if (_check == null)
                return false;
            // ADA-341: parts in a shuttle docking zone (a warning: the shuttles still fly, through the part).
            foreach (var slotId in _bayBlocking)
            {
                if (ImGui.SmallButton("Select##bay-zone-" + slotId))
                    _selectedSlotId = slotId;
                ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.OkColor);
                ImGui.TextWrapped("Warning: " + (_names.TryGetValue(slotId, out var name) ? name : slotId)
                    + " is in a shuttle docking zone (a shuttlebay's doors, or where shuttles dock at a cargo hold or fuel tank). Move it fore, aft or clear of the zone.");
                ImGui.PopStyleColor();
            }
            if (_checkLines.Count == 0)
            {
                if (_bayBlocking.Count > 0)
                    return false;
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.GoodColor);
                ImGui.TextWrapped("No layout problems.");
                ImGui.PopStyleColor();
                return false;
            }
            bool edited = false;
            if (_check.Errors.Count > 0)
            {
                if (ImGui.SmallButton("Fix all##layout-check"))
                {
                    int moved = ShipDesignLayout.FixAll(design, data);
                    SetStatus(moved == 0 ? "Fix all: no part with an error has a valid spot near it."
                        : $"Fix all: moved {moved} part(s) to the nearest valid spot.", moved > 0);
                    edited = moved > 0;
                }
                DesignerUiHooks.Item("fix-all");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Move every part with an error (and its mirror twin) to the nearest spot where it has none. The other parts stay put.");
                ImGui.SameLine();
            }
            ImGui.Text($"{_check.Errors.Count} error(s), {_check.Warnings.Count} warning(s)");
            for (int i = 0; i < _checkLines.Count && !edited; i++)
            {
                if (i < _check.Errors.Count)
                {
                    string slotId = _check.Errors[i].SlotId;
                    if (ImGui.SmallButton($"Fix##fix-{i}"))
                    {
                        bool moved = ShipDesignLayout.FixSlot(design, slotId, data);
                        _selectedSlotId = slotId;
                        SetStatus(moved ? "Fixed: moved to the nearest spot where it has no error." : "No valid spot near it: move it by hand, or change the rules.", moved);
                        edited = moved;
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Move this part (and its mirror twin) to the nearest spot where it has no error.");
                    ImGui.SameLine();
                }
                ImGui.PushStyleColor(ImGuiCol.Text, _checkLines[i].StartsWith("Error", StringComparison.Ordinal) ? Styles.BadColor : Styles.OkColor);
                ImGui.TextWrapped(_checkLines[i]);
                ImGui.PopStyleColor();
            }
            return edited;
        }

        string NameOf(SlotPlacement slot) => _names.TryGetValue(slot.SlotId, out var name) ? name : slot.SlotId;

        ComponentShapeSpec ShapeOf(ShipDesign design, ModDataStore? data, SlotPlacement slot, ComponentDesign component)
        {
            if (!ReferenceEquals(design, _shapesDesign))
            {
                _shapes.Clear();
                _shapesDesign = design;
            }
            if (!_shapes.TryGetValue(slot.ComponentDesignId, out var spec))
                _shapes[slot.ComponentDesignId] = spec = ShipDesignLayout.ShapeOf(component, data);
            return spec;
        }

        static ComponentDesign? ComponentOf(ShipDesign design, SlotPlacement slot)
            => design.Components.Select(c => c.design).FirstOrDefault(d => d.UniqueID == slot.ComponentDesignId);

        bool Canvas(ShipDesign design, ModDataStore? data, ShipLayout layout, Vector2 size)
        {
            bool edited = false;
            var draw = ImGui.GetWindowDrawList();
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##ship-layout-canvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
            bool hovered = ImGui.IsItemHovered();
            bool activated = ImGui.IsItemActivated();

            // Hold the view still while dragging, so the slot does not run away as the plan's bounds grow.
            var fit = ShipLayoutView.Fit(ShipLayoutView.PlanBounds(layout), origin, size, CanvasMargin);
            var mouse = ImGui.GetMousePos();
            var frameIo = ImGui.GetIO();
            // The wheel zooms about the cursor; a slot being dragged holds the view still.
            if (hovered && _dragSlotId == null && frameIo.MouseWheel != 0f)
                _view = _view.ZoomAt(mouse, origin, size, PlanViewport.WheelFactor(frameIo.MouseWheel));
            var t = _dragSlotId != null ? _dragTransform : _view.Apply(fit, origin, size);
            AutotestTransform = t;
            var plan = t.ToPlan(mouse);
            // A spine panel's strip is drawn over the hull at least a few pixels wide: it is picked there first.
            var hit = hovered ? ShipLayoutView.SpineSlotAt(layout, t, mouse) ?? ShipLayoutView.SlotAt(layout, plan) : null;
            // Dragging empty space or the middle button pans.
            if (_dragSlotId == null)
            {
                if (hovered && (ImGui.IsMouseClicked(ImGuiMouseButton.Middle)
                                || (activated && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && hit == null)))
                    _panning = true;
                if (_panning)
                {
                    if (ImGui.IsMouseDown(ImGuiMouseButton.Middle) || ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    {
                        _view = _view.Panned(frameIo.MouseDelta);
                        t = _view.Apply(fit, origin, size);
                        plan = t.ToPlan(mouse);
                    }
                    else
                    {
                        _panning = false;
                    }
                }
            }

            // ---- input ----
            var io = ImGui.GetIO();
            // A click on a pinned part's pin glyph unpins it (designer overhaul point 2: pins show, and go with one click).
            if (activated && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && hit is { Pinned: true }
                && Vector2.Distance(mouse, PinGlyphAt(t, hit)) <= PinGlyphRadius(t, hit) + 3f)
            {
                design.UnpinSlot(hit.SlotId);
                design.RefreshLayout(data);
                layout = design.Layout!;
                SetStatus("Unpinned " + NameOf(hit) + ": Auto-Layout may move it now.", true);
                _selectedSlotId = hit.SlotId;
                edited = true;
                activated = false;
                hit = layout.Find(hit.SlotId);
            }
            if (activated && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && _selectedSlotId != hit?.SlotId)
            {
                _selectedSlotId = hit?.SlotId;
                _status = null;
            }
            if (activated && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && hit != null)
            {
                _dragSlotId = hit.SlotId;
                _dragOffset = new Vec2(hit.RectM.Centre.X - plan.X, hit.RectM.Centre.Y - plan.Y);
                _dragTransform = t;
                _dragMoved = false;
                _dragTwinId = ShipDesignLayout.MirrorTwinOf(layout, hit.SlotId);
                _dragTwinStart = _dragTwinId != null ? layout.Find(_dragTwinId) : null;
                _dragStartLayout = layout;
                _dragFree = io.KeyShift;
            }
            if (_dragSlotId != null)
            {
                var dragged = layout.Find(_dragSlotId);
                bool free = io.KeyShift;
                if (dragged == null)
                {
                    _dragSlotId = null;
                }
                else if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                {
                    // A click only selects: nothing moves until the mouse has moved past ImGui's drag threshold. (The grid snap
                    // below would otherwise move a part whose centre is off the grid on the press itself, and the release would
                    // then lay the ship out again round it.)
                    bool dragging = _dragMoved || ImGui.IsMouseDragging(ImGuiMouseButton.Left);
                    double x = ShipLayoutView.Snap(plan.X + _dragOffset.X);
                    double y = ShipLayoutView.Snap(plan.Y + _dragOffset.Y);
                    if (dragging && (x != dragged.RectM.Centre.X || y != dragged.RectM.Centre.Y || free != _dragFree))
                    {
                        // The twin follows at the mirror image; with Shift held it goes back to where it was and stays.
                        if (free)
                            RestoreDragTwin(design);
                        ShipDesignLayout.MoveSlot(design, dragged.SlotId, free ? null : _dragTwinId, x, y);
                        // The armour follows the slot while it is dragged; the rest are laid out on release.
                        design.Layout = ShipDesignLayout.Recontour(design, design.Layout!, data);
                        layout = design.Layout!;
                        _dragFree = free;
                        _dragMoved = true;
                        edited = true;
                    }
                }
                else
                {
                    // Released: the rest flow around the slot (and its twin) where it was dropped, and it snaps against its
                    // neighbour, or onto the armour, unless Shift is held.
                    if (_dragMoved)
                    {
                        if (free)
                            RestoreDragTwin(design);
                        // A part dropped where it has an error goes on to the nearest valid spot (designer overhaul Q6), and says so.
                        ShipDesignLayout.DropSlot(design, dragged.SlotId, data, !free, free ? null : _dragTwinId, out string? dropMessage, _dragStartLayout);
                        if (ShipDesignLayout.ReorderRowByPlan(design, dragged.SlotId, data))
                            dropMessage = (dropMessage != null ? dropMessage + " " : "") + "Its row moved in the list to match the plan.";
                        if (dropMessage != null)
                        {
                            _selectedSlotId = dragged.SlotId;
                            SetStatus(dropMessage, true);
                        }
                        layout = design.Layout!;
                    }
                    _dragSlotId = null;
                    _dragTwinId = null;
                    _dragTwinStart = null;
                    _dragStartLayout = null;
                }
            }

            // Arrow keys nudge the selected slot, its twin mirrored (Shift: alone; Ctrl: the fine step).
            if (_selectedSlotId != null && design.Layout!.Find(_selectedSlotId) == null)
                _selectedSlotId = null;
            if (_selectedSlotId != null && _dragSlotId == null && !io.WantTextInput
                && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
            {
                var nudge = ShipLayoutView.NudgeDelta(ImGui.IsKeyPressed(ImGuiKey.LeftArrow), ImGui.IsKeyPressed(ImGuiKey.RightArrow),
                    ImGui.IsKeyPressed(ImGuiKey.UpArrow), ImGui.IsKeyPressed(ImGuiKey.DownArrow), io.KeyCtrl);
                if (nudge.X != 0 || nudge.Y != 0)
                {
                    ShipDesignLayout.NudgeSlot(design, _selectedSlotId, nudge.X, nudge.Y, data, mirror: !io.KeyShift);
                    ShipDesignLayout.ReorderRowByPlan(design, _selectedSlotId, data);
                    layout = design.Layout!;
                    edited = true;
                }
            }
            if (hovered && hit != null && _dragSlotId == null && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                _menuSlotId = hit.SlotId;
                ImGui.OpenPopup("##ship-layout-slot-menu");
            }
            edited |= SlotMenu(design, data);
            layout = design.Layout!;

            // ---- drawing ----
            draw.PushClipRect(origin, origin + size, true);
            draw.AddRectFilled(origin, origin + size, ImGui.GetColorU32(new Vector4(0.06f, 0.07f, 0.09f, 1f)));

            // Centreline.
            var bounds = ShipLayoutView.PlanBounds(layout);
            draw.AddLine(t.ToScreen(bounds.MinX - 1000, 0), t.ToScreen(bounds.MaxX + 1000, 0), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.08f)), 1f);

            // Job bay-doors-1218: the armour (and the spaced-armour skin) is cut over each bay door that opens through it.
            var doors = DoorsOf(design, data, layout);
            if (layout.SpacedArmorOutlineM != null)
                Outline(draw, t, layout.SpacedArmorOutlineM, ImGui.GetColorU32(new Vector4(0.55f, 0.60f, 0.70f, 0.55f)), 1f, 0, doors);
            Outline(draw, t, layout.ArmorOutlineM, ImGui.GetColorU32(new Vector4(0.80f, 0.84f, 0.90f, 1f)), 2f,
                ImGui.GetColorU32(new Vector4(0.30f, 0.34f, 0.40f, 0.25f)), doors);
            DoorMarks(draw, t, doors);

            NoseMarker(draw, t, layout.ArmorOutlineM.Bounds, layout.SpacedArmorOutlineM?.Bounds);

            string? hoverId = _dragSlotId ?? hit?.SlotId;
            string? twinId = _dragSlotId != null && !_dragFree ? _dragTwinId : null;
            foreach (var slot in layout.Slots.Where(s => !s.OnSpine).OrderByDescending(s => s.RectM.Area).ThenBy(s => s.SlotId, StringComparer.Ordinal))
            {
                var component = ComponentOf(design, slot);
                // Coloured by its damage role, as the 3D view colours it (designer-fixes-1218 item 2).
                var group = component != null ? ShipLayoutView.GroupOf(DamageRoles.Of(component)) : LayoutColourGroup.Other;
                var colour = ShipLayoutView.ColourOf(group);
                var (a, b) = t.ToScreen(slot.RectM);
                if (b.X < origin.X || a.X > origin.X + size.X || b.Y < origin.Y || a.Y > origin.Y + size.Y)
                    continue;
                if (b.X - a.X < 2f) b.X = a.X + 2f;
                if (b.Y - a.Y < 2f) b.Y = a.Y + 2f;
                bool isHover = slot.SlotId == hoverId || slot.SlotId == twinId || ListHover.Contains(slot.SlotId);
                bool isSelected = slot.SlotId == _selectedSlotId;
                float minSide = Math.Min(b.X - a.X, b.Y - a.Y);
                var spec = component != null ? ShapeOf(design, data, slot, component) : null;
                bool detail = spec != null && ShipLayoutShapes.ShowDetail(minSide) && slot.TiltDeg == 0;
                if (slot.TiltDeg != 0)
                {
                    // A part at a free angle: its own box turned by the tilt about its centre (its zones are not drawn turned).
                    var corners = TiltedCorners(t, slot);
                    draw.AddQuadFilled(corners[0], corners[1], corners[2], corners[3], ImGui.GetColorU32(colour with { W = isHover ? 0.95f : 0.75f }));
                    draw.AddRect(a, b, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.15f)));
                }
                else if (detail)
                {
                    // The envelope faintly behind, then each zone of the shape (a later zone covers an earlier one), then the hardpoints.
                    draw.AddRectFilled(a, b, ImGui.GetColorU32(colour with { W = isHover ? 0.40f : 0.22f }));
                    bool zoneNames = isHover || isSelected || minSide >= 90f;
                    foreach (var piece in ShipLayoutShapes.Project(slot, spec!))
                    {
                        DrawZone(draw, t, piece, ShipLayoutShapes.ZoneColour(piece.Zone, colour), isHover ? 0.95f : 0.80f);
                        if (zoneNames)
                            ZoneName(draw, t, piece);
                    }
                    if (minSide >= 24f)
                    {
                        foreach (var hardpoint in ShipLayoutShapes.Hardpoints(slot, spec!))
                            Hardpoint(draw, t.ToScreen(hardpoint.Point));
                    }
                }
                else
                {
                    draw.AddRectFilled(a, b, ImGui.GetColorU32(colour with { W = isHover ? 0.95f : 0.70f }));
                }
                uint border = _errorSlots.Contains(slot.SlotId) ? ImGui.GetColorU32(Styles.BadColor)
                    : isSelected ? ImGui.GetColorU32(new Vector4(1f, 0.85f, 0.3f, 1f))
                    : isHover ? ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f))
                    : ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.6f));
                float edgeWidth = isHover || isSelected || _errorSlots.Contains(slot.SlotId) ? 2f : 1f;
                if (slot.TiltDeg != 0)
                {
                    var corners = TiltedCorners(t, slot);
                    draw.AddPolyline(ref corners[0], 4, border, ImDrawFlags.Closed, edgeWidth);
                }
                else
                {
                    draw.AddRect(a, b, border, 0f, ImDrawFlags.None, edgeWidth);
                }
                if (slot.Pinned)
                {
                    // A drawing pin: a yellow head with a dark rim and a short needle; click it to unpin.
                    var head = PinGlyphAt(t, slot);
                    float r = PinGlyphRadius(t, slot);
                    draw.AddLine(head, head + new Vector2(r * 0.9f, r * 1.6f), ImGui.GetColorU32(new Vector4(0.1f, 0.1f, 0.1f, 0.95f)), 1.5f);
                    draw.AddCircleFilled(head, r, ImGui.GetColorU32(PinColour));
                    draw.AddCircle(head, r, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.9f)), 0, 1.2f);
                    draw.AddCircleFilled(head - new Vector2(r * 0.3f, r * 0.3f), r * 0.3f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.8f)));
                }
                string label = NameOf(slot);
                var textSize = ImGui.CalcTextSize(label);
                if (textSize.X + 6f < b.X - a.X && textSize.Y + 4f < b.Y - a.Y)
                {
                    if (detail)
                    {
                        // Top left, in white with a shadow, clear of the zones' own names.
                        var at = a + new Vector2(slot.Pinned ? 16f : 3f, 2f);
                        draw.AddText(at + new Vector2(1f, 1f), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.9f)), label);
                        draw.AddText(at, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.95f)), label);
                    }
                    else
                    {
                        draw.AddText((a + b) / 2 - textSize / 2, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.9f)), label);
                    }
                }
            }

            // Job solar-mounts-layout-1219: spine panels over the rest, each a strip along the centreline (ShipLayoutView.SpineStrip):
            // a dorsal one solid just above it with a D badge, a ventral one dashed just below it with a V badge.
            foreach (var slot in layout.Slots.Where(s => s.OnSpine))
            {
                var (a, b) = ShipLayoutView.SpineStrip(t, slot);
                bool dorsal = slot.Spine == SpineMount.Dorsal;
                var mountColour = dorsal ? DorsalColour : VentralColour;
                var component = ComponentOf(design, slot);
                var colour = ShipLayoutView.ColourOf(component != null ? ShipLayoutView.GroupOf(DamageRoles.Of(component)) : LayoutColourGroup.Other);
                bool isHover = slot.SlotId == hoverId || slot.SlotId == twinId || ListHover.Contains(slot.SlotId);
                bool isSelected = slot.SlotId == _selectedSlotId;
                bool error = _errorSlots.Contains(slot.SlotId);
                draw.AddRectFilled(a, b, ImGui.GetColorU32(colour with { W = dorsal ? (isHover ? 0.95f : 0.80f) : (isHover ? 0.70f : 0.45f) }));
                uint edge = error ? ImGui.GetColorU32(Styles.BadColor)
                    : isSelected ? ImGui.GetColorU32(new Vector4(1f, 0.85f, 0.3f, 1f))
                    : ImGui.GetColorU32(mountColour with { W = isHover ? 1f : 0.9f });
                float edgeWidth = isHover || isSelected || error ? 2f : 1.5f;
                if (dorsal)
                    draw.AddRect(a, b, edge, 0f, ImDrawFlags.None, edgeWidth);
                else
                    DashedRect(draw, a, b, edge, edgeWidth, 4f, 3f);
                // The badge at the strip's fore end (left on screen), outside it: above a dorsal strip, below a ventral one.
                float r = Math.Max(6f, ImGui.GetTextLineHeight() * 0.55f);
                var badge = new Vector2(a.X + r + 1f, dorsal ? a.Y - r - 2f : b.Y + r + 2f);
                MountBadge(draw, badge, r, dorsal ? "D" : "V", mountColour);
                string label = NameOf(slot) + (slot.RadialDeg is double deg ? FormattableString.Invariant($" (ring {deg:0}°)") : dorsal ? " (dorsal)" : " (ventral)");
                var textSize = ImGui.CalcTextSize(label);
                if (textSize.X + 2 * r + 8f < b.X - a.X)
                {
                    var at = new Vector2(a.X + 2 * r + 6f, dorsal ? a.Y - textSize.Y - 1f : b.Y + 1f);
                    draw.AddText(at + new Vector2(1f, 1f), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.9f)), label);
                    draw.AddText(at, ImGui.GetColorU32(mountColour), label);
                }
                if (slot.Pinned)
                {
                    var head = new Vector2(b.X - r - 1f, badge.Y);
                    draw.AddCircleFilled(head, r * 0.8f, ImGui.GetColorU32(PinColour));
                    draw.AddCircle(head, r * 0.8f, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.9f)), 0, 1.2f);
                }
            }

            // The structural supports over the parts, each drawn as a truss as in the 3D view (designer-fixes-1218 item 1): its two
            // chords along both sides of the gap it spans (two of its four struts seen from above; across the ship for a radial one),
            // at least 2 px wide so a strut of a few centimetres shows, with a rung and a diagonal brace across each bay.
            uint supportColour = ImGui.GetColorU32(SupportColour);
            uint braceColour = ImGui.GetColorU32(SupportColour with { W = 0.75f });
            foreach (var support in _supports)
            {
                float strutPx = Math.Max(2f, (float)(Math.Min(support.StrutDiameterM, (support.Radial ? support.PlanRect.Length : support.PlanRect.Width) / 2) * t.Scale));
                foreach (var line in ShipLayoutShapes.Truss(support))
                {
                    bool chord = line.Member == TrussMember.Chord;
                    draw.AddLine(t.ToScreen(line.A), t.ToScreen(line.B), chord ? supportColour : braceColour, chord ? strutPx : Math.Max(1f, strutPx * 0.6f));
                }
            }

            // Ship designer 1224: the exhaust or firing cone of the part under the mouse, the selected one, and those of the hovered list
            // row (and the dragged part's twin): a faint tint when clear, red when a part or the hull stands in it.
            foreach (var cone in _cones)
            {
                if (cone.SlotId != hoverId && cone.SlotId != twinId && cone.SlotId != _selectedSlotId && !ListHover.Contains(cone.SlotId))
                    continue;
                var colour = cone.Blocked ? Styles.BadColor : cone.Category == CoreCategory.Engines ? ExhaustConeColour : FiringConeColour;
                var points = cone.RegionM.Vertices.Select(t.ToScreen).ToArray();
                draw.AddConvexPolyFilled(ref points[0], points.Length, ImGui.GetColorU32(colour with { W = cone.Blocked ? 0.22f : 0.10f }));
                draw.AddPolyline(ref points[0], points.Length, ImGui.GetColorU32(colour with { W = cone.Blocked ? 0.9f : 0.45f }), ImDrawFlags.Closed, 1.5f);
                string label = (cone.Category switch { CoreCategory.Engines => "exhaust", CoreCategory.Weapons => "field of fire", _ => "field of view" })
                               + (cone.Blocked ? " blocked" : "");
                var middle = points.Aggregate(Vector2.Zero, (sum, p) => sum + p) / points.Length;
                draw.AddText(middle - ImGui.CalcTextSize(label) / 2, ImGui.GetColorU32(colour with { W = 0.9f }), label);
            }

            // ADA-341: the shuttle docking zones, see-through with a dashed edge, and the parts standing in them outlined in amber.
            if (_showBayZones)
            {
                uint zoneFill = ImGui.GetColorU32(BayZoneColour with { W = 0.12f });
                uint zoneEdge = ImGui.GetColorU32(BayZoneColour with { W = 0.85f });
                foreach (var zone in _bayZones)
                {
                    var (za, zb) = t.ToScreen(RectM.FromMinMax(zone.MinX, zone.MinY, zone.MaxX, zone.MaxY));
                    draw.AddRectFilled(za, zb, zoneFill);
                    DashedRect(draw, za, zb, zoneEdge, 1.5f);
                    // Ship designer 1222b: a hold's or tank's zone says what docks there.
                    string label = zone.Source switch { ClearanceSource.Cargo => "cargo dock", ClearanceSource.Fuel => "fuel dock", _ => "shuttles" };
                    var caption = ImGui.CalcTextSize(label);
                    if (caption.X + 6f < zb.X - za.X && caption.Y + 4f < zb.Y - za.Y)
                        draw.AddText((za + zb) / 2 - caption / 2, zoneEdge, label);
                }
                uint blockEdge = ImGui.GetColorU32(new Vector4(1f, 0.6f, 0.15f, 1f));
                foreach (var slotId in _bayBlocking)
                {
                    var slot = layout.Find(slotId);
                    if (slot == null)
                        continue;
                    var (ba, bb) = slot.OnSpine ? ShipLayoutView.SpineStrip(t, slot) : t.ToScreen(slot.RectM);
                    draw.AddRect(ba - new Vector2(2f, 2f), bb + new Vector2(2f, 2f), blockEdge, 0f, ImDrawFlags.None, 2f);
                }
            }

            ScaleBar(draw, t, origin, size);
            draw.AddText(origin + new Vector2(8f, 4f), ImGui.GetColorU32(Styles.DescriptiveColor), "STARBOARD -Y");
            draw.AddText(origin + new Vector2(8f, size.Y - 2 * ImGui.GetTextLineHeight() - 14f), ImGui.GetColorU32(Styles.DescriptiveColor), "PORT +Y");
            Legend(draw, origin, size, layout.Slots.Any(s => s.OnSpine));
            draw.PopClipRect();

            if (hit != null && _dragSlotId == null && !_panning && !ImGui.IsPopupOpen("##ship-layout-slot-menu"))
                SlotTooltip(design, data, hit, plan);
            return edited;
        }

        /// <summary>Slots the Current Design list's hovered row names this frame: outlined on the plan (set by the window).</summary>
        public HashSet<string> ListHover { get; } = new(StringComparer.Ordinal);

        /// <summary>The part selected on the plan (designer overhaul point 2: the list selects it too, and shows its row).</summary>
        public string? SelectedSlotId
        {
            get => _selectedSlotId;
            set
            {
                if (_selectedSlotId != value)
                    _status = null;
                _selectedSlotId = value;
            }
        }

        /// <summary>Ship designer 1224: the clear cones of the outer parts (<see cref="ShipLayoutShapes.Cones"/>), worked out with the layout check.</summary>
        List<ClearCone> _cones = new();

        static readonly Vector4 ExhaustConeColour = new(1f, 0.65f, 0.25f, 1f);

        static readonly Vector4 FiringConeColour = new(0.75f, 0.85f, 1f, 1f);

        /// <summary>ADA-341: the colour of the shuttle docking zones on the plan.</summary>
        static readonly Vector4 BayZoneColour = new(0.3f, 0.85f, 1f, 1f);

        static float PinGlyphRadius(PlanTransform t, SlotPlacement slot)
        {
            var (a, b) = t.ToScreen(slot.RectM);
            return Math.Clamp(Math.Min(b.X - a.X, b.Y - a.Y) * 0.2f, 3.5f, 6f);
        }

        static Vector2 PinGlyphAt(PlanTransform t, SlotPlacement slot)
        {
            var (a, _) = t.ToScreen(slot.RectM);
            float r = PinGlyphRadius(t, slot);
            return new Vector2(a.X + r + 2f, a.Y + r + 2f);
        }

        /// <summary>The screen corners of a part at a free angle: its own box (the quarter-turned footprint) turned by its tilt about its centre.</summary>
        static Vector2[] TiltedCorners(PlanTransform t, SlotPlacement slot)
        {
            var c = slot.RectM.Centre;
            double hl = slot.RectM.Length / 2, hw = slot.RectM.Width / 2;
            double rad = slot.TiltDeg * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
            var corners = new Vector2[4];
            var local = new[] { (hl, hw), (-hl, hw), (-hl, -hw), (hl, -hw) };
            for (int k = 0; k < 4; k++)
            {
                var (u, v) = local[k];
                corners[k] = t.ToScreen(c.X + u * cos - v * sin, c.Y + u * sin + v * cos);
            }
            return corners;
        }

        /// <summary>Puts the dragged slot's twin back where it was when the drag began (Shift: the slot moves alone).</summary>
        void RestoreDragTwin(ShipDesign design)
        {
            if (_dragTwinId == null || _dragTwinStart == null || design.Layout == null)
                return;
            design.Layout = design.Layout with
            {
                Slots = design.Layout.Slots.Select(s => s.SlotId == _dragTwinId ? _dragTwinStart : s).ToList(),
            };
        }

        bool SlotMenu(ShipDesign design, ModDataStore? data)
        {
            bool edited = false;
            if (!ImGui.BeginPopup("##ship-layout-slot-menu"))
                return false;
            var slot = _menuSlotId != null ? design.Layout?.Find(_menuSlotId) : null;
            if (slot == null)
            {
                ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
                return false;
            }
            ImGui.TextDisabled(NameOf(slot));
            ImGui.Separator();
            var c = slot.RectM.Centre;
            if (!slot.Pinned && ImGui.MenuItem("Pin here"))
            {
                design.PinSlot(slot.SlotId, c.X, c.Y, slot.RotationDeg);
                edited = true;
            }
            DesignerUiHooks.Item("menu-pin");
            if (slot.Pinned && ImGui.MenuItem("Unpin"))
            {
                design.UnpinSlot(slot.SlotId);
                design.RefreshLayout(data);
                edited = true;
            }
            bool outer = IsOuter(design, data, slot);
            bool mirror = !ImGui.GetIO().KeyShift;
            if (ShipDesignLayout.IsSideBySide(design, slot.SlotId, data) is { } abreast && ImGui.MenuItem(abreast ? "Arrange deck-stacked" : "Arrange side by side"))
            {
                bool done = ShipDesignLayout.SetSideBySide(design, slot.SlotId, !abreast, data, out string arranged);
                SetStatus(arranged, done);
                edited |= done;
            }
            if (ImGui.MenuItem("Turn left 90°"))
            {
                ShipDesignLayout.TurnSlot(design, slot.SlotId, (outer ? slot.AngleDeg : slot.RotationDeg) + 90, data, mirror);
                edited = true;
            }
            DesignerUiHooks.Item("menu-rotate0");
            if (ImGui.MenuItem("Turn right 90°"))
            {
                ShipDesignLayout.TurnSlot(design, slot.SlotId, (outer ? slot.AngleDeg : slot.RotationDeg) - 90, data, mirror);
                edited = true;
            }
            DesignerUiHooks.Item("menu-rotate90");
            if (CanMountOnSpine(design, data, slot) && ImGui.MenuItem(slot.SpineMounted ? "Mount on the side (ring from port)" : "Mount dorsal/ventral (ring from straight up)"))
            {
                ShipDesignLayout.MountOnSpine(design, slot.SlotId, !slot.SpineMounted, data, mirror);
                edited = true;
            }
            if (CanMountScannerOnSpine(design, data, slot))
            {
                bool ventral = CanMountVentral(design, data, slot);
                foreach (var mount in new[] { SpineMount.None, SpineMount.Dorsal, SpineMount.Ventral }.Where(m => m != slot.Spine && (ventral || m != SpineMount.Ventral)))
                {
                    string label = mount switch
                    {
                        SpineMount.Dorsal => "Mount dorsal (on top of the hull, looking up)",
                        SpineMount.Ventral => "Mount ventral (under the hull, looking down)",
                        _ => "Mount on its usual face",
                    };
                    if (ImGui.MenuItem(label))
                    {
                        ShipDesignLayout.SetSpineMount(design, slot.SlotId, mount, data, mirror);
                        edited = true;
                    }
                }
            }
            DesignerUiHooks.Item("menu-spine");
            ImGui.EndPopup();
            return edited;
        }

        void SlotTooltip(ShipDesign design, ModDataStore? data, SlotPlacement slot, Vec2 plan)
        {
            var component = ComponentOf(design, slot);
            var category = component != null ? ShipDesignLayout.CategoryOf(component) : CoreCategory.Other;
            ImGui.BeginTooltip();
            ImGui.Text(NameOf(slot));
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.Text($"Category: {ShipLayoutView.LabelOf(ShipLayoutView.GroupOf(category))} ({category})");
            ImGui.Text(FormattableString.Invariant($"Size: {slot.RectM.Length:0.##} m x {slot.RectM.Width:0.##} m, turned {Normalised(slot.AngleDeg):0.#}°"));
            ImGui.Text($"Centre: {slot.RectM.Centre.X:0.##} m fore, {slot.RectM.Centre.Y:0.##} m port");
            ImGui.Text($"Against the armour: {slot.Side}");
            if (slot.OnSpine)
            {
                bool dorsal = slot.Spine == SpineMount.Dorsal;
                double root = Math.Abs(slot.ZM) - slot.HeightM / 2;
                bool fin = component == null || SpineMounts.IsFin(category);
                string how = fin ? (dorsal ? "dorsal, upright above" : "ventral, upright below") : (dorsal ? "dorsal, looking up from on top of" : "ventral, looking down from under");
                if (slot.RadialDeg is double deg)
                    ImGui.Text(FormattableString.Invariant(
                        $"Mount: in a ring{(slot.SideRing ? " (side)" : "")}, pointing out {deg:0}° round from port toward dorsal, {slot.SpanM:0.##} m span"));
                else
                    ImGui.Text(FormattableString.Invariant(
                        $"Mount: {how} the hull{(slot.SideRing ? " (side ring)" : "")}, {slot.HeightM:0.##} m tall, its root {root:0.##} m {(dorsal ? "above" : "below")} the centre plane"));
            }
            ImGui.Text(slot.Pinned ? "Pinned: stays put on Auto-Layout (click the pin to unpin)" : "Not pinned: Auto-Layout may move it");
            if (component != null)
            {
                var spec = ShapeOf(design, data, slot, component);
                ImGui.Text($"Shape: {spec.Zones.Count} zone(s), {spec.Hardpoints.Count} hardpoint(s)");
                var piece = ShipLayoutShapes.ZoneAt(ShipLayoutShapes.Project(slot, spec), plan);
                if (piece != null)
                {
                    var zone = piece.Zone;
                    ImGui.Text($"Zone under the cursor: {(zone.Id.Length > 0 ? zone.Id : "(unnamed)")} ({zone.Op}, {zone.Bond})");
                    if (zone.Contents != null)
                        ImGui.Text($"Holds: {zone.Contents}");
                    ImGui.Text($"{piece.Bounds.Length:0.##} m x {piece.Bounds.Width:0.##} m");
                }
            }
            ImGui.PopStyleColor();
            ImGui.EndTooltip();
        }

        /// <summary>One zone of a component's shape: a block, a wall round a hollow, an ellipse or a nozzle bell.</summary>
        static void DrawZone(ImDrawListPtr draw, PlanTransform t, ZonePiece piece, Vector4 rgb, float alpha)
        {
            var (min, max) = t.ToScreen(piece.Bounds);
            uint fill = ImGui.GetColorU32(rgb with { W = alpha });
            uint edge = ImGui.GetColorU32(new Vector4(rgb.X * 0.45f, rgb.Y * 0.45f, rgb.Z * 0.45f, 0.9f));
            if (piece.OutlineM is { } outline)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int i = 0; i + 1 < outline.Length; i += 2)
                        draw.PathLineTo(t.ToScreen(outline[i], outline[i + 1]));
                    if (pass == 0)
                        draw.PathFillConcave(fill);
                    else
                        draw.PathStroke(edge, ImDrawFlags.Closed, 1f);
                }
                return;
            }
            switch (piece.Zone.Op)
            {
                case ZoneOp.Disc:
                {
                    var centre = (min + max) / 2;
                    var radius = (max - min) / 2;
                    int segments = (int)Math.Clamp(Math.Max(radius.X, radius.Y) * 1.2f, 12f, 96f);
                    for (int pass = 0; pass < 2; pass++)
                    {
                        for (int i = 0; i < segments; i++)
                        {
                            double angle = i * Math.PI * 2 / segments;
                            draw.PathLineTo(centre + new Vector2(radius.X * (float)Math.Cos(angle), radius.Y * (float)Math.Sin(angle)));
                        }
                        if (pass == 0)
                            draw.PathFillConvex(fill);
                        else
                            draw.PathStroke(edge, ImDrawFlags.Closed, 1f);
                    }
                    break;
                }
                case ZoneOp.Shell:
                {
                    float rim = Math.Min(Math.Max((float)piece.RimM * t.Scale, 1f), Math.Min(max.X - min.X, max.Y - min.Y) / 2);
                    draw.AddRectFilled(min, new Vector2(max.X, min.Y + rim), fill);
                    draw.AddRectFilled(new Vector2(min.X, max.Y - rim), max, fill);
                    draw.AddRectFilled(new Vector2(min.X, min.Y + rim), new Vector2(min.X + rim, max.Y - rim), fill);
                    draw.AddRectFilled(new Vector2(max.X - rim, min.Y + rim), new Vector2(max.X, max.Y - rim), fill);
                    draw.AddRect(min, max, edge);
                    if (rim >= 2f)
                        draw.AddRect(min + new Vector2(rim, rim), max - new Vector2(rim, rim), edge);
                    break;
                }
                default:
                    draw.AddRectFilled(min, max, fill);
                    draw.AddRect(min, max, edge);
                    break;
            }
        }

        /// <summary>The zone's id in the middle of it, when it fits.</summary>
        static void ZoneName(ImDrawListPtr draw, PlanTransform t, ZonePiece piece)
        {
            string text = piece.Zone.Id;
            if (text.Length == 0)
                return;
            var (min, max) = t.ToScreen(piece.Bounds);
            var textSize = ImGui.CalcTextSize(text);
            if (textSize.X + 4f > max.X - min.X || textSize.Y + 2f > max.Y - min.Y)
                return;
            var at = (min + max) / 2 - textSize / 2;
            draw.AddText(at + new Vector2(1f, 1f), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.9f)), text);
            draw.AddText(at, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.95f)), text);
        }

        static void Hardpoint(ImDrawListPtr draw, Vector2 p)
        {
            uint c = ImGui.GetColorU32(new Vector4(0.3f, 0.9f, 1f, 1f));
            draw.AddQuadFilled(p + new Vector2(0, -3.5f), p + new Vector2(3.5f, 0), p + new Vector2(0, 3.5f), p + new Vector2(-3.5f, 0), c);
        }

        static void Outline(ImDrawListPtr draw, PlanTransform t, Polygon2 polygon, uint colour, float thickness, uint fill,
            IReadOnlyList<BayDoorSpan> doors)
        {
            var points = polygon.Vertices.Select(t.ToScreen).ToArray();
            if (points.Length < 3)
                return;
            // The contoured armour is concave, which AddConvexPolyFilled cannot fill.
            if (fill != 0)
                draw.AddConcavePolyFilled(ref points[0], points.Length, fill);
            foreach (var (run, closed) in ShipLayoutView.OutlineStrokes(polygon, doors))
            {
                var line = run.Select(t.ToScreen).ToArray();
                if (line.Length >= 2)
                    draw.AddPolyline(ref line[0], line.Length, colour, closed ? ImDrawFlags.Closed : ImDrawFlags.None, thickness);
            }
        }

        /// <summary>The open bay doors of the layout on the plan (<see cref="BayDoorSpans"/>), worked out again when the layout changes.</summary>
        List<BayDoorSpan> DoorsOf(ShipDesign design, ModDataStore? data, ShipLayout layout)
        {
            if (!ReferenceEquals(layout, _doorsLayout))
            {
                _doors = BayDoorSpans.Of(layout, ShipDesignLayout.SlotInputs(design, data), ShipDesignLayout.StyleFor(design).ArmorClearanceM);
                _doorsLayout = layout;
            }
            return _doors;
        }

        ShipLayout? _doorsLayout;
        List<BayDoorSpan> _doors = new();

        /// <summary>
        /// Each open bay door in the gap the armour leaves for it: an amber line along the door's outer face, and its two leaves at
        /// the ends of the opening, from the door out to where the armour stops.
        /// </summary>
        static void DoorMarks(ImDrawListPtr draw, PlanTransform t, IReadOnlyList<BayDoorSpan> doors)
        {
            uint colour = ImGui.GetColorU32(new Vector4(1f, 0.72f, 0.25f, 1f));
            foreach (var d in doors)
            {
                double y = d.Side * d.DoorY, armour = d.Side * d.ArmourY;
                draw.AddLine(t.ToScreen(d.MinX, y), t.ToScreen(d.MaxX, y), colour, 3f);
                foreach (double x in new[] { d.MinX, d.MaxX })
                    draw.AddLine(t.ToScreen(x, y), t.ToScreen(x, armour), colour, 2f);
            }
        }

        static void NoseMarker(ImDrawListPtr draw, PlanTransform t, RectM armour, RectM? skin)
        {
            // The nose points left on screen.
            double noseX = Math.Max(armour.MaxX, skin?.MaxX ?? armour.MaxX);
            var tip = t.ToScreen(noseX, 0) - new Vector2(22f, 0f);
            uint colour = ImGui.GetColorU32(new Vector4(1f, 0.85f, 0.3f, 1f));
            draw.AddTriangleFilled(tip, tip + new Vector2(12f, 7f), tip + new Vector2(12f, -7f), colour);
            draw.AddText(tip + new Vector2(-4f, 8f), colour, "NOSE +X");
        }

        /// <summary>A 1/2/5 x 10^n metre bar in the canvas's lower left corner. Also drawn by the missile stack view.</summary>
        internal static void ScaleBar(ImDrawListPtr draw, PlanTransform t, Vector2 origin, Vector2 size)
        {
            // The largest of 1, 2, 5 x 10^n metres that fits in a fifth of the canvas.
            double maxM = size.X / 5 / t.Scale;
            if (!(maxM > 0) || double.IsInfinity(maxM))
                return;
            double p = Math.Pow(10, Math.Floor(Math.Log10(maxM)));
            double m = maxM >= 5 * p ? 5 * p : maxM >= 2 * p ? 2 * p : p;
            float px = (float)(m * t.Scale);
            var a = origin + new Vector2(8f, size.Y - 10f);
            uint colour = ImGui.GetColorU32(new Vector4(0.85f, 0.85f, 0.85f, 0.9f));
            draw.AddLine(a, a + new Vector2(px, 0), colour, 2f);
            draw.AddLine(a + new Vector2(0, -4f), a + new Vector2(0, 2f), colour, 1f);
            draw.AddLine(a + new Vector2(px, -4f), a + new Vector2(px, 2f), colour, 1f);
            draw.AddText(a + new Vector2(px + 4f, -8f), colour, $"{m:0.###} m");
        }

        /// <summary>The supports' colour in the plan: the 3D views' Structure colour.</summary>
        static readonly Vector4 SupportColour = new(PartColours.Of("Structure")!.Value, 0.95f);

        /// <summary>Job solar-mounts-layout-1219: the outline, badge and label of a dorsal panel on the plan (solid) and a ventral one (dashed).</summary>
        static readonly Vector4 DorsalColour = new(1f, 0.75f, 0.35f, 1f);

        static readonly Vector4 VentralColour = new(0.45f, 0.85f, 1f, 1f);

        /// <summary>An axis-aligned rectangle outlined in dashes, <paramref name="dash"/> px on, <paramref name="gap"/> px off.</summary>
        static void DashedRect(ImDrawListPtr draw, Vector2 a, Vector2 b, uint colour, float thickness, float dash = 6f, float gap = 4f)
        {
            var corners = new[] { a, new Vector2(b.X, a.Y), b, new Vector2(a.X, b.Y) };
            for (int i = 0; i < 4; i++)
            {
                var p = corners[i];
                var q = corners[(i + 1) % 4];
                float length = Vector2.Distance(p, q);
                if (length < 1e-3f)
                    continue;
                var step = (q - p) / length;
                for (float d = 0; d < length; d += dash + gap)
                    draw.AddLine(p + step * d, p + step * Math.Min(length, d + dash), colour, thickness);
            }
        }

        /// <summary>A small letter (<paramref name="text"/>) in a dark disc of radius <paramref name="r"/> at <paramref name="centre"/>, ringed in <paramref name="colour"/>.</summary>
        static void MountBadge(ImDrawListPtr draw, Vector2 centre, float r, string text, Vector4 colour)
        {
            draw.AddCircleFilled(centre, r, ImGui.GetColorU32(new Vector4(0.05f, 0.08f, 0.12f, 0.95f)));
            draw.AddCircle(centre, r, ImGui.GetColorU32(colour), 0, 1.2f);
            var size = ImGui.CalcTextSize(text);
            draw.AddText(centre - size / 2, ImGui.GetColorU32(colour), text);
        }

        static void Legend(ImDrawListPtr draw, Vector2 origin, Vector2 size, bool spine)
        {
            float lineHeight = ImGui.GetTextLineHeight();
            var groups = Enum.GetValues<LayoutColourGroup>();
            var at = origin + new Vector2(size.X - 112f, 4f);
            if (size.Y < (groups.Length + 1) * (lineHeight + 1f) + 30f || size.X < 320f)
                return;
            foreach (var group in groups)
            {
                draw.AddRectFilled(at + new Vector2(0, 3f), at + new Vector2(9f, lineHeight - 2f), ImGui.GetColorU32(ShipLayoutView.ColourOf(group)));
                draw.AddText(at + new Vector2(13f, 0), ImGui.GetColorU32(Styles.NeutralColor), ShipLayoutView.LabelOf(group));
                at.Y += lineHeight + 1f;
            }
            draw.AddRectFilled(at + new Vector2(0, 3f), at + new Vector2(9f, lineHeight - 2f), ImGui.GetColorU32(SupportColour));
            draw.AddText(at + new Vector2(13f, 0), ImGui.GetColorU32(Styles.NeutralColor), "Supports");
            if (spine)
            {
                at.Y += lineHeight + 1f;
                draw.AddRect(at + new Vector2(0, 3f), at + new Vector2(9f, lineHeight - 2f), ImGui.GetColorU32(DorsalColour), 0f, ImDrawFlags.None, 1f);
                draw.AddText(at + new Vector2(13f, 0), ImGui.GetColorU32(DorsalColour), "Dorsal (D)");
                at.Y += lineHeight + 1f;
                DashedRect(draw, at + new Vector2(0, 3f), at + new Vector2(9f, lineHeight - 2f), ImGui.GetColorU32(VentralColour), 1f, 3f, 2f);
                draw.AddText(at + new Vector2(13f, 0), ImGui.GetColorU32(VentralColour), "Ventral (V)");
            }
        }
    }
}
