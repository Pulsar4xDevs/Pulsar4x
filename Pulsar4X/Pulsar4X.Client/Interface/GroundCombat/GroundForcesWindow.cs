using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>A faction's armies and ground battles: raise an army and send it, tell it what to do, have a fleet support a battle, and open a battle's playback.</summary>
public class GroundForcesWindow : UniquePulsarGuiWindow<GroundForcesWindow>
{
    static readonly string[] _postures = Enum.GetNames<GroundPosture>();
    /// <summary>What a new army has to begin with; what the game data do not have is left out.</summary>
    static readonly Dictionary<string, int> _testForce = new() { ["rifle-section"] = 6, ["tank-squad"] = 3, ["anti-tank-gun-team"] = 2, ["supply-column"] = 1 };

    readonly CommandRefusalNotice _refusal = new();
    readonly Dictionary<string, int> _groups = new();
    string _name = "1st Army";
    int _home = -1, _goal = -1, _posture;
    /// <summary>The fleet picked for each battle, and the place picked for each army.</summary>
    readonly Dictionary<int, int> _fleets = new(), _goals = new();

    internal static GroundForcesWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<GroundForcesWindow>(out var window))
            return window;
        return _uiState.AddUniqueWindow(new GroundForcesWindow());
    }

    string _notice = "";

    /// <summary>Shows the window with something to tell at its top.</summary>
    internal void Open(string notice)
    {
        _notice = notice;
        GroundForcesSource.Refresh();
        SetActive();
    }

    internal override void Display()
    {
        if (!IsActive || _uiState.GameClient is not { } client)
            return;
        ImGui.SetNextWindowSize(Vector2.Min(new Vector2(760, 680), ImGui.GetMainViewport().WorkSize - new Vector2(40, 60)), ImGuiCond.FirstUseEver);
        using var w = Window.Scope("Armies and Ground Battles", ref IsActive, _flags);
        if (!w.Visible)
            return;
        var forces = GroundForcesSource.Get(client);
        if (forces.Reason.Length > 0)
        {
            Kit.Wrapped(forces.Reason, Kit.Muted);
            return;
        }
        _refusal.Draw(0);
        if (_notice.Length > 0)
            Kit.Wrapped(_notice, Kit.Warning);

        Kit.Title("Battles");
        if (forces.Battles.Count == 0)
            Kit.Small("None. One begins when hostile armies meet on a planet.");
        foreach (var battle in forces.Battles.OrderBy(b => b.Over).ThenByDescending(b => b.Id))
            Battle(client, forces, battle);

        Kit.Rule();
        Kit.Title("Armies");
        if (forces.Armies.Count == 0)
            Kit.Small("None yet.");
        foreach (var army in forces.Armies)
            Army(client, forces, army);

        Kit.Rule();
        Kit.Title("Raise an army");
        Raise(client, forces);
    }

    void Order(IGameClient client, GameCommand command) => Watch(client.SubmitCommandAsync(command));

    void Watch(Task<CommandResult> order)
    {
        _refusal.Watch(0, order);
        GroundForcesSource.Refresh();
    }

    void Battle(IGameClient client, GroundForcesView forces, GroundBattleView battle)
    {
        ImGui.PushID(battle.Id);
        Kit.BeginCard("battle" + battle.Id, battle.Over ? Kit.Line : Kit.Danger, padding: 10);
        Kit.Label($"{battle.Name} on {battle.BodyName}");
        Kit.Small($"{string.Join(" against ", battle.SideNames)}. {battle.State}");
        foreach (var clash in battle.Clashes)
        {
            Kit.SameLineIfFits(140);
            if (Kit.Button($"Clash {clash.Index + 1}, {clash.Opened:dd MMM}", Kit.Tone.Secondary, Kit.Glyph.Play, height: 26, px: Kit.SmallPx))
                GroundBattleWindow.GetInstance().Open(battle.Id, clash.Index);
            Kit.Tip($"Play it back.\n{clash.Text}");
        }
        if (battle.Clashes.Count == 0)
            Kit.Small("A clash can be played back once its window has closed.", Kit.Faint);

        if (!battle.Over && battle.YourSide != null)
        {
            foreach (var fleet in forces.Fleets.Where(f => f.SupportsBattleId == battle.Id))
            {
                Kit.Small($"{fleet.Name} supports it.", Kit.Success);
                ImGui.SameLine();
                if (Kit.Button($"Stop##{fleet.Id}", Kit.Tone.Ghost, height: 22, px: Kit.SmallPx))
                    Order(client, new SupportGroundBattleCommand(fleet.Id, -1));
            }
            var able = forces.Fleets.Where(f => f.CanSupport && f.SystemId == battle.SystemId && f.SupportsBattleId != battle.Id).ToList();
            if (able.Count > 0)
            {
                int picked = Pick("##fleet", able.Select(f => (f.Id, f.Name)).ToList(), _fleets.GetValueOrDefault(battle.Id, -1), 220);
                _fleets[battle.Id] = picked;
                ImGui.SameLine();
                if (Kit.Button("Support Ground Battle", Kit.Tone.Secondary, Kit.Glyph.Rocket, height: 26, px: Kit.SmallPx))
                    Order(client, new SupportGroundBattleCommand(picked, battle.Id));
                Kit.Tip("The fleet's guns fire on the enemy in this battle whenever they pass over it.");
            }
            else if (battle.Supporters.Count == 0)
                Kit.Small("No fleet of yours in this system has a gun and a fire control to support it with.", Kit.Faint);
        }
        if (battle.Notes.Count > 0 && ImGui.TreeNode("What happened"))
        {
            foreach (var note in battle.Notes)
                Kit.Wrapped(note, Kit.Muted, Kit.SmallPx);
            ImGui.TreePop();
        }
        Kit.EndCard();
        ImGui.PopID();
    }

    void Army(IGameClient client, GroundForcesView forces, GroundArmyView army)
    {
        ImGui.PushID(army.Id);
        Kit.BeginCard("army" + army.Id, padding: 10);
        Kit.Label($"{army.Name} on {army.BodyName}");
        Kit.Small($"It {(army.BattleId >= 0 ? "is " : "")}{army.Doing}. {army.Fit} of {army.Strength} fit: {string.Join(", ", army.Groups.Select(g => $"{g.Count} x {g.Name}"))}.");
        int posture = (int)army.Posture;
        if (Kit.Segmented("posture" + army.Id, ref posture, _postures))
            Order(client, new SetArmyPostureCommand(army.Id, (GroundPosture)posture));
        ImGui.SameLine();
        if (army.BattleId >= 0)
        {
            if (Kit.Button("Watch the battle", Kit.Tone.Secondary, Kit.Glyph.Play, height: 28, px: Kit.SmallPx))
                GroundBattleWindow.GetInstance().Open(army.BattleId);
        }
        else
        {
            var places = forces.Sites.Where(s => s.BodyId == army.BodyId).Select(s => (s.ColonyId, SiteName(s))).ToList();
            if (places.Count > 0)
            {
                int goal = Pick("##goal", places, _goals.GetValueOrDefault(army.Id, -1), 220);
                _goals[army.Id] = goal;
                ImGui.SameLine();
                if (Kit.Button("March", Kit.Tone.Secondary, Kit.Glyph.ChevronRight, height: 28, px: Kit.SmallPx))
                    Order(client, new MarchArmyCommand(army.Id, goal));
            }
        }
        Kit.EndCard();
        ImGui.PopID();
    }

    static string SiteName(GroundSiteView site) => site.Name + (site.Yours ? "" : " (not yours)");

    void Raise(IGameClient client, GroundForcesView forces)
    {
        var homes = forces.Sites.Where(s => s.Yours).ToList();
        if (homes.Count == 0)
        {
            Kit.Small("You have no colony with a place on its planet to raise one at.");
            return;
        }
        if (_groups.Count == 0)
            foreach (var design in forces.GroupDesigns)
                _groups[design.Id] = _testForce.GetValueOrDefault(design.Id);

        ImGui.SetNextItemWidth(220);
        ImGui.InputText("Name", ref _name, 60);
        _home = Pick("At", homes.Select(s => (s.ColonyId, $"{s.Name} on {s.BodyName}")).ToList(), _home, 220);
        int body = homes.First(s => s.ColonyId == _home).BodyId;
        _goal = Pick("Then march to", forces.Sites.Where(s => s.BodyId == body && s.ColonyId != _home).Select(s => (s.ColonyId, SiteName(s))).Prepend((-1, "nowhere: it stays")).ToList(), _goal, 220);
        Kit.Segmented("raise-posture", ref _posture, _postures);
        foreach (var design in forces.GroupDesigns)
        {
            int count = _groups.GetValueOrDefault(design.Id);
            Kit.Stepper("raise-" + design.Id, ref count, 0, 60);
            _groups[design.Id] = count;
            ImGui.SameLine();
            Kit.Small($"{design.Name} ({design.Members})", count > 0 ? Kit.Text : Kit.Muted);
        }
        if (Kit.Button("Raise the army", Kit.Tone.Primary, Kit.Glyph.Plus))
            Watch(RaiseAndSend(client, new RaiseArmyCommand(_home, _name, _groups.Where(g => g.Value > 0).ToDictionary(g => g.Key, g => g.Value), (GroundPosture)_posture), _goal));
        Kit.Small("For now an army costs nothing, and stands ready at once.", Kit.Faint);
    }

    static async Task<CommandResult> RaiseAndSend(IGameClient client, RaiseArmyCommand raise, int goal)
    {
        var raised = await client.SubmitCommandAsync(raise);
        return raised.Accepted && goal >= 0 && int.TryParse(raised.CommandId, out int army) ? await client.SubmitCommandAsync(new MarchArmyCommand(army, goal)) : raised;
    }

    /// <summary>A list to pick one from; the first when what was picked is not in it.</summary>
    static int Pick(string label, IReadOnlyList<(int Id, string Name)> from, int picked, float width)
    {
        var now = from.FirstOrDefault(f => f.Id == picked, from[0]);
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
