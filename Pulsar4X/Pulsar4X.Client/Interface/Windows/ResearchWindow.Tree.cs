using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The tech tree: every tech on a canvas that pans and zooms, laid out left to right by what it needs (the
    /// <see cref="TechTreeGraph"/> layout), each card saying its state in words. Choosing a tech lights the way into it and
    /// out of it; the side panel says what it needs and opens, and queues it, or the way to it, at the chosen lab.
    /// </summary>
    public partial class ResearchWindow
    {
        enum TechState { Done, Researching, Queued, Ready, Locked }

        TechTreeGraph? _graph;
        int _graphKey;
        Dictionary<string, TechTreeEntrySnapshot> _entries = new();

        string? _treeSelected;
        string? _centerOn;
        bool _treePlaced;
        Vector2 _pan;
        float _zoom = 0.85f;
        string _treeSearch = "";
        string _treeField = "";
        bool _showDone;

        static bool IsDone(TechTreeEntrySnapshot e) => !e.Locked && e.MaxLevel > 0 && e.Level >= e.MaxLevel;
        bool _panning;

        const float PanelWidth = 380f;

        /// <summary>Test hook: a locked tech two or more steps in, for the autotest's shot.</summary>
        internal string? FirstLockedForTest()
            => _graph?.Nodes.Where(n => _entries.TryGetValue(n.Id, out var e) && e.Locked && n.Column >= 2).Select(n => n.Id).FirstOrDefault();

        /// <summary>Test hook: back to the Labs page.</summary>
        internal void OpenLabsForTest() => SetView(View.Labs);

        // ---- Data ----------------------------------------------------------------------------------------------------

        /// <summary>The layout, rebuilt only when the tree itself changes (not when progress or locks do).</summary>
        private TechTreeGraph Graph(ResearchSnapshot research)
        {
            // Done techs drop out unless shown: the tree then starts at what is left to research.
            var tree = _showDone ? research.Tree : research.Tree.Where(e => !IsDone(e)).ToList();
            int key = tree.Count * 2 + (_showDone ? 1 : 0);
            foreach (var e in tree)
                key = key * 31 + e.Id.GetHashCode() + e.Opens.Count;
            if (_graph == null || key != _graphKey)
            {
                var specs = tree.Select(e => new TechTreeSpec(e.Id, e.Name, e.Description, e.CategoryId, e.CategoryName, "",
                    Math.Max(1, e.MaxLevel), e.Opens.Select(o => new TechTreeUnlock(o.Level, o.Id)).ToList())).ToList();
                var ids = new HashSet<string>(tree.Select(e => e.Id));
                var others = tree.SelectMany(e => e.Opens).Where(o => !ids.Contains(o.Id))
                    .Select(o => new TechTreeUnlockable(o.Id, o.Name, "other")).ToList();
                _graph = TechTreeGraph.Build(new TechTreeInput(specs, others));
                _graphKey = key;
            }
            _entries = research.Tree.ToDictionary(e => e.Id);
            return _graph;
        }

        /// <summary>Where a tech stands for the faction: done, researching (and where), queued, ready to queue, or locked.</summary>
        private (TechState State, Lab? Lab, int QueuePlace) StateOf(string id, List<Lab> labs)
        {
            if (!_entries.TryGetValue(id, out var entry))
                return (TechState.Locked, null, 0);
            if (entry.Locked)
                return (TechState.Locked, null, 0);
            if (entry.MaxLevel > 0 && entry.Level >= entry.MaxLevel)
                return (TechState.Done, null, 0);
            foreach (var lab in labs)
                if (Current(lab.View)?.Id == id)
                    return (TechState.Researching, lab, 1);
            foreach (var lab in labs)
            {
                int i = lab.View.TechQueue.ToList().IndexOf(id);
                if (i >= 0)
                    return (TechState.Queued, lab, i + 1);
            }
            return (TechState.Ready, null, 0);
        }

        static Vector4 StateColour(TechState state) => state switch
        {
            TechState.Done => Kit.Success,
            TechState.Researching => Kit.Accent,
            TechState.Queued => Kit.Accent,
            TechState.Ready => Kit.Text,
            _ => Kit.Faint,
        };

        string StateWords(TechTreeNode node, TechState state, Lab? lab, int place)
        {
            switch (state)
            {
                case TechState.Done:
                    return node.MaxLevel > 1 ? $"Done · all {node.MaxLevel} levels" : "Done";
                case TechState.Researching:
                    var tech = _techsById.GetValueOrDefault(node.Id);
                    return tech != null ? $"Researching · {DaysText(DaysFor(tech, lab!.View.PointsPerDay.Value))}" : "Researching";
                case TechState.Queued:
                    return $"Queued at {lab!.View.LocationName}, {Ordinal(place)}";
                case TechState.Ready:
                    return "Ready to research";
                default:
                    var needs = node.Prerequisites.Select(p => _graph?.Find(p)?.Name ?? p).FirstOrDefault();
                    return needs != null ? $"Locked: needs {needs}" : "Locked: not open to you yet";
            }
        }

        static string Ordinal(int n) => n switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => $"{n}th" };

        // ---- The view ------------------------------------------------------------------------------------------------

        private void TreeView(ResearchSnapshot research, List<Lab> labs)
        {
            if (research.Tree.Count == 0)
            {
                Kit.Empty("tree-none", Kit.Glyph.Timeline, "No tech tree", "This game has no techs to research.");
                return;
            }
            var graph = Graph(research);

            // The lab that queues: the one chosen on the Labs page, switchable here.
            bool manySystems = labs.Select(l => l.SystemId).Distinct().Count() > 1;
            Lab? lab = null;
            if (labs.Count > 0)
            {
                lab = labs.FirstOrDefault(l => l.Entity.Id == _selectedLabId) ?? labs[0];
                _selectedLabId = lab.Entity.Id;
                var options = labs.Select(l => Option(l, manySystems)).ToList();
                if (PlaceSwitcher.Draw("tree-lab", options, lab.Entity.Id, out int chosen, "lab", "labs"))
                    _selectedLabId = chosen;
                lab = labs.FirstOrDefault(l => l.Entity.Id == _selectedLabId) ?? lab;
            }
            else
                Kit.Callout("tree-no-lab", Kit.Glyph.Flask, Kit.Warning, "No lab to research in",
                    "The tree shows what there is to learn. Build a Research Lab at a colony under Production to start.", null);

            TreeFilters(research, graph);

            float h = MathF.Max(360f, ImGui.GetContentRegionAvail().Y - 4);
            float avail = ImGui.GetContentRegionAvail().X;
            bool side = avail >= 900;
            float canvasW = side ? avail - PanelWidth - 10 : avail;
            Canvas(graph, labs, lab, new Vector2(canvasW, side ? h : MathF.Max(360f, h * 0.6f)));
            if (side) ImGui.SameLine(0, 10);
            Panel(graph, labs, lab, new Vector2(side ? PanelWidth : avail, side ? h : 420f));
        }

        private void TreeFilters(ResearchSnapshot research, TechTreeGraph graph)
        {
            ImGui.SetNextItemWidth(260);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 6));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
            if (ImGui.InputTextWithHint("##tree-search", "Find a tech, then Enter", ref _treeSearch, 64, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                var hit = graph.Search(_treeSearch).FirstOrDefault();
                if (hit != null)
                {
                    _treeSelected = hit.Id;
                    _centerOn = hit.Id;
                }
            }
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
            Kit.Tip("Techs whose name or field matches light up; Enter goes to the first.");

            ImGui.SameLine(0, 10);
            int done = research.Tree.Count(IsDone);
            if (Kit.Chip("Done##tree-done", _showDone, done, _showDone ? Kit.Success : null))
            {
                _showDone = !_showDone;
                _centerOn = _treeSelected;
            }
            Kit.Tip(_showDone ? "Hide the techs you have finished: the tree starts at what is left." : "Show the techs you have finished too.");

            // Fields as chips, wrapping.
            var fields = new List<(string Id, string Name)> { ("", "Every field") };
            fields.AddRange(research.Tree.GroupBy(e => e.CategoryId).Select(g => (g.Key, g.First().CategoryName.Length > 0 ? g.First().CategoryName : "Other"))
                .OrderBy(f => f.Item2, StringComparer.CurrentCulture));
            float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            foreach (var (id, name) in fields)
            {
                float need = Kit.Measure(name, Kit.BodyPx).X + 40;
                ImGui.SameLine(0, 6);
                if (ImGui.GetCursorScreenPos().X + need > right)
                    ImGui.NewLine();
                if (Kit.Chip($"{name}##tree-field-{id}", _treeField == id))
                    _treeField = _treeField == id ? "" : id;
            }
        }

        // ---- The canvas ----------------------------------------------------------------------------------------------

        private void Canvas(TechTreeGraph graph, List<Lab> labs, Lab? lab, Vector2 size)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Sunken);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            if (ImGui.BeginChild("##tree-canvas", size, ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoMove))
            {
                var origin = ImGui.GetCursorScreenPos();
                var dl = ImGui.GetWindowDrawList();

                // First look: centred on what the lab researches, else the first tech ready to research.
                if (!_treePlaced)
                {
                    _treePlaced = true;
                    _centerOn ??= (lab != null ? Current(lab.View)?.Id : null)
                                  ?? graph.Nodes.FirstOrDefault(n => StateOf(n.Id, labs).State == TechState.Ready)?.Id
                                  ?? graph.Nodes.FirstOrDefault()?.Id;
                    _treeSelected ??= _centerOn;
                }
                if (_centerOn != null && graph.Find(_centerOn) is { } target)
                {
                    _pan = size / 2 - new Vector2(target.X + TechTreeGraph.NodeWidth / 2, target.Y + TechTreeGraph.NodeHeight / 2) * _zoom;
                    _centerOn = null;
                }

                // Input: drag to pan, wheel to zoom about the pointer, click to choose, double-click to queue.
                ImGui.SetCursorScreenPos(origin);
                ImGui.InvisibleButton("##tree-input", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
                bool hovered = ImGui.IsItemHovered();
                var mouse = ImGui.GetMousePos();
                if (ImGui.IsItemActive() && (ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4) || ImGui.IsMouseDragging(ImGuiMouseButton.Right, 2) || ImGui.IsMouseDragging(ImGuiMouseButton.Middle, 2)))
                {
                    _pan += ImGui.GetIO().MouseDelta;
                    _panning = true;
                }
                if (hovered && ImGui.GetIO().MouseWheel != 0)
                {
                    float old = _zoom;
                    _zoom = Math.Clamp(_zoom * (ImGui.GetIO().MouseWheel > 0 ? 1.12f : 1 / 1.12f), 0.3f, 1.6f);
                    var local = mouse - origin;
                    _pan = local - (local - _pan) * (_zoom / old);
                }

                TechTreeNode? under = null;
                if (hovered)
                    foreach (var node in graph.Nodes)
                    {
                        var (a, b) = NodeRect(node, origin);
                        if (mouse.X >= a.X && mouse.Y >= a.Y && mouse.X <= b.X && mouse.Y <= b.Y)
                        {
                            under = node;
                            break;
                        }
                    }
                if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) && hovered && !_panning)
                    _treeSelected = under?.Id ?? _treeSelected;
                if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsMouseDown(ImGuiMouseButton.Right) && !ImGui.IsMouseDown(ImGuiMouseButton.Middle))
                    _panning = false;
                if (under != null && hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && lab != null
                    && StateOf(under.Id, labs).State == TechState.Ready)
                    SubmitCommand(new AddTechToQueueCommand(lab.Entity.Id, under.Id));

                // What lights up: the chosen (or pointed-at) tech, the way into it and the way out.
                string? focus = under?.Id ?? _treeSelected;
                var upstream = focus != null ? new HashSet<string>(graph.Upstream(focus)) : new HashSet<string>();
                var downstream = focus != null ? new HashSet<string>(graph.Downstream(focus)) : new HashSet<string>();
                var matches = _treeSearch.Trim().Length > 0 ? new HashSet<string>(graph.Search(_treeSearch).Select(n => n.Id)) : null;

                bool Dim(TechTreeNode n) => (_treeField.Length > 0 && n.CategoryId != _treeField) || (matches != null && !matches.Contains(n.Id));

                // Edges first, under the cards.
                var states = graph.Nodes.ToDictionary(n => n.Id, n => StateOf(n.Id, labs));
                foreach (var edge in graph.Edges)
                {
                    var from = graph.Find(edge.From);
                    var to = graph.Find(edge.To);
                    if (from == null || to == null) continue;
                    var a = origin + _pan + new Vector2(from.X + TechTreeGraph.NodeWidth, from.Y + TechTreeGraph.NodeHeight / 2) * _zoom;
                    var b = origin + _pan + new Vector2(to.X, to.Y + TechTreeGraph.NodeHeight / 2) * _zoom;
                    if (MathF.Max(a.X, b.X) < origin.X || MathF.Min(a.X, b.X) > origin.X + size.X) continue;
                    bool intoFocus = upstream.Contains(edge.From) && upstream.Contains(edge.To);
                    bool outOfFocus = downstream.Contains(edge.From) && downstream.Contains(edge.To);
                    Vector4 colour;
                    float thick = 1.5f;
                    if (intoFocus) { colour = Kit.Accent; thick = 2.5f; }
                    else if (outOfFocus) { colour = Kit.Teal; thick = 2.5f; }
                    else if (states[edge.From].State == TechState.Done) colour = Kit.Alpha(Kit.Success, 0.45f);
                    else colour = Kit.Alpha(Kit.Muted, 0.35f);
                    if (Dim(from) && Dim(to)) colour = Kit.Alpha(colour, colour.W * 0.3f);
                    float dx = MathF.Max(30f, (b.X - a.X) * 0.5f);
                    dl.AddBezierCubic(a, a + new Vector2(dx, 0), b - new Vector2(dx, 0), b, Kit.U32(colour), thick * MathF.Max(0.7f, _zoom));
                    dl.AddCircleFilled(b, 3f * _zoom, Kit.U32(colour));
                    if (edge.AtLevel > 1 && _zoom >= 0.6f && (intoFocus || outOfFocus))
                        Kit.TextAt(b + new Vector2(-46 * _zoom, -16 * _zoom), $"at level {edge.AtLevel}", colour, Kit.SmallPx * _zoom);
                }

                // The cards.
                foreach (var node in graph.Nodes)
                {
                    var (a, b) = NodeRect(node, origin);
                    if (b.X < origin.X || a.X > origin.X + size.X || b.Y < origin.Y || a.Y > origin.Y + size.Y) continue;
                    var (state, stateLab, place) = states[node.Id];
                    bool selected = node.Id == _treeSelected;
                    bool lit = focus != null && (upstream.Contains(node.Id) || downstream.Contains(node.Id));
                    bool dim = Dim(node);
                    float alpha = dim ? 0.3f : state == TechState.Locked && !lit && !selected ? 0.7f : 1f;
                    DrawCard(dl, node, a, b, state, stateLab, place, selected, lit, node.Id == under?.Id, alpha);
                }

                Legend(dl, origin + new Vector2(12, size.Y - 34));
                ZoomButtons(origin + new Vector2(size.X - 3 * 34 - 10, 10), graph, labs, lab, size);
                if (under != null && !_panning)
                    PlainText.Tooltip(under.Name + "\nClick to see it in the panel" + (StateOf(under.Id, labs).State == TechState.Ready && lab != null ? $"; double-click to queue it at {lab.View.LocationName}." : "."));
            }
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
        }

        (Vector2 Min, Vector2 Max) NodeRect(TechTreeNode node, Vector2 origin)
        {
            var a = origin + _pan + new Vector2(node.X, node.Y) * _zoom;
            return (a, a + new Vector2(TechTreeGraph.NodeWidth, TechTreeGraph.NodeHeight) * _zoom);
        }

        /// <summary>One tech: field, name and level, its state in words, and a bar while it is under way.</summary>
        private void DrawCard(ImDrawListPtr dl, TechTreeNode node, Vector2 a, Vector2 b, TechState state, Lab? lab, int place,
            bool selected, bool lit, bool hover, float alpha)
        {
            float z = _zoom;
            Vector4 A(Vector4 c) => Kit.Alpha(c, c.W * alpha);
            var colour = StateColour(state);
            float r = 8f * z;
            var fill = state == TechState.Done ? Kit.Alpha(Kit.Success, 0.10f) : hover ? Kit.SurfaceHover : Kit.Surface;
            if (state == TechState.Locked) fill = Kit.Alpha(Kit.Surface, 0.75f);
            dl.AddRectFilled(a, b, Kit.U32(A(fill)), r);
            // A state stripe down the left edge.
            dl.AddRectFilled(a, new Vector2(a.X + 4 * z, b.Y), Kit.U32(A(colour)), r, ImDrawFlags.RoundCornersLeft);
            var border = selected ? Kit.Accent : state == TechState.Researching ? Kit.Alpha(Kit.Accent, 0.8f) : lit ? Kit.Alpha(Kit.Text, 0.35f) : Kit.Line;
            dl.AddRect(a, b, Kit.U32(A(border)), r, ImDrawFlags.None, selected ? 2.5f : state == TechState.Researching ? 1.8f : 1f);

            if (z < 0.45f)
            {
                Kit.TextFit(a + new Vector2(10, 8) * z, node.Name, (b.X - a.X) - 14 * z, A(Kit.Text), Kit.BodyPx * z * 1.4f);
                return;
            }
            float w = (b.X - a.X) - 22 * z;
            var entry = _entries.GetValueOrDefault(node.Id);
            string level = node.MaxLevel > 1 && entry != null ? $"{Math.Min(entry.Level, node.MaxLevel)}/{node.MaxLevel}" : "";
            float lw = level.Length > 0 ? Kit.Measure(level, Kit.SmallPx * z).X + 8 * z : 0;
            Kit.TextFit(a + new Vector2(14, 6) * z, node.CategoryName.ToUpperInvariant(), w - lw, A(Kit.Faint), (Kit.SmallPx - 1) * z);
            if (level.Length > 0)
                Kit.TextAt(new Vector2(b.X - 10 * z - lw + 8 * z, a.Y + 6 * z), level, A(Kit.Muted), Kit.SmallPx * z);
            Kit.TextFit(a + new Vector2(14, 21) * z, node.Name, w, A(state == TechState.Locked ? Kit.Muted : Kit.Text), Kit.BodyPx * z);
            Kit.TextFit(a + new Vector2(14, 40) * z, StateWords(node, state, lab, place), w,
                A(state == TechState.Ready ? Kit.Muted : colour), Kit.SmallPx * z);

            // Progress along the bottom when a level is under way.
            var tech = _techsById.GetValueOrDefault(node.Id);
            if (tech != null && tech.ResearchCost > 0 && tech.ResearchProgress > 0 && state != TechState.Done)
            {
                float frac = Math.Clamp((float)tech.ResearchProgress / tech.ResearchCost, 0, 1);
                var p = new Vector2(a.X + 14 * z, b.Y - 6 * z);
                dl.AddRectFilled(p, p + new Vector2(w, 3 * z), Kit.U32(A(Kit.Line)), 2);
                dl.AddRectFilled(p, p + new Vector2(w * frac, 3 * z), Kit.U32(A(Kit.Accent)), 2);
            }
        }

        private static void Legend(ImDrawListPtr dl, Vector2 pos)
        {
            var items = new[] { (TechState.Done, "Done"), (TechState.Researching, "Researching or queued"), (TechState.Ready, "Ready"), (TechState.Locked, "Locked") };
            float width = 16 + items.Sum(i => Kit.Measure(i.Item2, Kit.SmallPx).X + 26);
            dl.AddRectFilled(pos, pos + new Vector2(width, 24), Kit.U32(Kit.Alpha(Kit.Canvas, 0.85f)), 8);
            float x = pos.X + 10;
            foreach (var (state, words) in items)
            {
                dl.AddRectFilled(new Vector2(x, pos.Y + 7), new Vector2(x + 4, pos.Y + 17), Kit.U32(StateColour(state)), 2);
                Kit.TextAt(new Vector2(x + 10, pos.Y + 5), words, Kit.Muted, Kit.SmallPx);
                x += Kit.Measure(words, Kit.SmallPx).X + 26;
            }
        }

        /// <summary>Zoom out, zoom in, and back to what the lab researches, top right of the canvas.</summary>
        private void ZoomButtons(Vector2 pos, TechTreeGraph graph, List<Lab> labs, Lab? lab, Vector2 size)
        {
            ImGui.SetCursorScreenPos(pos);
            if (Kit.IconButton("tree-zoom-out", Kit.Glyph.Minus, "Zoom out (or the mouse wheel)", null, 28))
                Zoom(1 / 1.25f, size);
            ImGui.SameLine(0, 6);
            if (Kit.IconButton("tree-zoom-in", Kit.Glyph.Plus, "Zoom in (or the mouse wheel)", null, 28))
                Zoom(1.25f, size);
            ImGui.SameLine(0, 6);
            if (Kit.IconButton("tree-home", Kit.Glyph.Flask, "Back to what the lab researches now", null, 28))
            {
                _centerOn = (lab != null ? Current(lab.View)?.Id : null) ?? _treeSelected;
                _treeSelected = _centerOn ?? _treeSelected;
            }
        }

        void Zoom(float factor, Vector2 size)
        {
            float old = _zoom;
            _zoom = Math.Clamp(_zoom * factor, 0.3f, 1.6f);
            var centre = size / 2;
            _pan = centre - (centre - _pan) * (_zoom / old);
        }

        // ---- The panel -----------------------------------------------------------------------------------------------

        /// <summary>The chosen tech: what it is, where it stands, Queue (or the way there), what it needs and what it opens.</summary>
        private void Panel(TechTreeGraph graph, List<Lab> labs, Lab? lab, Vector2 size)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 14));
            if (ImGui.BeginChild("##tree-panel", size, ImGuiChildFlags.AlwaysUseWindowPadding))
            {
                var node = _treeSelected != null ? graph.Find(_treeSelected) : null;
                if (node == null)
                    Kit.Small("Click a tech on the tree to see what it needs and what it opens.", Kit.Faint);
                else
                    PanelContent(graph, labs, lab, node);
            }
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
        }

        private void PanelContent(TechTreeGraph graph, List<Lab> labs, Lab? lab, TechTreeNode node)
        {
            var (state, stateLab, place) = StateOf(node.Id, labs);
            var entry = _entries.GetValueOrDefault(node.Id);
            var tech = _techsById.GetValueOrDefault(node.Id);

            Kit.Eyebrow(node.CategoryName.Length > 0 ? node.CategoryName : "Tech");
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Title(node.Name, Kit.TitlePx + 3);
            Kit.Pill(StateWords(node, state, stateLab, place), StateColour(state) == Kit.Text ? Kit.Muted : StateColour(state),
                glyph: state switch { TechState.Done => Kit.Glyph.Check, TechState.Locked => Kit.Glyph.Cross, TechState.Ready => Kit.Glyph.Plus, _ => Kit.Glyph.Clock });
            if (node.MaxLevel > 1 && entry != null)
            {
                ImGui.SameLine(0, 8);
                Kit.Small($"level {Math.Min(entry.Level, node.MaxLevel)} of {node.MaxLevel}", Kit.Muted);
            }
            if (node.Description.Length > 0)
                Kit.Wrapped(node.Description, Kit.Muted, Kit.SmallPx + 1);

            // Cost and time, at the lab that queues.
            if (tech != null && state != TechState.Done && tech.ResearchCost > 0)
            {
                float frac = (float)tech.ResearchProgress / tech.ResearchCost;
                Kit.Bar(frac, Kit.Accent, -1, 6);
                string time = lab != null ? $" · {DaysText(DaysFor(tech, lab.View.PointsPerDay.Value))} at {lab.Name}, {lab.View.LocationName}" : "";
                Kit.Small($"{tech.ResearchProgress:N0} of {tech.ResearchCost:N0} points{time}", Kit.Muted);
            }

            // The action.
            ImGui.Dummy(new Vector2(0, 2));
            if (lab == null)
                Kit.Small("Build a Research Lab to research it.", Kit.Faint);
            else if (state == TechState.Ready)
            {
                if (Kit.Button($"Queue at {lab.View.LocationName}##tree-queue", Kit.Tone.Primary, Kit.Glyph.Plus, width: -1))
                    SubmitCommand(new AddTechToQueueCommand(lab.Entity.Id, node.Id));
                Kit.Tip($"Add it to the end of {lab.Name}'s queue at {lab.View.LocationName}.");
            }
            else if (state == TechState.Locked)
            {
                // The way there: every tech it needs that can be researched now, in the order they open each other.
                var way = graph.Upstream(node.Id).Where(id => id != node.Id)
                    .Select(id => graph.Find(id)!).Where(n => n != null && StateOf(n.Id, labs).State == TechState.Ready)
                    .OrderBy(n => n.Column).ToList();
                var queuedWay = graph.Upstream(node.Id).Where(id => id != node.Id && StateOf(id, labs).State is TechState.Queued or TechState.Researching).ToList();
                if (way.Count > 0)
                {
                    if (Kit.Button($"Queue the way there · {way.Count} {(way.Count == 1 ? "tech" : "techs")}##tree-way", Kit.Tone.Primary, Kit.Glyph.Timeline, width: -1))
                        foreach (var n in way)
                            SubmitCommand(new AddTechToQueueCommand(lab.Entity.Id, n.Id));
                    Kit.Tip($"Queue at {lab.View.LocationName}: " + string.Join(", ", way.Select(n => n.Name)) + ". Each opens the next; the techs they open then queue in turn.");
                }
                else if (queuedWay.Count > 0)
                    Kit.Small("On its way: the techs before it are queued.", Kit.Accent);
                else if (node.Prerequisites.Count > 0)
                    Kit.Small("Locked until a tech before it is researched.", Kit.Faint);
            }

            // Needs.
            if (node.Prerequisites.Count > 0)
            {
                Kit.Eyebrow("Needs");
                foreach (var id in node.Prerequisites)
                    TechLink(graph, labs, id, node.Id);
            }
            else if (state != TechState.Locked)
            {
                Kit.Eyebrow("Needs");
                Kit.Small("Nothing: it is a starting tech.", Kit.Faint);
            }

            // Opens, by level.
            if (node.Unlocks.Count > 0)
            {
                Kit.Eyebrow("Opens");
                foreach (var group in node.Unlocks.GroupBy(u => u.Level).OrderBy(g => g.Key))
                {
                    if (node.MaxLevel > 1)
                        Kit.Small($"At level {group.Key}", Kit.Faint);
                    foreach (var u in group.Where(u => u.Kind == TechTreeUnlockKind.Tech))
                        TechLink(graph, labs, u.Id, null);
                    var things = group.Where(u => u.Kind != TechTreeUnlockKind.Tech).ToList();
                    if (things.Count > 0)
                    {
                        float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
                        bool first = true;
                        foreach (var t in things)
                        {
                            if (!first)
                            {
                                ImGui.SameLine(0, 6);
                                if (ImGui.GetCursorScreenPos().X + Kit.Measure(t.Name, Kit.SmallPx).X + 40 > right)
                                    ImGui.NewLine();
                            }
                            first = false;
                            Kit.Pill(t.Name, Kit.Muted, glyph: Kit.Glyph.Box);
                        }
                    }
                }
            }
        }

        /// <summary>A tech named in the panel: its state's stripe, name and state words; click to go to it on the tree.</summary>
        private void TechLink(TechTreeGraph graph, List<Lab> labs, string id, string? from)
        {
            var target = graph.Find(id);
            if (target == null) return;
            var (state, stateLab, place) = StateOf(id, labs);
            var size = new Vector2(ImGui.GetContentRegionAvail().X, 40);
            if (Kit.BeginTile($"tree-link-{id}", size, out var min, out _, false, null, Kit.Surface))
            {
                _treeSelected = id;
                _centerOn = id;
            }
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(min + new Vector2(0, 6), min + new Vector2(3, size.Y - 6), Kit.U32(StateColour(state)), 2);
            Kit.TextFit(min + new Vector2(12, 4), target.Name, size.X - 40, Kit.Text, Kit.BodyPx);
            Kit.TextFit(min + new Vector2(12, 22), StateWords(target, state, stateLab, place), size.X - 40,
                state == TechState.Ready ? Kit.Muted : StateColour(state), Kit.SmallPx);
            Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, min + new Vector2(size.X - 16, size.Y / 2), 10, Kit.U32(Kit.Faint));
            Kit.EndTile(min, size);
        }
    }
}
