using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// The Ground Forces function: a faction's battles, assaults on colonies and armies with their orders, the map of a planet with them (<see cref="GroundFlatMap"/>), the form that raises an army and says what it costs, and
/// the builder of its groups and formations. A battle's playback and an assault open in windows of their own, and the units themselves are
/// designed in the Design panel (<see cref="GroundUnitDesignWindow"/>).
/// </summary>
public class GroundForcesWindow : UniquePulsarGuiWindow<GroundForcesWindow>
{
    internal const string Title = "Ground Forces";
    /// <summary>The Space Master's tool that makes armies free, registered by the host.</summary>
    internal const string FreeArmiesTool = "ground-free-armies";

    internal enum View { Overview, Map, Raise, Formations, Air }

    static readonly string[] _views = { "Overview", "Map", "Raise", "Formations", "Air" };
    static readonly Kit.Glyph[] _viewGlyphs = { Kit.Glyph.Army, Kit.Glyph.Globe, Kit.Glyph.Plus, Kit.Glyph.Person, Kit.Glyph.Rocket };
    static readonly string[] _postures = Enum.GetNames<GroundPosture>();
    /// <summary>The orders on an army's card: the postures, and one that is none.</summary>
    static readonly string[] _orders = _postures.Append("Reinforce").ToArray();
    const string PostureTip = "Attack: goes for the enemy, marches on after a victory, and storms a hostile colony that it reaches. At a colony of yours it sallies out against an enemy army that comes near, and goes back.\nDefend: digs in where it stands. At a colony of yours it does not go out to fight. When the colony is attacked, armed vehicles and the soldiers with the longest reach hold positions outside, and the rest the inside; those who are driven back go in, and all defend it room by room.\nWithdraw: breaks off a battle and goes home. At a colony of yours all soldiers stay inside.";

    readonly CommandRefusalNotice _refusal = new();
    GroundFormationBuilder _builder = new();
    /// <summary>The game whose groups are in the builder and the forms.</summary>
    IGameClient? _client;
    readonly GroundFlatMap _map = new();
    /// <summary>What the army of the form has, of groups and of formations.</summary>
    readonly Dictionary<string, int> _groups = new(), _formations = new();
    View _view;
    string _notice = "", _name = "";
    int _home = -1, _goal = -1, _posture;
    /// <summary>The army that the groups of the form are for, or -1 for a new one.</summary>
    int _forArmy = -1;
    /// <summary>An army was raised by the form's last order. Set on whichever thread the order ends.</summary>
    volatile bool _raised;
    /// <summary>By battle, what the missiles of a fleet that is to support it are aimed at.</summary>
    readonly Dictionary<int, AttackProfile> _aims = new();
    /// <summary>The fleet picked for each battle, and the place picked for each army.</summary>
    readonly Dictionary<int, int> _fleets = new(), _goals = new(), _targets = new();
    /// <summary>The armies whose cards show whom they could reinforce, and by army the one picked for that.</summary>
    readonly HashSet<int> _reinforcing = new();
    readonly Dictionary<int, int> _others = new();
    /// <summary>By ship, the place picked for its troops to go down to, and the latitude and longitude typed in for any other. By army, the ship picked for it.</summary>
    readonly Dictionary<int, int> _landings = new(), _carriers = new(), _flotillas = new();
    readonly Dictionary<int, Vector2> _typed = new();
    readonly GroundAirbases _airbases = new();
    readonly MarchForecasts _marches = new();

    internal static GroundForcesWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<GroundForcesWindow>(out var window))
            return window;
        return _uiState.AddUniqueWindow(new GroundForcesWindow());
    }

    /// <summary>Shows the armies and battles, with something to tell above them.</summary>
    internal void Open(string notice)
    {
        _notice = notice;
        GroundForcesSource.Refresh();
        Open(View.Overview);
    }

    internal void Open(View view)
    {
        _view = view;
        SetActive();
    }

    /// <summary>Begins a group with a unit design in it.</summary>
    internal void OpenGroupOf(string design)
    {
        Builder().NewGroup(design);
        Open(View.Formations);
    }

    GroundFormationBuilder Builder()
    {
        ForgetOtherGame();
        return _builder;
    }

    /// <summary>What was picked and built in another game is not for this one.</summary>
    void ForgetOtherGame()
    {
        if (_uiState.GameClient == _client)
            return;
        (_client, _builder) = (_uiState.GameClient, new());
        _groups.Clear();
        _formations.Clear();
        _airbases.Picked = "";
    }

    /// <summary>Puts a group in the builder, or a new one when the id is null, without showing this panel.</summary>
    internal void EditGroup(string? group)
    {
        if (_uiState.GameClient is { } client)
            Builder().Open(group, GroundForcesSource.Get(client));
    }

    internal void ResumeBuilder() => Builder().Resume();

    /// <summary>The builder inside another window (the Design panel). It is the same one as here, with what is on its table.</summary>
    internal void DrawBuilder()
    {
        if (_uiState.GameClient is not { } client)
            return;
        Kit.PushBody();
        var forces = GroundForcesSource.Get(client);
        if (forces.Reason.Length > 0)
            Kit.Empty("ground-group-none", Kit.Glyph.Army, "No ground forces", forces.Reason);
        else
        {
            _refusal.Draw(0);
            Build(client, forces);
        }
        Kit.PopFont();
    }

    void Build(IGameClient client, GroundForcesView forces) => Builder().Draw(client, forces, Watch, id =>
    {
        if (forces.GroupDesigns.Any(g => g.Id == id && g.Flies))
        {
            _airbases.Picked = id;
            Open(View.Air);
            return;
        }
        // An army of this, and nothing else.
        bool formation = forces.Formations.Any(f => f.Id == id);
        _formations.Clear();
        _groups.Clear();
        (formation ? _formations : _groups)[id] = 1;
        Open(View.Raise);
    });

    /// <summary>The builder needs the room of the whole map area.</summary>
    internal bool DesignerShown => IsActive && _view == View.Formations;

    internal override void Display()
    {
        if (!IsActive || _uiState.GameClient is not { } client)
            return;
        ImGui.SetNextWindowSize(new Vector2(760, 680), ImGuiCond.FirstUseEver);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
        using var w = Window.Scope(Title, ref IsActive, _flags);
        ImGui.PopStyleColor();
        if (!w.Visible)
            return;
        Kit.PushBody();
        Kit.PushInherited();
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
        var forces = GroundForcesSource.Get(client);
        if (forces.Reason.Length > 0)
            Kit.Empty("ground-none", Kit.Glyph.Army, "No ground forces", forces.Reason);
        else
            Content(client, forces);
        ImGui.PopStyleVar();
        Kit.PopInherited();
        Kit.PopFont();
    }

    void Content(IGameClient client, GroundForcesView forces)
    {
        ForgetOtherGame();
        if (_raised)
        {
            _raised = false;
            _name = "";
            _groups.Clear();
            _formations.Clear();
            _view = View.Overview;
        }
        int view = (int)_view;
        if (Kit.Segmented("ground-view", ref view, _views, _viewGlyphs))
            _view = (View)view;
        if (_uiState.DevTools.FirstOrDefault(t => t.Key == FreeArmiesTool) is { } tool && (_uiState.SMenabled || tool.IsActive()))
        {
            Kit.SameLineIfFits(150, 14);
            bool free = tool.IsActive();
            if (Kit.Toggle("ground-free", "Free armies", ref free))
            {
                tool.Toggle();
                GroundForcesSource.Refresh();
            }
            Kit.Tip("For testing: an army costs nothing and is ready at once. Off, it takes people, goods and time from its colony.");
        }
        _refusal.Draw(0);
        if (_notice.Length > 0 && Kit.Callout("ground-notice", Kit.Glyph.Flag, Kit.Warning, "Space Master", _notice, "OK"))
            _notice = "";

        if (_view is View.Overview or View.Formations)
        {
            if (Kit.Button("Open Ground Unit Designer", Kit.Tone.Secondary, Kit.Glyph.Ruler, height: 28, px: Kit.SmallPx))
                DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, null);
            Kit.Tip("Soldiers and vehicles are designed in the Design panel, under Ground Units, and their weapons under Ground Parts.");
        }
        if (_view == View.Formations)
        {
            Build(client, forces);
            return;
        }
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        // A scroll place for each view.
        if (ImGui.BeginChild("##ground-" + _view, Vector2.Zero))
        {
            if (_view == View.Raise)
                Raise(client, forces);
            else if (_view == View.Map)
                _map.Draw(client, _uiState, forces);
            else if (_view == View.Air)
                _airbases.Draw(forces, command => Order(client, command));
            else
                Overview(client, forces);
            ImGui.Dummy(new Vector2(0, 6));
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    void Order(IGameClient client, GameCommand command) => Watch(client.SubmitCommandAsync(command));

    void Watch(Task<CommandResult> order)
    {
        _refusal.Watch(0, order);
        GroundForcesSource.Refresh();
    }

    // ----- armies and battles -----

    void Overview(IGameClient client, GroundForcesView forces)
    {
        Kit.Eyebrow(forces.Armies.Count == 0 ? "Armies" : $"Armies ({forces.Armies.Count})");
        if (forces.Armies.Count == 0 && Kit.Empty("ground-no-armies", Kit.Glyph.Army, "No armies yet", "A colony raises one from its people and its stock.", "Raise an army"))
            _view = View.Raise;
        foreach (var army in forces.Armies)
            Army(client, forces, army);

        Kit.Eyebrow(forces.Battles.Count == 0 ? "Battles" : $"Battles ({forces.Battles.Count})");
        if (forces.Battles.Count == 0)
            Kit.Empty("ground-no-battles", Kit.Glyph.Flag, "No ground battles", "One begins when hostile armies meet on a planet.", height: 96);
        foreach (var battle in forces.Battles.OrderBy(b => b.Over).ThenByDescending(b => b.Id))
            Battle(client, forces, battle);

        if (forces.Sieges.Count > 0)
            Kit.Eyebrow($"Colonies and ships fought over ({forces.Sieges.Count})");
        foreach (var siege in forces.Sieges)
            Siege(siege);

        if (forces.TroopShips.Count > 0)
            Kit.Eyebrow($"Troops aboard ships ({forces.TroopShips.Count})");
        foreach (var ship in forces.TroopShips)
            TroopShip(client, ship);

        if (forces.Flights.Count > 0)
            Kit.Eyebrow($"Between ship and ground ({forces.Flights.Count})");
        foreach (var flight in forces.Flights)
            Flight(flight);
    }

    void Battle(IGameClient client, GroundForcesView forces, GroundBattleView battle)
    {
        ImGui.PushID(battle.Id);
        var colour = battle.Over ? Kit.Faint : battle.WindowOpen ? Kit.Danger : Kit.Warning;
        Kit.BeginCard("battle" + battle.Id, colour, padding: 12);
        Kit.Label($"{battle.Name} on {battle.BodyName}", px: Kit.TitlePx);
        Kit.SameLineIfFits(110, 10);
        Kit.Pill(battle.Over ? "Over" : battle.WindowOpen ? "Fighting now" : "Between clashes", colour);
        for (int side = 0; side < battle.SideNames.Count; side++)
        {
            if (side > 0)
            {
                ImGui.SameLine(0, 6);
                Kit.Small("against");
                ImGui.SameLine(0, 6);
            }
            Kit.Label(battle.SideNames[side] + (side == battle.YourSide ? " (you)" : ""), GroundSymbols.Side(side, battle.YourSide), Kit.SmallPx);
        }
        Kit.Wrapped($"{battle.Type.Name}. {battle.Type.Goal}", Kit.Muted, Kit.SmallPx);
        Kit.Wrapped(battle.State + ".", Kit.Text, Kit.SmallPx);

        if (battle.Clashes.Count == 0)
            Kit.Wrapped("A clash can be watched once it has been fought to its end.", Kit.Muted, Kit.SmallPx);
        else
        {
            var last = battle.Clashes[^1];
            Kit.Wrapped($"{last.Opened:yyyy-MM-dd HH:mm}  {last.Text}", Kit.Muted, Kit.SmallPx);
            if (Kit.Button("Watch the last clash", Kit.Tone.Primary, Kit.Glyph.Play, height: 28, px: Kit.SmallPx))
                GroundBattleWindow.GetInstance().Open(battle.Id, last.Index);
            Kit.Tip("Plays it back on its map, with a log in which every hit can be seen again in 3D.");
            Kit.SameLineIfFits(120);
            if (Kit.Button("After action", Kit.Tone.Secondary, Kit.Glyph.List, height: 28, px: Kit.SmallPx))
                GroundBattleWindow.GetInstance().Open(battle.Id, last.Index, report: true);
            Kit.Tip("What each group did, and what it cost.");
            foreach (var clash in battle.Clashes.SkipLast(1).Reverse())
            {
                Kit.SameLineIfFits(110);
                if (Kit.Chip($"Clash {clash.Index + 1}, {clash.Opened:dd MMM}", false))
                    GroundBattleWindow.GetInstance().Open(battle.Id, clash.Index);
                Kit.Tip($"Watch it.\n{clash.Text}");
            }
        }

        if (!battle.Over && battle.YourSide != null)
            Support(client, forces, battle);
        if (battle.Notes.Count > 0 && ImGui.TreeNode("What happened between the clashes"))
        {
            foreach (var note in battle.Notes)
                Kit.Wrapped(note, Kit.Muted, Kit.SmallPx);
            ImGui.TreePop();
        }
        Kit.EndCard();
        ImGui.PopID();
    }

    /// <summary>A colony that is or was assaulted, with its ruins and occupation, or a ship that is or was boarded.</summary>
    static void Siege(GroundSiegeView siege)
    {
        ImGui.PushID(siege.ColonyId);
        var colour = !siege.Over ? Kit.Danger : siege.Occupation != null ? Kit.Warning : Kit.Faint;
        Kit.BeginCard("siege" + siege.ColonyId, colour, padding: 12);
        Kit.Label(siege.ColonyName + GroundSiegeWindow.Place(siege), px: Kit.TitlePx);
        Kit.SameLineIfFits(110, 10);
        Kit.Pill(!siege.Over ? siege.IsShip ? "Boarded" : "Under assault" : siege.Occupation != null ? "Occupied" : siege.Ruins.Count > 0 ? "In ruins" : "Over", colour);
        if (siege.SideNames.Count > 0)
        {
            Kit.Label(siege.SideNames[0] + (siege.YourSide == 0 ? " (you)" : ""), GroundSymbols.Side(0, siege.YourSide), Kit.SmallPx);
            ImGui.SameLine(0, 6);
            Kit.Small(siege.IsShip ? $"boarded the {siege.Building} of" : $"attacked the {siege.Building.ToLowerInvariant()} of");
            ImGui.SameLine(0, 6);
            Kit.Label(siege.SideNames[1] + (siege.YourSide == 1 ? " (you)" : ""), GroundSymbols.Side(1, siege.YourSide), Kit.SmallPx);
            Kit.Wrapped($"{siege.Started:yyyy-MM-dd HH:mm}  {siege.State}.", Kit.Text, Kit.SmallPx);
        }
        if (siege.Occupation is { } held)
            Kit.Wrapped($"Control {held.Control:0}% ({held.ChangePerDay:+0.0;-0.0;0} a day), garrison {held.Garrison} of {held.GarrisonNeeded}. {held.Status}.", held.ChangePerDay < 0 ? Kit.Danger : Kit.Muted, Kit.SmallPx);
        if (siege.Ruins.Count > 0)
            Kit.Wrapped($"{siege.Ruins.Count} things in it are still broken.", Kit.Muted, Kit.SmallPx);
        if (siege.SideNames.Count > 0 && Kit.Button(siege.Over ? siege.IsShip ? "Watch the boarding" : "Watch the assault" : "Watch it live", Kit.Tone.Primary, Kit.Glyph.Play, height: 28, px: Kit.SmallPx))
            GroundSiegeWindow.GetInstance().Open(siege.ColonyId);
        if (siege.SideNames.Count > 0)
        {
            Kit.SameLineIfFits(120);
            if (Kit.Button("After action", Kit.Tone.Secondary, Kit.Glyph.List, height: 28, px: Kit.SmallPx))
                GroundSiegeWindow.GetInstance().Open(siege.ColonyId, report: true);
            Kit.Tip("What each group did, and what it cost.");
        }
        if (siege.Over && (siege.Ruins.Count > 0 || siege.Occupation != null && siege.Yours))
        {
            Kit.SameLineIfFits(170);
            if (Kit.Button("See it as it is now", Kit.Tone.Secondary, Kit.Glyph.Shield, height: 28, px: Kit.SmallPx))
                GroundSiegeWindow.GetInstance().Open(siege.ColonyId, now: true);
        }
        Kit.EndCard();
        ImGui.PopID();
    }

    /// <summary>Troops on their way up or down.</summary>
    static void Flight(GroundFlightView flight)
    {
        Kit.BeginCard("flight" + flight.Id, Kit.Warning, padding: 12);
        Kit.Label(flight.Name, px: Kit.TitlePx);
        Kit.SameLineIfFits(110, 10);
        Kit.Pill("Under way", Kit.Warning);
        Kit.Wrapped($"{flight.Strength} strong, it {flight.Doing}, there at {flight.Arrives:yyyy-MM-dd HH:mm}.", Kit.Text, Kit.SmallPx);
        Kit.Wrapped(string.Join(", ", flight.Groups.Select(g => $"{g.Count} x {g.Name}")), Kit.Muted, Kit.SmallPx);
        Kit.EndCard();
    }

    /// <summary>Where a ship's troops can go down, and how: whole in landers, or fast in pods.</summary>
    void Down(IGameClient client, GroundTroopShipView ship)
    {
        if (ship.BodyId < 0)
        {
            Kit.Wrapped("No landing: " + ship.NoLanding, Kit.Faint, Kit.SmallPx);
            return;
        }
        var places = ship.Landings.Select((l, i) => (i, l.Name)).Append((ship.Landings.Count, "open ground, by latitude and longitude")).ToList();
        int picked = Pick("##landing", places, _landings.GetValueOrDefault(ship.ShipId, -1), 260);
        _landings[ship.ShipId] = picked;
        bool open = picked == ship.Landings.Count;
        var (latitude, longitude) = (0.0, 0.0);
        string land = "", drop = "";
        if (open)
        {
            var typed = _typed.GetValueOrDefault(ship.ShipId, ship.Landings.Count == 0 ? default : new Vector2((float)ship.Landings[0].LatitudeDeg, (float)ship.Landings[0].LongitudeDeg));
            ImGui.SetNextItemWidth(260);
            if (ImGui.InputFloat2("latitude, longitude", ref typed, "%.2f"))
                _typed[ship.ShipId] = typed;
            (latitude, longitude) = (typed.X, typed.Y);
        }
        else
        {
            var place = ship.Landings[picked];
            (latitude, longitude, land, drop) = (place.LatitudeDeg, place.LongitudeDeg, place.LandRefusal, place.DropRefusal);
            Kit.SameLineIfFits(250);
        }
        if (Kit.Button("Land", Kit.Tone.Secondary, Kit.Glyph.Flag, height: 28, px: Kit.SmallPx, enabled: land.Length == 0))
            Order(client, new LandTroopsCommand(ship.ShipId, latitude, longitude));
        GroundUnitDesigner.ItemDrawn?.Invoke("land");
        Kit.Tip($"Landers bring all troops down to {ship.BodyName} whole, where no enemy is near. They stand there as an army and dig in.{(land.Length > 0 ? "\n" + land : "")}");
        Kit.SameLineIfFits(130);
        if (Kit.Button("Drop Pods", Kit.Tone.Danger, Kit.Glyph.Rocket, height: 28, px: Kit.SmallPx, enabled: drop.Length == 0))
            Order(client, new DropPodAssaultCommand(ship.ShipId, latitude, longitude));
        GroundUnitDesigner.ItemDrawn?.Invoke("drop-pods");
        Kit.Tip($"All troops drop in pods: there in minutes, scattered, and not all alive. They attack whoever is there, and storm a hostile colony.{(open ? "" : FormattableString.Invariant($"\nAbout {ship.Landings[picked].DropLoss:P0} of them would be lost on the way down."))}{(drop.Length > 0 ? "\n" + drop : "")}");
        if (land.Length > 0 && drop.Length == 0)
            Kit.Wrapped(land, Kit.Faint, Kit.SmallPx);
        else if (drop.Length > 0)
            Kit.Wrapped(drop, Kit.Warning, Kit.SmallPx);
    }

    /// <summary>A ship with troops, whom they can board and where they can land.</summary>
    void TroopShip(IGameClient client, GroundTroopShipView ship)
    {
        ImGui.PushID(ship.ShipId);
        Kit.BeginCard("troops" + ship.ShipId, ship.BoardsId >= 0 ? Kit.Danger : Kit.Faint, padding: 12);
        Kit.Label(ship.Name, px: Kit.TitlePx);
        Kit.Wrapped($"{ship.Fit} of {ship.Strength} people fit, {ship.Doing}.", Kit.Text, Kit.SmallPx);
        Kit.Wrapped(string.Join(", ", ship.Groups.Select(g => $"{g.Count} x {g.Name}")), Kit.Muted, Kit.SmallPx);
        if (ship.RoomKg > 0)
            Kit.Small($"{Weight(ship.TakenKg)} of {Weight(ship.RoomKg)} of berths taken");
        if (ship.BoardsId < 0 && ship.Groups.Count > 0)
            Down(client, ship);
        if (ship.BoardsId < 0 && ship.Targets.Count == 0)
            Kit.Wrapped("No hostile ship is in sight.", Kit.Faint, Kit.SmallPx);
        else if (ship.BoardsId < 0)
        {
            int picked = Pick("##target", ship.Targets.Select(t => (t.ShipId, $"{t.Name}, {t.DistanceKm:N0} km")).ToList(), _targets.GetValueOrDefault(ship.ShipId, -1), 260);
            _targets[ship.ShipId] = picked;
            string refusal = ship.Targets.First(t => t.ShipId == picked).Refusal;
            Kit.SameLineIfFits(120);
            if (Kit.Button("Board Ship", Kit.Tone.Primary, Kit.Glyph.ChevronRight, height: 28, px: Kit.SmallPx, enabled: refusal.Length == 0))
                Order(client, new BoardShipCommand(ship.ShipId, picked));
            Kit.Tip("All fit troops go across and fight from room to room. Whoever holds the bridge in the end has the ship.");
            if (refusal.Length > 0)
                Kit.Wrapped(refusal, Kit.Warning, Kit.SmallPx);
        }
        Kit.EndCard();
        ImGui.PopID();
    }

    /// <summary>The fleets that fire on the enemy from orbit, and one more.</summary>
    void Support(IGameClient client, GroundForcesView forces, GroundBattleView battle)
    {
        foreach (var fleet in forces.Fleets.Where(f => f.SupportsBattleId == battle.Id))
        {
            Kit.Small($"{fleet.Name} supports it from orbit.", Kit.Success);
            ImGui.SameLine();
            if (Kit.Button($"Stop##{fleet.Id}", Kit.Tone.Ghost, height: 22, px: Kit.SmallPx))
                Order(client, new SupportGroundBattleCommand(fleet.Id, -1));
            if (fleet.HasMissiles && Aim(fleet.Id, fleet.Profile) is var aim && aim != fleet.Profile)
                Order(client, new SupportGroundBattleCommand(fleet.Id, battle.Id) { Profile = aim });
        }
        var able = forces.Fleets.Where(f => f.CanSupport && f.SystemId == battle.SystemId && f.SupportsBattleId != battle.Id).ToList();
        if (able.Count > 0)
        {
            int picked = Pick("##fleet", able.Select(f => (f.Id, f.Name)).ToList(), _fleets.GetValueOrDefault(battle.Id, -1), 200);
            _fleets[battle.Id] = picked;
            var profile = _aims.GetValueOrDefault(battle.Id);
            if (able.Any(f => f.Id == picked && f.HasMissiles))
                _aims[battle.Id] = profile = Aim(battle.Id, profile);
            Kit.SameLineIfFits(190);
            if (Kit.Button("Support Ground Battle", Kit.Tone.Secondary, Kit.Glyph.Rocket, height: 28, px: Kit.SmallPx))
                Order(client, new SupportGroundBattleCommand(picked, battle.Id) { Profile = profile });
            Kit.Tip("The fleet's guns and ground attack missiles fire on the enemy in this battle whenever they pass over it during a clash.");
        }
        else if (battle.Supporters.Count == 0)
            Kit.Wrapped("No fleet of yours in this system has a gun or a ground attack missile, and a fire control, to support it with.", Kit.Faint, Kit.SmallPx);
    }

    /// <summary>What a fleet's missiles are to be aimed at, on the line of what was drawn last.</summary>
    static AttackProfile Aim(int id, AttackProfile now)
    {
        Kit.SameLineIfFits(170);
        var picked = (AttackProfile)Pick($"##aim{id}", new[] { ((int)AttackProfile.Direct, "Missiles: direct"), ((int)AttackProfile.TopAttack, "Missiles: top attack"), ((int)AttackProfile.BunkerBuster, "Missiles: bunker buster") }, (int)now, 170);
        Kit.Tip("What the fleet's missiles are aimed at. Its guns are not changed by it.\nDirect: the whole blast, for people in the open.\nTop attack: a seeker brings it down on the roof of a vehicle, where the armour is thin; the blast is small.\nBunker buster: it goes into the ground first, so trenches and bunkers help much less, and wrecks them; the blast is smaller.");
        return picked;
    }

    void Army(IGameClient client, GroundForcesView forces, GroundArmyView army)
    {
        ImGui.PushID(army.Id);
        Kit.BeginCard("army" + army.Id, padding: 12);
        Kit.Label(army.Name, px: Kit.TitlePx);
        Kit.SameLineIfFits(110, 10);
        // What it has to do with a crossing of the sea says more than that it is ready.
        bool busy = army.BattleId >= 0 || army.AssaultId >= 0 || army.ReadyAt != null;
        if (busy || army.Ferry.Length == 0)
            Kit.Pill(army.BattleId >= 0 ? army.Defence.Length > 0 ? "Defending outside" : "In battle" : army.AssaultId >= 0 ? army.GarrisonId >= 0 ? "Defending inside" : "Storming in" : army.ReadyAt != null ? "Mustering" : army.Doing.StartsWith("marches") ? "Marching" : "Ready",
                army.BattleId >= 0 || army.AssaultId >= 0 ? Kit.Danger : army.ReadyAt != null ? Kit.Warning : Kit.Success);
        else
            Kit.Pill(army.Ferry, Kit.Teal);
        if (busy && army.Ferry.Length > 0)
        {
            Kit.SameLineIfFits(180, 6);
            Kit.Pill(army.Ferry, Kit.Teal);
        }
        ArmyMarks.StationPill(army);
        Kit.Wrapped($"On {army.BodyName}. It {(army.BattleId >= 0 ? "is " : "")}{army.Doing}.", Kit.Text, Kit.SmallPx);
        Kit.Wrapped(string.Join(", ", army.Groups.Select(g => $"{g.Count} x {g.Name}")), Kit.Muted, Kit.SmallPx);
        if (army.Defence.Length > 0)
            Kit.Wrapped(army.Defence, Kit.Text, Kit.SmallPx);
        Kit.Small(army.DeckKg > 0 ? $"Sails {army.KmPerDay:0} km a day. Room for {army.Seats} soldiers and {Weight(army.DeckKg)} of vehicles and guns."
            : $"Marches {army.KmPerDay:0} km a day over open, level ground." + (army.Seats > 0 ? $" Its transports have {army.Seats} seats for {army.OnFoot} on foot." : ""));
        Kit.Tip(army.DeckKg > 0 ? "It takes an army across the sea: soldiers in its seats, and vehicles and guns on its vehicle decks. Order an army to a place across the sea, and a free flotilla with room for it comes for it."
            : "An army keeps together. When there is a transport with room for every group on foot, a seat in its own vehicles for every soldier of a group that has some, and a vehicle to tow each gun, they all ride; otherwise it goes at the pace of those who walk.\nSand, rock, ice and climbs slow a march. On each stretch the army waits for whoever is slowest there: trucks on wheels lose most, tracks least.");
        if (army.Going.Length > 0)
            Kit.Wrapped(army.Going, Kit.Text, Kit.SmallPx);
        var bar = ImGui.GetCursorScreenPos() + new Vector2(0, 5);
        Kit.DrawBar(ImGui.GetWindowDrawList(), bar, new Vector2(140, 6), (float)army.Fit / Math.Max(1, army.Strength), army.Fit * 2 < army.Strength ? Kit.Warning : Kit.Success);
        ImGui.Dummy(new Vector2(140, 6));
        ImGui.SameLine();
        Kit.Small($"{army.Fit} of {army.Strength} fit");
        Kit.Tip("People, and vehicles and guns, that can fight.");

        Kit.SameLineIfFits(80, 12);
        if (Kit.Button("Map", Kit.Tone.Ghost, Kit.Glyph.Globe, height: 24, px: Kit.SmallPx))
        {
            _map.Show(army);
            _view = View.Map;
        }
        Kit.Tip("Where it is on its planet, and where it goes.");

        bool fights = army.BattleId >= 0 || army.AssaultId >= 0;
        bool reinforces = !fights && (army.ReinforcesId >= 0 || _reinforcing.Contains(army.Id));
        int order = reinforces ? _postures.Length : (int)army.Posture;
        if (Kit.Segmented("posture" + army.Id, ref order, fights ? _postures : _orders))
        {
            if (order == _postures.Length)
                _reinforcing.Add(army.Id);
            else
            {
                _reinforcing.Remove(army.Id);
                Order(client, new SetArmyPostureCommand(army.Id, (GroundPosture)order));
            }
        }
        Kit.Tip(PostureTip + "\nReinforce: marches to another army of yours on this planet and joins it.");
        if (reinforces)
            Reinforce(client, army);
        // The place picked for it, or -1 for one that cannot be sent anywhere now.
        int goal = -1;
        GroundMarchForecast? march = null;
        if (army.BattleId >= 0)
        {
            Kit.SameLineIfFits(140, 12);
            if (Kit.Button("Watch the battle", Kit.Tone.Secondary, Kit.Glyph.Play, height: 28, px: Kit.SmallPx))
                GroundBattleWindow.GetInstance().Open(army.BattleId);
        }
        else if (army.AssaultId >= 0)
        {
            Kit.SameLineIfFits(140, 12);
            if (Kit.Button("Watch the assault", Kit.Tone.Secondary, Kit.Glyph.Play, height: 28, px: Kit.SmallPx))
                GroundSiegeWindow.GetInstance().Open(army.AssaultId);
        }
        else if (!reinforces && forces.Sites.Where(s => s.BodyId == army.BodyId).Select(s => (s.ColonyId, SiteName(s))).ToList() is { Count: > 0 } places)
        {
            Kit.SameLineIfFits(290, 12);
            goal = Pick("##goal", places, _goals.GetValueOrDefault(army.Id, -1), 180);
            _goals[army.Id] = goal;
            march = _marches.Get(client, army, goal);
            ImGui.SameLine();
            if (Kit.Button("March", Kit.Tone.Secondary, Kit.Glyph.ChevronRight, height: 28, px: Kit.SmallPx, enabled: march is not { Refusal.Length: > 0 }))
                Order(client, new MarchArmyCommand(army.Id, goal));
            Kit.Tip(army.Aboard ? "Its flotilla takes it there, or to the shore from which it can march there."
                : $"It goes there by land. Where only the sea leads there, a free flotilla with room for it fetches it at the shore, takes it across and is free again there{SeaNeeds(army)}. If it meets an enemy army on the way, they fight. Told to attack, it storms a hostile colony when it is there.");
        }
        if (army.BattleId < 0 && army.AssaultId < 0 && !army.Aboard && !army.HasArmyAboard)
        {
            Kit.SameLineIfFits(90, 12);
            if (Kit.Button("Disband", Kit.Tone.Danger, height: 28, px: Kit.SmallPx))
                Order(client, new DisbandArmyCommand(army.Id));
            Kit.Tip("Disband this army and return its surviving soldiers to its home colony population.");
        }
        if (goal >= 0)
            MarchForecasts.Draw(march);
        if (army.Aboard)
        {
            if (Kit.Button("Disembark", Kit.Tone.Secondary, Kit.Glyph.ChevronRight, height: 28, px: Kit.SmallPx, enabled: army.NoLanding.Length == 0))
                Order(client, new LeaveFlotillaCommand(army.Id));
            Kit.Tip("It goes ashore where its flotilla is, and then the flotilla is free. That takes some hours, longer with many vehicles and few vessels. Until it is done the army is aboard.");
            if (army.NoLanding.Length > 0)
                Kit.Wrapped(army.NoLanding, Kit.Faint, Kit.SmallPx);
        }
        else if (army.FlotillaId >= 0 && army.BattleId < 0 && army.AssaultId < 0)
        {
            if (Kit.Button("Cancel the crossing", Kit.Tone.Secondary, height: 28, px: Kit.SmallPx))
                Order(client, new LeaveFlotillaCommand(army.Id));
            Kit.Tip("The army stops where it is, and the flotilla that was to take it across is free. Until all of the army is aboard it counts as on the shore.");
        }
        else if (army.BattleId < 0 && army.AssaultId < 0 && army.Flotillas.Count > 0)
        {
            int flotilla = Pick("##flotilla", army.Flotillas.Select(f => (f.Id, f.Name)).ToList(), _flotillas.GetValueOrDefault(army.Id, -1), 180);
            _flotillas[army.Id] = flotilla;
            var picked = army.Flotillas.First(f => f.Id == flotilla);
            ImGui.SameLine();
            if (Kit.Button("Embark on flotilla", Kit.Tone.Secondary, Kit.Glyph.ChevronRight, height: 28, px: Kit.SmallPx, enabled: picked.Refusal.Length == 0))
                Order(client, new BoardFlotillaCommand(army.Id, flotilla));
            Kit.Tip($"It goes aboard this flotilla and stays there until you send it somewhere or put it ashore. When they are apart they meet at a shore. A march across the sea does this by itself{SeaNeeds(army)}.\n{picked.Name} has room for {picked.Seats} soldiers and {Weight(picked.DeckKg)} of vehicles and guns.");
            if (picked.Refusal.Length > 0)
                Kit.Wrapped(picked.Refusal, Kit.Faint, Kit.SmallPx);
        }
        if (army.BattleId < 0 && army.AssaultId < 0 && !army.Aboard && !army.HasArmyAboard && army.Ships.Count > 0)
        {
            int ship = Pick("##carrier", army.Ships.Select(s => (s.ShipId, s.Name)).ToList(), _carriers.GetValueOrDefault(army.Id, -1), 180);
            _carriers[army.Id] = ship;
            string refusal = army.Ships.First(s => s.ShipId == ship).Refusal;
            ImGui.SameLine();
            if (Kit.Button("Embark", Kit.Tone.Secondary, Kit.Glyph.Rocket, height: 28, px: Kit.SmallPx, enabled: refusal.Length == 0))
                Order(client, new EmbarkArmyCommand(ship, army.Id));
            Kit.Tip($"It goes aboard the ship in orbit, with all it has: {Weight(army.BerthKg)} of berths.{(refusal.Length > 0 ? "\n" + refusal : "")}");
            if (refusal.Length > 0)
                Kit.Wrapped(refusal, Kit.Faint, Kit.SmallPx);
        }
        Kit.EndCard();
        ImGui.PopID();
    }

    /// <summary>The army that this one is to join.</summary>
    void Reinforce(IGameClient client, GroundArmyView army)
    {
        if (army.Others.Count == 0)
        {
            Kit.Wrapped($"You have no other army on {army.BodyName}.", Kit.Faint, Kit.SmallPx);
            return;
        }
        int other = Pick("##reinforce", army.Others.OrderBy(o => o.Refusal.Length > 0).Select(o => (o.ArmyId, o.Name)).ToList(), _others.GetValueOrDefault(army.Id, army.ReinforcesId), 240, "pick an army");
        if (other >= 0)
            _others[army.Id] = other;
        string refusal = other < 0 ? "Pick the army that it is to join." : army.Others.First(o => o.ArmyId == other).Refusal;
        ImGui.SameLine();
        if (Kit.Button("March and join", Kit.Tone.Primary, Kit.Glyph.ChevronRight, height: 28, px: Kit.SmallPx, enabled: refusal.Length == 0 && army.ReinforcesId != other))
        {
            _reinforcing.Remove(army.Id);
            Order(client, new ReinforceArmyCommand(army.Id, other));
        }
        Kit.Tip("It goes there by land, and after the other army when that moves. There its groups join that army, which keeps its name and orders, and this army is gone. Pick another order to call it off: then it stops where it is.");
        if (refusal.Length > 0)
            Kit.Wrapped(refusal, Kit.Faint, Kit.SmallPx);
    }

    /// <summary>What an army needs aboard a flotilla, as the end of a sentence.</summary>
    static string SeaNeeds(GroundArmyView army)
        => $": it needs {army.SeaSeats} seats" + (army.SeaDeckKg > 0 ? $" and {Weight(army.SeaDeckKg)} of vehicle deck" : "");

    static string SiteName(GroundSiteView site) => site.Name + (site.Yours ? "" : " (not yours)");

    // ----- a new army -----

    void Raise(IGameClient client, GroundForcesView forces)
    {
        var homes = forces.Sites.Where(s => s.Yours).ToList();
        if (homes.Count == 0)
        {
            Kit.Empty("ground-no-home", Kit.Glyph.Globe, "Nowhere to raise an army", "You have no colony with a place on its planet.");
            return;
        }
        // One that was picked and then deleted or marked obsolete is not in the list to be taken out again.
        foreach (var gone in forces.GroupDesigns.Where(d => d.Deleted || d.Obsolete))
            _groups[gone.Id] = 0;
        if (_name.Length == 0)
            _name = Enumerable.Range(1, forces.Armies.Count + 1).Select(n => Ordinal(n) + " Army").First(n => forces.Armies.All(a => a.Name != n));

        Kit.Eyebrow("The army");
        Kit.BeginCard("raise-who", padding: 12);
        _home = Pick("Raised at", homes.Select(s => (s.ColonyId, $"{s.Name} on {s.BodyName}")).ToList(), _home, 240);
        var home = homes.First(s => s.ColonyId == _home);
        _forArmy = Pick("Groups for", forces.Armies.Where(a => a.Yours && a.TakesGroupsAtId == _home).Select(a => (a.Id, a.Name)).Prepend((-1, "a new army")).ToList(), _forArmy, 240);
        Kit.Tip("A new army, or one of yours that stands at this colony. The groups cost the same and take as long to muster. When they are ready they join it, and follow it when it has left.");
        var forArmy = forces.Armies.FirstOrDefault(a => a.Id == _forArmy);
        if (forArmy == null)
        {
            ImGui.SetNextItemWidth(240);
            ImGui.InputText("Name", ref _name, 60);
            _goal = Pick("Then marches to", forces.Sites.Where(s => s.BodyId == home.BodyId && s.ColonyId != _home).Select(s => (s.ColonyId, SiteName(s))).Prepend((-1, "nowhere, it stays")).ToList(), _goal, 240);
            Kit.Segmented("raise-posture", ref _posture, _postures);
            Kit.Tip(PostureTip);
        }
        Kit.EndCard();

        int most = forces.Raising.MostGroupsInArmy;
        GroundDesignUi.HideStockBox("hide-stock-raise", GroundDesignUi.HideStockTip + "\nThose that the army has stay.");
        Kit.Eyebrow("Its formations");
        var formations = forces.Formations.Where(f => GroundDesignUi.Shown(f, forces) || _formations.GetValueOrDefault(f.Id) > 0).ToList();
        if (formations.Count == 0 && GroundDesignUi.HideStock)
            Kit.Wrapped($"You have no formation of your own. Untick {GroundDesignUi.HideStockLabel} to see the stock ones.", Kit.Faint, Kit.SmallPx);
        foreach (var formation in formations)
            Choose(_formations, formation.Id, formation.Name + (formation.Yours ? " (yours)" : ""),
                GroundFormationBuilder.WithSpeed(GroundFormationBuilder.SpeedsOf(forces, formation), GroundFormationBuilder.Contents(forces, formation.Groups, formation.Formations)), most,
                forces.GroupDesigns.FirstOrDefault(d => d.Locked != "" && formation.AllGroups.GetValueOrDefault(d.Id) > 0)?.Locked ?? "");
        Kit.Eyebrow("Its other groups");
        var others = forces.GroupDesigns.Where(d => d is { Obsolete: false, Flies: false } && (GroundDesignUi.Shown(d) || _groups.GetValueOrDefault(d.Id) > 0)).ToList();
        if (others.Count == 0 && GroundDesignUi.HideStock)
            Kit.Wrapped($"You have no group of your own to raise. Untick {GroundDesignUi.HideStockLabel} to see the stock ones.", Kit.Faint, Kit.SmallPx);
        foreach (var design in others)
            Choose(_groups, design.Id, design.Name + (design.Yours ? " (yours)" : ""),
                GroundFormationBuilder.WithSpeed(GroundFormationBuilder.SpeedsOf(forces, design), $"{design.People} people, {Weight(design.KitKg)} of arms and vehicles"), most, design.Locked);
        if (Kit.Button("Make a group or formation", Kit.Tone.Ghost, Kit.Glyph.Wrench, height: 28, px: Kit.SmallPx))
            _view = View.Formations;

        Kit.Eyebrow("What it takes");
        Kit.BeginCard("raise-cost", padding: 12);
        // Every group in it, with those of its formations. One that was deleted since is not in it.
        var counts = forces.GroupDesigns.ToDictionary(d => d.Id, d => _groups.GetValueOrDefault(d.Id) + forces.Formations.Sum(f => _formations.GetValueOrDefault(f.Id) * f.AllGroups.GetValueOrDefault(d.Id)));
        var chosen = forces.GroupDesigns.Where(d => counts[d.Id] > 0).ToList();
        long people = chosen.Sum(d => counts[d.Id] * d.People), size = chosen.Sum(d => counts[d.Id]);
        int has = forArmy?.Groups.Sum(g => g.Count) ?? 0;
        Kit.Small(forArmy == null ? $"{size:N0} of at most {most} groups" : $"{size:N0} new groups and the {has} of {forArmy.Name}, of at most {most}", has + size > most ? Kit.Danger : Kit.Muted);
        if (GroundFormationBuilder.Carries(forces, chosen.Select(d => (d, (long)counts[d.Id]))) is { Length: > 0 } carries)
            Kit.Wrapped(carries, Kit.Text, Kit.SmallPx);
        bool enough = true;
        if (size == 0)
            Kit.Wrapped("No groups are picked yet. Pick a formation or a group above to see what it takes.", Kit.Muted, Kit.SmallPx);
        else if (forces.Raising.Free)
            Kit.Wrapped($"Nothing, and it is ready at once: armies are free now. {people:N0} people serve in {(forArmy == null ? "it" : "the new groups")}.", Kit.Success, Kit.SmallPx);
        else
        {
            string trainedTip = home.HasTrainingBase
                ? $"Trained soldiers ready at {home.Name}'s Ground Training Base ({home.HousingCapacity:N0} housing places{(home.InTraining > 0 ? $", {home.InTraining:N0} in training" : "")})."
                : $"{home.Name} has no Ground Training Base. Build one to train standing soldiers.";
            enough = Price("Trained soldiers", people, home.TrainedSoldiers, n => $"{n:N0}", trainedTip);
            foreach (var (good, name) in forces.GoodNames)
                if (chosen.Sum(d => counts[d.Id] * d.GoodsKg.GetValueOrDefault(good)) is var kg and > 0)
                    enough &= Price(name, kg, home.StockKg.GetValueOrDefault(good), Weight, $"From the stock of {home.Name}.");
            Kit.Small($"Ready after {forces.Raising.Days(chosen.Sum(d => counts[d.Id] * d.KitKg)):0.0} days");
        }
        if (Kit.Button(forArmy == null ? "Raise the army" : $"Add to {forArmy.Name}", Kit.Tone.Primary, Kit.Glyph.Plus, enabled: enough && size > 0 && has + size <= most))
            Watch(RaiseAndSend(client, new RaiseArmyCommand(_home, _name, chosen.Where(d => _groups.GetValueOrDefault(d.Id) > 0).ToDictionary(d => d.Id, d => _groups[d.Id]), (GroundPosture)_posture)
            {
                Formations = forces.Formations.Where(f => _formations.GetValueOrDefault(f.Id) > 0).ToDictionary(f => f.Id, f => _formations[f.Id]),
                ForArmyId = _forArmy,
            }, forArmy == null ? _goal : -1));
        GroundUnitDesigner.ItemDrawn?.Invoke("raise-army");
        Kit.Tip(size == 0 ? "It needs at least one group." : has + size > most ? $"An army has at most {most} groups." : enough ? "" : $"{home.Name} does not have enough of what is red.");
        Kit.EndCard();
    }

    /// <summary>One group or formation there is, and how many of it the army has.</summary>
    /// <param name="locked">The research that it waits for: then the army has none of it. Empty for none.</param>
    static void Choose(Dictionary<string, int> counts, string id, string name, string text, int most, string locked)
    {
        int count = locked == "" ? counts.GetValueOrDefault(id) : 0;
        ImGui.BeginDisabled(locked != "");
        Kit.Stepper("raise-" + id, ref count, 0, locked == "" ? most : 0);
        GroundUnitDesigner.ItemDrawn?.Invoke("raise-" + id);
        ImGui.EndDisabled();
        counts[id] = count;
        ImGui.SameLine(0, 12);
        ImGui.BeginGroup();
        Kit.Label(name, count > 0 ? Kit.Text : Kit.Muted);
        Kit.Wrapped(text, Kit.Faint, Kit.SmallPx);
        if (locked != "")
            Kit.Wrapped(locked, Kit.Warning, Kit.SmallPx);
        ImGui.EndGroup();
    }

    /// <summary>A line of the price: how much of what there is it takes. False when there is not enough.</summary>
    static bool Price(string name, double needs, double has, Func<double, string> text, string tip)
    {
        bool enough = needs <= has;
        Kit.Small(name, Kit.Text);
        Kit.Tip(tip);
        ImGui.SameLine(150);
        var p = ImGui.GetCursorScreenPos() + new Vector2(0, 5);
        Kit.DrawBar(ImGui.GetWindowDrawList(), p, new Vector2(110, 6), has > 0 ? (float)(needs / has) : 1, enough ? Kit.Accent : Kit.Danger);
        ImGui.Dummy(new Vector2(110, 6));
        ImGui.SameLine();
        Kit.Small($"{text(needs)} of {text(has)}", enough ? Kit.Muted : Kit.Danger);
        return enough;
    }

    async Task<CommandResult> RaiseAndSend(IGameClient client, RaiseArmyCommand raise, int goal)
    {
        var raised = await client.SubmitCommandAsync(raise);
        _raised = raised.Accepted;
        return raised.Accepted && goal >= 0 && int.TryParse(raised.CommandId, out int army) ? await client.SubmitCommandAsync(new MarchArmyCommand(army, goal)) : raised;
    }

    internal static string Weight(double kg) => kg < 1000 ? $"{kg:0} kg" : $"{kg / 1000:N1} t";

    static string Ordinal(int n) => n + (n % 100 is >= 11 and <= 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

    /// <summary>A list to pick one from. When what was picked is not in it, the first; or with a text for <paramref name="none"/> that text, and -1.</summary>
    internal static int Pick(string label, IReadOnlyList<(int Id, string Name)> from, int picked, float width, string? none = null)
    {
        var now = from.FirstOrDefault(f => f.Id == picked, none == null ? from[0] : (Id: -1, Name: none));
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo(label, now.Name))
        {
            foreach (var one in from)
                if (ImGui.Selectable($"{one.Name}##{one.Id}", one.Id == now.Id))
                    now = one;
            ImGui.EndCombo();
        }
        return now.Id;
    }
}
