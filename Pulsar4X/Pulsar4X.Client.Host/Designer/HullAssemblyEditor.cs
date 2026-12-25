using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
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
    /// The ship designer's 3D assembly view, for a design built on hull mounts (docs/plans/hull-mounts.md). A part dragged from the parts
    /// list, or picked up in the view with everything it holds, snaps to the free mount point under the mouse and is joined there when
    /// let go. The design's <see cref="Pulsar4X.Ships.ShipDesign.Hull"/> is changed only through <see cref="Spec"/>, which the window
    /// copies to the design and its parts list when <see cref="Display"/> says it changed.
    /// </summary>
    public sealed class HullAssemblyEditor
    {
        /// <summary>The drag-and-drop payload of a part dragged from the parts list; the part itself is in <see cref="DraggedPart"/>.</summary>
        public const string PartPayload = "SHIP_HULL_PART";

        /// <summary>The part a <see cref="PartPayload"/> carries.</summary>
        public static ComponentDesign? DraggedPart;

        /// <summary>How near (pixels) a free mount point takes the dragged part.</summary>
        const float SnapPx = 46;

        /// <summary>How far (pixels) the mouse goes with the button down before a press on a part is a drag.</summary>
        const float DragPx = 5;

        const int MaxUndo = 100;

        readonly XRayRenderer _xray = new();
        readonly XRayRaster _raster = new();
        readonly XRayCamera _camera = new();
        readonly XRayOptions _options = new() { HullColour = XRayHullColour.Plain, ModuleAlpha = 0.96f, ShowCallouts = false, ShowHullWire = false };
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

        // A drag under way: what is dragged, as an assembly of its own hung from the part in hand, and the ship without it.
        sealed class Drag
        {
            public required HullAssembly Held;
            public required int Id;
            public required HullAssembly Rest;
            /// <summary>The spec with the held parts in it, loose: what a drop joins.</summary>
            public required ShipHullSpec Whole;
            public required HullPose Start;
            public bool FromList;
            public double RollDeg;
            public int PointStep;
            public Vector3 Grab;
        }

        sealed record Target(HullPart3D Onto, MountPoint Point, MountPoint Own);

        Drag? _drag;
        Target? _target;
        HullPose _ghostPose = HullPose.Identity;
        bool _tight;
        // A press on a part, not yet a drag.
        (int Id, Vector2 At, Vector3 Hit)? _press;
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

        /// <summary>The hull worked out; null only before <see cref="Open"/>.</summary>
        public HullAssembly? Assembly => _assembly;

        /// <summary>The component design of the selected part, for the inspector.</summary>
        public string? SelectedDesignId => _selected is int id ? _assembly?.Find(id)?.Design.UniqueID : null;

        /// <summary>The selected part's slot on the ship, for the design's list.</summary>
        public string? SelectedSlotId => _selected is int id ? _assembly?.Find(id)?.SlotId : null;

        /// <summary>What keeps a ship from being built on this hull (loose parts), and what is only worth a look.</summary>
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
            _drag = null;
            _press = null;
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
            Toolbar();
            float strip = ImGui.GetFrameHeightWithSpacing() * 2 + ImGui.GetTextLineHeight() + ImGui.GetTextLineHeightWithSpacing() * 2 + ImGui.GetStyle().WindowPadding.Y * 2;
            float top = ImGui.GetFrameHeightWithSpacing();
            Canvas(new Vector2(Math.Max(60, size.X), Math.Max(80, size.Y - strip - top - ImGui.GetStyle().ItemSpacing.Y)));
            if (ImGui.BeginChild("hull-selected", new Vector2(size.X, 0), ImGuiChildFlags.Borders))
                SelectedStrip();
            ImGui.EndChild();
            return !ReferenceEquals(before, _spec);
        }

        void Toolbar()
        {
            if (ImGui.SmallButton("Front##hull"))
                _camera.SetView(0f, 8f);
            ImGui.SameLine();
            if (ImGui.SmallButton("Side##hull"))
                _camera.SetView(90f, 5f);
            ImGui.SameLine();
            if (ImGui.SmallButton("Top##hull"))
                _camera.SetView(90f, 85f);
            ImGui.SameLine();
            if (ImGui.SmallButton("Whole ship##hull"))
                _frameNext = true;
            ImGui.SameLine(0, 16);
            ImGui.BeginDisabled(_undo.Count == 0);
            if (ImGui.SmallButton("Undo##hull"))
                Step(_undo, _redo);
            ImGui.EndDisabled();
            DesignerUiHooks.Item("hull-undo");
            ImGui.SameLine();
            ImGui.BeginDisabled(_redo.Count == 0);
            if (ImGui.SmallButton("Redo##hull"))
                Step(_redo, _undo);
            ImGui.EndDisabled();
            ImGui.SameLine(0, 16);
            ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X, 30, 100));
            DotSlider.SliderFloat("##hull-parts-alpha", ref _options.ModuleAlpha, 0.2f, 1f, "");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("How solid the parts are drawn.");
        }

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
                    if (_drag is not { FromList: true } || _drag.Held.Parts[0].Design != part)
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
            if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && Pick(io.MousePos) == null)
                _frameNext = true;
            if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                var hit = Pick(io.MousePos);
                if (hit?.Id != _selected)
                    _status = "";
                _selected = hit?.Id;
                _press = hit is { } h ? (h.Id, io.MousePos, h.At) : null;
            }
            if (active && _press is { } press && _drag == null && (io.MousePos - press.At).Length() > DragPx)
                PickUp(press.Id, press.Hit);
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
                _press = null;
                _cancelled = false;
            }
            Keys(hovered);

            // A ship grown out of the view is brought back into it, so the next part has somewhere to go.
            if (_checkView && _drag == null)
            {
                _checkView = false;
                _frameNext |= _selected is int on && _assembly!.Find(on) is { } added && added.Points.Any(p => !_camera.Project(V(added.Pose.Place(p.Position)), out var at, out _)
                    || at.X < origin.X + SnapPx || at.Y < origin.Y + SnapPx || at.X > origin.X + canvas.X - SnapPx || at.Y > origin.Y + canvas.Y - SnapPx);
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
            object built = (key, _camera.Target, _camera.Yaw, _camera.Pitch, _camera.Distance, origin, canvas, _options.ModuleAlpha);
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
            if (_drag != null)
            {
                if (ImGui.IsKeyPressed(ImGuiKey.R, false))
                    _drag.RollDeg += shift ? -45 : 45;
                if (ImGui.IsKeyPressed(ImGuiKey.F, false))
                    _drag.PointStep++;
                if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
                {
                    _drag = null;
                    _press = null;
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
                    Commit(HullEdits.Roll(_spec, id, shift ? -45 : 45));
                else if (ImGui.IsKeyPressed(ImGuiKey.F, false))
                    Flip(id);
                else if (ImGui.IsKeyPressed(ImGuiKey.Delete, false) || ImGui.IsKeyPressed(ImGuiKey.Backspace, false))
                    TakeOut(id);
            }
        }

        // ---- picking parts up and putting them down ----

        void PickUpNew(ComponentDesign part)
        {
            int id = HullEdits.NextId(_spec);
            var node = new ShipHullNode(id, part.UniqueID) { Loose = HullPose.Identity.ToSpec() };
            Func<string, ComponentDesign?> designOf = d => d == part.UniqueID ? part : _designOf(d);
            if (HullAssembly.Build(new ShipHullSpec(new[] { node }), designOf, _data, out _) is not { } held)
                return;
            _designOf = designOf;
            _drag = new Drag { Held = held, Id = id, Rest = _assembly!, Whole = HullEdits.Add(_spec, node), Start = HullPose.Identity, FromList = true, Grab = _camera.Target };
        }

        /// <summary>Picks a part up with all it holds. One of a group lying loose brings its whole group, hung from the part in hand.</summary>
        void PickUp(int id, Vector3 grab)
        {
            var from = _assembly!;
            int root = id;
            while (from.Find(root)!.Node.ParentId is int up)
                root = up;
            bool loose = from.Roots.Count() > 1 && root != MainRoot(from);
            var spec = loose ? HullEdits.Reroot(from, id) : from.Find(id)!.Node.ParentId == null ? _spec : HullEdits.Loosen(_spec, id, from.Find(id)!.Pose);
            var ids = HullEdits.Subtree(spec, id);
            if (ids.Count == spec.Nodes.Count && spec.Nodes.Count > 1)
            {
                // The part the ship hangs from: it comes out alone, and what it held stays, hung from the next part.
                spec = HullEdits.Remove(from, id);
                spec = HullEdits.Add(spec, from.Find(id)!.Node);
                ids = new HashSet<int> { id };
            }
            var rest = HullAssembly.Build(HullEdits.RemoveAll(spec, ids), _designOf, _data, out _);
            var held = HullAssembly.Build(new ShipHullSpec(spec.Nodes.Where(n => ids.Contains(n.Id)).ToList()), _designOf, _data, out _);
            if (rest == null || held == null)
                return;
            _drag = new Drag { Held = held, Id = id, Rest = rest, Whole = spec, Start = from.Find(id)!.Pose, Grab = grab };
        }

        static int MainRoot(HullAssembly a) => a.Roots.OrderByDescending(r => HullEdits.Subtree(a.Spec, r.Id).Count).ThenBy(r => r.Id).First().Id;

        /// <summary>Where the parts in hand would go with the mouse here: onto the mount point it is at, or loose under it.</summary>
        void Follow(Vector2 mouse)
        {
            var drag = _drag!;
            var part = drag.Held.Find(drag.Id)!;
            var free = part.Points.Where(p => drag.Held.IsFree(drag.Id, p.Id)).ToList();
            // Of the part under the mouse, its nearest free point; else the nearest free point of all, when it is near.
            var under = Hit(drag.Rest, mouse)?.Id;
            _target = null;
            double best = double.MaxValue;
            foreach (var (onto, point) in drag.Rest.FreePoints())
            {
                if (free.Count == 0 || !MountPoints.CanJoin(part.Design, onto.Design) || !_camera.Project(V(onto.Pose.Place(point.Position)), out var at, out float depth))
                    continue;
                double off = (at - mouse).Length();
                if (onto.Id != under && off > SnapPx)
                    continue;
                // A point facing away behind one facing the eye is not the one meant.
                if (Vector3.Dot(V(onto.Pose.Turn(point.Normal)), _camera.Eye - V(onto.Pose.Place(point.Position))) < 0)
                    off += 6;
                off += depth * 1e-3;
                if (off >= best)
                    continue;
                best = off;
                var own = HullEdits.PointFor(drag.Start, free, onto, point)!;
                own = free[(free.IndexOf(own) + drag.PointStep) % free.Count];
                _target = new Target(onto, point, own);
            }
            if (_target is { } t)
                _ghostPose = HullPose.Joined(t.Onto.Pose, t.Point, t.Own, ((drag.RollDeg % 360) + 360) % 360);
            else
            {
                // Under the mouse, in the plane across the view that it was picked up in.
                var ray = _camera.RayThrough(mouse);
                float toPlane = Vector3.Dot(drag.Grab - _camera.Eye, _camera.Forward) / Math.Max(1e-3f, Vector3.Dot(ray, _camera.Forward));
                var hand = _camera.Eye + ray * toPlane;
                _ghostPose = drag.FromList ? drag.Start with { Position = D(hand) } : drag.Start.Moved(D(hand - drag.Grab));
            }
            _tight = _target != null && Ghosts().Any(g => drag.Rest.Parts.Any(o => o.Id != _target.Onto.Id && HullAssembly.Overlap(g, o)));
        }

        /// <summary>The parts in hand where they would go.</summary>
        IEnumerable<HullPart3D> Ghosts()
        {
            var start = _drag!.Held.Find(_drag.Id)!.Pose;
            foreach (var p in _drag.Held.Parts)
                yield return p with
                {
                    Pose = new HullPose(_ghostPose.Place(start.Unturn(p.Pose.Position - start.Position)), _ghostPose.Turn(start.Unturn(p.Pose.Fore)), _ghostPose.Turn(start.Unturn(p.Pose.Up))),
                };
        }

        void Drop()
        {
            var drag = _drag!;
            _drag = null;
            _press = null;
            string name = drag.Held.Find(drag.Id)!.Design.Name;
            bool first = drag.Rest.Parts.Count == 0;
            bool done = _target is { } t
                ? Commit(HullEdits.Join(drag.Whole, drag.Id, t.Own.Id, t.Onto.Id, t.Point.Id, ((drag.RollDeg % 360) + 360) % 360))
                : Commit(HullEdits.Loosen(drag.Whole, drag.Id, first ? HullPose.Identity : _ghostPose));
            if (!done)
                return;
            _selected = drag.Id;
            _checkView = drag.FromList;
            if (_target is { } on)
                SetStatus(_tight ? $"{name} is on {on.Onto.Design.Name}, but runs into another part." : $"{name} attached to {on.Onto.Design.Name}.", _tight);
            else if (first)
                SetStatus(MountPoints.IsMount(drag.Held.Parts[0].Design) ? "Now drag a component onto a mount point." : "Now drag a hull mount onto either end of it.");
            else if (drag.FromList)
                SetStatus($"{name} is loose. Drag it onto a free mount point to attach it.", true);
            else
                SetStatus("The ship is in pieces. Drag either piece onto a free mount point of the other to join them.", true);
        }

        void TakeOut(int id)
        {
            string name = _assembly!.Find(id)!.Design.Name;
            var held = _spec.Nodes.Where(n => n.ParentId == id).ToList();
            if (Commit(HullEdits.Remove(_assembly, id)))
                SetStatus(held.Count > 0 ? $"{name} taken out. What it held is loose until it is attached again." : $"{name} taken out.");
        }

        /// <summary>Turns the part end for end: joined by its next free point.</summary>
        void Flip(int id)
        {
            var part = _assembly!.Find(id)!;
            if (part.Node is not { ParentId: int parentId } node)
            {
                Commit(HullEdits.Loosen(_spec, id, part.Pose with { Fore = -part.Pose.Fore }));
                return;
            }
            var points = part.Points.Where(p => p.Id == node.Point || _assembly.IsFree(id, p.Id)).ToList();
            if (points.Count < 2)
            {
                SetStatus($"{part.Design.Name} has no other free point to be held by.", true);
                return;
            }
            var next = points[(points.FindIndex(p => p.Id == node.Point) + 1) % points.Count];
            Commit(HullEdits.Join(_spec, id, next.Id, parentId, node.ParentPoint!, node.RollDeg));
        }

        // ---- picking with the mouse ----

        static readonly ConditionalWeakTable<ComponentDesign, List<SolidMeshes.SolidTri>> Meshes = new();

        List<SolidMeshes.SolidTri> MeshOf(ComponentDesign design) => Meshes.GetValue(design, d =>
        {
            var tris = new List<SolidMeshes.SolidTri>();
            var rims = new List<(Vector3, Vector3)>();
            foreach (var s in HullShipModel.SolidsOf(d, _data!))
                SolidMeshes.Tessellate(s, 0, tris, rims, 8);
            return tris;
        });

        (int Id, Vector3 At)? Pick(Vector2 mouse) => Hit(_assembly!, mouse);

        /// <summary>The nearest part of <paramref name="ship"/> under the mouse, by its drawn faces, and where.</summary>
        (int Id, Vector3 At)? Hit(HullAssembly ship, Vector2 mouse)
        {
            Vector3 eye = _camera.Eye, ray = _camera.RayThrough(mouse);
            (int, Vector3)? found = null;
            float nearest = float.MaxValue;
            foreach (var p in ship.Parts)
            {
                // The ray in the part's own frame, against the ball round it first.
                var from = V(p.Pose.Unturn(D(eye) - p.Pose.Position));
                var along = V(p.Pose.Unturn(D(ray)));
                float radius = (float)p.SizeM.Length * 0.55f, closest = -Vector3.Dot(from, along);
                if ((from + along * closest).Length() > radius || closest + radius < 0)
                    continue;
                foreach (var t in MeshOf(p.Design))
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
            object key = _drag == null ? _spec : (_drag.Rest.Spec, _drag.Id, _ghostPose, _target != null, _tight);
            if (_model != null && (ReferenceEquals(key, _modelKey) || _drag != null && Equals(key, _modelKey)))
                return (_model, _modelKey!);
            var model = HullShipModel.Of(_drag?.Rest ?? _assembly!, _data!);
            if (_drag != null)
            {
                string colour = _target == null ? "GhostLoose" : _tight ? "GhostTight" : "GhostGood";
                model = model with { Modules = model.Modules.Concat(Ghosts().Select(g => HullShipModel.Module("ghost" + g.Id, g.Design, g.Pose, g.SizeM, _data!, colour))).ToList() };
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

            // The free mount points: those of the hull mounts, and, while a mount is in hand, the components' ends it could go on.
            var held = _drag?.Held.Find(_drag.Id)?.Design;
            foreach (var (part, point) in ship.FreePoints())
            {
                bool mount = MountPoints.IsMount(part.Design);
                bool takes = held != null && MountPoints.CanJoin(held, part.Design);
                if (held == null ? !mount && _selected != part.Id : !takes)
                    continue;
                var at = part.Pose.Place(point.Position);
                if (!_camera.Project(V(at), out var p, out _))
                    continue;
                bool away = Vector3.Dot(V(part.Pose.Turn(point.Normal)), _camera.Eye - V(at)) < 0;
                bool on = _target is { } t && _drag != null && t.Onto.Id == part.Id && t.Point.Id == point.Id;
                var colour = on ? Kit.Success : held != null ? Kit.Accent : Kit.Muted;
                float r = on ? 8 : held != null ? 6 : 4;
                uint col = Kit.U32(Kit.Alpha(colour, away && !on ? 0.4f : 1f));
                // A short stalk shows which way it faces.
                double stalk = Math.Max(0.4, _camera.Distance * 0.025);
                if (_camera.Project(V(at + part.Pose.Turn(point.Normal) * stalk), out var tip, out _))
                    draw.AddLine(p, tip, col, 2f);
                draw.AddCircleFilled(p, r, col);
                draw.AddCircle(p, r + 1, Kit.U32(Kit.Canvas), 0, 1.5f);
                DesignerUiHooks.Box($"hull-point:{part.Id}:{point.Id}", p - new Vector2(3), p + new Vector2(3));
            }
            foreach (var part in ship.Parts)
                if (DesignerUiHooks.Recording && _camera.Project(V(part.Pose.Position), out var middle, out _))
                    DesignerUiHooks.Box("hull-part:" + part.Id, middle - new Vector2(2), middle + new Vector2(2));

            var help = _drag != null
                ? new[] { "Let go on a mount point to attach it", "R: roll", "F: other end", "Esc: put it back" }
                : ship.Parts.Count == 0 ? Array.Empty<string>() : new[] { "Drag a part: move it", "drag off the ship: pan", "right drag: orbit", "wheel: zoom" };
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
            if (_drag == null && hovered && Pick(ImGui.GetMousePos()) is { } under)
                draw.AddText(new Vector2(origin.X + 8, line.Y + 18), white, ship.Find(under.Id)!.Design.Name);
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
                string[] lines = { "Drag a part from the Parts list to here to start.", "Then a Ring Mount onto either end of it, then the next part onto the ring." };
                for (int i = 0; i < lines.Length; i++)
                    draw.AddText(origin + new Vector2((canvas.X - ImGui.CalcTextSize(lines[i]).X) / 2, canvas.Y / 2 - 20 + 22 * i), i == 0 ? white : Kit.U32(Kit.Muted), lines[i]);
            }
        }

        /// <summary>The edges of the box round a part, turned with it.</summary>
        void Box(ImDrawListPtr draw, HullPart3D part, uint colour, float width)
        {
            var half = part.SizeM * 0.5;
            Vector2? Corner(int k) => _camera.Project(V(part.Pose.Place(new Vec3d(half.X * ((k & 1) != 0 ? 1 : -1), half.Y * ((k & 2) != 0 ? 1 : -1), half.Z * ((k & 4) != 0 ? 1 : -1)))), out var p, out _) ? p : null;
            for (int k = 0; k < 8; k++)
                foreach (int bit in new[] { 1, 2, 4 })
                    if ((k & bit) == 0 && Corner(k) is { } a && Corner(k | bit) is { } b)
                        draw.AddLine(a, b, colour, width);
        }

        void SelectedStrip()
        {
            if (_selected is int id && _assembly!.Find(id) is { } part)
            {
                bool held = part.Node.ParentId != null;
                string where = held ? $"on {_assembly.Find(part.Node.ParentId!.Value)!.Design.Name}, {part.Node.ParentPoint} point"
                    : _assembly.Roots.Count() == 1 || part.Id == MainRoot(_assembly) ? "the ship hangs from it" : "loose";
                ImGui.Text(part.Design.Name);
                ImGui.SameLine();
                ImGui.TextDisabled($"{where}   {part.SizeM.X:0.#} x {part.SizeM.Y:0.#} x {part.SizeM.Z:0.#} m");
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
                int matching = HullEdits.FreeMatching(_assembly, id).Count;
                Do("Roll", "Turn it 45 degrees about its joint (R; Shift+R the other way).", true, () => Commit(HullEdits.Roll(_spec, id, ImGui.GetIO().KeyShift ? -45 : 45)));
                Do("Flip", "Hold it by its other end (F).", true, () => Flip(id));
                Do("Detach", "Let it go, with everything it holds. It stays where it is.", held, () => Commit(HullEdits.Loosen(_spec, id, part.Pose)));
                Do(matching > 0 ? $"Fill {matching} matching" : "Fill matching", "Put a copy of it, and of all it holds, on every free mount point like the one it is on.", matching > 0, () =>
                {
                    if (!Commit(HullEdits.FillMatching(_assembly!, id)))
                        return;
                    _frameNext = true;
                    SetStatus($"{matching} more {part.Design.Name} attached.");
                });
                Do("Remove", "Take it out of the design (Delete).", true, () => TakeOut(id));
                ImGui.NewLine();
            }
            else
            {
                ImGui.TextDisabled("Click a part to turn, detach or remove it.");
                ImGui.Dummy(new Vector2(1, ImGui.GetFrameHeight()));
            }
            if (_status != "")
                Kit.Wrapped(_status, _statusBad ? Kit.Warning : Kit.Muted);
        }
    }
}
