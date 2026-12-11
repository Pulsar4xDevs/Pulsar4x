using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

/// <summary>
/// Rule-based, deterministic plan-view ship layout. Plan view: +X fore, -X aft, +Y port, -Y starboard, metres.
/// <para>Stages:</para>
/// <list type="number">
/// <item>Classify every slot (internal, surface, external, straddle), its allowed faces and clear arc (<see cref="LayoutRules"/>).</item>
/// <item>Lay the internal spine fore to aft in the style's CoreOrderForeToAft, engines always aft-most. In each section the most
/// protected slot sits on the centreline and the rest stack outward, alternating port and starboard.</item>
/// <item>Wrap a convex armor outline round the internals with BulkheadGapM clearance plus the armor (and the spaced-armor skin).</item>
/// <item>Place straddlers across the armor line: aft and fore in centred rows, port and starboard along the sides.</item>
/// <item>Place surface and external slots outside the hull on their faces, clear of every arc; port/starboard pairs mirror when Symmetric.</item>
/// <item>Place mounted slots against their targets.</item>
/// </list>
/// <para>Pinned slots keep their placement; the rest flow around them. Inputs are sorted by SlotId (ordinal) first and no randomness
/// is used, so the same inputs in any order give the same layout.</para>
/// </summary>
public sealed class AutoLayoutSolver
{
    public AutoLayoutSolver(LayoutSettings? settings = null)
    {
        Settings = settings ?? LayoutSettings.Default;
    }

    public LayoutSettings Settings { get; }

    /// <summary>
    /// Lays out <paramref name="slots"/> on <paramref name="hull"/> in <paramref name="style"/>.
    /// When <paramref name="previous"/> is given the result's LayoutVersion is one more than its, and pinned slots without their own
    /// <see cref="LayoutSlotInput.PinnedPlacement"/> keep the previous placement.
    /// </summary>
    public ShipLayout Solve(IReadOnlyList<LayoutSlotInput> slots, LayoutHullInput hull, ResolvedLayoutStyle style, ShipLayout? previous = null)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(hull);
        ArgumentNullException.ThrowIfNull(style);
        if (!(hull.DiameterM > 0))
            throw new ArgumentOutOfRangeException(nameof(hull), hull.DiameterM, "Hull diameter must be above zero.");
        return new Run(Settings, slots, hull, style, previous).Execute();
    }

    private sealed class Item
    {
        public Item(LayoutSlotInput input) { Input = input; }

        public LayoutSlotInput Input { get; }
        public string Id => Input.SlotId;
        public LayoutMountKind Kind;
        public LayoutFace Faces;
        public double Length;
        public double Width;
        public int Rotation;
        public RectM? Rect;
        public bool IsPinned;
        public bool IsMount;
        public LayoutFace Face;
        /// <summary>Set on the port item of a mirrored pair: its starboard twin.</summary>
        public Item? Twin;
        public bool IsTwin;
    }

    private sealed class Run
    {
        private readonly LayoutSettings _s;
        private readonly LayoutHullInput _hull;
        private readonly ResolvedLayoutStyle _style;
        private readonly ShipLayout? _previous;
        private readonly List<Item> _items;
        private readonly Dictionary<string, Item> _byId = new(StringComparer.Ordinal);
        private readonly double _sliceDepth;
        private readonly double _gap;
        private readonly double _armor;

        // Everything placed so far: footprints and clear-arc regions.
        private readonly List<RectM> _rects = new();
        private readonly List<Polygon2> _arcs = new();

        // Outline parameters, set in stage 3.
        private double _aftX, _foreX, _halfY, _chamfer;
        private Polygon2 _outline = null!;
        private Polygon2? _skin;
        private RectM _skinBox;

        public Run(LayoutSettings settings, IReadOnlyList<LayoutSlotInput> slots, LayoutHullInput hull, ResolvedLayoutStyle style, ShipLayout? previous)
        {
            _s = settings;
            _hull = hull;
            _style = style;
            _previous = previous;
            _sliceDepth = LayoutRules.SliceDepthM(hull.DiameterM);
            _gap = Math.Max(0, style.BulkheadGapM);
            _armor = Math.Max(0, hull.ArmorThicknessM);
            _items = slots.OrderBy(s => s.SlotId, StringComparer.Ordinal).Select(s => new Item(s)).ToList();
            foreach (var item in _items)
            {
                if (string.IsNullOrEmpty(item.Id))
                    throw new ArgumentException("Every slot needs a SlotId.", nameof(slots));
                if (!_byId.TryAdd(item.Id, item))
                    throw new ArgumentException($"Slot id '{item.Id}' appears twice.", nameof(slots));
                if (!(item.Input.VolumeM3 >= 0))
                    throw new ArgumentException($"Slot '{item.Id}' has a negative or undefined volume.", nameof(slots));
            }
        }

        public ShipLayout Execute()
        {
            Classify();
            Pin();
            MarkMounts();

            var internals = _items.Where(i => !i.IsPinned && !i.IsMount && i.Kind == LayoutMountKind.Internal).ToList();
            var exposed = _items.Where(i => !i.IsPinned && !i.IsMount && i.Kind != LayoutMountKind.Internal).ToList();

            var box = LayInternals(internals);
            AssignFaces(exposed);
            BuildOutline(box, exposed);
            PlaceRow(exposed, LayoutFace.Aft);
            PlaceRow(exposed, LayoutFace.Fore);
            PlaceSideStraddlers(exposed);
            // Mounts on internals and straddlers go on before the externals, so the externals flow around them too.
            PlaceMounts(final: false);
            PlaceExternals(exposed);
            PlaceMounts(final: true);

            var placements = _items.Select(i => new SlotPlacement
            {
                SlotId = i.Id,
                ComponentDesignId = i.Input.ComponentDesignId,
                RectM = i.Rect!.Value,
                RotationDeg = i.Rotation,
                Side = LayoutRules.SideOf(i.Rect!.Value, _outline, _s.AreaToleranceM2),
                MountedOnSlotId = i.Input.MountedOnSlotId,
                Pinned = i.Input.Pinned,
            }).ToList();

            return new ShipLayout
            {
                LayoutVersion = (_previous?.LayoutVersion ?? 0) + 1,
                StyleId = _style.Id,
                Slots = placements,
                ArmorOutlineM = _outline,
                SpacedArmorOutlineM = _skin,
                SliceDepthM = _sliceDepth,
                SliceAreaScale = _s.SliceAreaScale,
            };
        }

        // ---- Stage 1: classify and size ----

        private void Classify()
        {
            foreach (var item in _items)
            {
                item.Kind = LayoutRules.ClassifyKind(item.Input);
                item.Faces = LayoutRules.AllowedFaces(item.Input, _style);
                double area = LayoutRules.SliceAreaM2(item.Input.VolumeM3, _sliceDepth, _s.SliceAreaScale);
                double preferred = item.Input.PreferredLengthM ?? 0;
                if (preferred > 0)
                {
                    item.Length = preferred;
                    item.Width = area / preferred;
                }
                else
                {
                    double aspect = item.Input.AspectHint > 0 ? item.Input.AspectHint : 1.0;
                    item.Length = Math.Sqrt(area * aspect);
                    item.Width = Math.Sqrt(area / aspect);
                }
            }
        }

        private void Pin()
        {
            foreach (var item in _items.Where(i => i.Input.Pinned))
            {
                var previous = _previous?.Find(item.Id);
                RectM? rect = item.Input.PinnedPlacement?.RectM ?? previous?.RectM;
                if (rect == null)
                    continue; // Nothing to keep yet: lay it out normally this time.
                item.Rect = rect;
                item.Rotation = item.Input.PinnedPlacement?.RotationDeg ?? previous!.RotationDeg;
                item.IsPinned = true;
                AddPlaced(item, rect.Value, LayoutFace.None);
            }
        }

        /// <summary>A slot is laid against its target when the target exists, is not itself, and the mount chain has no loop.</summary>
        private void MarkMounts()
        {
            foreach (var item in _items.Where(i => !i.IsPinned && i.Input.MountedOnSlotId != null))
            {
                if (!_byId.TryGetValue(item.Input.MountedOnSlotId!, out var target) || target == item)
                    continue;
                var seen = new HashSet<Item> { item };
                var current = target;
                bool loop = false;
                while (!current.IsPinned && current.Input.MountedOnSlotId != null
                       && _byId.TryGetValue(current.Input.MountedOnSlotId, out var next))
                {
                    if (!seen.Add(current))
                    {
                        loop = true;
                        break;
                    }
                    current = next;
                }
                item.IsMount = !loop;
            }
        }

        // ---- Stage 2: internal spine ----

        private int SectionRank(CoreCategory category)
        {
            if (category == CoreCategory.Engines)
                return int.MaxValue;
            int index = -1;
            for (int i = 0; i < _style.CoreOrderForeToAft.Count; i++)
            {
                if (_style.CoreOrderForeToAft[i] == category)
                {
                    index = i;
                    break;
                }
            }
            return index >= 0 ? index : 1000 + (int)category;
        }

        private RectM? LayInternals(List<Item> internals)
        {
            double totalArea = internals.Sum(i => i.Length * i.Width);
            double innerD = _hull.DiameterM - 2 * (_armor + _gap);
            double width;
            if (_hull.LengthHintM is > 0)
                width = totalArea / Math.Max(_hull.LengthHintM.Value - 2 * (_armor + _gap), 1e-9);
            else
                width = Math.Sqrt(totalArea / (_style.TargetAspect > 0 ? _style.TargetAspect : 1.0));
            if (innerD > 0)
                width = Math.Min(width, innerD);
            foreach (var item in internals)
                width = Math.Max(width, Math.Min(item.Length, item.Width));
            foreach (var item in internals)
            {
                if (item.Width > width + _s.DistanceToleranceM && item.Length <= width + _s.DistanceToleranceM)
                {
                    (item.Length, item.Width) = (item.Width, item.Length);
                    item.Rotation = 90;
                }
            }

            // Sections in spine order; inside a section, most protected first, then biggest, then by id.
            var sections = internals
                .GroupBy(i => (SectionRank(i.Input.Category), (int)i.Input.Category))
                .OrderBy(g => g.Key.Item1).ThenBy(g => g.Key.Item2)
                .Select(g => g.OrderBy(i => i, Comparer<Item>.Create((a, b) => LayoutRules.CompareProtection(a.Input, b.Input, _style)))
                    .ThenByDescending(i => i.Length * i.Width)
                    .ThenBy(i => i.Id, StringComparer.Ordinal)
                    .ToList())
                .ToList();

            // Pack each section into rows no wider than the width budget. Each row: (items, y offsets, first row of its section).
            var rows = new List<(List<Item> Items, List<double> Ys, bool NewSection)>();
            foreach (var section in sections)
            {
                bool first = true;
                List<Item>? rowItems = null;
                List<double>? ys = null;
                double port = 0, starboard = 0;
                foreach (var item in section)
                {
                    double spacing = _s.InternalSpacingM;
                    if (rowItems != null && port + starboard + spacing + item.Width > width + _s.DistanceToleranceM)
                    {
                        rows.Add((rowItems, ys!, first));
                        first = false;
                        rowItems = null;
                    }
                    if (rowItems == null)
                    {
                        rowItems = new List<Item> { item };
                        ys = new List<double> { 0 };
                        port = starboard = item.Width / 2;
                        continue;
                    }
                    rowItems.Add(item);
                    if (port <= starboard)
                    {
                        ys!.Add(port + spacing + item.Width / 2);
                        port += spacing + item.Width;
                    }
                    else
                    {
                        ys!.Add(-(starboard + spacing + item.Width / 2));
                        starboard += spacing + item.Width;
                    }
                }
                if (rowItems != null)
                    rows.Add((rowItems, ys!, first));
            }

            double totalLength = 0;
            for (int r = 0; r < rows.Count; r++)
            {
                totalLength += rows[r].Items.Max(i => i.Length);
                if (r > 0)
                    totalLength += rows[r].NewSection ? _gap : _s.InternalSpacingM;
            }

            // Fore to aft, centred on X = 0 when nothing is pinned. A row that would hit a pinned slot moves aft past it.
            var pinnedRects = _items.Where(i => i.IsPinned).Select(i => i.Rect!.Value).ToList();
            double cursor = totalLength / 2;
            for (int r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                if (r > 0)
                    cursor -= row.NewSection ? _gap : _s.InternalSpacingM;
                double rowLength = row.Items.Max(i => i.Length);
                while (true)
                {
                    double centreX = cursor - rowLength / 2;
                    double pushTo = double.PositiveInfinity;
                    for (int k = 0; k < row.Items.Count; k++)
                    {
                        var rect = new RectM(centreX, row.Ys[k], row.Items[k].Length, row.Items[k].Width);
                        foreach (var pinned in pinnedRects)
                        {
                            if (pinned.Expanded(_gap).OverlapArea(rect) > _s.AreaToleranceM2)
                                pushTo = Math.Min(pushTo, pinned.MinX - _gap);
                        }
                    }
                    if (double.IsPositiveInfinity(pushTo))
                        break;
                    cursor = pushTo;
                }
                for (int k = 0; k < row.Items.Count; k++)
                {
                    var item = row.Items[k];
                    var rect = new RectM(cursor - rowLength / 2, row.Ys[k], item.Length, item.Width);
                    item.Rect = rect;
                    AddPlaced(item, rect, LayoutFace.None);
                }
                cursor -= rowLength;
            }

            RectM? box = null;
            foreach (var item in _items.Where(i => i.Rect != null && i.Kind == LayoutMountKind.Internal))
                box = box == null ? item.Rect!.Value : box.Value.Union(item.Rect!.Value);
            return box;
        }

        // ---- Faces for exposed slots ----

        private void AssignFaces(List<Item> exposed)
        {
            var used = new Dictionary<LayoutFace, int>
            {
                [LayoutFace.Port] = 0, [LayoutFace.Starboard] = 0, [LayoutFace.Fore] = 0, [LayoutFace.Aft] = 0,
            };
            var groups = exposed
                .OrderBy(i => i.Input.ComponentDesignId, StringComparer.Ordinal)
                .ThenBy(i => i.Id, StringComparer.Ordinal)
                .GroupBy(i => (i.Input.ComponentDesignId, i.Kind, i.Faces, i.Length, i.Width));
            foreach (var group in groups)
            {
                var members = group.ToList();
                if (members[0].Input.Category == CoreCategory.Engines && (members[0].Faces & LayoutFace.Aft) != 0)
                {
                    foreach (var m in members)
                        m.Face = LayoutFace.Aft;
                    continue;
                }
                if (_style.Symmetric && (members[0].Faces & LayoutFace.Both) == LayoutFace.Both)
                {
                    for (int k = 0; k + 1 < members.Count; k += 2)
                    {
                        members[k].Face = LayoutFace.Port;
                        members[k + 1].Face = LayoutFace.Starboard;
                        members[k].Twin = members[k + 1];
                        members[k + 1].IsTwin = true;
                    }
                    if (members.Count % 2 == 1)
                    {
                        var last = members[^1];
                        last.Face = (last.Faces & LayoutFace.Fore) != 0 ? LayoutFace.Fore
                            : (last.Faces & LayoutFace.Aft) != 0 ? LayoutFace.Aft
                            : LayoutFace.Port;
                    }
                    continue;
                }
                foreach (var m in members)
                {
                    LayoutFace best = LayoutFace.None;
                    foreach (var face in new[] { LayoutFace.Port, LayoutFace.Starboard, LayoutFace.Fore, LayoutFace.Aft })
                    {
                        if ((m.Faces & face) != 0 && (best == LayoutFace.None || used[face] < used[best]))
                            best = face;
                    }
                    m.Face = best == LayoutFace.None ? LayoutFace.Port : best;
                    used[m.Face]++;
                }
            }
        }

        // ---- Stage 3: armor outline ----

        private void BuildOutline(RectM? box, List<Item> exposed)
        {
            double f = Math.Clamp(_s.StraddleInsideFraction, 0, 1);
            var straddlers = exposed.Where(i => i.Kind == LayoutMountKind.Straddle).ToList();
            double aftDepth = straddlers.Where(i => i.Face == LayoutFace.Aft).Select(i => f * i.Length).DefaultIfEmpty(0).Max();
            double foreDepth = straddlers.Where(i => i.Face == LayoutFace.Fore).Select(i => f * i.Length).DefaultIfEmpty(0).Max();
            double sideDepth = straddlers.Where(i => i.Face is LayoutFace.Port or LayoutFace.Starboard).Select(i => f * i.Width).DefaultIfEmpty(0).Max();

            var inner = box ?? new RectM(0, 0, 0, 0);
            double halfInner = Math.Max(Math.Abs(inner.MinY), Math.Abs(inner.MaxY));
            double e = _gap + _armor;
            // The 45-degree corner cut keeps at least BulkheadGapM between the cut and the internal box corner.
            _chamfer = Math.Max(0, Math.Min(e, 2 * e - Math.Sqrt(2) * _gap));

            _aftX = inner.MinX - _gap - Math.Max(_armor, aftDepth);
            _foreX = inner.MaxX + _gap + Math.Max(_armor, foreDepth);
            _halfY = halfInner + _gap + Math.Max(_armor, sideDepth);
            _halfY = Math.Max(_halfY, RowWidth(straddlers, LayoutFace.Aft) / 2 + _chamfer);
            _halfY = Math.Max(_halfY, RowWidth(straddlers, LayoutFace.Fore) / 2 + _chamfer);
            _outline = LayoutRules.ChamferedOutline(_aftX, _foreX, _halfY, _chamfer);

            if (_style.SpacedArmor && _style.SpacedArmorGapM > 0)
            {
                double g = _style.SpacedArmorGapM;
                _skin = LayoutRules.ChamferedOutline(_aftX - g, _foreX + g, _halfY + g, _chamfer + g * (2 - Math.Sqrt(2)));
                _skinBox = RectM.FromMinMax(_aftX - g, -_halfY - g, _foreX + g, _halfY + g);
            }
            else
            {
                _skin = null;
                _skinBox = RectM.FromMinMax(_aftX, -_halfY, _foreX, _halfY);
            }

            // Pinned slots were placed before there was an outline to tell their face; now their arcs can be kept clear too.
            foreach (var item in _items.Where(i => i.IsPinned && i.Kind != LayoutMountKind.Internal))
            {
                var rect = item.Rect!.Value;
                var arc = LayoutRules.EffectiveArc(item.Input, item.Kind, rect, LayoutRules.FaceOf(rect, _outline), _s);
                if (arc != null)
                    _arcs.Add(LayoutRules.ArcPolygon(rect, arc.Value));
            }
        }

        private double RowWidth(List<Item> items, LayoutFace face)
        {
            var row = items.Where(i => i.Face == face).ToList();
            return row.Count == 0 ? 0 : row.Sum(i => i.Width) + _s.MountSpacingM * (row.Count - 1);
        }

        // ---- Stage 4: straddlers ----

        /// <summary>Aft or fore straddlers: one row across the belt line, centred on the centreline (a palindrome when Symmetric).</summary>
        private void PlaceRow(List<Item> exposed, LayoutFace face)
        {
            var row = exposed.Where(i => i.Kind == LayoutMountKind.Straddle && i.Face == face)
                .OrderBy(i => i.Input.ComponentDesignId, StringComparer.Ordinal)
                .ThenBy(i => i.Id, StringComparer.Ordinal)
                .ToList();
            if (row.Count == 0)
                return;
            if (_style.Symmetric)
            {
                var left = new List<Item>();
                var right = new List<Item>();
                var middle = new List<Item>();
                foreach (var group in row.GroupBy(i => (i.Input.ComponentDesignId, i.Width)))
                {
                    var members = group.ToList();
                    for (int k = 0; k + 1 < members.Count; k += 2)
                    {
                        left.Add(members[k]);
                        right.Add(members[k + 1]);
                    }
                    if (members.Count % 2 == 1)
                        middle.Add(members[^1]);
                }
                right.Reverse();
                row = left.Concat(middle).Concat(right).ToList();
            }

            double f = Math.Clamp(_s.StraddleInsideFraction, 0, 1);
            double total = row.Sum(i => i.Width) + _s.MountSpacingM * (row.Count - 1);
            double y = -total / 2;
            foreach (var item in row)
            {
                double centreX = face == LayoutFace.Aft
                    ? _aftX + f * item.Length - item.Length / 2
                    : _foreX - f * item.Length + item.Length / 2;
                var rect = new RectM(centreX, y + item.Width / 2, item.Length, item.Width);
                y += item.Width + _s.MountSpacingM;
                if (Blockers(rect, item, face, alongX: false).Count > 0)
                {
                    rect = Scan(v => new RectM(centreX, v, item.Length, item.Width), 0, -_halfY, _halfY, alongX: false, item, face, mirrored: false)
                           ?? rect;
                }
                item.Rect = rect;
                AddPlaced(item, rect, face);
            }
        }

        /// <summary>Port and starboard straddlers along the straight part of each side, fore first.</summary>
        private void PlaceSideStraddlers(List<Item> exposed)
        {
            double f = Math.Clamp(_s.StraddleInsideFraction, 0, 1);
            foreach (var item in exposed.Where(i => i.Kind == LayoutMountKind.Straddle && !i.IsTwin
                                                    && i.Face is LayoutFace.Port or LayoutFace.Starboard))
            {
                double sign = item.Face == LayoutFace.Port ? 1 : -1;
                double centreY = sign * (_halfY - f * item.Width + item.Width / 2);
                PlaceAlongSide(item, centreY);
            }
        }

        // ---- Stage 5: surface and external slots ----

        private void PlaceExternals(List<Item> exposed)
        {
            foreach (var item in exposed.Where(i => i.Kind is LayoutMountKind.External or LayoutMountKind.Surface && !i.IsTwin))
            {
                bool surface = item.Kind == LayoutMountKind.Surface;
                double standoff = surface ? 0 : _s.ExternalStandoffM;
                if (item.Face is LayoutFace.Port or LayoutFace.Starboard)
                {
                    double baseY = (surface ? _halfY : _skinBox.MaxY) + standoff;
                    double sign = item.Face == LayoutFace.Port ? 1 : -1;
                    RectM? found = null;
                    for (int k = 0; k < _s.MaxScanRows && found == null; k++)
                    {
                        double centreY = sign * (baseY + k * (item.Width + _s.MountSpacingM) + item.Width / 2);
                        found = TryAlongSide(item, centreY);
                    }
                    if (found == null)
                        PlaceAlongSide(item, sign * (baseY + item.Width / 2));
                    else
                        Commit(item, found.Value);
                }
                else
                {
                    bool fore = item.Face == LayoutFace.Fore;
                    double baseX = fore ? (surface ? _foreX : _skinBox.MaxX) + standoff : (surface ? _aftX : _skinBox.MinX) - standoff;
                    double sign = fore ? 1 : -1;
                    double lo = -Math.Max(0, _halfY - item.Width / 2);
                    double hi = -lo;
                    RectM? found = null;
                    RectM first = default;
                    for (int k = 0; k < _s.MaxScanRows && found == null; k++)
                    {
                        double centreX = baseX + sign * (k * (item.Length + _s.MountSpacingM) + item.Length / 2);
                        if (k == 0)
                            first = new RectM(centreX, 0, item.Length, item.Width);
                        found = Scan(v => new RectM(centreX, v, item.Length, item.Width), 0, lo, hi, alongX: false, item, item.Face, mirrored: false);
                    }
                    item.Rect = found ?? first;
                    AddPlaced(item, item.Rect.Value, item.Face);
                }
            }
        }

        /// <summary>Place on a side at <paramref name="centreY"/>, scanning fore to aft; falls back to the fore-most spot.</summary>
        private void PlaceAlongSide(Item item, double centreY)
        {
            var found = TryAlongSide(item, centreY);
            Commit(item, found ?? new RectM(SideRange(item).Hi, centreY, item.Length, item.Width));
        }

        private RectM? TryAlongSide(Item item, double centreY)
        {
            var (lo, hi) = SideRange(item);
            return Scan(v => new RectM(v, centreY, item.Length, item.Width), hi, lo, hi, alongX: true, item, item.Face, mirrored: item.Twin != null);
        }

        /// <summary>Centre-X range that keeps the item on the straight part of the side.</summary>
        private (double Lo, double Hi) SideRange(Item item)
        {
            double lo = _aftX + _chamfer + item.Length / 2;
            double hi = _foreX - _chamfer - item.Length / 2;
            if (lo > hi)
                lo = hi = (_aftX + _foreX) / 2;
            return (lo, hi);
        }

        private void Commit(Item item, RectM rect)
        {
            item.Rect = rect;
            AddPlaced(item, rect, item.Face);
            if (item.Twin != null)
            {
                item.Twin.Rect = rect.MirroredY;
                AddPlaced(item.Twin, rect.MirroredY, item.Twin.Face);
            }
        }

        // ---- Stage 6: mounts ----

        /// <summary>
        /// Places every mount whose target is placed, against the target's outward edge. Before the externals
        /// (<paramref name="final"/> false) mounts on unplaced targets wait; on the final pass every mount must resolve.
        /// </summary>
        private void PlaceMounts(bool final)
        {
            var pending = _items.Where(i => i.IsMount && i.Rect == null).ToList();
            while (pending.Count > 0)
            {
                bool progress = false;
                foreach (var item in pending.ToList())
                {
                    var target = _byId[item.Input.MountedOnSlotId!];
                    if (target.Rect == null)
                        continue;
                    var t = target.Rect.Value;
                    var face = LayoutRules.FaceOf(t, _outline);
                    var rect = face switch
                    {
                        LayoutFace.Port => new RectM(t.Centre.X, t.MaxY + item.Width / 2, item.Length, item.Width),
                        LayoutFace.Starboard => new RectM(t.Centre.X, t.MinY - item.Width / 2, item.Length, item.Width),
                        LayoutFace.Fore => new RectM(t.MaxX + item.Length / 2, t.Centre.Y, item.Length, item.Width),
                        _ => new RectM(t.MinX - item.Length / 2, t.Centre.Y, item.Length, item.Width),
                    };
                    item.Face = face;
                    item.Rect = rect;
                    AddPlaced(item, rect, face);
                    pending.Remove(item);
                    progress = true;
                }
                if (!progress)
                {
                    if (!final)
                        return;
                    throw new InvalidOperationException("Mount chain could not be resolved: " + string.Join(", ", pending.Select(p => p.Id)));
                }
            }
        }

        // ---- Free-space search ----

        private void AddPlaced(Item item, RectM rect, LayoutFace face)
        {
            _rects.Add(rect);
            if (face == LayoutFace.None)
                return;
            var arc = LayoutRules.EffectiveArc(item.Input, item.Kind, rect, face, _s);
            if (arc != null)
                _arcs.Add(LayoutRules.ArcPolygon(rect, arc.Value));
        }

        /// <summary>
        /// What stops <paramref name="rect"/> going here, as boxes to jump past along the scan axis: placed slots it overlaps,
        /// the part of any arc it sits in, and placed slots that would sit in its own arc. Arcs are clipped to the band the rect
        /// sweeps along the axis, so a widening cone blocks only as much as it really covers there.
        /// </summary>
        private List<RectM> Blockers(RectM rect, Item item, LayoutFace face, bool alongX)
        {
            const double far = 1e6;
            RectM Band(RectM r) => alongX ? RectM.FromMinMax(-far, r.MinY, far, r.MaxY) : RectM.FromMinMax(r.MinX, -far, r.MaxX, far);

            var blockers = new List<RectM>();
            foreach (var placed in _rects)
            {
                if (placed.OverlapArea(rect) > _s.AreaToleranceM2)
                    blockers.Add(placed);
            }
            foreach (var arc in _arcs)
            {
                if (arc.IntersectionArea(rect) > _s.AreaToleranceM2)
                    blockers.Add(arc.ClippedBounds(Band(rect)) ?? arc.Bounds);
            }
            var own = LayoutRules.EffectiveArc(item.Input, item.Kind, rect, face, _s);
            if (own != null)
            {
                var ownPolygon = LayoutRules.ArcPolygon(rect, own.Value);
                foreach (var placed in _rects)
                {
                    if (ownPolygon.IntersectionArea(placed) > _s.AreaToleranceM2)
                    {
                        // Express the blocker so that moving the rect past it also moves the arc past it.
                        var ownBox = ownPolygon.ClippedBounds(Band(placed)) ?? ownPolygon.Bounds;
                        blockers.Add(RectM.FromMinMax(
                            placed.MinX - (ownBox.MaxX - rect.MaxX), placed.MinY - (ownBox.MaxY - rect.MaxY),
                            placed.MaxX + (rect.MinX - ownBox.MinX), placed.MaxY + (rect.MinY - ownBox.MinY)));
                    }
                }
            }
            return blockers;
        }

        /// <summary>
        /// Best-first search along one axis for a free position. Candidates start at <paramref name="start"/>; each blocker adds the
        /// positions just past either end of it. Along X the fore-most candidate is tried first; along Y the one nearest the centreline
        /// (port before starboard). With <paramref name="mirrored"/> the mirror image across the centreline must be free too.
        /// </summary>
        private RectM? Scan(Func<double, RectM> rectAt, double start, double lo, double hi, bool alongX, Item item, LayoutFace face, bool mirrored)
        {
            var candidates = new List<double> { Math.Clamp(start, lo, hi) };
            var seen = new List<double>(candidates);
            for (int iteration = 0; iteration < _s.MaxScanCandidates && candidates.Count > 0; iteration++)
            {
                double v = alongX
                    ? candidates.Max()
                    : candidates.OrderBy(Math.Abs).ThenByDescending(c => c).First();
                candidates.Remove(v);
                var rect = rectAt(v);
                var blockers = Blockers(rect, item, face, alongX);
                if (mirrored)
                {
                    var mirrorFace = face == LayoutFace.Port ? LayoutFace.Starboard : face == LayoutFace.Starboard ? LayoutFace.Port : face;
                    blockers.AddRange(Blockers(rect.MirroredY, item, mirrorFace, alongX).Select(b => b.MirroredY));
                }
                if (blockers.Count == 0)
                    return rect;
                foreach (var b in blockers)
                {
                    double half = alongX ? rect.Length / 2 : rect.Width / 2;
                    double bMin = alongX ? b.MinX : b.MinY;
                    double bMax = alongX ? b.MaxX : b.MaxY;
                    foreach (var next in new[] { bMax + _s.MountSpacingM + half, bMin - _s.MountSpacingM - half })
                    {
                        if (next < lo - _s.DistanceToleranceM || next > hi + _s.DistanceToleranceM)
                            continue;
                        if (seen.Any(s => Math.Abs(s - next) <= _s.DistanceToleranceM))
                            continue;
                        seen.Add(next);
                        candidates.Add(next);
                    }
                }
            }
            return null;
        }
    }
}
