using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using SDL3;

namespace Pulsar4X.Client;

/// <summary>
/// The playback of a ground battle's clashes: the map from above with every group on it or the field in 3D, the time controls, the log and the group picked, and
/// a hit of the log fired again in 3D. It draws <see cref="GroundClashView"/>; nothing here can change the game.
/// </summary>
public class GroundBattleWindow : UniquePulsarGuiWindow<GroundBattleWindow>
{
    /// <summary>Opens the 3D hit viewer on a record: its target id, time and sequence. Set by the host, which has the viewer.</summary>
    internal static Action<int, DateTime, long>? OpenHit3D;

    const float SideWidth = 400, RowPx = 20, HitPanelHeight = 150;
    static readonly double[] _speeds = { 0.5, 1, 2, 4, 8 };
    static readonly string[] _speedNames = { "1/2x", "1x", "2x", "4x", "8x" };
    static readonly string[] _sights = { "Spotted only", "All units" };
    static readonly string[] _views = { "2D map", "3D", "After action" };
    static readonly string[] _scopes = { "Whole battle", "This clash" };
    const int ReportView = 2;

    IGameClient? _client;
    int _battleId = -1;
    GroundClashPlayer? _player;
    string _problem = "";
    int _speed = 1;
    /// <summary>0 for what one's own side had spotted, 1 for all units. For one who only looks on it is always all.</summary>
    int _sight;
    /// <summary>The group picked, by its place in the clash, or -1.</summary>
    int _group = -1;
    /// <summary>0 for the map from above, 1 for the field in 3D and <see cref="ReportView"/> for what each group did.</summary>
    int _view;
    /// <summary>What the report is on: 0 for the whole battle, 1 for the clash.</summary>
    int _scope;
    /// <summary>The report on the whole battle, and how many clashes that was after.</summary>
    (IReadOnlyList<GroundSideReport> Sides, int Clashes) _battleReport = (Array.Empty<GroundSideReport>(), 0);
    GroundField3D? _field;
    GroundHitView? _hit;
    /// <summary>One's own side never saw who fired it.</summary>
    bool _hitByUnseen;

    IntPtr _ground;
    /// <summary>The ground of a clash with aircraft, for the way they fly.</summary>
    (GroundClashView? Clash, GroundRelief? Relief) _over;
    float _zoom = 1;
    /// <summary>What is in the middle of the map's picture, as shares of the ground's length and width.</summary>
    Vector2 _middle = new(0.5f);

    bool _onlyGroup, _onlyHits;
    List<GroundLogRow> _rows = new();
    (GroundClashPlayer?, int, bool, int?) _rowsOf;
    int _beatInView = -1;

    internal static GroundBattleWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<GroundBattleWindow>(out var window))
            return window;
        return _uiState.AddUniqueWindow(new GroundBattleWindow());
    }

    /// <summary>Shows a battle, at one of its clashes or at the last.</summary>
    /// <param name="report">What each group did, not the playback.</param>
    internal void Open(int battleId, int clash = -1, bool report = false)
    {
        SetActive();
        _battleId = battleId;
        if (report || _view == ReportView)
            _view = report ? ReportView : 0;
        Drop();
        if (_uiState.GameClient is not { } client)
            return;
        _client = client;
        if (clash < 0)
            clash = (GroundForcesSource.Get(client).Battles.FirstOrDefault(b => b.Id == battleId)?.Clashes.Count ?? 0) - 1;
        if (clash < 0)
            _problem = "No clash of this battle has been fought to its end yet.";
        else
            Load(client, clash);
    }

    void Load(IGameClient client, int clash)
    {
        Drop();
        var view = client.GetGroundClash(_battleId, clash);
        _problem = view.Reason;
        if (view.Reason.Length > 0 || view.Frames.Count == 0)
            return;
        // The list may be from before the last clash; then the report is asked for once more.
        _battleReport = (view.BattleReport, GroundForcesSource.Get(client).Battles.FirstOrDefault(b => b.Id == _battleId)?.Clashes.Count ?? 0);
        _player = new GroundClashPlayer(view) { BeatsPerSecond = _speeds[_speed] };
        _middle = new Vector2(0.5f);
        _zoom = 1;
        _beatInView = -1;
    }

    void Drop()
    {
        _player = null;
        _hit = null;
        _group = -1;
        _problem = "";
        if (_ground != IntPtr.Zero)
            Textures.DeleteTexture(_ground);
        _ground = IntPtr.Zero;
        _field?.Dispose();
        _field = null;
    }

    internal override void Display()
    {
        if (_client != _uiState.GameClient)
        {
            // Another game: its battles are not these.
            Drop();
            _battleId = -1;
            _client = _uiState.GameClient;
        }
        if (!IsActive || _client is not { } client)
            return;
        var work = ImGui.GetMainViewport();
        var opens = Vector2.Min(new Vector2(1240, 780), work.WorkSize - new Vector2(40, 60));
        ImGui.SetNextWindowSize(opens, ImGuiCond.FirstUseEver);
        // Against the right side, so that what it was opened from can be seen.
        ImGui.SetNextWindowPos(work.WorkPos + new Vector2(work.WorkSize.X - opens.X - 20, 50), ImGuiCond.FirstUseEver);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
        using var w = Window.Scope("Ground Battle Playback", ref IsActive, _flags);
        ImGui.PopStyleColor();
        if (!w.Visible)
            return;
        Kit.PushBody();
        Kit.PushInherited();
        Content(client);
        Kit.PopInherited();
        Kit.PopFont();
    }

    void Content(IGameClient client)
    {
        var battles = GroundForcesSource.Get(client).Battles;
        if (battles.FirstOrDefault(b => b.Id == _battleId) is not { } battle)
        {
            if (battles.Count == 0)
            {
                Kit.Empty("no-battles", Kit.Glyph.Flag, "No ground battles", "A battle begins when hostile armies meet on a planet.");
                return;
            }
            Open(battles[^1].Id);
            battle = battles[^1];
        }
        Header(client, battles, battle);
        if (_player is not { } player)
        {
            Kit.Wrapped(_problem.Length > 0 ? _problem : "No clash of this battle has been fought to its end yet.", Kit.Muted);
            // The first may end while one waits.
            if (_problem.Length > 0 && battle.Clashes.Count > 0)
                Load(client, battle.Clashes.Count - 1);
            return;
        }
        player.SeenBy = _sight == 0 ? battle.YourSide : null;
        player.Advance(ImGui.GetIO().DeltaTime);

        var size = ImGui.GetContentRegionAvail();
        float left = MathF.Max(300, size.X - SideWidth - 8);
        if (ImGui.BeginChild("##ground-left", new Vector2(left, 0)))
        {
            Views(player, battle);
            var area = ImGui.GetContentRegionAvail();
            var picture = new Vector2(area.X, MathF.Max(120, area.Y - 92 - (_hit != null ? HitPanelHeight : 0)));
            if (_view == ReportView)
                Report(client, player, battle, area.Y - (_hit != null ? HitPanelHeight : 0));
            else
            {
                if (_view == 0)
                    Map(player, battle, picture);
                else if ((_field ??= new GroundField3D(player)).Display(player, battle, picture, ref _group) is var (line, hit))
                    Inspect(client, player, line, hit);
                Controls(player);
            }
            if (_hit != null)
                Hit(_hit);
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##ground-right"))
        {
            Inspector(player, battle, ImGui.GetContentRegionAvail().Y * 0.45f);
            Log(client, player);
        }
        ImGui.EndChild();
    }

    void Header(IGameClient client, IReadOnlyList<GroundBattleView> battles, GroundBattleView battle)
    {
        ImGui.SetNextItemWidth(300);
        if (ImGui.BeginCombo("##ground-battle", battle.Name))
        {
            foreach (var other in battles)
                if (ImGui.Selectable($"{other.Name}##{other.Id}", other.Id == battle.Id) && other.Id != battle.Id)
                    Open(other.Id, report: _view == ReportView);
            ImGui.EndCombo();
        }
        // A battle of many days has a clash for each.
        foreach (var clash in battle.Clashes)
        {
            Kit.SameLineIfFits(110);
            if (Kit.Chip($"Clash {clash.Index + 1}, {clash.Opened:dd MMM}", _player?.Clash.Clash == clash.Index) && _player?.Clash.Clash != clash.Index)
                Load(client, clash.Index);
            Kit.Tip($"{clash.Opened:yyyy-MM-dd HH:mm}\n{clash.Text}");
        }
        for (int side = 0; side < battle.SideNames.Count; side++)
        {
            if (side > 0)
                ImGui.SameLine();
            Kit.Pill(battle.SideNames[side] + (side == battle.YourSide ? " (you)" : ""), GroundSymbols.Side(side, battle.YourSide));
        }
        ImGui.SameLine();
        Kit.Pill(battle.Type.Name, Kit.Muted);
        Kit.Tip(battle.Type.Goal);
        ImGui.SameLine();
        Kit.Small(battle.State);
        if (_player?.Clash.Coarse == true)
        {
            ImGui.SameLine();
            Kit.Small("Coarse results: the damage engine in use has no ground targets.", Kit.Warning);
        }
        if (GroundForcesSource.Get(client).Sieges.FirstOrDefault(s => s.BodyId == battle.BodyId && s.SideNames.Any(battle.SideNames.Contains)) is { } siege)
        {
            Kit.SameLineIfFits(220, 14);
            if (Kit.Button($"Inside {siege.ColonyName}", Kit.Tone.Secondary, Kit.Glyph.Shield, height: 26, px: Kit.SmallPx))
                GroundSiegeWindow.GetInstance().Open(siege.ColonyId);
            Kit.Tip("The assault on the colony, room by room.");
        }
        if (battle.YourSide != null)
        {
            Kit.SameLineIfFits(250, 14);
            Kit.Segmented("ground-sight", ref _sight, _sights);
            Kit.Tip("Spotted only: the enemy as your side saw it. A unit out of sight stays, faint, where it was last seen, and the log leaves out what nobody saw.\nAll units: both sides, as it really was.");
        }
    }

    /// <summary>The switch between the map, the field in 3D and the report, and what there is to choose in each.</summary>
    void Views(GroundClashPlayer player, GroundBattleView battle)
    {
        Kit.Segmented("ground-view", ref _view, _views);
        Kit.Tip("The same clash from above with symbols, or as a field in 3D. The time controls, the log and the group picked are the same.\nAfter action: what each group did, and what it cost.");
        if (_view == 1)
            (_field ??= new GroundField3D(player)).Controls(player, _group);
        if (_view == ReportView && battle.Clashes.Count > 1)
        {
            ImGui.SameLine(0, 14);
            Kit.Segmented("ground-scope", ref _scope, _scopes);
        }
    }

    // ----- the report -----

    void Report(IGameClient client, GroundClashPlayer player, GroundBattleView battle, float height)
    {
        // Another clash has been fought since.
        if (_battleReport.Clashes != battle.Clashes.Count)
            _battleReport = (client.GetGroundClash(_battleId, player.Clash.Clash).BattleReport, battle.Clashes.Count);
        if (ImGui.BeginChild("##ground-report", new Vector2(0, height)))
        {
            Kit.Small(battle.Clashes.Count == 1 || _scope == 1 ? $"Clash {player.Clash.Clash + 1}, from its start to its end." : $"All {battle.Clashes.Count} clashes fought so far, together.");
            ImGui.SameLine();
            Kit.Small("Click a group to see it and find it in the log.", Kit.Faint);
            var sides = battle.Clashes.Count > 1 && _scope == 0 ? _battleReport.Sides : player.Clash.Report;
            int picked = _group < 0 ? -1 : player.Clash.Groups[_group].Id;
            if (GroundAfterAction.Display(sides, battle.SideNames, battle.YourSide, player.SeenBy, picked) is { } id)
                // One that was not in this clash is not on its map.
                _group = player.Clash.Groups.ToList().FindIndex(g => g.Id == id);
        }
        ImGui.EndChild();
    }

    // ----- the map -----

    void Map(GroundClashPlayer player, GroundBattleView battle, Vector2 size)
    {
        var clash = player.Clash;
        var map = clash.Map;
        var origin = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        ImGui.InvisibleButton("##ground-map", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        bool hovered = ImGui.IsItemHovered();
        var io = ImGui.GetIO();

        float fit = MathF.Min(size.X / (float)map.LengthM, size.Y / (float)map.WidthM);
        var metres = new Vector2((float)map.LengthM, (float)map.WidthM);
        Vector2 Middle() => new(_middle.X * metres.X, _middle.Y * metres.Y);
        if (hovered && io.MouseWheel != 0)
        {
            // What is under the mouse stays under it.
            Vector2 off = (io.MousePos - origin - size / 2) * new Vector2(1, -1), under = Middle() + off / (fit * _zoom);
            _zoom = Math.Clamp(_zoom * MathF.Pow(1.2f, io.MouseWheel), 1, 12);
            _middle = (under - off / (fit * _zoom)) / metres;
        }
        if (ImGui.IsItemActive() && (ImGui.IsMouseDragging(ImGuiMouseButton.Left) || ImGui.IsMouseDragging(ImGuiMouseButton.Right)))
            _middle -= io.MouseDelta * new Vector2(1, -1) / (fit * _zoom) / metres;
        float scale = fit * _zoom;
        var seen = Vector2.Min(size / scale / metres / 2, new Vector2(0.5f));
        _middle = Vector2.Clamp(_middle, seen, Vector2.One - seen);
        var middle = Middle();
        Vector2 At(double x, double y) => origin + size / 2 + new Vector2((float)x - middle.X, middle.Y - (float)y) * scale;

        dl.AddRectFilled(origin, origin + size, Kit.U32(Kit.Canvas));
        dl.PushClipRect(origin, origin + size, true);
        if (_ground == IntPtr.Zero)
            _ground = GroundTexture(map);
        if (_ground != IntPtr.Zero)
            dl.AddImage(_ground.ToTextureRef(), At(0, map.WidthM), At(map.LengthM, 0));
        for (int cell = 0; cell < map.Craters.Length; cell++)
        {
            if (map.Craters[cell] == 0 && map.Wrecks[cell] == 0)
                continue;
            var c = At((cell % map.Columns + 0.5) * map.CellM, (cell / map.Columns + 0.5) * map.CellM);
            float r = MathF.Max(2, (float)map.CellM * scale * 0.2f);
            if (map.Craters[cell] > 0)
                dl.AddCircle(c, r, Kit.U32(new Vector4(0.08f, 0.07f, 0.06f, 0.8f)), 10, 1.5f);
            if (map.Wrecks[cell] > 0)
                Kit.DrawGlyph(dl, Kit.Glyph.Cross, c, 2 * r + 2, Kit.U32(new Vector4(0.05f, 0.05f, 0.05f, 0.9f)));
        }

        // Each cell a little larger than it is, so that they run into one another.
        var smoke = clash.Smoke.FirstOrDefault(s => s.Beat == Math.Min(player.Beat, clash.Beats - 1));
        for (int i = 0; i < smoke?.Cells.Count; i++)
            dl.AddCircleFilled(At((smoke.Cells[i] % map.Columns + 0.5) * map.CellM, (smoke.Cells[i] / map.Columns + 0.5) * map.CellM), MathF.Max(2, (float)map.CellM * scale * 0.75f),
                Kit.U32(new Vector4(0.80f, 0.80f, 0.82f, 0.12f + 0.6f * smoke.Levels[i] / 100)), 12);

        HomeEdges(dl, clash, battle, At, scale);
        if (clash.Type.HasObjective)
        {
            var objective = At(clash.ObjectiveXM, clash.ObjectiveYM);
            dl.AddCircle(objective, (float)clash.ObjectiveRadiusM * scale, Kit.U32(Kit.Alpha(Kit.Warning, 0.9f)), 48, 2);
            Kit.DrawGlyph(dl, Kit.Glyph.Flag, objective, 20, Kit.U32(Kit.Warning));
        }

        var shown = player.Shown();
        // Groups that stand close together get their symbols side by side, each with a line to where it really is.
        var symbols = shown.Select(g => At(g.XM, g.YM)).ToArray();
        GroundClashPlayer.Spread(symbols, 2 * GroundSymbols.Half + new Vector2(6, 14));
        var places = new Dictionary<int, Vector2>();
        for (int i = 0; i < shown.Count; i++)
        {
            places[shown[i].Index] = symbols[i];
            var really = At(shown[i].XM, shown[i].YM);
            if (Vector2.Distance(really, symbols[i]) > 6)
            {
                uint line = Kit.U32(Kit.Alpha(GroundSymbols.Side(clash.Groups[shown[i].Index].Side, battle.YourSide), 0.7f * shown[i].Alpha));
                dl.AddLine(really, symbols[i], line, 1);
                dl.AddCircleFilled(really, 3, line);
            }
        }
        foreach (var (at, age) in player.Wormsign())
            dl.AddCircleFilled(At(at.XM, at.YM), (1.5f + 4 * age) * MathF.Min(2, _zoom), Kit.U32(new Vector4(0.86f, 0.72f, 0.48f, 0.55f * (1 - age))), 10);
        foreach (var breach in clash.Breaches)
            if (player.At >= breach.From && player.At < Math.Min(breach.To, breach.From + 1))
                dl.AddCircle(At(breach.XM, breach.YM), 8 + 30 * (float)(player.At - breach.From), Kit.U32(new Vector4(0.95f, 0.80f, 0.5f, 1 - (float)(player.At - breach.From))), 28, 3);
        // The way each has come, and where it is going.
        var ways = new Dictionary<int, Vector2>();
        foreach (var g in shown)
        {
            var trail = player.Trail(g).Select(t => (At: At(t.XM, t.YM), t.Motion)).ToList();
            var side = GroundSymbols.Side(clash.Groups[g.Index].Side, battle.YourSide);
            for (int i = 1; i < trail.Count; i++)
                GroundSymbols.DrawTrail(dl, trail[i - 1].At, trail[i].At, trail[i].Motion, side, g.Alpha * (0.35f + 0.5f * i / trail.Count));
            // On a whole beat too it is the way of the beat that begins.
            var next = clash.Frames[Math.Min((int)player.At + 1, clash.Beats)][g.Index];
            if (!g.LastSeen && (next.XM - g.Frame.XM, next.YM - g.Frame.YM) is var (east, north) && Math.Abs(east) + Math.Abs(north) > 1)
                ways[g.Index] = Vector2.Normalize(new Vector2((float)east, -(float)north));
        }
        Strikes(dl, player, battle, places, At, scale);
        Shelling(dl, player, battle, places, At, scale);
        Tracers(dl, player, battle, places);

        int over = -1;
        float nearest = 18;
        foreach (var g in shown)
        {
            var group = clash.Groups[g.Index];
            var c = places[g.Index];
            var colour = GroundSymbols.Side(group.Side, battle.YourSide);
            float alpha = g.Alpha * (g.Frame.Withdrawn ? 0.55f : 1);
            GroundSymbols.DrawFacing(dl, c, g.FacingDeg, g.Frame.DugIn, clash.DugInArcDeg, colour, alpha);
            GroundSymbols.Draw(dl, c, group.Kind, colour, alpha, afloat: group.Afloat);
            if (group.Observer)
                GroundSymbols.DrawObserver(dl, c, colour, alpha);
            if (player.Passengers(g.Index) > 0)
                GroundSymbols.DrawPassengers(dl, c, colour, alpha);
            GroundSymbols.DrawState(dl, c, g.Frame, group.Members, clash, alpha);
            if (g.Index == _group)
                dl.AddRect(c - GroundSymbols.Half - new Vector2(4), c + GroundSymbols.Half + new Vector2(4), Kit.U32(Kit.Text), 3, ImDrawFlags.None, 2);
            if (hovered && Vector2.Distance(io.MousePos, c) < nearest)
                (over, nearest) = (g.Index, Vector2.Distance(io.MousePos, c));
        }
        // Over all the symbols, or those close by would hide them.
        foreach (var g in shown)
        {
            var motion = player.Motion(g.Index);
            if (motion == GroundMotion.None || g.LastSeen)
                continue;
            var c = places[g.Index];
            var colour = GroundSymbols.Side(clash.Groups[g.Index].Side, battle.YourSide);
            if (ways.TryGetValue(g.Index, out var way))
                GroundSymbols.DrawMotion(dl, c, way, motion, colour, g.Alpha);
            // In words too, where there is room for them.
            if (_zoom >= 2.5f || g.Index == _group)
                Kit.TextAt(c + new Vector2(-GroundSymbols.Half.X, GroundSymbols.Half.Y + 10), GroundSymbols.MotionName(motion), Kit.Alpha(GroundSymbols.MotionColour(motion, colour), g.Alpha), Kit.SmallPx);
        }
        Sorties(dl, player, battle, places, At);
        ScaleBar(dl, origin + new Vector2(12, size.Y - 14), scale);
        Kit.TextAt(origin + new Vector2(10, 8), player.Clock, Kit.Text, 20);
        if (smoke != null)
            Kit.TextAt(origin + new Vector2(10, 32), $"Smoke on the field, up to {smoke.Levels.Max()} %{(smoke.BlocksThermal is { } thermal ? $", of which up to {thermal.Max()} % hides from thermal sights" : "")}", Kit.Text, Kit.SmallPx);
        dl.PopClipRect();
        dl.AddRect(origin, origin + size, Kit.U32(Kit.Line));

        if (over >= 0)
        {
            PlainText.Tooltip(Tip(player, shown.First(g => g.Index == over)));
        }
        else if (hovered && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            var at = (io.MousePos - origin - size / 2) * new Vector2(1, -1) / scale + middle;
            int column = (int)Math.Floor(at.X / map.CellM), row = (int)Math.Floor(at.Y / map.CellM);
            if (column >= 0 && column < map.Columns && row >= 0 && row < map.Rows)
            {
                int cell = row * map.Columns + column;
                PlainText.Tooltip($"{at.X:0} m east, {at.Y:0} m north\n{(map.WayAt(cell) is var way && way != GroundWay.None ? way.ToString() : map.Ground[cell] == Pulsar4X.Api.Surfaces.SurfaceKind.Ocean ? "Water" : map.Ground[cell].ToString())}, height {map.HeightM[cell]:0} m, cover {map.Cover[cell]:P0}"
                    + (cell < map.WaterDepthM.Length && map.WaterDepthM[cell] > 0 ? $"\nwater {map.WaterDepthM[cell]:0.0} m deep" : "")
                    + (map.Wrecks[cell] > 0 ? $"\nwrecks: {map.Wrecks[cell]}" : "") + (map.Craters[cell] > 0 ? $"\ncraters: {map.Craters[cell]}" : "")
                    + (smoke != null && smoke.Cells.ToList().IndexOf(cell) is >= 0 and var there ? $"\nsmoke {smoke.Levels[there]} %: it hides who is in it or behind it, and lasers lose power in it"
                        + (smoke.BlocksThermal is { } heat && heat[there] > 0 ? $"\n{heat[there]} % hides from thermal sights too" : "") : ""));
            }
        }
        // A click, not the end of a drag.
        if (hovered && ImGui.IsMouseReleased(ImGuiMouseButton.Left) && ImGui.GetMouseDragDelta(ImGuiMouseButton.Left).Length() < 4)
            _group = over;
    }

    /// <summary>
    /// A band along the map's edge where each side came from and falls back to, with the names of its armies there, so that one can tell a
    /// retreat from a pursuit that goes the same way on the map.
    /// </summary>
    static void HomeEdges(ImDrawListPtr dl, GroundClashView clash, GroundBattleView battle, Func<double, double, Vector2> at, float scale)
    {
        foreach (var band in GroundClashPlayer.HomeBands(clash))
        {
            int edge = band.Edge;
            bool upright = edge < 2;
            Vector2 a = at(band.From.XM, band.From.YM), b = at(band.To.XM, band.To.YM);
            Vector2 inwards = edge switch { 0 => new(1, 0), 1 => new(-1, 0), 2 => new(0, -1), _ => new(0, 1) };
            var colour = GroundSymbols.Side(band.Side, battle.YourSide);
            uint strong = Kit.U32(Kit.Alpha(colour, 0.55f)), gone = Kit.U32(Kit.Alpha(colour, 0));
            var (min, max) = (Vector2.Min(Vector2.Min(a, b), Vector2.Min(a, b) + inwards * 26), Vector2.Max(Vector2.Max(a, b), Vector2.Max(a, b) + inwards * 26));
            // West, east, south and north; the corners are upper left, upper right, lower right and lower left.
            dl.AddRectFilledMultiColor(min, max, edge is 0 or 3 ? strong : gone, edge is 1 or 3 ? strong : gone, edge is 1 or 2 ? strong : gone, edge is 0 or 2 ? strong : gone);
            dl.AddLine(a + inwards, b + inwards, Kit.U32(colour), 3);
            string text = band.Text;
            var size = Kit.Measure(text, Kit.SmallPx);
            var middle = (a + b) / 2 + inwards * (upright ? 8 + size.X / 2 : 6 + size.Y / 2);
            dl.AddRectFilled(middle - size / 2 - new Vector2(4, 2), middle + size / 2 + new Vector2(4, 2), Kit.U32(new Vector4(0.05f, 0.06f, 0.08f, 0.75f)), 3);
            Kit.TextAt(middle - size / 2, text, colour, Kit.SmallPx);
        }
    }

    /// <summary>A group in words, for the pointer over it.</summary>
    internal static string Tip(GroundClashPlayer player, ShownGroup shown)
    {
        var clash = player.Clash;
        var group = clash.Groups[shown.Index];
        var frame = shown.Frame;
        return $"{group.Name} ({GroundSymbols.KindName(group)}{(group.Observer ? ", forward observer" : "")}){(shown.LastSeen ? "\nOut of sight: it was last seen here." : "")}\n{frame.Fit} of {group.Members} fit, morale {frame.Morale:0}, suppression {frame.Suppression:0}\n{MotionText(player, shown.Index)}"
            + (group.Afloat switch { GroundAfloat.Vessel => $"\nafloat: it needs {group.DraftM:0.0} m of water", GroundAfloat.Hovercraft => "\na hovercraft: it goes over water and flat land", GroundAfloat.Swims => "\nit can swim", _ => "" })
            + (player.Passengers(shown.Index) is > 0 and var aboard ? $"\n{aboard} soldiers sit in it" : "") + string.Concat(GroundSymbols.Badges(frame, clash).Select(b => "\n" + b.Means));
    }

    /// <summary>What a group is doing, in a line: also which way it goes, and for one that goes back how far its own edge is.</summary>
    static string MotionText(GroundClashPlayer player, int group)
    {
        var clash = player.Clash;
        var motion = player.Motion(group);
        if (player.State(group) is not { } now || motion == GroundMotion.None)
            return player.State(group)?.Action ?? "";
        var next = clash.Frames[Math.Min((int)player.At + 1, clash.Beats)][group];
        double east = next.XM - now.XM, north = next.YM - now.YM;
        bool inSight = !player.Hidden(group, player.Beat);
        string text = GroundSymbols.MotionName(motion) + (!inSight || player.AtEnd ? "" : Math.Abs(east) + Math.Abs(north) > 1 ? $" to the {GroundCompass.Name(east, north)}"
            : now.Suppression >= clash.PinnedAt ? ", but pinned where it is" : ", but not moving");
        if (GroundSymbols.GoesBack(motion) && clash.Groups[group].Home is >= 0 and var home)
        {
            var edge = clash.Homes[home];
            text += $"; its own edge is {Math.Sqrt(Math.Pow(edge.XM - now.XM, 2) + Math.Pow(edge.YM - now.YM, 2)) / 1000:0.0} km to the {GroundCompass.Name(edge.XM - now.XM, edge.YM - now.YM)}";
        }
        return text;
    }

    static IntPtr GroundTexture(GroundMapView map)
    {
        var texture = IntPtr.Zero;
        var pixels = GCHandle.Alloc(GroundMapRaster.Pixels(map), GCHandleType.Pinned);
        try
        {
            int width = map.Columns * GroundMapRaster.Scale;
            Textures.CreateTexture(_uiState.ViewPort.Renderer, ref texture, width, map.Rows * GroundMapRaster.Scale, 32, width * 4, pixels.AddrOfPinnedObject());
        }
        finally
        {
            pixels.Free();
        }
        return texture;
    }

    /// <summary>The fire of the beat under the playhead: a line for each target, brighter where it hits, with rounds going along it.</summary>
    void Tracers(ImDrawListPtr dl, GroundClashPlayer player, GroundBattleView battle, Dictionary<int, Vector2> places)
    {
        double now = ImGui.GetTime();
        if (player.AtEnd)
            return;
        foreach (var fire in player.Clash.Fire)
        {
            if (fire.Beat != player.Beat || !places.TryGetValue(fire.To, out var to))
                continue;
            if (fire.Hits > 0)
                dl.AddCircle(to, 14 + (float)(now * 3 % 1) * 6, Kit.U32(new Vector4(1, 0.6f, 0.2f, 0.8f)), 20, 2);
            // Of an enemy who fires unseen only the hits show.
            if (player.Hidden(fire.From, fire.Beat) || !places.TryGetValue(fire.From, out var from) || Vector2.Distance(from, to) < 1)
                continue;
            var colour = GroundSymbols.Side(player.Clash.Groups[fire.From].Side, battle.YourSide);
            bool picked = _group == fire.From || _group == fire.To;
            dl.AddLine(from, to, Kit.U32(Kit.Alpha(colour, picked ? 0.7f : fire.Hits > 0 ? 0.4f : 0.18f)), picked ? 2 : 1);
            var along = Vector2.Normalize(to - from);
            float length = Vector2.Distance(from, to);
            if (fire.BeamShare is { } share)
            {
                // A beam all the way, that fades to what is left of it.
                float flash = 0.75f + 0.25f * MathF.Sin((float)now * 14 + fire.From);
                for (int i = 0; i < 10; i++)
                    dl.AddLine(Vector2.Lerp(from, to, i / 10f), Vector2.Lerp(from, to, (i + 1) / 10f), Kit.U32(new Vector4(1, 0.15f, 0.2f, flash * (1 + ((float)share - 1) * (i + 1) / 10))), 2.5f);
                continue;
            }
            if (fire.FromAbove)
            {
                var top = (from + to) / 2 - new Vector2(0, MathF.Min(110, 0.3f * length) + 26);
                dl.AddBezierQuadratic(from, top, to, Kit.U32(new Vector4(1, 0.92f, 0.55f, 0.9f)), 1.5f, 24);
                FromAbove(dl, to);
                continue;
            }
            // Three rounds on the way at any time, those of each pair out of step with the others'.
            for (int i = 0; i < 3; i++)
            {
                float at = (float)((now * 1.5 + i / 3.0 + fire.From * 0.37) % 1) * length;
                dl.AddLine(from + along * at, from + along * MathF.Min(length, at + 9), Kit.U32(new Vector4(1, 0.92f, 0.55f, 0.95f)), 2);
            }
        }
    }

    /// <summary>A broken line from a forward observer on the ground, or a scout in the air, to where the fire falls that it directs, if one's own side knows of it.</summary>
    void Directs(ImDrawListPtr dl, GroundClashPlayer player, GroundBattleView battle, Dictionary<int, Vector2> places, Func<double, double, Vector2> at, int observer, int airObserver, Vector2 to)
    {
        var clash = player.Clash;
        Vector2 from;
        int side;
        if (observer >= 0 && !player.IsEnemy(observer) && places.TryGetValue(observer, out var by))
            (from, side) = (by, clash.Groups[observer].Side);
        else if (airObserver >= 0 && (player.SeenBy ?? clash.Air[airObserver].Side) == clash.Air[airObserver].Side
            && clash.Sorties.FirstOrDefault(s => s.Air == airObserver && s.Beat <= player.Beat && s.EndBeat >= player.Beat) is { } scout)
        {
            var place = Lead(clash, scout, player.At);
            (from, side) = (at(place.X, place.Y), clash.Air[airObserver].Side);
        }
        else
            return;
        GroundSymbols.DrawTrail(dl, from, to, GroundMotion.Withdrawing, GroundSymbols.Side(side, battle.YourSide), 0.8f);
    }

    /// <summary>Where the 3D picture has the first of a sortie.</summary>
    Vector3 Lead(GroundClashView clash, GroundSortieView sortie, double beats)
    {
        if (_over.Clash != clash)
            _over = (clash, new GroundRelief(clash.Map));
        return GroundAir3D.Lead(_over.Relief!, sortie, clash.Air[sortie.Air].Lift, new Vector2((float)clash.ObjectiveXM, (float)clash.ObjectiveYM), beats);
    }

    /// <summary>
    /// The shells that artillery lobs in the beat under the playhead: a high arc from the guns, with shells going along it, and a burst where
    /// each comes down.
    /// </summary>
    void Shelling(ImDrawListPtr dl, GroundClashPlayer player, GroundBattleView battle, Dictionary<int, Vector2> places, Func<double, double, Vector2> at, float scale)
    {
        if (player.AtEnd)
            return;
        double now = ImGui.GetTime();
        foreach (var fire in player.Clash.Shelling.Where(s => s.Beat == player.Beat))
        {
            var bursts = fire.Landed.Select(l => at(l.XM, l.YM)).ToList();
            for (int i = 0; i < bursts.Count; i++)
            {
                // One after the other, as they would come down.
                float flash = 1 - (float)((now * 0.8 + i * 0.618) % 1);
                dl.AddCircleFilled(bursts[i], MathF.Max(3, (float)fire.LethalRadiusM * scale), Kit.U32(new Vector4(1, 0.45f, 0.1f, 0.35f + 0.6f * flash)), 16);
                dl.AddCircle(bursts[i], MathF.Max(6, (float)fire.SuppressionRadiusM * scale), Kit.U32(new Vector4(1, 0.75f, 0.3f, 0.25f + 0.4f * flash)), 20, 1.2f);
            }
            var aim = bursts.Aggregate(Vector2.Zero, (sum, b) => sum + b) / bursts.Count;
            Directs(dl, player, battle, places, at, fire.Observer, fire.AirObserver, aim);
            // Of an enemy who fires unseen only the bursts show.
            if (player.Hidden(fire.From, fire.Beat) || !places.TryGetValue(fire.From, out var from))
                continue;
            var colour = GroundSymbols.Side(player.Clash.Groups[fire.From].Side, battle.YourSide);
            var top = (from + aim) / 2 - new Vector2(0, MathF.Min(140, 0.35f * Vector2.Distance(from, aim)));
            dl.AddBezierQuadratic(from, top, aim, Kit.U32(Kit.Alpha(colour, _group == fire.From || _group == fire.To ? 0.95f : 0.6f)), 2, 32);
            Vector2 Along(float t) => (1 - t) * (1 - t) * from + 2 * t * (1 - t) * top + t * t * aim;
            for (int i = 0; i < 3; i++)
                dl.AddCircleFilled(Along((float)((now * 0.7 + i / 3.0 + fire.From * 0.37) % 1)), 3, Kit.U32(new Vector4(1, 0.92f, 0.55f, 1)), 10);
        }
    }

    /// <summary>An arrow down onto the roof of what is hit.</summary>
    static void FromAbove(ImDrawListPtr dl, Vector2 at)
    {
        uint colour = Kit.U32(new Vector4(1, 0.55f, 0.95f, 1));
        var tip = at - new Vector2(0, GroundSymbols.Half.Y + 3);
        dl.AddLine(tip - new Vector2(0, 26), tip - new Vector2(0, 8), colour, 3);
        dl.AddTriangleFilled(tip, tip - new Vector2(7, 10), tip - new Vector2(-7, 10), colour);
    }

    void Strikes(ImDrawListPtr dl, GroundClashPlayer player, GroundBattleView battle, Dictionary<int, Vector2> places, Func<double, double, Vector2> at, float scale)
    {
        foreach (var strike in player.Clash.Strikes.Where(s => s.Beat == player.Beat && !player.AtEnd))
        {
            var c = at(strike.XM, strike.YM);
            Directs(dl, player, battle, places, at, strike.Observer, strike.AirObserver, c);
            dl.AddCircleFilled(c, MathF.Max(3, (float)strike.LethalRadiusM * scale), Kit.U32(new Vector4(1, 0.45f, 0.1f, 0.55f)), 24);
            dl.AddCircle(c, MathF.Max(5, (float)strike.SuppressionRadiusM * scale), Kit.U32(new Vector4(1, 0.75f, 0.3f, 0.7f)), 32, 1.5f);
            if (strike.Profile == AttackProfile.Direct)
                continue;
            FromAbove(dl, c);
            Kit.TextAt(c + new Vector2(10, -GroundSymbols.Half.Y - 26), strike.Profile == AttackProfile.TopAttack ? "top attack" : "bunker buster", Kit.Text, Kit.SmallPx);
        }
    }

    /// <summary>The aircraft over the field, where the 3D picture has them, with who fires at them and what they drop.</summary>
    void Sorties(ImDrawListPtr dl, GroundClashPlayer player, GroundBattleView battle, Dictionary<int, Vector2> places, Func<double, double, Vector2> at)
    {
        var clash = player.Clash;
        if (player.AtEnd || clash.Sorties.Count == 0)
            return;
        float t = (float)(player.At - player.Beat);
        foreach (var sortie in clash.Sorties.Where(s => player.Beat >= s.Beat && player.Beat <= s.EndBeat))
        {
            var air = clash.Air[sortie.Air];
            var colour = GroundSymbols.Side(air.Side, battle.YourSide);
            Vector3 now = Lead(clash, sortie, player.At), next = Lead(clash, sortie, player.At + 0.01);
            var c = at(now.X, now.Y);
            int down = sortie.Lost.Count(l => l.Beat < player.Beat || l.Beat == player.Beat && t >= GroundAir3D.Falls);
            string text = $"{air.Name}, {sortie.Aircraft - down} {GroundSymbols.RoleName(air.Role)}{(sortie.Path.Count > 0 ? ", " + GroundSymbols.BandName(sortie.Path[0].Band) : "")}";
            if (sortie.Loiters)
            {
                // The way it has just flown.
                double since = Math.Max(sortie.Beat, player.At - 1.5);
                var before = Lead(clash, sortie, since);
                for (int i = 1; i <= 24; i++)
                {
                    var then = Lead(clash, sortie, since + (player.At - since) * i / 24);
                    dl.AddLine(at(before.X, before.Y), at(then.X, then.Y), Kit.U32(Kit.Alpha(colour, 0.5f * i / 24)), 1.5f);
                    before = then;
                }
            }
            foreach (var fight in sortie.Fights.Where(f => f.Beat == player.Beat))
                if (clash.Sorties.FirstOrDefault(s => s.Air == fight.Other && s.Beat <= fight.Beat && s.EndBeat >= fight.Beat) is { } other)
                {
                    var target = Lead(clash, other, player.At);
                    if (t < GroundAir3D.Release)
                        dl.AddLine(c, at(target.X, target.Y), Kit.U32(fight.Hits > 0 ? new Vector4(1, 0.5f, 0.2f, 0.9f) : new Vector4(1, 0.92f, 0.55f, 0.7f)), fight.Missiles ? 2 : 1.2f);
                    if (!text.Contains(", fights"))
                        text += $", fights {clash.Air[fight.Other].Name}";
                }
            foreach (var fire in sortie.Fire)
                if (fire.Beat == player.Beat && !player.Hidden(fire.From, fire.Beat) && places.TryGetValue(fire.From, out var from) && t < GroundAir3D.Release)
                    dl.AddLine(from, c, Kit.U32(fire.Hits > 0 ? new Vector4(1, 0.5f, 0.2f, 0.9f) : new Vector4(1, 0.92f, 0.55f, 0.7f)), fire.Missiles ? 2 : 1.2f);
            if (player.SeenBy is not { } side || side == air.Side)
                foreach (var find in sortie.Found)
                    if (find.Beat == player.Beat && places.TryGetValue(find.Group, out var found))
                    {
                        dl.AddLine(c, found, Kit.U32(Kit.Alpha(colour, 0.6f)), 1.2f);
                        dl.AddCircle(found, 22, Kit.U32(new Vector4(1, 0.92f, 0.45f, 0.9f)), 28, 1.8f);
                    }
            if (t >= GroundAir3D.Falls)
                foreach (var lost in sortie.Lost.Where(l => l.Beat == player.Beat))
                    Kit.DrawGlyph(dl, Kit.Glyph.Cross, at(Math.Clamp(lost.XM, 0, clash.Map.Columns * clash.Map.CellM), Math.Clamp(lost.YM, 0, clash.Map.Rows * clash.Map.CellM)), 14, Kit.U32(Kit.Danger));
            if (down > 0)
                text += $", {down} shot down";
            if (player.Beat == sortie.EndBeat)
            {
                var target = at(sortie.XM, sortie.YM);
                if (sortie.End == GroundSortieEnd.Attacked)
                {
                    Directs(dl, player, battle, places, at, sortie.Observer, sortie.AirObserver, target);
                    dl.AddLine(c, target, Kit.U32(Kit.Alpha(colour, 0.6f)), 1.5f);
                }
                if (t >= GroundAir3D.Release)
                    foreach (var attack in sortie.Attacks)
                    {
                        foreach (var (x, y) in attack.Landed)
                            dl.AddCircleFilled(at(x, y), 4, Kit.U32(new Vector4(1, 0.45f, 0.1f, 0.8f)), 12);
                        if (attack.Weapon == GroundAirWeapon.Missiles)
                            FromAbove(dl, target);
                    }
                if (sortie.End == GroundSortieEnd.DrivenOff)
                    text += ", driven off";
                if (down >= sortie.Aircraft)
                    continue;
            }
            var way = at(next.X, next.Y) - c;
            GroundSymbols.DrawAircraft(dl, c, way.Length() > 0.001f ? Vector2.Normalize(way) : new Vector2(0, -1), colour, air.Role);
            Kit.TextAt(c + new Vector2(13, -7), text, colour, Kit.SmallPx);
        }
    }

    static void ScaleBar(ImDrawListPtr dl, Vector2 at, float scale)
    {
        int metres = new[] { 100, 200, 500, 1000 }.LastOrDefault(m => m * scale < 180, 100);
        var end = at + new Vector2(metres * scale, 0);
        dl.AddLine(at, end, Kit.U32(Kit.Text), 2);
        dl.AddLine(at - new Vector2(0, 4), at + new Vector2(0, 4), Kit.U32(Kit.Text), 2);
        dl.AddLine(end - new Vector2(0, 4), end + new Vector2(0, 4), Kit.U32(Kit.Text), 2);
        Kit.TextAt(at + new Vector2(4, -20), $"{metres} m", Kit.Text, Kit.SmallPx);
    }

    // ----- time -----

    void Controls(GroundClashPlayer player)
    {
        var clash = player.Clash;
        // The hits of each beat over the scrubber, to see where the fighting is.
        var strip = ImGui.GetCursorScreenPos() + new Vector2(8, 3);
        float width = ImGui.GetContentRegionAvail().X - 16;
        var dl = ImGui.GetWindowDrawList();
        var hits = new int[Math.Max(1, clash.Beats)];
        foreach (var line in clash.Log)
            if (line.Hits.Count > 0 && player.LineText(line) != null)
                hits[line.Beat] += line.Hits.Count;
        float most = Math.Max(1, hits.Max()), wide = width / hits.Length;
        for (int beat = 0; beat < hits.Length; beat++)
            dl.AddRectFilled(strip + new Vector2(beat * wide, 14 - 14 * hits[beat] / most), strip + new Vector2((beat + 1) * wide - 1, 14), Kit.U32(Kit.Alpha(Kit.Danger, beat == player.Beat ? 1 : 0.5f)));
        ImGui.Dummy(new Vector2(width, 18));

        float at = (float)player.At;
        ImGui.SetNextItemWidth(-1);
        if (DotSlider.SliderFloat("##ground-time", ref at, 0, Math.Max(1, clash.Beats), $"{player.Clock} of {player.TimeText(clash.Beats)}", ImGuiSliderFlags.NoInput))
            // It stops at whole beats, where what it shows is what was saved.
            player.Seek(Math.Round(at));

        if (Kit.IconButton("##ground-back", Kit.Glyph.ChevronLeft, "Back a beat", size: 30, enabled: player.At > 0))
            player.Step(-1);
        ImGui.SameLine();
        if (Kit.Button((player.Playing ? "Pause" : "Play") + "##ground-play", Kit.Tone.Primary, player.Playing ? Kit.Glyph.Pause : Kit.Glyph.Play, 92, 30))
        {
            if (player.Playing)
                player.Pause();
            else
                player.Play();
        }
        ImGui.SameLine();
        if (Kit.IconButton("##ground-on", Kit.Glyph.ChevronRight, "On a beat", size: 30, enabled: !player.AtEnd))
            player.Step(1);
        ImGui.SameLine(0, 14);
        if (Kit.Segmented("ground-speed", ref _speed, _speedNames))
            player.BeatsPerSecond = _speeds[_speed];
        Kit.Tip($"At 1x a beat of {clash.BeatMinutes:0} minutes takes a second.");
        ImGui.SameLine(0, 14);
        ImGui.AlignTextToFramePadding();
        Kit.Small(player.AtEnd ? "The end" : player.At == 0 ? "The start" : $"Beat {player.Beat + 1} of {clash.Beats}");
        Kit.SameLineIfFits(320, 14);
        Kit.Small(_view == 0 ? "Wheel: zoom. Drag: move. Click a symbol: inspect." : "Wheel: zoom. Left drag: turn. Right drag: move.", Kit.Faint);
    }

    // ----- the group -----

    void Inspector(GroundClashPlayer player, GroundBattleView battle, float height)
    {
        if (ImGui.BeginChild("##ground-group", new Vector2(0, height), ImGuiChildFlags.Borders))
        {
            var clash = player.Clash;
            if (_group < 0)
            {
                if (_view == 1)
                {
                    Kit.Label("The field in 3D");
                    Kit.Wrapped("The ring round a group has its side's colour, and an arrow shows where it goes. A bank of earth before it is how well it is dug in. Soldiers who lie down are pinned, and a burnt hull is a vehicle that was knocked out.", Kit.Muted, Kit.SmallPx);
                    Kit.Wrapped("A pink missile from orbit noses over and falls on a roof: a top attack. A blue one comes straight down and throws up a pillar of earth: a bunker buster. A yellow one that climbs and dives was fired from the ground. A red beam is a laser, and dims where smoke lies in its way.", Kit.Muted, Kit.SmallPx);
                    if (clash.Breaches.Count > 0 || clash.Groups.Any(g => g.Beast != null))
                        Kit.Wrapped("A ridge that runs through the sand, with dust over it, is a sandworm on its way. Nobody can shoot at it until it comes up.", Kit.Muted, Kit.SmallPx);
                    Kit.Wrapped("A round mark under a group is a hit: click it to fire that shot again. Click a group to see how it is.", Kit.Muted, Kit.SmallPx);
                }
                Kit.Label("The symbols");
                foreach (var kind in Enum.GetValues<GroundUnitKind>())
                {
                    var p = ImGui.GetCursorScreenPos();
                    GroundSymbols.Draw(ImGui.GetWindowDrawList(), p + new Vector2(20, 11), kind, GroundSymbols.Side(0, 0), 1, 0.9f);
                    ImGui.Dummy(new Vector2(42, 22));
                    ImGui.SameLine();
                    Kit.Small(GroundSymbols.KindName(kind));
                }
                foreach (var (afloat, means) in new[] { (GroundAfloat.Vessel, "vessels"), (GroundAfloat.Swims, "waves under a symbol: goes over water too") })
                {
                    var p = ImGui.GetCursorScreenPos();
                    GroundSymbols.Draw(ImGui.GetWindowDrawList(), p + new Vector2(20, 11), GroundUnitKind.Armour, GroundSymbols.Side(0, 0), 1, 0.9f, afloat);
                    ImGui.Dummy(new Vector2(42, 26));
                    ImGui.SameLine();
                    Kit.Small(means);
                }
                var eye = ImGui.GetCursorScreenPos();
                GroundSymbols.DrawObserver(ImGui.GetWindowDrawList(), eye + new Vector2(20, 9 + GroundSymbols.Half.Y + 6), GroundSymbols.Side(0, 0), 1);
                ImGui.Dummy(new Vector2(42, 18));
                ImGui.SameLine();
                Kit.Small("over a symbol: has a forward observer");
                var heads = ImGui.GetCursorScreenPos();
                GroundSymbols.DrawPassengers(ImGui.GetWindowDrawList(), heads + new Vector2(20, 9 + GroundSymbols.Half.Y + 5), GroundSymbols.Side(0, 0), 1);
                ImGui.Dummy(new Vector2(42, 18));
                ImGui.SameLine();
                Kit.Small("over a symbol: soldiers ride in it");
                Kit.Wrapped("An arc is artillery that lobs its shells, with a burst where each lands. A broken line goes from the forward observer who directs them, or a strike from orbit, to where they fall.", Kit.Muted, Kit.SmallPx);
                Kit.Wrapped("An arrow from above is a missile that comes down on the roof. A red line is a laser, fainter the less of it gets through. Grey clouds are smoke, from shells, blasts and burning vehicles.", Kit.Muted, Kit.SmallPx);
                if (clash.Sorties.Count > 0)
                    Kit.Wrapped("A dart is a flight of aircraft: with a bar across it fighters, in a ring scouts, else ground attack. Fighters and scouts leave a trail as they circle. A line between two darts is fire from the one at the other, one from the ground is anti-aircraft fire, "
                        + $"and those from your scouts go to the enemies whom they have just found{(_view == 1 ? ". The line under each flight goes down to the ground below it" : "")}.", Kit.Muted, Kit.SmallPx);
                Kit.Wrapped("The point shows which way a group faces, and the lines before it how well it is dug in and across what arc that helps. "
                    + "Green is its strength and blue its morale. S: suppressed, P: pinned, M: shaken, R: routing or broken, W: has given up the fight.", Kit.Muted, Kit.SmallPx);
                foreach (var motion in Enum.GetValues<GroundMotion>().Where(m => m != GroundMotion.None))
                {
                    var p = ImGui.GetCursorScreenPos() + new Vector2(2, 9);
                    var draws = ImGui.GetWindowDrawList();
                    GroundSymbols.DrawTrail(draws, p, p + new Vector2(28, 0), motion, GroundSymbols.Side(0, 0), 1);
                    GroundSymbols.DrawMotion(draws, p, new Vector2(1, 0), motion, GroundSymbols.Side(0, 0), 1);
                    ImGui.Dummy(new Vector2(58, 18));
                    ImGui.SameLine();
                    Kit.Small(motion switch
                    {
                        GroundMotion.Advancing => "Advancing",
                        GroundMotion.Pursuing => "Pursuing an enemy that goes back",
                        GroundMotion.Withdrawing => "Withdrawing in order, to its own edge",
                        _ => "Routing, to its own edge",
                    }, GroundSymbols.MotionColour(motion, Kit.Text));
                }
                Kit.Wrapped("The band on the map's edge is where a side came from, and where it falls back to.", Kit.Muted, Kit.SmallPx);
                if (player.SeenBy != null)
                    Kit.Wrapped("A faint enemy is out of sight, and shown where it was last seen.", Kit.Muted, Kit.SmallPx);
                Kit.Wrapped($"{clash.Type.Name}. {clash.Type.Goal}{(clash.Type.HasObjective ? " The yellow ring is the objective." : "")} Click a symbol to see how the group is.", Kit.Muted, Kit.SmallPx);
            }
            else if (player.State(_group) is not { } frame)
                Kit.Wrapped("Your side has not seen this group yet.", Kit.Muted);
            else
            {
                var group = clash.Groups[_group];
                var p = ImGui.GetCursorScreenPos();
                GroundSymbols.Draw(ImGui.GetWindowDrawList(), p + new Vector2(18, 12), group.Kind, GroundSymbols.Side(group.Side, battle.YourSide), 1, afloat: group.Afloat);
                ImGui.Dummy(new Vector2(38, 24));
                ImGui.SameLine();
                Kit.Label(group.Name);
                Kit.Small($"{group.Design}, {GroundSymbols.KindName(group)}{(group.Observer ? " with a forward observer" : "")}{(group.Home >= 0 ? " of " + clash.Homes[group.Home].Army : "")}.");
                var motion = player.Motion(_group);
                string doing = frame.OnMap ? MotionText(player, _group) : frame.RidesIn >= 0 ? frame.Action : "not on the map";
                Kit.Wrapped($"At {player.TimeText(Math.Floor(player.At))}: {doing}.", motion == GroundMotion.None ? Kit.Muted : GroundSymbols.MotionColour(motion, Kit.Text), Kit.SmallPx);
                Measure("Strength", (double)frame.Fit / Math.Max(1, group.Members), $"{frame.Fit} of {group.Members} fit", Kit.Success);
                Measure("Morale", frame.Morale / 100, $"{frame.Morale:0}, {frame.Mood}", Kit.Accent);
                Measure("Suppression", frame.Suppression / 100, $"{frame.Suppression:0}" + (frame.Suppression >= clash.PinnedAt ? ", pinned" : frame.Suppression >= clash.SuppressedAt ? ", suppressed" : ""), Kit.Warning);
                Measure("Dug in", frame.DugIn / 3, $"level {Math.Floor(frame.DugIn + 1e-6):0} of 3", new Vector4(0.95f, 0.80f, 0.45f, 1));
                if (group.Seats > 0 && !player.IsEnemy(_group))
                    Kit.Small($"{player.Passengers(_group)} soldiers ride in it. It had seats for {group.Seats} at the start.");
                if (frame.Withdrawn)
                    Kit.Small(frame.Surrendered ? "It has surrendered." : "It has given up the fight.", Kit.Warning);
                if (player.IsEnemy(_group))
                    Kit.Small(player.Hidden(_group, player.Beat) ? "Out of sight. This is how it was last seen." : "Your side sees it.");
                else
                    Kit.Small(frame.Spotted ? "The enemy knows where it is." : "The enemy does not see it.");
                Kit.Eyebrow("Members");
                foreach (var m in frame.Members)
                    Kit.Small($"{m.Count} x {m.Name}", m.Name.EndsWith(", fit") ? Kit.Text : Kit.Warning);
                // Nobody sees into the enemy's magazines.
                if (!player.IsEnemy(_group))
                {
                    Kit.Eyebrow("Ammunition and supplies");
                    foreach (var a in frame.Ammo)
                        Kit.Small(a.Name.StartsWith("kg ") ? $"{a.Count} {a.Name}" : $"{a.Count} x {a.Name}", a.Count == 0 ? Kit.Danger : Kit.Text);
                }
            }
        }
        ImGui.EndChild();
    }

    static void Measure(string name, double share, string text, Vector4 colour)
    {
        Kit.Small(name);
        ImGui.SameLine(100);
        var p = ImGui.GetCursorScreenPos() + new Vector2(0, 5);
        Kit.DrawBar(ImGui.GetWindowDrawList(), p, new Vector2(110, 6), (float)Math.Clamp(share, 0, 1), colour);
        ImGui.Dummy(new Vector2(110, 6));
        ImGui.SameLine();
        Kit.Small(text, Kit.Text);
    }

    // ----- the log -----

    void Log(IGameClient client, GroundClashPlayer player)
    {
        var clash = player.Clash;
        ImGui.Dummy(new Vector2(0, 2));
        if (Kit.Chip("Only hits", _onlyHits))
            _onlyHits = !_onlyHits;
        ImGui.SameLine();
        if (Kit.Chip("Only the group picked", _onlyGroup))
            _onlyGroup = !_onlyGroup;
        int about = _onlyGroup ? _group : -1;
        if (_rowsOf != (player, about, _onlyHits, player.SeenBy))
        {
            _rows = player.Rows(about, _onlyHits);
            _rowsOf = (player, about, _onlyHits, player.SeenBy);
            _beatInView = -1;
        }

        if (ImGui.BeginChild("##ground-log", Vector2.Zero, ImGuiChildFlags.Borders))
        {
            // The log follows the playhead, and can be scrolled while that rests.
            if (_beatInView != player.Beat)
            {
                _beatInView = player.Beat;
                int row = _rows.FindIndex(r => r.Beat >= player.Beat);
                if (row >= 0)
                    ImGui.SetScrollY(Math.Max(0, row * RowPx - ImGui.GetWindowHeight() * 0.2f));
            }
            if (_rows.Count == 0)
                Kit.Small("Nothing in the log is about it.");
            // All rows are as high as one another, so only those in view need be drawn.
            var top = ImGui.GetCursorScreenPos();
            float width = ImGui.GetContentRegionAvail().X;
            int first = Math.Max(0, (int)(ImGui.GetScrollY() / RowPx) - 1), last = Math.Min(_rows.Count, first + (int)(ImGui.GetWindowHeight() / RowPx) + 3);
            for (int i = first; i < last; i++)
            {
                ImGui.SetCursorScreenPos(top + new Vector2(0, i * RowPx));
                Row(client, player, _rows[i], i, width);
            }
            ImGui.SetCursorScreenPos(top);
            ImGui.Dummy(new Vector2(width, _rows.Count * RowPx));
        }
        ImGui.EndChild();
    }

    void Row(IGameClient client, GroundClashPlayer player, GroundLogRow row, int number, float width)
    {
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        bool clicked = ImGui.InvisibleButton($"##row{number}", new Vector2(width, RowPx));
        bool hovered = ImGui.IsItemHovered();
        if (hovered || row.Line < 0 && row.Beat == player.Beat)
            dl.AddRectFilled(p, p + new Vector2(width, RowPx), Kit.U32(hovered ? Kit.SurfaceHover : Kit.Alpha(Kit.Accent, 0.25f)), 3);
        dl.PushClipRect(p, p + new Vector2(width, RowPx), true);
        if (row.Line < 0)
        {
            Kit.TextAt(p + new Vector2(4, 2), $"{player.TimeText(row.Beat)}  beat {row.Beat + 1}", row.Beat == player.Beat ? Kit.Accent : Kit.Muted, Kit.SmallPx);
            if (clicked)
                player.Seek(row.Beat);
        }
        else if (row.Hit < 0)
        {
            var line = player.Clash.Log[row.Line];
            string text = player.LineText(line) ?? "";
            Kit.TextAt(p + new Vector2(14, 2), text, line.Group >= 0 && line.Group == _group ? Kit.Text : Kit.Muted, Kit.SmallPx);
            if (hovered)
                PlainText.Tooltip(text);
            if (clicked)
            {
                player.Seek(row.Beat);
                if (line.Group >= 0)
                    _group = player.Unseen(line.Group, line.Beat) ? line.Target : line.Group;
            }
        }
        else
        {
            var hit = player.Clash.Log[row.Line].Hits[row.Hit];
            var colour = !hit.CanReplay ? Kit.Faint : _hit?.Event == hit.Event ? Kit.Text : hit.DidHarm ? Kit.Warning : Kit.Muted;
            Kit.DrawGlyph(dl, Kit.Glyph.Play, p + new Vector2(36, RowPx / 2), 9, Kit.U32(colour));
            Kit.TextAt(p + new Vector2(46, 2), hit.Text, colour, Kit.SmallPx);
            if (hovered)
                PlainText.Tooltip(hit.CanReplay ? "Fire this very shot again, and see it in 3D." : "The blast of a strike from orbit, the burst of an artillery shell, or a hit of a battle begun before shots were kept: it cannot be fired again.");
            if (clicked && hit.CanReplay)
                Inspect(client, player, row.Line, row.Hit);
        }
        dl.PopClipRect();
    }

    // ----- a hit -----

    /// <summary>Fires a hit of the log again, and shows it in 3D.</summary>
    void Inspect(IGameClient client, GroundClashPlayer player, int number, int hit)
    {
        var line = player.Clash.Log[number];
        player.Seek(line.Beat);
        _hitByUnseen = line.Group >= 0 && player.Unseen(line.Group, line.Beat);
        _hit = client.ReplayGroundHit(player.Clash.BattleId, player.Clash.Clash, line.Hits[hit].Event);
        if (_hit.Reason.Length == 0)
            OpenHit3D?.Invoke(_hit.ReplayTargetId, _hit.At, _hit.ReplaySequence);
    }

    void Hit(GroundHitView hit)
    {
        if (ImGui.BeginChild("##ground-hit", Vector2.Zero, ImGuiChildFlags.Borders))
        {
            if (hit.Reason.Length > 0)
                Kit.Wrapped("This hit cannot be fired again: " + hit.Reason, Kit.Warning);
            else
            {
                Kit.Pill(hit.Matches ? "Same result as in the log" : "NOT the result in the log", hit.Matches ? Kit.Success : Kit.Danger, glyph: hit.Matches ? Kit.Glyph.Check : Kit.Glyph.Warning);
                ImGui.SameLine();
                if (OpenHit3D != null && Kit.Button("See it in 3D##ground-hit-3d", Kit.Tone.Secondary, Kit.Glyph.Layers, height: 24, px: Kit.SmallPx))
                    OpenHit3D(hit.ReplayTargetId, hit.At, hit.ReplaySequence);
                ImGui.SameLine();
                Kit.Label($"{hit.Round} on {hit.Target}: {hit.Again}");
                Kit.Wrapped($"{(_hitByUnseen ? "An unseen enemy" : $"{hit.Shooter} ({hit.Weapon})")} at {hit.TargetGroup}, {(hit.FromOrbit ? "from orbit" : hit.FromAir ? "from the air" : $"{hit.RangeM:0} m")}, {hit.From}. "
                    + $"It meets the target {Math.Abs(hit.BearingDeg):0} degrees {(hit.BearingDeg >= 0 ? "left" : "right")} of its front and {hit.ElevationDeg:0} degrees above the level, "
                    + (hit.BeamJ > 0 ? $"with {hit.BeamJ / 1000:0.#} kJ of light. " : $"at {hit.FiredSpeedMs:0} m/s in the shot and {hit.ImpactSpeedMs:0} m/s in the clash. ") + $"Seed {hit.Seed}, engine {hit.Engine}.", Kit.Muted, Kit.SmallPx);
                Kit.Small($"The shot on an undamaged target, in the log: {hit.Logged}. Fired again: {hit.Again}. This target before the hit: {hit.Before}. After it: {hit.After}.", Kit.Text);
                if (hit.Parts.Count > 0)
                    Kit.Wrapped("Damaged: " + string.Join(", ", hit.Parts.Select(p => p.Destroyed ? $"{p.Name} destroyed" : $"{p.Name} {p.HealthLeft:P0} left")) + ".", Kit.Muted, Kit.SmallPx);
            }
            if (Kit.Button("Close##ground-hit-close", Kit.Tone.Ghost, height: 22, px: Kit.SmallPx))
                _hit = null;
        }
        ImGui.EndChild();
    }
}
