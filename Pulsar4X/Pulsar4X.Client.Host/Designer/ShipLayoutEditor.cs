using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Components;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Client
{
    /// <summary>The groups the layout canvas colours slots by.</summary>
    public enum LayoutColourGroup
    {
        Engine,
        Weapon,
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

        public static string LabelOf(LayoutColourGroup group) => group switch
        {
            LayoutColourGroup.Engine => "Engine",
            LayoutColourGroup.Weapon => "Weapon",
            LayoutColourGroup.FuelTank => "Fuel / tank",
            LayoutColourGroup.Sensor => "Sensor",
            LayoutColourGroup.Crew => "Crew / bridge",
            LayoutColourGroup.Power => "Reactor / power",
            LayoutColourGroup.Cargo => "Cargo",
            _ => "Other",
        };

        public static Vector4 ColourOf(LayoutColourGroup group) => group switch
        {
            LayoutColourGroup.Engine => new Vector4(0.95f, 0.50f, 0.15f, 1f),
            LayoutColourGroup.Weapon => new Vector4(0.90f, 0.20f, 0.25f, 1f),
            LayoutColourGroup.FuelTank => new Vector4(0.85f, 0.75f, 0.20f, 1f),
            LayoutColourGroup.Sensor => new Vector4(0.25f, 0.80f, 0.90f, 1f),
            LayoutColourGroup.Crew => new Vector4(0.35f, 0.80f, 0.35f, 1f),
            LayoutColourGroup.Power => new Vector4(0.70f, 0.45f, 0.95f, 1f),
            LayoutColourGroup.Cargo => new Vector4(0.55f, 0.45f, 0.30f, 1f),
            _ => new Vector4(0.60f, 0.62f, 0.68f, 1f),
        };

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
            float padX = (size.X - (float)(w * scale)) / 2;
            float padY = (size.Y - (float)(h * scale)) / 2;
            return new PlanTransform(origin + new Vector2(padX, padY), bounds.MaxX, bounds.MinY, scale);
        }

        static bool Contains(RectM rect, Vec2 p)
            => p.X >= rect.MinX && p.X <= rect.MaxX && p.Y >= rect.MinY && p.Y <= rect.MaxY;

        /// <summary>The slot under <paramref name="point"/>; where slots overlap (a mount on its target) the smallest wins.</summary>
        public static SlotPlacement? SlotAt(ShipLayout layout, Vec2 point)
            => layout.Slots.Where(s => Contains(s.RectM, point)).OrderBy(s => s.RectM.Area).ThenBy(s => s.SlotId, StringComparer.Ordinal).FirstOrDefault();

        public static double Snap(double value) => Math.Round(value / SnapM) * SnapM;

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
    /// (and its twin, mirrored). The contoured armour follows a dragged slot. Edits the working <see cref="ShipDesign"/> in place;
    /// the designer sends the style and pins with the save.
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
        bool _dragFree;
        string? _selectedSlotId;
        string? _menuSlotId;

        // Recomputed when the design's layout object changes.
        ShipLayout? _checkedLayout;
        LayoutValidationResult? _check;
        List<string> _checkLines = new();
        Dictionary<string, string> _names = new();
        HashSet<string> _errorSlots = new();

        /// <summary>Draws the editor in <paramref name="size"/> pixels. True when the layout was edited (the design is unsaved).</summary>
        public bool Display(ShipDesign design, ModDataStore? data, Vector2 size)
        {
            bool edited = false;
            var layout = design.Layout;
            if (layout == null)
            {
                ImGui.TextDisabled("Add components to lay the ship out.");
                return false;
            }

            edited |= Toolbar(design, data);
            layout = design.Layout!;
            Refresh(design, data, layout);

            var style = ImGui.GetStyle();
            float top = ImGui.GetFrameHeightWithSpacing();
            var avail = new Vector2(size.X, Math.Max(40f, size.Y - top));
            float checkWidth = Math.Clamp(avail.X * 0.3f, 160f, 360f);
            var canvasSize = new Vector2(Math.Max(80f, avail.X - checkWidth - style.ItemSpacing.X), avail.Y);

            edited |= Canvas(design, data, layout, canvasSize);
            ImGui.SameLine();
            if (ImGui.BeginChild("##ship-layout-check", new Vector2(checkWidth, avail.Y), ImGuiChildFlags.Borders))
                CheckPanel();
            ImGui.EndChild();
            return edited;
        }

        bool Toolbar(ShipDesign design, ModDataStore? data)
        {
            bool edited = false;
            var choices = ShipDesignLayout.StyleChoices();
            string current = ShipDesignLayout.StyleFor(design.LayoutStyleId).Id;
            int index = Math.Max(0, choices.ToList().FindIndex(c => c.Id == current));
            ImGui.SetNextItemWidth(170f);
            if (ImGui.BeginCombo("##layout-style", choices[index].Name))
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
                ImGui.SetTooltip("Layout style: the house style the auto-layout follows (shape, spine order, spaced armour).");

            ImGui.SameLine();
            if (ImGui.Button("Auto-Layout"))
            {
                var before = design.Layout!;
                var after = design.Relayout(data);
                edited |= !ShipDesignLayout.SamePlan(before, after);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Lay the ship out again. Pinned slots stay where they are; the rest flow around them.");

            ImGui.SameLine();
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

            ImGui.SameLine();
            ImGui.TextDisabled("(?)");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Top-down plan, nose to the left, port down.\nDrag a slot to move it; a moved slot is pinned.\n" +
                                 "Its mirror twin, if it has one, follows on the other side; a lone slot moves alone.\n" +
                                 "On release it snaps flush against the slot it is next to; a weapon snaps onto the armour.\n" +
                                 "Hold Shift to place it freely: no twin, no snap.\n" +
                                 "Click a slot to select it; the arrow keys nudge it " + ShipLayoutView.NudgeM + " m (Ctrl: " +
                                 ShipLayoutView.FineNudgeM + " m), its twin mirrored (Shift: alone).\n" +
                                 "The armour follows the slots it holds.\n" +
                                 "Right-click a slot to pin, unpin or turn it.");
            return edited;
        }

        void Refresh(ShipDesign design, ModDataStore? data, ShipLayout layout)
        {
            if (ReferenceEquals(layout, _checkedLayout))
                return;
            _check = design.ValidateLayout(data);
            _names = ShipDesignLayout.SlotNames(design);
            _checkLines = ShipDesignLayout.Describe(_check, _names);
            _errorSlots = _check.Errors.Select(e => e.SlotId).ToHashSet(StringComparer.Ordinal);
            _checkedLayout = design.Layout;
        }

        void CheckPanel()
        {
            DisplayHelpers.Header("Layout Check", "Hard errors (red) make the layout unusable; warnings (yellow) say it goes against the style.");
            if (_check == null)
                return;
            if (_checkLines.Count == 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.GoodColor);
                ImGui.TextWrapped("No layout problems.");
                ImGui.PopStyleColor();
                return;
            }
            ImGui.Text($"{_check.Errors.Count} error(s), {_check.Warnings.Count} warning(s)");
            foreach (var line in _checkLines)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, line.StartsWith("Error", StringComparison.Ordinal) ? Styles.BadColor : Styles.OkColor);
                ImGui.TextWrapped(line);
                ImGui.PopStyleColor();
            }
        }

        string NameOf(SlotPlacement slot) => _names.TryGetValue(slot.SlotId, out var name) ? name : slot.SlotId;

        static ComponentDesign? ComponentOf(ShipDesign design, SlotPlacement slot)
            => design.Components.Select(c => c.design).FirstOrDefault(d => d.UniqueID == slot.ComponentDesignId);

        bool Canvas(ShipDesign design, ModDataStore? data, ShipLayout layout, Vector2 size)
        {
            bool edited = false;
            var draw = ImGui.GetWindowDrawList();
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##ship-layout-canvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
            bool hovered = ImGui.IsItemHovered();
            bool activated = ImGui.IsItemActivated();

            // Hold the view still while dragging, so the slot does not run away as the plan's bounds grow.
            var t = _dragSlotId != null ? _dragTransform : ShipLayoutView.Fit(ShipLayoutView.PlanBounds(layout), origin, size, CanvasMargin);
            var mouse = ImGui.GetMousePos();
            var plan = t.ToPlan(mouse);
            var hit = hovered ? ShipLayoutView.SlotAt(layout, plan) : null;

            // ---- input ----
            var io = ImGui.GetIO();
            if (activated && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                _selectedSlotId = hit?.SlotId;
            if (activated && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && hit != null)
            {
                _dragSlotId = hit.SlotId;
                _dragOffset = new Vec2(hit.RectM.Centre.X - plan.X, hit.RectM.Centre.Y - plan.Y);
                _dragTransform = t;
                _dragMoved = false;
                _dragTwinId = ShipDesignLayout.MirrorTwinOf(layout, hit.SlotId);
                _dragTwinStart = _dragTwinId != null ? layout.Find(_dragTwinId) : null;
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
                    double x = ShipLayoutView.Snap(plan.X + _dragOffset.X);
                    double y = ShipLayoutView.Snap(plan.Y + _dragOffset.Y);
                    if (x != dragged.RectM.Centre.X || y != dragged.RectM.Centre.Y || free != _dragFree)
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
                        ShipDesignLayout.DropSlot(design, dragged.SlotId, data, snap: !free, twinId: free ? null : _dragTwinId);
                        layout = design.Layout!;
                    }
                    _dragSlotId = null;
                    _dragTwinId = null;
                    _dragTwinStart = null;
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

            if (layout.SpacedArmorOutlineM != null)
                Outline(draw, t, layout.SpacedArmorOutlineM, ImGui.GetColorU32(new Vector4(0.55f, 0.60f, 0.70f, 0.55f)), 1f, 0);
            Outline(draw, t, layout.ArmorOutlineM, ImGui.GetColorU32(new Vector4(0.80f, 0.84f, 0.90f, 1f)), 2f,
                ImGui.GetColorU32(new Vector4(0.30f, 0.34f, 0.40f, 0.25f)));

            NoseMarker(draw, t, layout.ArmorOutlineM.Bounds, layout.SpacedArmorOutlineM?.Bounds);

            string? hoverId = _dragSlotId ?? hit?.SlotId;
            string? twinId = _dragSlotId != null && !_dragFree ? _dragTwinId : null;
            foreach (var slot in layout.Slots.OrderByDescending(s => s.RectM.Area).ThenBy(s => s.SlotId, StringComparer.Ordinal))
            {
                var component = ComponentOf(design, slot);
                var group = ShipLayoutView.GroupOf(component != null ? ShipDesignLayout.CategoryOf(component) : CoreCategory.Other);
                var colour = ShipLayoutView.ColourOf(group);
                var (a, b) = t.ToScreen(slot.RectM);
                if (b.X - a.X < 2f) b.X = a.X + 2f;
                if (b.Y - a.Y < 2f) b.Y = a.Y + 2f;
                bool isHover = slot.SlotId == hoverId || slot.SlotId == twinId;
                bool isSelected = slot.SlotId == _selectedSlotId;
                draw.AddRectFilled(a, b, ImGui.GetColorU32(colour with { W = isHover ? 0.95f : 0.70f }));
                uint border = _errorSlots.Contains(slot.SlotId) ? ImGui.GetColorU32(Styles.BadColor)
                    : isSelected ? ImGui.GetColorU32(new Vector4(1f, 0.85f, 0.3f, 1f))
                    : isHover ? ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f))
                    : ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.6f));
                draw.AddRect(a, b, border, 0f, ImDrawFlags.None, isHover || isSelected || _errorSlots.Contains(slot.SlotId) ? 2f : 1f);
                if (slot.Pinned)
                {
                    float r = Math.Clamp(Math.Min(b.X - a.X, b.Y - a.Y) * 0.18f, 2.5f, 5f);
                    draw.AddCircleFilled(new Vector2(a.X + r + 2f, a.Y + r + 2f), r, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.95f)));
                    draw.AddCircle(new Vector2(a.X + r + 2f, a.Y + r + 2f), r, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.9f)));
                }
                string label = NameOf(slot);
                var textSize = ImGui.CalcTextSize(label);
                if (textSize.X + 6f < b.X - a.X && textSize.Y + 4f < b.Y - a.Y)
                    draw.AddText((a + b) / 2 - textSize / 2, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.9f)), label);
            }

            ScaleBar(draw, t, origin, size);
            draw.AddText(origin + new Vector2(8f, 4f), ImGui.GetColorU32(Styles.DescriptiveColor), "STARBOARD -Y");
            draw.AddText(origin + new Vector2(8f, size.Y - 2 * ImGui.GetTextLineHeight() - 14f), ImGui.GetColorU32(Styles.DescriptiveColor), "PORT +Y");
            Legend(draw, origin, size);
            draw.PopClipRect();

            if (hit != null && _dragSlotId == null && !ImGui.IsPopupOpen("##ship-layout-slot-menu"))
                SlotTooltip(design, hit);
            return edited;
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
            if (slot.Pinned && ImGui.MenuItem("Unpin"))
            {
                design.UnpinSlot(slot.SlotId);
                design.RefreshLayout(data);
                edited = true;
            }
            bool quarter = slot.RotationDeg % 180 != 0;
            if (ImGui.MenuItem("Rotate 0°", "", !quarter) && quarter)
            {
                design.PinSlot(slot.SlotId, c.X, c.Y, 0);
                design.RefreshLayout(data);
                edited = true;
            }
            if (ImGui.MenuItem("Rotate 90°", "", quarter) && !quarter)
            {
                design.PinSlot(slot.SlotId, c.X, c.Y, 90);
                design.RefreshLayout(data);
                edited = true;
            }
            ImGui.EndPopup();
            return edited;
        }

        void SlotTooltip(ShipDesign design, SlotPlacement slot)
        {
            var component = ComponentOf(design, slot);
            var category = component != null ? ShipDesignLayout.CategoryOf(component) : CoreCategory.Other;
            ImGui.BeginTooltip();
            ImGui.Text(NameOf(slot));
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.Text($"Category: {ShipLayoutView.LabelOf(ShipLayoutView.GroupOf(category))} ({category})");
            ImGui.Text($"Size: {slot.RectM.Length:0.##} m x {slot.RectM.Width:0.##} m, turned {slot.RotationDeg}°");
            ImGui.Text($"Centre: {slot.RectM.Centre.X:0.##} m fore, {slot.RectM.Centre.Y:0.##} m port");
            ImGui.Text($"Against the armour: {slot.Side}");
            ImGui.Text(slot.Pinned ? "Pinned: stays put on Auto-Layout" : "Not pinned: Auto-Layout may move it");
            ImGui.PopStyleColor();
            ImGui.EndTooltip();
        }

        static void Outline(ImDrawListPtr draw, PlanTransform t, Polygon2 polygon, uint colour, float thickness, uint fill)
        {
            var points = polygon.Vertices.Select(t.ToScreen).ToArray();
            if (points.Length < 3)
                return;
            // The contoured armour is concave, which AddConvexPolyFilled cannot fill.
            if (fill != 0)
                draw.AddConcavePolyFilled(ref points[0], points.Length, fill);
            draw.AddPolyline(ref points[0], points.Length, colour, ImDrawFlags.Closed, thickness);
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

        static void Legend(ImDrawListPtr draw, Vector2 origin, Vector2 size)
        {
            float lineHeight = ImGui.GetTextLineHeight();
            var groups = Enum.GetValues<LayoutColourGroup>();
            var at = origin + new Vector2(size.X - 112f, 4f);
            if (size.Y < groups.Length * (lineHeight + 1f) + 30f || size.X < 320f)
                return;
            foreach (var group in groups)
            {
                draw.AddRectFilled(at + new Vector2(0, 3f), at + new Vector2(9f, lineHeight - 2f), ImGui.GetColorU32(ShipLayoutView.ColourOf(group)));
                draw.AddText(at + new Vector2(13f, 0), ImGui.GetColorU32(Styles.NeutralColor), ShipLayoutView.LabelOf(group));
                at.Y += lineHeight + 1f;
            }
        }
    }
}
