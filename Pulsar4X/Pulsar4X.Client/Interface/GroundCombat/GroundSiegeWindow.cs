using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// An assault on a colony, seen into its facilities from above: the rooms and what the air in them is, doors and walls, both sides' groups,
/// charges, shots and air that rushes out; or the same of a ship that is boarded, its bow to the right. It follows a fight that goes on, and
/// plays one back; and it shows the building as it is now, with
/// the occupation. It draws <see cref="GroundInteriorView"/>; nothing here can change the game.
/// </summary>
public class GroundSiegeWindow : UniquePulsarGuiWindow<GroundSiegeWindow>
{
    const float SideWidth = 380;
    static readonly double[] _speeds = { 0.5, 1, 2, 4 };
    static readonly string[] _speedNames = { "1/2x", "1x", "2x", "4x" };
    static readonly string[] _shows = { "The fight", "After action", "As it is now" };
    const int ShowFight = 0, ShowReport = 1, ShowNow = 2;

    IGameClient? _client;
    int _colonyId = -1;
    bool _ship;
    InteriorPlayer? _player;
    InteriorLayout? _layout;
    static readonly string[] _pictures = { "2D plan", "3D" };
    /// <summary>0 for the plan from above, 1 for the rooms in 3D.</summary>
    int _picture;
    InteriorField3D? _field;
    string _problem = "";
    long _asked;
    int _speed = 1, _show;
    bool _onlyImportant;
    int _beatInView = -1;

    internal static GroundSiegeWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<GroundSiegeWindow>(out var window))
            return window;
        return _uiState.AddUniqueWindow(new GroundSiegeWindow());
    }

    /// <summary>Shows a colony's assault, or what it left, or the boarding of a ship.</summary>
    /// <param name="now">The building as it is now, not the fight.</param>
    /// <param name="report">What each group did, not the fight.</param>
    internal void Open(int colonyId, bool now = false, bool report = false)
    {
        SetActive();
        _client = _uiState.GameClient;
        // The list may be from before this fight began.
        GroundForcesSource.Refresh();
        (_colonyId, _player, _show, _beatInView) = (colonyId, null, now ? ShowNow : report ? ShowReport : ShowFight, -1);
        if (_client != null)
            Load(_client);
        // The log and the numbers beside a report are those of the end, too.
        if (report && _player is { View.Over: true } player)
            player.Seek(player.View.Beats);
    }

    /// <summary>Asks for the fight again: for its next beats, or for the repairs since.</summary>
    void Load(IGameClient client)
    {
        _asked = Environment.TickCount64;
        var view = client.GetGroundInterior(_colonyId);
        _problem = view.Reason;
        _ship = view.IsShip;
        if (view.Reason.Length > 0)
            _player = null;
        else if (_player != null && _player.View.Started == view.Started && view.Beats >= _player.View.Beats)
            _player.Update(view);
        else
            _player = new InteriorPlayer(view) { BeatsPerSecond = _speeds[_speed] };
    }

    internal override void Display()
    {
        if (_client != _uiState.GameClient)
        {
            (_client, _colonyId, _player) = (_uiState.GameClient, -1, null);
            _field?.Dispose();
            _field = null;
        }
        if (!IsActive || _client is not { } client)
            return;
        var work = ImGui.GetMainViewport();
        // Ships are long.
        var opens = Vector2.Min(new Vector2(_ship ? 1500 : 1200, 780), work.WorkSize - new Vector2(40, 60));
        ImGui.SetNextWindowSize(opens, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(work.WorkPos + new Vector2(work.WorkSize.X - opens.X - 20, 50), ImGuiCond.FirstUseEver);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
        using var w = Window.Scope(_ship ? "Ship Boarding" : "Colony Assault", ref IsActive, _flags);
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
        var sieges = GroundForcesSource.Get(client).Sieges;
        if (sieges.FirstOrDefault(s => s.ColonyId == _colonyId) is not { } siege)
        {
            if (sieges.Count == 0)
            {
                Kit.Empty("no-sieges", Kit.Glyph.Shield, "Nothing was assaulted", "An army with orders to attack that reaches a hostile colony goes in. Troops aboard a ship board another.");
                return;
            }
            siege = sieges[0];
            Open(siege.ColonyId);
        }
        if (Environment.TickCount64 - _asked > 1000 && (_player == null || !_player.View.Over || !siege.Over || _player.View.Started != (siege.Started ?? _player.View.Started) || Now != null))
            Load(client);
        Header(sieges, siege);
        if (_player is not { } player)
        {
            Kit.Wrapped(_problem, Kit.Muted);
            if (siege.Occupation is { } held)
                Occupation(held);
            return;
        }
        player.Advance(ImGui.GetIO().DeltaTime);

        var size = ImGui.GetContentRegionAvail();
        if (ImGui.BeginChild("##siege-left", new Vector2(MathF.Max(320, size.X - SideWidth - 8), 0)))
        {
            if (_show == ShowReport && Now == null)
                Report(player.View);
            else
            {
                Kit.Segmented("siege-view", ref _picture, _pictures);
                Kit.Tip("The same fight on a plan from above, or in 3D with the roofs off. The time controls and the log are the same.");
                bool deep = _picture == 1;
                if (deep)
                {
                    (_field ??= new InteriorField3D(player.View)).Show(player.View);
                    _field.Controls(player, Now != null);
                }
                var area = ImGui.GetContentRegionAvail();
                var picture = new Vector2(area.X, MathF.Max(160, area.Y - (Now == null ? 122 : 56)));
                if (deep)
                    _field!.Display(player, Now, picture);
                else
                    Building(player, picture);
                Legend();
                if (Now == null)
                    Controls(player);
            }
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##siege-right"))
        {
            if (siege.Occupation is { } held)
                Occupation(held);
            if (Now != null)
                Ruins(siege);
            else
            {
                Forces(player);
                Log(player);
            }
        }
        ImGui.EndChild();
    }

    /// <summary>The building as it is now, while that is shown; null while the fight is.</summary>
    InteriorFrame? Now => _player?.View is { } view && (_show == ShowNow || view.Frames.Count == 0) ? view.Now : null;

    static void Report(GroundInteriorView view)
    {
        Kit.Small(view.Over ? view.State + "." : view.State + ". The report grows with the fight.", view.Over ? Kit.Muted : Kit.Warning);
        GroundAfterAction.Display(view.Report, view.SideNames.Select((name, side) => (side == 0 ? "Attack: " : "Defence: ") + name).ToList(), view.YourSide, null, -1);
    }

    internal static string Place(GroundSiegeView siege) => siege.BodyName.Length == 0 ? " in deep space" : (siege.IsShip ? " at " : " on ") + siege.BodyName;

    void Header(IReadOnlyList<GroundSiegeView> sieges, GroundSiegeView siege)
    {
        ImGui.SetNextItemWidth(230);
        if (ImGui.BeginCombo("##siege-colony", siege.ColonyName))
        {
            foreach (var other in sieges)
                if (ImGui.Selectable($"{other.ColonyName}{Place(other)}##{other.ColonyId}", other.ColonyId == siege.ColonyId) && other.ColonyId != siege.ColonyId)
                    Open(other.ColonyId);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        Kit.Small(siege.Building + Place(siege), Kit.Text);
        for (int side = 0; side < siege.SideNames.Count; side++)
        {
            ImGui.SameLine();
            Kit.Pill((side == 0 ? "Attack: " : "Defence: ") + siege.SideNames[side] + (side == siege.YourSide ? " (you)" : ""), GroundSymbols.Side(side, siege.YourSide));
        }
        ImGui.SameLine();
        if (!siege.Over)
        {
            Kit.Pill("Live", Kit.Danger, solid: true);
            ImGui.SameLine();
        }
        Kit.Small(siege.State, siege.Over ? Kit.Muted : Kit.Warning);
        if (_player?.View is { Frames.Count: > 0 } view)
        {
            // While it is fought over, and for a ship, there is no other state to show.
            if (view.Now == null && _show == ShowNow)
                _show = ShowFight;
            Kit.SameLineIfFits(view.Now == null ? 210 : 330, 14);
            Kit.Segmented("siege-show", ref _show, view.Now == null ? _shows[..ShowNow] : _shows);
            Kit.Tip("The fight: every beat of it, to play back.\nAfter action: what each group did, and what it cost." + (view.Now == null ? "" : "\nAs it is now: what is broken still, and how the repairs go."));
        }
    }

    // ----- the building -----

    internal static Vector4 AirColour(InteriorAir air) => air switch
    {
        InteriorAir.Good => new(0.13f, 0.29f, 0.33f, 1),
        InteriorAir.Thin => new(0.36f, 0.27f, 0.10f, 1),
        InteriorAir.Vacuum => new(0.035f, 0.035f, 0.10f, 1),
        InteriorAir.Poisonous => new(0.25f, 0.34f, 0.08f, 1),
        _ => new(0.42f, 0.15f, 0.08f, 1),
    };

    internal static string AirName(InteriorAir air) => air switch
    {
        InteriorAir.Good => "breathable",
        InteriorAir.Thin => "too thin",
        InteriorAir.Vacuum => "vacuum",
        InteriorAir.Poisonous => "poisonous",
        _ => "crushing",
    };

    static string DoorName(InteriorDoor state) => state switch
    {
        InteriorDoor.Open => "open",
        InteriorDoor.Closed => "closed",
        InteriorDoor.Locked => "locked",
        _ => "blown in",
    };

    void Building(InteriorPlayer player, Vector2 size)
    {
        var view = player.View;
        var now = Now;
        var (before, after) = now != null ? (now, now) : (player.Before, player.After);
        float share = now != null ? 1 : player.Share;
        var origin = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        ImGui.InvisibleButton("##siege-map", size);
        bool hovered = ImGui.IsItemHovered();
        var mouse = ImGui.GetIO().MousePos;
        float time = (float)ImGui.GetTime();

        dl.PushClipRect(origin, origin + size, true);
        dl.AddRectFilled(origin, origin + size, Kit.U32(Vector4.Lerp(AirColour(view.OutsideAir), new Vector4(0, 0, 0, 1), 0.45f)));
        if (view.OutsideAir == InteriorAir.Vacuum)
            for (int i = 0; i < 90; i++)
                dl.AddCircleFilled(origin + new Vector2(i * 97 % size.X, i * i * 53 % size.Y), i % 7 == 0 ? 1.4f : 0.8f, Kit.U32(new Vector4(1, 1, 1, 0.12f + 0.03f * (i % 5))));
        if (_layout == null || !_layout.IsOf(view, origin, size))
            _layout = new InteriorLayout(view, origin, size);
        var layout = _layout;

        Hull(dl, layout);
        // The largest first: others may stand in it.
        foreach (var room in view.Rooms.OrderByDescending(r => layout.Rooms[r.Id].Half.X))
            Room(dl, layout.Rooms[room.Id], room, before.Rooms[room.Id], after.Rooms[room.Id], share, siege: view, time, layout.DeckOf(room.Id), layout.WrapsNames);
        var places = now != null ? Array.Empty<Vector2>() : layout.Places(before).Zip(layout.Places(after)).Select((p, i) => layout.Between(p.First, before.Groups[i].Room, p.Second, after.Groups[i].Room, Math.Clamp(share * 1.6f - 0.4f, 0, 1))).ToArray();
        foreach (var p in view.Passages)
        {
            // Charges set in the beat before go off as a beat begins.
            var state = share > 0.12f ? after.Passages[p.Id] : before.Passages[p.Id];
            Passage(dl, layout.Passages[p.Id], p, state, time);
        }

        if (now == null)
        {
            foreach (var shot in view.Shots.Where(s => s.Beat == player.Beat && share is > 0.15f and < 0.95f))
            {
                var colour = GroundSymbols.Side(view.Groups[shot.Group].Side, view.YourSide);
                var (from, to) = (places[shot.Group], places[shot.Target]);
                dl.AddLine(from, to, Kit.U32(Kit.Alpha(colour, shot.Hits > 0 ? 0.55f : 0.22f)), shot.Hits > 0 ? 1.6f : 1);
                float bullet = (time * 2.5f + shot.Group * 0.37f) % 1;
                dl.AddLine(Vector2.Lerp(from, to, bullet), Vector2.Lerp(from, to, MathF.Min(1, bullet + 0.08f)), Kit.U32(Kit.Alpha(Kit.Text, 0.9f)), 2);
            }
            for (int i = 0; i < view.Groups.Count; i++)
                Group(dl, view, i, places[i], share < 0.5f ? before.Groups[i] : after.Groups[i]);
            foreach (var g in (share <= 0.12f ? before.Groups : share < 0.5f ? Array.Empty<InteriorGroupFrame>() : after.Groups).Where(g => g.SetsAt >= 0 && g.InFight))
            {
                var at = layout.Passages[g.SetsAt].At;
                dl.AddCircleFilled(at, 5 + 1.5f * MathF.Sin(time * 9), Kit.U32(Kit.Warning));
                Kit.TextAt(at + new Vector2(8, 4), "charges set", Kit.Warning, Kit.SmallPx);
            }
            // Charges go off at the start of a beat, thrown ones as well.
            foreach (var charge in view.Charges.Where(c => c.Beat == player.Beat && share is > 0 and < 0.6f))
            {
                var at = charge.Passage >= 0 ? layout.Passages[charge.Passage].At : charge.Room >= 0 ? layout.Rooms[charge.Room].Centre : layout.Passages[0].At;
                float wide = 14 + 60 * share;
                dl.AddCircleFilled(at, wide * 0.6f, Kit.U32(new Vector4(1, 0.75f, 0.3f, 0.75f * (0.6f - share))));
                dl.AddCircle(at, wide, Kit.U32(new Vector4(1, 0.55f, 0.2f, 1.4f * (0.6f - share))), 32, 3);
            }
            Kit.TextAt(origin + new Vector2(10, 8), $"{player.TimeText(player.At)} of {player.TimeText(view.Beats)}", Kit.Text, 20);
        }
        else
            Kit.TextAt(origin + new Vector2(10, 8), "As it is now", Kit.Text, 20);
        Kit.TextAt(origin + new Vector2(10, size.Y - 20), $"Outside: {AirName(view.OutsideAir)}, {view.OutsideKPa:0} kPa", Kit.Muted, Kit.SmallPx);
        dl.PopClipRect();
        dl.AddRect(origin, origin + size, Kit.U32(Kit.Line));

        if (hovered)
            Tooltip(view, layout, places, share < 0.5f ? before : after, mouse);
    }

    /// <summary>The hull of a ship as its design has it, and what stands on it, behind the rooms.</summary>
    static void Hull(ImDrawListPtr dl, InteriorLayout layout)
    {
        var hull = layout.Hull;
        if (hull.Length == 0)
            return;
        foreach (var (min, max) in layout.Fittings)
        {
            dl.AddRectFilled(min, max, Kit.U32(new Vector4(0.42f, 0.46f, 0.54f, 0.35f)), 2);
            dl.AddRect(min, max, Kit.U32(new Vector4(0.62f, 0.67f, 0.76f, 0.45f)), 2);
        }
        dl.AddConcavePolyFilled(ref hull[0], hull.Length, Kit.U32(new Vector4(0.13f, 0.15f, 0.19f, 1)));
        dl.AddPolyline(ref hull[0], hull.Length, Kit.U32(new Vector4(0.80f, 0.84f, 0.90f, 0.9f)), ImDrawFlags.Closed, 2.5f);
    }

    static void Room(ImDrawListPtr dl, RoomShape shape, InteriorRoomView room, InteriorRoomFrame before, InteriorRoomFrame after, float share, GroundInteriorView siege, float time, int deck, bool wraps)
    {
        void Fill(Vector4 colour)
        {
            if (shape.Round)
                dl.AddCircleFilled(shape.Centre, shape.Half.X, Kit.U32(colour), 72);
            else
                dl.AddRectFilled(shape.Centre - shape.Half, shape.Centre + shape.Half, Kit.U32(colour), 4);
        }
        // Fuller and thinner air within one kind, too, or a slow leak would not show.
        Vector4 Tint(InteriorRoomFrame f) => f.Air == InteriorAir.Good ? Vector4.Lerp(AirColour(InteriorAir.Vacuum), AirColour(InteriorAir.Good), Math.Clamp((float)f.PressureKPa / 100, 0.3f, 1)) : AirColour(f.Air);
        double Now(Func<InteriorRoomFrame, double> of) => of(before) + (of(after) - of(before)) * share;
        Fill(Vector4.Lerp(Tint(before), Tint(after), share));
        float smoke = (float)Now(f => f.Smoke) / 100, fire = (float)Now(f => f.Fire) / 100, damage = (float)Now(f => f.Damage) / 100;
        if (smoke > 0.01f)
            Fill(new Vector4(0.55f, 0.55f, 0.55f, 0.55f * smoke));
        var (min, max) = (shape.Centre - shape.Half, shape.Centre + shape.Half);
        if (damage > 0.005f && !shape.Round)
            Kit.Hatch(dl, min, max, Kit.U32(new Vector4(0.9f, 0.35f, 0.2f, 0.12f + 0.35f * damage)), 9, 1.5f);
        if (fire > 0)
        {
            int flames = 3 + (int)(fire * 8);
            // In a dome in its middle: at its edge other rooms stand.
            float span = shape.Round ? shape.Half.X * 0.6f : shape.Half.X * 1.7f, floor = shape.Round ? shape.Centre.Y + shape.Half.Y * 0.3f : max.Y - 3;
            for (int i = 0; i < flames; i++)
            {
                float x = shape.Centre.X - span / 2 + span * (i + 0.5f) / flames, high = (9 + 9 * fire) * (0.75f + 0.25f * MathF.Sin(time * 11 + i * 2.1f));
                dl.AddTriangleFilled(new Vector2(x - 5, floor), new Vector2(x + 5, floor), new Vector2(x, floor - high), Kit.U32(new Vector4(1, 0.45f, 0.12f, 0.85f)));
                dl.AddTriangleFilled(new Vector2(x - 2.5f, floor), new Vector2(x + 2.5f, floor), new Vector2(x, floor - high * 0.55f), Kit.U32(new Vector4(1, 0.85f, 0.35f, 0.9f)));
            }
        }

        var held = share < 0.7f ? before.HeldBy : after.HeldBy;
        var wall = Kit.U32(Kit.Alpha(GroundSymbols.Side(held, siege.YourSide), 0.85f));
        if (shape.Round)
            dl.AddCircle(shape.Centre, shape.Half.X, wall, 72, 3);
        else
            dl.AddRect(min, max, wall, 4, ImDrawFlags.None, 2.5f);
        string name = char.ToUpperInvariant(room.Name[0]) + room.Name[1..];
        var state = share < 0.5f ? before : after;
        string air = $"{Now(f => f.PressureKPa):0} kPa" + (state.Air == InteriorAir.Good ? "" : ", " + AirName(state.Air)) + (smoke >= 0.05f ? $", smoke {smoke:P0}" : "");
        var text = shape.Round ? new Vector2(shape.Centre.X - Kit.Measure(name, Kit.SmallPx).X / 2, min.Y + 12) : min + new Vector2(6, 4);
        if (deck != 0)
        {
            // Points up for the upper deck and down for the lower one.
            var tip = text + new Vector2(4, deck > 0 ? 3 : 12);
            dl.AddTriangleFilled(tip, tip + new Vector2(-4, 8 * deck), tip + new Vector2(4, 8 * deck), Kit.U32(Kit.Accent));
        }
        // On the roof of one that is too narrow for it and a name.
        bool onRoof = wraps && shape.Half.X < 40;
        if (room.Objective)
            Kit.DrawGlyph(dl, Kit.Glyph.Flag, onRoof ? new Vector2(max.X - 5, min.Y - 8) : new Vector2(max.X - 11, min.Y + 12), 15, Kit.U32(GroundSymbols.Side(held, siege.YourSide)));
        float mark = deck == 0 ? 0 : 11, wide = MathF.Max(30, max.X - text.X - mark - (room.Objective && !onRoof ? 22 : 4));
        if (wraps && Kit.Measure(name, Kit.SmallPx).X > wide)
        {
            // As many whole words as fit, or the first one.
            int end = name.IndexOf(' ');
            for (int next = end; next > 0 && Kit.Measure(name[..next], Kit.SmallPx).X <= wide; next = name.IndexOf(' ', next + 1))
                end = next;
            if (end > 0)
            {
                Kit.TextFit(text, name[..end], wide, Kit.Text, Kit.SmallPx);
                text.Y += 14;
                name = name[(end + 1)..];
            }
        }
        Kit.TextFit(text + new Vector2(mark, 0), name, wide, Kit.Text, Kit.SmallPx);
        Kit.TextFit(text + new Vector2(0, 14), air, MathF.Max(30, max.X - text.X - 2), state.Air == InteriorAir.Good ? Kit.Muted : Kit.Warning, Kit.SmallPx);
    }

    static void Passage(ImDrawListPtr dl, PassageShape at, InteriorPassageView passage, InteriorPassageFrame state, float time)
    {
        var across = new Vector2(-at.Way.Y, at.Way.X);
        if (at.Round is { } round)
            dl.AddPolyline(ref round[0], round.Length, Kit.U32(Kit.Alpha(Kit.Muted, passage.IsDoor ? 0.6f : 0.35f)), ImDrawFlags.None, 3);
        // A tunnel between rooms that do not touch.
        else if (Vector2.Distance(at.From, at.To) > 3)
            foreach (int side in new[] { -1, 1 })
                dl.AddLine(at.From + across * 6 * side, at.To + across * 6 * side, Kit.U32(Kit.Alpha(Kit.Muted, passage.IsDoor ? 0.6f : 0.25f)), 1.5f);
        float half = at.Round != null ? 5 : passage.IsDoor ? 11 : 15;
        var (a, b) = (at.At - across * half, at.At + across * half);
        switch (state.State)
        {
            case InteriorDoor.Breached:
                // Jagged ends of what was there.
                uint red = Kit.U32(Kit.Danger);
                dl.AddLine(a, b, Kit.U32(new Vector4(0, 0, 0, 0.9f)), 7);
                foreach (var (end, inward) in new[] { (a, across), (b, -across) })
                {
                    dl.AddLine(end, end + inward * 5 + at.Way * 4, red, 2.5f);
                    dl.AddLine(end, end + inward * 6 - at.Way * 5, red, 2.5f);
                }
                break;
            case InteriorDoor.Open:
                dl.AddLine(a, b, Kit.U32(new Vector4(0, 0, 0, 0.8f)), 5);
                dl.AddLine(a, a + at.Way * 10, Kit.U32(Kit.Success), 3);
                break;
            default:
                bool locked = state.State == InteriorDoor.Locked;
                var colour = !passage.IsDoor ? Kit.Faint : locked ? Kit.Warning : Kit.Text;
                dl.AddLine(a, b, Kit.U32(colour), passage.IsDoor ? 5 : 3);
                if (passage.IsDoor && locked)
                    dl.AddCircleFilled(at.At, 3.5f, Kit.U32(Kit.Canvas));
                break;
        }
        if (state.State != InteriorDoor.Breached && state.Strength < 0.995)
            dl.AddLine(a, Vector2.Lerp(b, a, (float)state.Strength), Kit.U32(Kit.Danger), 3);
        // Air that rushes through.
        if (Math.Abs(state.FlowKPa) < 0.5)
            return;
        var way = state.FlowKPa > 0 ? at.Way : -at.Way;
        float strong = Math.Clamp((float)Math.Abs(state.FlowKPa) / 60, 0.25f, 1), reach = 26 + 44 * strong;
        for (int i = 0; i < 9; i++)
        {
            float t = (time * (0.9f + 0.6f * strong) + i * 0.377f) % 1, off = (i % 5 - 2) * 3.5f * (1 + 1.3f * t);
            var start = at.At + way * (reach * (t * 1.35f - 0.35f)) + across * off;
            dl.AddLine(start, start + way * (6 + 9 * strong), Kit.U32(new Vector4(0.72f, 0.9f, 1, (1 - t) * (0.45f + 0.5f * strong))), 1.8f);
        }
    }

    static void Group(ImDrawListPtr dl, GroundInteriorView view, int index, Vector2 at, InteriorGroupFrame group)
    {
        var colour = GroundSymbols.Side(view.Groups[index].Side, view.YourSide);
        float alpha = group.InFight ? 1 : group.Status == "surrendered" ? 0.65f : 0.28f;
        var (min, max) = (at - InteriorLayout.Token / 2, at + InteriorLayout.Token / 2);
        dl.AddRectFilled(min, max, Kit.U32(Kit.Alpha(Vector4.Lerp(colour, new Vector4(0, 0, 0, 1), 0.55f) with { W = 1 }, alpha)), 4);
        dl.AddRect(min, max, Kit.U32(Kit.Alpha(colour, alpha)), 4, ImDrawFlags.None, 1.5f);
        Kit.DrawGlyph(dl, group.Status == "surrendered" ? Kit.Glyph.Cross : Kit.Glyph.Person, min + new Vector2(9, 10), 11, Kit.U32(Kit.Alpha(Kit.Text, alpha)));
        Kit.TextAt(min + new Vector2(18, 3), group.Fit.ToString(), Kit.Alpha(Kit.Text, alpha), Kit.SmallPx);
        if (!group.InFight)
            return;
        // How hard it is pressed, under it.
        dl.AddRectFilled(new Vector2(min.X + 2, max.Y - 3), new Vector2(min.X + 2 + (InteriorLayout.Token.X - 4) * (float)group.Suppression / 100, max.Y - 1), Kit.U32(Kit.Warning));
        if (group.Mood is "routing" or "broken")
            Kit.TextAt(new Vector2(max.X - 7, min.Y - 5), "!", Kit.Danger, Kit.BodyPx);
    }

    static void Tooltip(GroundInteriorView view, InteriorLayout layout, Vector2[] places, InteriorFrame frame, Vector2 mouse)
    {
        for (int i = places.Length - 1; i >= 0; i--)
            if (new RoomShape(places[i], InteriorLayout.Token / 2, false).Contains(mouse))
            {
                PlainText.Tooltip(GroupTip(view, i, frame));
                return;
            }
        foreach (var p in view.Passages)
            if (Vector2.Distance(layout.Passages[p.Id].At, mouse) < 13)
            {
                PlainText.Tooltip(PassageTip(view, p.Id, frame));
                return;
            }
        foreach (var r in view.Rooms.OrderBy(r => layout.Rooms[r.Id].Half.X))
            if (layout.Rooms[r.Id].Contains(mouse))
            {
                PlainText.Tooltip(RoomTip(view, r.Id, layout.DeckOf(r.Id), frame));
                return;
            }
    }

    internal static string GroupTip(GroundInteriorView view, int group, InteriorFrame frame)
    {
        var (g, f) = (view.Groups[group], frame.Groups[group]);
        return $"{g.Name}, {g.Party}\n{f.Fit} of {g.Strength} fit{(f.Status.Length > 0 ? ", " + f.Status : "")}\nMorale {f.Morale:0} ({f.Mood}), suppression {f.Suppression:0}\nBreaching charges: {f.Charges}";
    }

    internal static string PassageTip(GroundInteriorView view, int passage, InteriorFrame frame)
    {
        var (p, f) = (view.Passages[passage], frame.Passages[passage]);
        string Side(int room) => room < 0 ? "outside" : view.Rooms[room].Name;
        return $"{(p.IsDoor ? "Door" : "Wall")}, {Side(p.RoomA)} to {Side(p.RoomB)}: {(p.IsDoor || f.State == InteriorDoor.Breached ? DoorName(f.State) : "whole")}\n{f.Strength:P0} of its strength is left"
            + (Math.Abs(f.FlowKPa) >= 0.5 ? $"\nAir rushes to {(f.FlowKPa > 0 ? Side(p.RoomB) : Side(p.RoomA))}, driven by {Math.Abs(f.FlowKPa):0} kPa" : "");
    }

    /// <param name="deck">1 on the upper deck, -1 on the lower one, 0 where there is only one.</param>
    internal static string RoomTip(GroundInteriorView view, int room, int deck, InteriorFrame frame)
    {
        var (r, f) = (view.Rooms[room], frame.Rooms[room]);
        return $"{r.Name}, {r.VolumeM3:N0} m3{(r.Objective ? ", an objective" : "")}{deck switch { > 0 => ", upper deck", < 0 => ", lower deck", _ => "" }}\n{f.PressureKPa:0} kPa, {f.OxygenKPa:0.0} kPa of oxygen: {AirName(f.Air)}\nSmoke {f.Smoke:0}%{(f.LaserShare < 0.995 ? $" (lets {f.LaserShare:P0} of a laser through)" : "")}, fire {f.Fire:0}%, wrecked {f.Damage:0}%"
            + (f.LeakM2 > 0 ? $"\nLeaks through {f.LeakM2:0.##} m2" : "") + (view.SideNames.Count > 0 ? $"\nHeld by {view.SideNames[f.HeldBy]}" : "");
    }

    static void Legend()
    {
        void Patch(Vector4 colour, string text, string tip)
        {
            Kit.SameLineIfFits(90, 12);
            var p = ImGui.GetCursorScreenPos();
            ImGui.GetWindowDrawList().AddRectFilled(p + new Vector2(0, 3), p + new Vector2(12, 13), Kit.U32(colour), 2);
            ImGui.GetWindowDrawList().AddRect(p + new Vector2(0, 3), p + new Vector2(12, 13), Kit.U32(Kit.Line), 2);
            ImGui.Dummy(new Vector2(12, 14));
            ImGui.SameLine(0, 5);
            Kit.Small(text);
            Kit.Tip(tip);
        }
        foreach (var air in Enum.GetValues<InteriorAir>())
            Patch(AirColour(air), AirName(air), "The air of a room, by its colour. People without a sealed suit only last in air that is breathable.");
        Patch(Kit.Text, "closed door", "Airtight; anybody can open it.");
        Patch(Kit.Warning, "locked door", "The defenders have the keys. Attackers blow it in.");
        Patch(Kit.Success, "open door", "Air and shots go through.");
        Patch(Kit.Danger, "blown in", "A hole that nobody can shut until it is repaired.");
        Patch(Kit.Faint, "wall", "Outer and inner walls that charges can go through.");
    }

    void Controls(InteriorPlayer player)
    {
        var view = player.View;
        float at = (float)player.At;
        ImGui.SetNextItemWidth(-1);
        if (DotSlider.SliderFloat("##siege-time", ref at, 0, Math.Max(1, view.Beats), "", ImGuiSliderFlags.NoInput))
            player.Seek(Math.Round(at));
        if (Kit.IconButton("##siege-back", Kit.Glyph.ChevronLeft, "Back a beat", size: 30, enabled: player.At > 0))
            player.Step(-1);
        ImGui.SameLine();
        if (Kit.Button((player.Playing ? "Pause" : "Play") + "##siege-play", Kit.Tone.Primary, player.Playing ? Kit.Glyph.Pause : Kit.Glyph.Play, 92, 30))
        {
            if (player.Playing)
                player.Pause();
            else
                player.Play();
        }
        ImGui.SameLine();
        if (Kit.IconButton("##siege-on", Kit.Glyph.ChevronRight, "On a beat", size: 30, enabled: !player.AtEnd))
            player.Step(1);
        ImGui.SameLine(0, 14);
        if (Kit.Segmented("siege-speed", ref _speed, _speedNames))
            player.BeatsPerSecond = _speeds[_speed];
        Kit.Tip($"At 1x a beat of {view.BeatSeconds:0} seconds takes a second.");
        ImGui.SameLine(0, 14);
        ImGui.AlignTextToFramePadding();
        Kit.Small(player.Follows && player.AtEnd ? "Live: it goes on as the game's clock runs" : player.AtEnd ? "The end" : player.At == 0 ? "The start" : $"Beat {player.Beat + 1} of {view.Beats}", player.Follows ? Kit.Warning : Kit.Muted);
        if (!view.Over && !player.Follows)
        {
            ImGui.SameLine();
            if (Kit.Button("Go live", Kit.Tone.Secondary, Kit.Glyph.Clock, height: 26, px: Kit.SmallPx))
                player.Seek(view.Beats);
        }
    }

    // ----- beside it -----

    internal static void Occupation(GroundOccupationView held)
    {
        Kit.BeginCard("siege-occupation", held.ChangePerDay < 0 ? Kit.Danger : Kit.Warning, padding: 12);
        Kit.Label("Under occupation", px: Kit.TitlePx);
        Kit.Wrapped($"Taken from {held.FormerOwner} on {held.Since:yyyy-MM-dd}. {held.Status}.", Kit.Text, Kit.SmallPx);
        void Line(string name, double share, string text, Vector4 colour, string tip)
        {
            Kit.Small(name);
            Kit.Tip(tip);
            ImGui.SameLine(80);
            var p = ImGui.GetCursorScreenPos() + new Vector2(0, 5);
            Kit.DrawBar(ImGui.GetWindowDrawList(), p, new Vector2(120, 6), (float)Math.Clamp(share, 0, 1), colour);
            ImGui.Dummy(new Vector2(120, 6));
            ImGui.SameLine();
            Kit.Small(text, Kit.Text);
        }
        Line("Control", held.Control / 100, $"{held.Control:0}%, {held.ChangePerDay:+0.0;-0.0;0} a day", held.Control < 25 ? Kit.Danger : Kit.Accent, "At 100% the colony is settled and the occupation is over. At 0% its people rise, and it goes back to its former owner.");
        Line("Unrest", 1 - held.Control / 100, $"{100 - held.Control:0}%", Kit.Warning, "What control is missing.");
        Line("Garrison", (double)held.Garrison / Math.Max(1, held.GarrisonNeeded), $"{held.Garrison} of {held.GarrisonNeeded} people", held.Garrison >= held.GarrisonNeeded ? Kit.Success : Kit.Danger, "Fit people of your armies that stand at the colony. Too few of them, and control slips away.");
        Line("Output", held.OutputShare, $"{held.OutputShare:P0} of the usual", Kit.Teal, "What its industry, mines and labs do. It grows with control.");
        Kit.EndCard();
    }

    static void Ruins(GroundSiegeView siege)
    {
        Kit.BeginCard("siege-ruins", siege.Ruins.Count > 0 ? Kit.Danger : Kit.Success, padding: 12);
        Kit.Label(siege.Ruins.Count > 0 ? "In ruins" : "Whole again", px: Kit.TitlePx);
        Kit.Wrapped(siege.Ruins.Count > 0 ? "The colony repairs some of it every day, the outer walls and doors first. An assault before it is done goes in through the holes."
            : "Everything that the fight broke is repaired.", Kit.Muted, Kit.SmallPx);
        foreach (var line in siege.Ruins)
            Kit.Wrapped(line, Kit.Text, Kit.SmallPx);
        Kit.EndCard();
    }

    static void Forces(InteriorPlayer player)
    {
        var view = player.View;
        var frame = player.Share < 0.5f ? player.Before : player.After;
        Kit.BeginCard("siege-forces", padding: 10);
        for (int side = 0; side < 2; side++)
        {
            var groups = view.Groups.Select((g, i) => (Group: g, Frame: frame.Groups[i])).Where(g => g.Group.Side == side).ToList();
            var colour = GroundSymbols.Side(side, view.YourSide);
            Kit.Label($"{(side == 0 ? "Attack" : "Defence")}: {groups.Sum(g => g.Frame.InFight ? g.Frame.Fit : 0)} of {groups.Sum(g => g.Group.Strength)} still fight", colour, Kit.SmallPx);
            int rooms = frame.Rooms.Count(r => r.HeldBy == side);
            Kit.Small($"{groups.Count(g => g.Frame.InFight)} of {groups.Count} groups, {rooms} of {frame.Rooms.Count} rooms"
                + (groups.Count(g => g.Frame.Status == "surrendered") is > 0 and var gave ? $", {gave} surrendered" : ""));
        }
        Kit.EndCard();
    }

    void Log(InteriorPlayer player)
    {
        if (Kit.Chip("Only what matters most", _onlyImportant))
            (_onlyImportant, _beatInView) = (!_onlyImportant, -1);
        Kit.Tip("Charges, air that is lost, rooms taken and groups that give up.");
        if (ImGui.BeginChild("##siege-log", Vector2.Zero, ImGuiChildFlags.Borders))
        {
            int beat = -1;
            // What is to come is not told before it is shown.
            foreach (var line in player.View.Log.Where(l => (!_onlyImportant || l.Important) && l.Beat < player.At))
            {
                if (line.Beat != beat)
                {
                    beat = line.Beat;
                    if (Kit.Link($"{player.TimeText(beat)}##beat{beat}", beat == player.Beat ? Kit.Accent : Kit.Muted, Kit.SmallPx))
                        player.Seek(beat);
                }
                var colour = line.Group >= 0 ? GroundSymbols.Side(player.View.Groups[line.Group].Side, player.View.YourSide) : Kit.Warning;
                Kit.Wrapped(line.Text, line.Important ? colour : Kit.Alpha(Kit.Text, 0.8f), Kit.SmallPx);
            }
            if (beat < 0)
                Kit.Small("Nothing has happened yet.");
            if (_beatInView != player.Beat || player.Playing)
            {
                _beatInView = player.Beat;
                ImGui.SetScrollHereY(1);
            }
        }
        ImGui.EndChild();
    }
}
