using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Hulls;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The ship designer's 3D assembly view, for a design built from hull sections (docs/plans/hull-sections.md). A part dragged from the parts
    /// list, or picked up in the view with everything it holds, goes where the mouse is: a section on the end of another or against its
    /// side, a tank or cabin inside one, an engine or panel on its skin. The design's <see cref="Pulsar4X.Ships.ShipDesign.Hull"/> is changed only through <see cref="Spec"/>, which the window
    /// copies to the design and its parts list when <see cref="Display"/> says it changed.
    /// </summary>
    public sealed class HullAssemblyEditor
    {
        /// <summary>The drag-and-drop payload of a part dragged from the parts list; the part itself is in <see cref="DraggedPart"/>.</summary>
        public const string PartPayload = "SHIP_HULL_PART";

        /// <summary>The part a <see cref="PartPayload"/> carries.</summary>
        public static ComponentDesign? DraggedPart;

        /// <summary>How near (pixels) the end of a section takes the dragged part.</summary>
        const float SnapPx = 46;

        /// <summary>The steps a part goes along and round a section in, unless Shift is held.</summary>
        const double SnapM = 0.5, SnapDeg = 15;

        /// <summary>Off, one on each copy of what holds it, and so many round it.</summary>
        static readonly int[] Symmetries = { HullEdits.Single, 1, 2, 3, 4, 6, 8 };

        /// <summary>How far (pixels) the mouse goes with the button down before a press on a part is a drag.</summary>
        const float DragPx = 5;

        const int MaxUndo = 100;

        readonly XRayRenderer _xray = new();
        readonly XRayRaster _raster = new();
        readonly XRayCamera _camera = new();
        readonly XRayOptions _options = new() { HullColour = XRayHullColour.Plain, ModuleAlpha = 0.96f, SectionAlpha = 0.28f, ShowCallouts = false, ShowHullWire = false };
        static readonly uint Background = XRayRenderer.Rgba(0.04f, 0.05f, 0.07f, 1);

        ShipHullSpec _spec = HullEdits.Empty;
        HullAssembly? _assembly;
        List<string> _problems = new(), _warnings = new();
        readonly List<ShipHullSpec> _undo = new(), _redo = new();
        int? _selected;
        // Bring the whole ship into view: from the usual side when the design was just opened, else as it is looked at now.
        bool _frameNext = true, _frameFresh = true;
        // Look whether the part just put on is still in view.
        bool _checkView;
        string _status = "";
        bool _statusBad;

        // A drag under way: the parts in hand, and the ship without them.
        sealed class Drag
        {
            public required HullPiece Piece;
            /// <summary>The part in hand: it holds the rest of the piece.</summary>
            public required HullPart3D Held;
            public required HullAssembly Rest;
            public bool FromList;
            public double RollDeg;
            /// <summary>The roll it had where it was picked up; how it is held there has it already.</summary>
            public double RollBefore;
            public int PointStep;
            public Vector3 Grab;
            /// <summary>The symmetry to go back to after the drag, which has that of the part picked up; null when the player has changed it since.</summary>
            public int? SymmetryBefore;

            public bool Inside;

            /// <summary>A section in hand that others are joined to end to end; not a port, which stands on the skin as a component does.</summary>
            public bool Joins => Held.Section is { IsPort: false };
            /// <summary>Where it would go; null for loose under the mouse.</summary>
            public HullSpot? Spot;
            /// <summary>The ship as it would be if it were let go now. Null while it is held off the view, which takes it out.</summary>
            public HullAssembly? Would;
            /// <summary>What would be wrong with that; empty when nothing is.</summary>
            public string Trouble = "";
        }

        Drag? _drag;
        int _symmetry = HullEdits.Single;
        // A press on a part, not yet a drag: the part a drag would take, and the one a click would choose.
        (int Drag, int Click, Vector2 At, Vector3 Hit)? _press;
        // Esc put the drag back: nothing more comes of this press until the button is up.
        bool _cancelled;

        ReplayModel3D? _model;
        DamageReplay? _replay;
        object? _modelKey;
        object? _built;

        /// <summary>The hull being edited.</summary>
        public ShipHullSpec Spec => _spec;

        public int? Selected
        {
            get => _selected;
            set => _selected = value;
        }

        public XRayCamera Camera => _camera;

        /// <summary>How many of a part go on at once; <see cref="HullEdits.Single"/> when symmetry is off, and each part is put on, moved and turned by itself.</summary>
        public int Symmetry => _symmetry;

        bool Alone => _symmetry == HullEdits.Single;

        string SymmetryName => Alone ? "Off" : $"{_symmetry}x";

        /// <summary>The hull worked out; null only before <see cref="Open"/>.</summary>
        public HullAssembly? Assembly => _assembly;

        /// <summary>The component design of the selected part, for the inspector.</summary>
        public string? SelectedDesignId => _selected is int id ? _assembly?.Find(id)?.Design.UniqueID : null;

        /// <summary>The selected part's slot on the ship, for the design's list.</summary>
        public string? SelectedSlotId => _selected is int id ? _assembly?.Find(id)?.SlotId : null;

        /// <summary>What keeps a ship from being built on this hull (loose parts, an overfull section), and what is only worth a look.</summary>
        public IReadOnlyList<string> Problems => _problems;

        public IReadOnlyList<string> Warnings => _warnings;

        public void SelectSlot(string slotId) => _selected = _assembly?.Find(slotId)?.Id ?? _selected;

        /// <summary>Parts of the design's list hovered this frame: outlined in the view.</summary>
        public readonly HashSet<string> ListHover = new(StringComparer.Ordinal);

        /// <summary>Starts on another design: nothing selected, nothing to undo, the whole ship in view.</summary>
        public void Open()
        {
            _undo.Clear();
            _redo.Clear();
            _selected = null;
            EndDrag();
            _frameNext = _frameFresh = true;
            _status = "";
            _assembly = null;
            _problems = new();
            _warnings = new();
        }

        public void SetStatus(string text, bool bad = false)
        {
            _status = text;
            _statusBad = bad;
        }

        Func<string, ComponentDesign?> _designOf = _ => null;
        ModDataStore? _data;

        /// <summary>
        /// Takes the design's hull as it now is (after a change made elsewhere, such as a count in the parts list). A change is one undo
        /// step when <paramref name="undoable"/>.
        /// </summary>
        public void Load(ShipHullSpec spec, Func<string, ComponentDesign?> designOf, ModDataStore? data, bool undoable = false)
        {
            _designOf = designOf;
            _data = data;
            if (_assembly != null && ReferenceEquals(spec, _spec))
                return;
            if (undoable && _assembly != null)
            {
                Remember();
                _frameNext = true;
            }
            Set(spec);
        }

        void Remember()
        {
            _undo.Add(_spec);
            if (_undo.Count > MaxUndo)
                _undo.RemoveAt(0);
            _redo.Clear();
        }

        bool Set(ShipHullSpec spec)
        {
            var assembly = HullAssembly.Build(spec, _designOf, _data, out string? error);
            if (assembly == null)
            {
                SetStatus(error ?? "That does not hold together.", true);
                if (_assembly != null)
                    return false;
                assembly = HullAssembly.Build(HullEdits.Empty, _designOf, _data, out _)!;
                spec = HullEdits.Empty;
            }
            // The first part of a ship comes into view.
            _frameNext |= _assembly is { Parts.Count: 0 } && assembly.Parts.Count > 0;
            _spec = spec;
            _assembly = assembly;
            _meshes.Clear();
            _problems = assembly.Problems().ToList();
            _warnings = assembly.Warnings().ToList();
            if (_selected is int id && assembly.Find(id) == null)
                _selected = null;
            return true;
        }

        /// <summary>An edit of the player's: one undo step. False when it makes no sense (the status says why).</summary>
        bool Commit(ShipHullSpec spec)
        {
            Remember();
            if (Set(spec))
                return true;
            _undo.RemoveAt(_undo.Count - 1);
            return false;
        }

        bool Step(List<ShipHullSpec> from, List<ShipHullSpec> to)
        {
            if (from.Count == 0)
                return false;
            to.Add(_spec);
            var spec = from[^1];
            from.RemoveAt(from.Count - 1);
            _status = "";
            return Set(spec);
        }

        /// <summary>
        /// The view and, under it, the selected part's controls, <paramref name="size"/> pixels in all. True when <see cref="Spec"/> changed.
        /// </summary>
        public bool Display(Vector2 size)
        {
            if (_assembly == null || _data == null)
            {
                ImGui.TextDisabled("The assembly view needs the game's own data, which this client does not have.");
                return false;
            }
            var before = _spec;
            float top = ImGui.GetCursorPosY();
            Toolbar();
            top = ImGui.GetCursorPosY() - top;
            float strip = ImGui.GetFrameHeightWithSpacing() * 3 + ImGui.GetTextLineHeight() + ImGui.GetTextLineHeightWithSpacing() * 2 + ImGui.GetStyle().WindowPadding.Y * 2;
            Canvas(new Vector2(Math.Max(60, size.X), Math.Max(80, size.Y - strip - top - ImGui.GetStyle().ItemSpacing.Y)));
            if (ImGui.BeginChild("hull-selected", new Vector2(size.X, 0), ImGuiChildFlags.Borders))
                SelectedStrip();
            ImGui.EndChild();
            return !ReferenceEquals(before, _spec);
        }

        void Toolbar()
        {
            // On as many lines as the view is wide for.
            float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            bool first = true;
            void Place(float width, float gap = 8)
            {
                if (!first && ImGui.GetItemRectMax().X + gap + width <= right)
                    ImGui.SameLine(0, gap);
                first = false;
            }
            bool Small(string label, string id, float gap = 8)
            {
                Place(ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2, gap);
                return ImGui.SmallButton(label + id);
            }
            if (Small("Front", "##hull"))
                _camera.SetView(0f, 8f);
            if (Small("Side", "##hull"))
                _camera.SetView(90f, 5f);
            if (Small("Top", "##hull"))
                _camera.SetView(90f, 85f);
            if (Small("Whole ship", "##hull"))
                _frameNext = true;
            ImGui.BeginDisabled(_undo.Count == 0);
            if (Small("Undo", "##hull", 16))
                Step(_undo, _redo);
            ImGui.EndDisabled();
            DesignerUiHooks.Item("hull-undo");
            ImGui.BeginDisabled(_redo.Count == 0);
            if (Small("Redo", "##hull"))
                Step(_redo, _undo);
            ImGui.EndDisabled();
            if (Small($"Symmetry: {SymmetryName}", "###hull-symmetry", 16))
                NextSymmetry(ImGui.GetIO().KeyShift);
            DesignerUiHooks.Item("hull-symmetry");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Off: every part is put on, moved, turned and removed by itself.\n"
                    + "2x to 8x: so many go on at once, evenly round the hull and on every copy of it, and are then changed together.\n"
                    + "1x, on a ship with copies: one goes on each copy.\n(X; Shift+X back)");
            float hull = _options.SectionAlpha ?? 1f;
            const float width = 70;
            Place(2 * width + 8, 16);
            ImGui.SetNextItemWidth(width);
            if (DotSlider.SliderFloat("##hull-sections-alpha", ref hull, 0.08f, 1f, ""))
                _options.SectionAlpha = hull;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("How solid the hull is drawn.");
            Place(width);
            ImGui.SetNextItemWidth(width);
            DotSlider.SliderFloat("##hull-parts-alpha", ref _options.ModuleAlpha, 0.2f, 1f, "");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("How solid the parts are drawn.");
        }

        void NextSymmetry(bool back)
        {
            // One on each copy is the same as off where there are no copies.
            bool copies = (_drag?.Rest.Spec ?? _spec).Nodes.Where(n => n.Group != null).GroupBy(n => n.Group).Any(g => g.Count() > 1);
            var steps = Symmetries.Where(s => s != 1 || copies).ToList();
            _symmetry = steps[(Math.Max(0, steps.IndexOf(_symmetry)) + (back ? steps.Count - 1 : 1)) % steps.Count];
            if (_drag != null)
                _drag.SymmetryBefore = null;
        }

        void EndDrag()
        {
            _symmetry = _drag?.SymmetryBefore ?? _symmetry;
            _drag = null;
            _press = null;
        }

        /// <summary>The hull for a change to a part: with symmetry off it is first made a part of its own.</summary>
        ShipHullSpec For(int id) => Alone ? HullEdits.Apart(_spec, id) : _spec;

        static Vector3 V(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);
        static Vec3d D(Vector3 v) => new(v.X, v.Y, v.Z);

        void Canvas(Vector2 canvas)
        {
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##hull-canvas", canvas, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
            DesignerUiHooks.Item("hull-canvas");
            bool hovered = ImGui.IsItemHovered(), active = ImGui.IsItemActive();
            var io = ImGui.GetIO();
            _camera.Update(origin, canvas);

            // A part from the parts list, held over the view.
            bool overWithPart = false;
            if (ImGui.BeginDragDropTarget())
            {
                bool delivered = Accepts(out bool over);
                if (over && !_cancelled && DraggedPart is { } part)
                {
                    overWithPart = true;
                    if (_drag is not { FromList: true } || _drag.Held.Design != part)
                        PickUpNew(part);
                    Follow(io.MousePos);
                    if (delivered)
                        Drop();
                }
                ImGui.EndDragDropTarget();
            }
            if (_drag is { FromList: true } && !overWithPart)
                _drag = null;

            if (hovered && io.MouseWheel != 0)
            {
                ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
                _camera.Zoom(io.MouseWheel);
            }
            if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && Pick(_assembly, io.MousePos) == null)
                _frameNext = true;
            if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                // The hull first; a click on a section already chosen reaches what is inside it.
                var outer = Pick(_assembly, io.MousePos);
                var inner = outer is { } o && _assembly.Find(o.Id)!.Section != null ? Pick(_assembly, io.MousePos, o.Id) : null;
                if (outer is not { } hit)
                    _selected = null;
                else
                {
                    bool chosen = _selected == hit.Id, within = inner != null && _selected == inner.Value.Id;
                    _press = (within ? inner!.Value.Id : hit.Id, chosen && inner != null ? inner.Value.Id : hit.Id, io.MousePos, within ? inner!.Value.At : hit.At);
                    if (!within)
                        _selected = hit.Id;
                }
                _status = "";
            }
            if (active && _press is { } press && _drag == null && (io.MousePos - press.At).Length() > DragPx)
                PickUp(press.Drag, press.Hit);
            if (_drag is { FromList: false })
            {
                Follow(io.MousePos);
                if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    Drop();
            }
            else if (active && _press == null && !_cancelled && io.MouseDelta != Vector2.Zero)
            {
                // As the other 3D views: right drag orbits, left (off the ship) and middle drag pan.
                if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
                    _camera.Orbit(io.MouseDelta.X, io.MouseDelta.Y);
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseDown(ImGuiMouseButton.Middle))
                    _camera.Pan(io.MouseDelta.X, io.MouseDelta.Y);
            }
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (_press is { } click && !_cancelled)
                    _selected = click.Click;
                _press = null;
                _cancelled = false;
            }
            Keys(hovered);

            // A ship grown out of the view is brought back into it, so the next part has somewhere to go.
            if (_checkView && _drag == null)
            {
                _checkView = false;
                _frameNext |= _selected is int on && _assembly.Find(on) is { } added && !added.Inside && Corners(added).Any(c => c is not { } at
                    || at.X < origin.X || at.Y < origin.Y || at.X > origin.X + canvas.X || at.Y > origin.Y + canvas.Y);
            }
            var (model, key) = Shown();
            if (_frameNext && _drag == null && _assembly!.Parts.Count > 0)
            {
                float yaw = _camera.Yaw, pitch = _camera.Pitch;
                _camera.Frame(model);
                if (!_frameFresh)
                    (_camera.Yaw, _camera.Pitch) = (yaw, pitch);
                _frameNext = _frameFresh = false;
            }
            _camera.Update(origin, canvas);
            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + canvas, true);
            object built = (key, _camera.Target, _camera.Yaw, _camera.Pitch, _camera.Distance, origin, canvas, _options.ModuleAlpha, _options.SectionAlpha);
            if (!Equals(_built, built))
            {
                _xray.Build(_camera, _replay!, 0, _options);
                _raster.Paint(_xray, origin, canvas, Background);
                _built = built;
            }
            if (!_raster.Draw(draw, origin))
            {
                draw.AddRectFilled(origin, origin + canvas, Background);
                var flags = draw.Flags;
                draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
                _xray.Draw(draw);
                draw.Flags = flags;
            }
            Overlay(draw, origin, canvas, hovered);
            draw.PopClipRect();
            ListHover.Clear();
        }

        static unsafe bool Accepts(out bool over)
        {
            var payload = ImGui.AcceptDragDropPayload(PartPayload, ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
            over = payload.NativePtr != null;
            return over && payload.IsDelivery();
        }

        void Keys(bool hovered)
        {
            if (ImGui.GetIO().WantTextInput || !hovered && _drag == null)
                return;
            bool shift = ImGui.GetIO().KeyShift, ctrl = ImGui.GetIO().KeyCtrl;
            if (!ctrl && ImGui.IsKeyPressed(ImGuiKey.X, false))
                NextSymmetry(shift);
            if (_drag != null)
            {
                if (ImGui.IsKeyPressed(ImGuiKey.R, false))
                    _drag.RollDeg += shift ? -45 : 45;
                if (ImGui.IsKeyPressed(ImGuiKey.F, false))
                    _drag.PointStep++;
                if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
                {
                    EndDrag();
                    _cancelled = true;
                }
                return;
            }
            if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Z, false))
            {
                if (shift)
                    Step(_redo, _undo);
                else
                    Step(_undo, _redo);
            }
            else if (ctrl && ImGui.IsKeyPressed(ImGuiKey.Y, false))
                Step(_redo, _undo);
            else if (_selected is int id && !ctrl)
            {
                if (ImGui.IsKeyPressed(ImGuiKey.R, false))
                    Commit(HullEdits.Roll(For(id), id, shift ? -45 : 45));
                else if (ImGui.IsKeyPressed(ImGuiKey.F, false))
                    Flip(id);
                else if (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false))
                    TakeOut(id);
            }
        }

        // ---- picking parts up and putting them down ----

        void PickUpNew(ComponentDesign part)
        {
            var from = _designOf;
            _designOf = d => d == part.UniqueID ? part : from(d);
            TakeInHand(_spec, HullEdits.NewPiece(_spec, part), _camera.Target, true);
        }

        void PickUp(int id, Vector3 grab)
        {
            _press = null;
            var (ship, piece) = HullEdits.Lift(_assembly!, id, Alone);
            // The whole of the ship in hand has nowhere to go: the view pans instead.
            if (ship.Nodes.Count == 0)
                return;
            var node = _assembly!.Find(id)!.Node;
            if (!TakeInHand(ship, piece, grab, false))
                return;
            _drag!.RollDeg = _drag.RollBefore = node.RollDeg;
            if (_symmetry != piece.Symmetry)
                (_drag.SymmetryBefore, _symmetry) = (_symmetry, piece.Symmetry);
        }

        bool TakeInHand(ShipHullSpec ship, HullPiece piece, Vector3 grab, bool fromList)
        {
            if (HullAssembly.Build(ship, _designOf, _data, out _) is not { } rest || HullAssembly.Build(piece.Parts, _designOf, _data, out _)?.Find(piece.RootId) is not { } held)
                return false;
            _drag = new Drag { Piece = piece, Held = held, Rest = rest, FromList = fromList, Grab = grab, Inside = HullParts.GoesInside(held.Design, _data) };
            return true;
        }

        static double Snapped(double v, double step) => ImGui.GetIO().KeyShift ? v : Math.Round(v / step) * step;

        /// <summary>Works out where the parts in hand would go with the mouse here, and the ship with them there.</summary>
        void Follow(Vector2 mouse)
        {
            var drag = _drag!;
            drag.Spot = SpotAt(drag, mouse);
            drag.Trouble = "";
            drag.Would = null;
            if (drag.Spot is { } spot)
                drag.Would = HullAssembly.Build(HullEdits.Put(drag.Rest.Spec, drag.Piece, spot, _symmetry), _designOf, _data, out _);
            else if (drag.FromList || _camera.Contains(mouse))
            {
                // Under the mouse, in the plane across the view that it was picked up in.
                var ray = _camera.RayThrough(mouse);
                float toPlane = Vector3.Dot(drag.Grab - _camera.Eye, _camera.Forward) / Math.Max(1e-3f, Vector3.Dot(ray, _camera.Forward));
                var hand = _camera.Eye + ray * toPlane;
                var pose = (drag.FromList ? HullPose.Identity with { Position = D(hand) } : drag.Held.Pose.Moved(D(hand - drag.Grab)))
                    .Turned(drag.PointStep * 90, drag.RollDeg - drag.RollBefore);
                drag.Would = HullAssembly.Build(HullEdits.PutLoose(drag.Rest.Spec, drag.Piece, pose), _designOf, _data, out _);
            }
            if (drag.Spot is not { } at || drag.Would is not { } would)
                return;
            if (at.Place == ShipHullPlace.Inside)
            {
                if (would.UsedOf(at.ParentId) > 1 + 1e-9)
                    drag.Trouble = "there is not room for it";
            }
            else if (Ghosts(drag).Where(g => !g.Inside).Any(g => would.Parts.Any(o => o.Id != g.Id && !o.Inside && o.Id != g.Node.ParentId && g.Id != o.Node.ParentId && HullAssembly.Overlap(g, o))))
                drag.Trouble = "it runs into another part";
        }

        /// <summary>The parts in hand, with their copies, where they would go.</summary>
        static IEnumerable<HullPart3D> Ghosts(Drag drag) => drag.Would?.Parts.Where(p => drag.Rest.Find(p.Id) == null) ?? Enumerable.Empty<HullPart3D>();

        /// <summary>The place on the ship the mouse is at for the parts in hand; null for none.</summary>
        HullSpot? SpotAt(Drag drag, Vector2 mouse)
        {
            var held = drag.Held;
            double roll = ((drag.RollDeg % 360) + 360) % 360;
            var hit = SkinAt(drag.Rest, mouse);
            if (drag.Inside)
                return hit is { } home ? new HullSpot(home.Section.Id, ShipHullPlace.Inside) : null;

            // The end of a section the mouse is near, or on the flat of.
            (HullPart3D Part, HullPoint End, double Off)? near = null;
            bool thruster = HullParts.IsThruster(held.Design);
            // An engine goes where it is held on the flat of an end; only from beside a stern does its middle take it.
            bool onFlat = hit is { } flat && flat.Face != SectionShape.Side && drag.Rest.IsClear(flat.Section.Id, flat.Face, flat.Along);
            foreach (var part in drag.Joins || thruster && !onFlat ? drag.Rest.Sections : Enumerable.Empty<HullPart3D>())
                foreach (var end in part.Ends)
                {
                    if (drag.Joins ? !drag.Rest.IsFree(part.Id, end.Id, held.Section!.WidestM / 2) || !HoldsFor(drag, part, end.Id).Any() : end.Id is not (SectionShape.Fore or SectionShape.Aft) || !drag.Rest.IsOpen(part.Id, end.Id) || part.Pose.Turn(end.Normal).X > -0.5)
                        continue;
                    if (!_camera.Project(V(part.Pose.Place(end.Position)), out var at, out _))
                        continue;
                    bool on = hit is { } h && h.Section.Id == part.Id && h.Face == end.Id;
                    double off = (at - mouse).Length();
                    if (!on && off > SnapPx)
                        continue;
                    // One that faces away, behind one that faces the eye, is not the one meant.
                    if (Vector3.Dot(V(part.Pose.Turn(end.Normal)), _camera.Eye - V(part.Pose.Place(end.Position))) < 0)
                        off += 6;
                    // On the flat of an end it is that one, but for a point of the disk's rim right under the mouse.
                    if (on)
                        off = Math.Min(off, 10);
                    else if (hit is { } under && under.Face != SectionShape.Side && !(under.Section.Id == part.Id && part.Section!.IsRim(end.Id)))
                        off += SnapPx;
                    if (near == null || off < near.Value.Off)
                        near = (part, end, off);
                }
            if (near is { } n)
            {
                if (!drag.Joins)
                    return new HullSpot(n.Part.Id, ShipHullPlace.Skin, n.End.Id, GripOf(drag, n.End.Id), 0, 0, roll);
                // By the end that turns it least; branching off to a side either is as good, and its own fore looks out. A new disk goes on by a face.
                var back = -n.Part.Pose.Turn(n.End.Normal);
                var own = HoldsFor(drag, n.Part, n.End.Id);
                var first = own.OrderBy(e => drag.FromList && held.Section!.IsRim(e.Id) ? 1 : 0)
                    .ThenByDescending(e => Math.Round(held.Pose.Turn(e.Normal).Dot(back), 1)).ThenBy(e => e.Id == SectionShape.Aft ? 0 : 1).First();
                own = OneRim(held.Section!, own, first.Id);
                return new HullSpot(n.Part.Id, ShipHullPlace.End, n.End.Id, own[(own.IndexOf(first) + drag.PointStep) % own.Count].Id, 0, 0, roll);
            }
            if (hit is not { } skin)
                return null;
            string face = skin.Face;
            var shape = skin.Section.Section!;
            if (face != SectionShape.Side && (drag.Joins || HullParts.IsCollar(held.Design) || shape.Ends().All(e => e.Id != face) && shape.IsPort))
                return null;
            double angle = (Snapped(skin.AngleDeg, SnapDeg) + 360) % 360, along;
            if (face == SectionShape.Side)
                along = Math.Clamp(Snapped(skin.Along * shape.HalfLengthM, SnapM) / shape.HalfLengthM, -1, 1);
            else
            {
                double radius = shape.RadiusAt(face == SectionShape.Fore ? shape.HalfLengthM : -shape.HalfLengthM);
                along = Math.Clamp(Snapped(skin.Along * radius, SnapM / 2) / radius, 0, 1);
                // The middle is easily hit.
                if (!ImGui.GetIO().KeyShift && along * radius < 2 * SnapM)
                    along = 0;
                if (along == 0)
                    angle = 0;
                if (!drag.Rest.IsClear(skin.Section.Id, face, along))
                    return null;
            }
            return new HullSpot(skin.Section.Id, ShipHullPlace.Skin, face, held.Section != null ? null : GripOf(drag, face), along, angle, roll);
        }

        List<HullPoint> EndsInHand(Drag drag)
            => drag.Held.Ends.Where(e => drag.Piece.Parts.Nodes.All(n => n.ParentId != drag.Piece.RootId || n.Place == ShipHullPlace.Inside || n.ParentPoint != e.Id)).ToList();

        /// <summary>Its ends in hand that an end of a section on the ship takes.</summary>
        List<HullPoint> HoldsFor(Drag drag, HullPart3D part, string end)
            => EndsInHand(drag).Where(e => SectionShape.CanJoin(part.Section!, end, drag.Held.Section!, e.Id)).ToList();

        /// <summary>A disk is the same all round, so of the ends on its rim only one is a way of its own to hold it: <paramref name="kept"/>, or else the first.</summary>
        static List<HullPoint> OneRim(SectionShape shape, List<HullPoint> ends, string? kept)
        {
            string? rim = shape.IsRim(kept) ? kept : ends.FirstOrDefault(e => shape.IsRim(e.Id))?.Id;
            return ends.Where(e => !shape.IsRim(e.Id) || e.Id == rim).ToList();
        }

        string? GripOf(Drag drag, string face)
        {
            if (face == SectionShape.Side && HullParts.IsCollar(drag.Held.Design))
                return null;
            var grips = HullParts.Grips(drag.Held.Design, face, _data);
            return grips[drag.PointStep % grips.Count].Id;
        }

        void Drop()
        {
            var drag = _drag!;
            EndDrag();
            string name = drag.Held.Design.Name;
            bool section = drag.Held.Section != null;
            if (drag.Would is not { } would)
            {
                if (!drag.FromList && Commit(drag.Rest.Spec))
                    SetStatus($"{name} taken out.");
                return;
            }
            bool firstSection = section && !drag.Rest.Sections.Any();
            var spec = would.Spec;
            if (firstSection)
            {
                spec = HullEdits.PutLoose(drag.Rest.Spec, drag.Piece, would.Find(drag.Piece.RootId)!.Pose with { Position = Vec3d.Zero });
                if (HullAssembly.Build(spec, _designOf, _data, out _) is { } begun)
                    spec = HullEdits.Seat(begun, _designOf, _data);
            }
            int copies = would.Parts.Count(p => p.Design == drag.Held.Design) - drag.Rest.Parts.Count(p => p.Design == drag.Held.Design)
                - drag.Piece.Parts.Nodes.Count(n => n.ComponentDesignId == drag.Held.Design.UniqueID) + 1;
            if (!Commit(spec))
                return;
            _selected = drag.Piece.RootId;
            _checkView = drag.FromList;
            _frameNext |= firstSection;
            string many = copies > 1 ? $"{copies} x {name}" : name;
            if (firstSection)
                SetStatus("Now drag tanks and cabins into it, and engines, sensors and panels onto its skin.");
            else if (drag.Spot is not { } spot)
                SetStatus(section ? drag.Joins ? $"{name} is loose. Drag it onto an end or the side of another section." : $"{name} is loose. Drag it onto the skin of a section."
                    : !_assembly!.Sections.Any() ? "Now drag a hull section in to hold it." : $"{name} is loose. Drag it onto a hull section.", true);
            else
            {
                string holder = _assembly!.Find(spot.ParentId)!.Design.Name;
                SetStatus($"{many} {(spot.Place == ShipHullPlace.Inside ? "stowed in" : "attached to")} {holder}{(drag.Trouble == "" ? "." : ", but " + drag.Trouble + ".")}", drag.Trouble != "");
            }
        }

        void TakeOut(int id)
        {
            var part = _assembly!.Find(id)!;
            bool heldSections = part.Section != null && _assembly.Parts.Any(p => p.Section != null && p.Node.ParentId == id);
            if (Commit(HullEdits.Remove(_assembly, id, Alone)))
                SetStatus(part.Section == null ? $"{part.Design.Name} taken out." : heldSections ? $"{part.Design.Name} taken out with what was in and on it. Join up the sections it held."
                    : $"{part.Design.Name} taken out with what was in and on it.");
        }

        /// <summary>Holds the part by its next free end, or stands it on its next side; a loose one, or the ship, is turned over a quarter.</summary>
        void Flip(int id)
        {
            var part = _assembly!.Find(id)!;
            var node = part.Node;
            if (part.Inside)
                return;
            if (node.ParentId is not int holder)
            {
                Commit(HullEdits.Tilt(_spec, id, ImGui.GetIO().KeyShift ? -90 : 90));
                return;
            }
            var points = part.Section is { } shape
                ? node.Place != ShipHullPlace.End ? new List<string>() : OneRim(shape, part.Ends.Where(p => p.Id == node.Point || _assembly.IsFree(id, p.Id)
                    && SectionShape.CanJoin(_assembly.Find(holder)!.Section!, node.ParentPoint, shape, p.Id)).ToList(), node.Point).Select(p => p.Id).ToList()
                : node.ParentPoint == SectionShape.Side && HullParts.IsCollar(part.Design) ? new List<string>()
                : HullParts.Grips(part.Design, node.ParentPoint!, _data).Select(g => g.Id).ToList();
            if (points.Count < 2)
            {
                SetStatus($"{part.Design.Name} has no other way to be held here.", true);
                return;
            }
            Commit(HullEdits.Hold(For(id), id, points[(Math.Max(0, points.IndexOf(node.Point ?? "")) + 1) % points.Count]));
        }

        // ---- picking with the mouse ----

        // Of the ship as it stands: made again when it changes.
        readonly Dictionary<int, List<SolidMeshes.SolidTri>> _meshes = new();

        List<SolidMeshes.SolidTri> MeshOf(HullPart3D part)
        {
            if (_meshes.TryGetValue(part.Id, out var tris))
                return tris;
            tris = new List<SolidMeshes.SolidTri>();
            var rims = new List<(Vector3, Vector3)>();
            foreach (var s in HullShipModel.SolidsOf(part.Design, part.Fit, _data!))
                SolidMeshes.Tessellate(s, 0, tris, rims, 8);
            return _meshes[part.Id] = tris;
        }

        /// <summary>The section of <paramref name="ship"/> under the mouse, and where on its skin (<see cref="SectionShape.Hit"/>).</summary>
        (HullPart3D Section, string Face, double Along, double AngleDeg)? SkinAt(HullAssembly ship, Vector2 mouse)
        {
            Vec3d eye = D(_camera.Eye), ray = D(_camera.RayThrough(mouse)).Normalized();
            (HullPart3D, string, double, double)? found = null;
            double nearest = double.MaxValue;
            foreach (var s in ship.Sections)
                if (s.Section!.Hit(s.Pose.Unturn(eye - s.Pose.Position), s.Pose.Unturn(ray)) is { } hit && hit.Distance < nearest)
                {
                    nearest = hit.Distance;
                    found = (s, hit.Face, hit.Along, hit.AngleDeg);
                }
            return found;
        }

        /// <summary>
        /// The nearest part of the ship under the mouse, by its drawn faces, and where: of those outside, or of what is
        /// <paramref name="inside"/> a section.
        /// </summary>
        (int Id, Vector3 At)? Pick(HullAssembly ship, Vector2 mouse, int? inside = null)
        {
            Vector3 eye = _camera.Eye, ray = _camera.RayThrough(mouse);
            (int, Vector3)? found = null;
            float nearest = float.MaxValue;
            foreach (var p in ship.Parts.Where(p => inside == null ? !p.Inside : p.Inside && p.Node.ParentId == inside))
            {
                // The ray in the part's own frame, against the ball round it first.
                var from = V(p.Pose.Unturn(D(eye) - p.Pose.Position));
                var along = V(p.Pose.Unturn(D(ray)));
                float radius = (float)p.SizeM.Length * 0.55f, closest = -Vector3.Dot(from, along);
                if ((from + along * closest).Length() > radius || closest + radius < 0)
                    continue;
                foreach (var t in MeshOf(p))
                {
                    var e1 = t.B - t.A;
                    var e2 = t.C - t.A;
                    var h = Vector3.Cross(along, e2);
                    float a = Vector3.Dot(e1, h);
                    if (MathF.Abs(a) < 1e-9f)
                        continue;
                    var s = from - t.A;
                    float u = Vector3.Dot(s, h) / a;
                    var q = Vector3.Cross(s, e1);
                    float v = Vector3.Dot(along, q) / a, d = Vector3.Dot(e2, q) / a;
                    if (u < 0 || v < 0 || u + v > 1 || d < 0.05f || d >= nearest)
                        continue;
                    nearest = d;
                    found = (p.Id, eye + ray * d);
                }
            }
            return found;
        }

        // ---- drawing ----

        /// <summary>The ship as it is shown, with the parts in hand where they would go; and what it was made of, to tell when to make it again.</summary>
        (ReplayModel3D Model, object Key) Shown()
        {
            object key = _drag == null ? _spec : (_drag.Rest.Spec, _drag.Spot, _drag.Would, _drag.Trouble);
            if (_model != null && (ReferenceEquals(key, _modelKey) || _drag != null && Equals(key, _modelKey)))
                return (_model, _modelKey!);
            var ship = _drag == null ? _assembly! : _drag.Would ?? _drag.Rest;
            var model = HullShipModel.Of(ship, _data!);
            if (_drag != null)
            {
                string how = _drag.Spot == null ? "Loose" : _drag.Trouble != "" ? "Tight" : "Good";
                var ghosts = Ghosts(_drag).ToDictionary(g => g.SlotId, g => (g.Section != null ? "HullSection" : "Ghost") + how);
                model = model with { Modules = model.Modules.Select(m => ghosts.TryGetValue(m.SlotId, out string? colour) ? m with { Category = colour } : m).ToList() };
            }
            _model = model;
            _modelKey = key;
            _replay = DesignModel3D.ReplayOf(model);
            return (model, key);
        }

        void Overlay(ImDrawListPtr draw, Vector2 origin, Vector2 canvas, bool hovered)
        {
            var ship = _drag?.Rest ?? _assembly!;
            uint accent = Kit.U32(Kit.Accent), white = Kit.U32(Kit.Text);
            if (_selected is int id && _drag == null && ship.Find(id) is { } chosen)
                Box(draw, chosen, accent, 2f);
            foreach (var part in ship.Parts.Where(p => ListHover.Contains(p.SlotId)))
                Box(draw, part, white, 1.5f);

            // The free ends, and while a section is in hand, or an engine beside the stern, which one takes it.
            bool sectionInHand = _drag is { Joins: true };
            foreach (var (part, end) in sectionInHand ? ship.FreeEnds(_drag!.Held.Section!.WidestM / 2) : ship.FreeEnds())
            {
                var at = part.Pose.Place(end.Position);
                if (_drag != null && !sectionInHand || !_camera.Project(V(at), out var p, out _))
                    continue;
                bool away = Vector3.Dot(V(part.Pose.Turn(end.Normal)), _camera.Eye - V(at)) < 0;
                bool on = _drag?.Spot is { Place: ShipHullPlace.End } t && t.ParentId == part.Id && t.ParentPoint == end.Id;
                var colour = on ? Kit.Success : sectionInHand ? Kit.Accent : Kit.Muted;
                float r = on ? 8 : sectionInHand ? 6 : 4;
                uint col = Kit.U32(Kit.Alpha(colour, away && !on ? 0.4f : 1f));
                // A short stalk shows which way it faces.
                double stalk = Math.Max(0.4, _camera.Distance * 0.025);
                if (_camera.Project(V(at + part.Pose.Turn(end.Normal) * stalk), out var tip, out _))
                    draw.AddLine(p, tip, col, 2f);
                draw.AddCircleFilled(p, r, col);
                draw.AddCircle(p, r + 1, Kit.U32(Kit.Canvas), 0, 1.5f);
                DesignerUiHooks.Box($"hull-end:{part.Id}:{end.Id}", p - new Vector2(3), p + new Vector2(3));
            }
            // With a part in hand that goes inside, how full each section is, or would be; a port only when it would take it.
            if (_drag is { Inside: true } stowing)
                foreach (var s in ship.Sections.Where(s => !s.Section!.IsPort || stowing.Spot?.ParentId == s.Id))
                    if (_camera.Project(V(s.Pose.Position), out var middle, out _))
                    {
                        bool here = stowing.Spot?.ParentId == s.Id;
                        double used = (here ? stowing.Would ?? ship : ship).UsedOf(s.Id);
                        string full = $"{used:0%} full";
                        var size = ImGui.CalcTextSize(full);
                        draw.AddRectFilled(middle - size / 2 - new Vector2(6, 3), middle + size / 2 + new Vector2(6, 3), Kit.U32(Kit.Alpha(Kit.Canvas, 0.8f)), 4);
                        draw.AddText(middle - size / 2, Kit.U32(used > 1 + 1e-9 ? Kit.Warning : here ? Kit.Success : Kit.Text), full);
                    }
            foreach (var part in ship.Parts)
                if (DesignerUiHooks.Recording && _camera.Project(V(part.Pose.Position), out var middle, out _))
                    DesignerUiHooks.Box("hull-part:" + part.Id, middle - new Vector2(2), middle + new Vector2(2));

            var help = _drag != null
                ? new[] { _drag.Would == null ? "Let go here to take it out" : _drag.Inside ? "Let go on a section to stow it inside" : sectionInHand ? "Let go at an end, or on a side" : "Let go on the hull to attach it",
                    $"X: symmetry ({SymmetryName})", "R: roll", _drag.Held.Section?.Atb.Shape == HullSectionAtb.Disk ? "F: face, rim" : "F: other way", "Shift: no snapping", "Esc: put it back" }
                : ship.Parts.Count == 0 ? Array.Empty<string>() : new[] { "Drag a part: move it", "off the view: take it out", "drag beside the ship: pan", "right drag: orbit", "wheel: zoom" };
            // On as many lines as the view is wide for.
            var line = origin + new Vector2(8, 6);
            foreach (string h in help)
            {
                float w = ImGui.CalcTextSize(h).X;
                if (line.X > origin.X + 8 && line.X + w > origin.X + canvas.X - 8)
                    line = new Vector2(origin.X + 8, line.Y + 18);
                draw.AddText(line, Kit.U32(Kit.Muted), h);
                line.X += w + 20;
            }
            if (_drag == null && hovered && Pick(ship, ImGui.GetMousePos()) is { } under)
            {
                string text = ship.Find(under.Id)!.Design.Name;
                if (ship.Find(under.Id)!.Section != null)
                    text += $" ({ship.UsedOf(under.Id):0%} full)" + (Pick(ship, ImGui.GetMousePos(), under.Id) is { } within ? $", inside: {ship.Find(within.Id)!.Design.Name}" : "");
                draw.AddText(new Vector2(origin.X + 8, line.Y + 18), white, text);
            }
            else if (_drag is { Trouble: not "" })
                draw.AddText(new Vector2(origin.X + 8, line.Y + 18), Kit.U32(Kit.Warning), char.ToUpperInvariant(_drag.Trouble[0]) + _drag.Trouble[1..] + ".");
            // Which way is fore.
            var c = origin + new Vector2(38, canvas.Y - 38);
            var scale = 26f;
            var fore = new Vector2(Vector3.Dot(Vector3.UnitX, _camera.Right), -Vector3.Dot(Vector3.UnitX, _camera.Up)) * scale;
            draw.AddCircle(c, 30, Kit.U32(Kit.Line));
            draw.AddLine(c, c + fore, accent, 2);
            draw.AddCircleFilled(c + fore, 3, accent);
            draw.AddText(c + fore + new Vector2(5, -8), Kit.U32(Kit.Muted), "Fore");
            if (ship.Parts.Count == 0 && _drag == null)
            {
                string[] lines = { "Drag a Hull Section here to start.", "Then tanks and cabins into it,", "and engines and panels onto it." };
                for (int i = 0; i < lines.Length; i++)
                    draw.AddText(origin + new Vector2((canvas.X - ImGui.CalcTextSize(lines[i]).X) / 2, canvas.Y / 2 - 20 + 22 * i), i == 0 ? white : Kit.U32(Kit.Muted), lines[i]);
            }
        }

        /// <summary>The corners of the box round a part, turned with it, on the screen: null for one behind the eye.</summary>
        IEnumerable<Vector2?> Corners(HullPart3D part)
        {
            var half = part.SizeM * 0.5;
            for (int k = 0; k < 8; k++)
                yield return _camera.Project(V(part.Pose.Place(new Vec3d(half.X * ((k & 1) != 0 ? 1 : -1), half.Y * ((k & 2) != 0 ? 1 : -1), half.Z * ((k & 4) != 0 ? 1 : -1)))), out var p, out _) ? p : null;
        }

        void Box(ImDrawListPtr draw, HullPart3D part, uint colour, float width)
        {
            var corners = Corners(part).ToList();
            for (int k = 0; k < 8; k++)
                foreach (int bit in new[] { 1, 2, 4 })
                    if ((k & bit) == 0 && corners[k] is { } a && corners[k | bit] is { } b)
                        draw.AddLine(a, b, colour, width);
        }

        void SelectedStrip()
        {
            if (_selected is int id && _assembly!.Find(id) is { } part)
            {
                var node = part.Node;
                string where = node.ParentId is int on
                    ? (part.Inside ? "inside " : node.Place == ShipHullPlace.End ? $"on the {node.ParentPoint} end of " : "on the skin of ") + _assembly.Find(on)!.Design.Name
                    : part.Id == _assembly.Root!.Id && part.Section != null ? "the ship hangs from it" : "loose";
                int twins = HullEdits.Twins(_spec, id).Count;
                ImGui.Text(twins > 1 ? $"{part.Design.Name}, one of {twins}{(Alone ? "" : " changed together")}" : part.Design.Name);
                string about = $"{where}   {part.SizeM.X:0.#} x {part.SizeM.Y:0.#} x {part.SizeM.Z:0.#} m";
                if (ImGui.CalcTextSize(about).X < ImGui.GetContentRegionAvail().X - ImGui.GetItemRectSize().X - 8)
                    ImGui.SameLine();
                ImGui.TextDisabled(about);
                void Do(string label, string tip, bool enabled, Action act)
                {
                    ImGui.BeginDisabled(!enabled);
                    if (ImGui.Button(label + "##hull-do"))
                        act();
                    ImGui.EndDisabled();
                    DesignerUiHooks.Item("hull-do:" + label);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip(tip);
                    ImGui.SameLine();
                }
                Do("Roll", "Turn it 45 degrees about its joint (R; Shift+R the other way).", !part.Inside, () => Commit(HullEdits.Roll(For(id), id, ImGui.GetIO().KeyShift ? -45 : 45)));
                if (node.ParentId == null)
                    Do("Tilt", "Turn it over a quarter, with all it holds: a disk from upright to level (F; Shift+F the other way).", true, () => Flip(id));
                else
                    Do("Flip", part.Section?.Atb.Shape == HullSectionAtb.Disk ? "Hold it by its other face, or by its rim (F)."
                        : part.Section != null ? "Hold it by its other end (F)." : "Stand it on another of its sides (F).", !part.Inside, () => Flip(id));
                if (twins > 1)
                    Do("Separate", "Make each of the copies a part of its own, to be moved one by one.", true, () => Commit(HullEdits.Ungroup(_spec, id)));
                Do("Remove", part.Section != null ? "Take it out of the design, with what is in and on it (Delete)." : "Take it out of the design (Delete).", true, () => TakeOut(id));
                ImGui.NewLine();
                if (part.Section != null)
                    Contents(part);
            }
            else
            {
                Kit.Wrapped("Click a part to turn or remove it, and a chosen section again for what is inside it.", Kit.Muted);
                ImGui.Dummy(new Vector2(1, ImGui.GetFrameHeight()));
            }
            if (_status != "")
                Kit.Wrapped(_status, _statusBad ? Kit.Warning : Kit.Muted);
        }

        /// <summary>How full a section is, and what is in it: a click chooses it.</summary>
        void Contents(HullPart3D section)
        {
            double used = _assembly!.UsedOf(section.Id);
            var inside = _assembly.Parts.Where(p => p.Inside && p.Node.ParentId == section.Id).ToList();
            if (inside.Count == 0)
            {
                Kit.Wrapped("Empty: drag tanks, cabins and other inside parts into it.", Kit.Muted);
                return;
            }
            ImGui.AlignTextToFramePadding();
            // TextColored would take the % for a format.
            ImGui.PushStyleColor(ImGuiCol.Text, used > 1 + 1e-9 ? Kit.Warning : Kit.Muted);
            ImGui.TextUnformatted($"{used:0%} full:");
            ImGui.PopStyleColor();
            float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            foreach (var group in inside.GroupBy(p => p.Design))
            {
                string label = group.Count() > 1 ? $"{group.Count()} x {group.Key.Name}" : group.Key.Name;
                ImGui.SameLine();
                if (ImGui.GetCursorScreenPos().X + ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2 > right)
                    ImGui.NewLine();
                if (ImGui.SmallButton($"{label}##inside{group.First().Id}"))
                    _selected = group.First().Id;
            }
        }
    }
}
