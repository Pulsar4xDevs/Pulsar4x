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
/// The group and formation builder in the Ground Forces panel. On the left what there is: groups of unit designs, and formations of groups
/// and other formations. On the right the one that is being made or changed, with what there is to put in it.
/// </summary>
internal sealed class GroundFormationBuilder
{
    /// <summary>What is on the table is a formation; otherwise a group.</summary>
    bool _formation;
    /// <summary>The faction's own that is being changed; empty for a new one.</summary>
    string _id = "";
    /// <summary>The group or formation that was put on the table last.</summary>
    string _from = "";
    string _name = "";
    /// <summary>Of a group its unit designs, of a formation its groups, by id; and a formation's other formations.</summary>
    Dictionary<string, int> _parts = new(), _formations = new();
    bool _changed, _started;
    /// <summary>What the last save or delete came to, set on whichever thread it ends.</summary>
    volatile string? _savedId;
    volatile bool _deleted;
    /// <summary>Goes up when something else is put on the table, so that what an order for the last one came to is not taken for it.</summary>
    volatile int _table;
    bool _hideObsolete = true;
    readonly GroundDesignButtons _buttons = new(GroundDesignKind.Group);

    public void NewGroup(string design)
    {
        Start(false, "", "", new() { [design] = 1 }, new());
        _changed = true;
    }

    /// <summary>Puts a group on the table, or a new one when the id is null. One that is there already stays, with its changes.</summary>
    public void Open(string? group, GroundForcesView forces)
    {
        if (_started && !_formation && _changed && (group ?? "") == (_id.Length > 0 ? _id : _from))
            return;
        if (group == null)
            Start(false, "", "", new(), new());
        else if (forces.GroupDesigns.FirstOrDefault(g => g.Id == group && !g.Deleted) is { } found)
            Open(found);
    }

    /// <summary>With nothing on the table yet, begins a group.</summary>
    public void Resume()
    {
        if (!_started)
            Start(false, "", "", new(), new());
    }

    void Start(bool formation, string id, string name, Dictionary<string, int> parts, Dictionary<string, int> formations, string from = "")
    {
        (_formation, _id, _name, _parts, _formations, _changed, _started, _from) = (formation, id, name, parts, formations, false, true, from);
        _table++;
        (_savedId, _deleted) = (null, false);
    }

    /// <summary>Puts one on the table: one's own to change, another's as the beginning of a new one.</summary>
    void Open(GroundGroupDesignView group) => Start(false, group.Yours ? group.Id : "", group.Yours ? group.Name : "", new(group.Units), new(), group.Id);
    void Open(GroundFormationView formation) => Start(true, formation.Yours ? formation.Id : "", formation.Yours ? formation.Name : "", new(formation.Groups), new(formation.Formations), formation.Id);

    /// <summary>Draws it. <paramref name="order"/> sends a command, and <paramref name="raise"/> opens the raise form with a group or formation in it.</summary>
    public void Draw(IGameClient client, GroundForcesView forces, Action<Task<CommandResult>> order, Action<string> raise)
    {
        if (!_started && forces.Formations.Count > 0)
            Open(forces.Formations[0]);
        if (_savedId is { } saved)
            (_id, _changed, _savedId) = (saved, false, null);
        if (_deleted)
        {
            _deleted = false;
            Start(_formation, "", "", new(), new());
        }
        var room = ImGui.GetContentRegionAvail();
        bool beside = room.X >= 820;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        if (ImGui.BeginChild("##formations-list", new Vector2(beside ? MathF.Floor(room.X * 0.36f) : room.X, beside ? 0 : room.Y * 0.35f)))
            List(forces);
        ImGui.EndChild();
        if (beside)
            ImGui.SameLine(0, 12);
        if (ImGui.BeginChild("##formations-table", Vector2.Zero))
            Table(client, forces, order, raise);
        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    // ----- what there is -----

    void List(GroundForcesView forces)
    {
        GroundDesignUi.HideStockBox("hide-stock-groups");
        if (forces.GroupDesigns.Any(g => g.Obsolete && !g.Deleted))
        {
            Kit.SameLineIfFits(130);
            ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-groups", ref _hideObsolete);
        }
        Kit.Eyebrow("Formations");
        if (Kit.Button("New formation", Kit.Tone.Secondary, Kit.Glyph.Plus, height: 28, px: Kit.SmallPx))
            Start(true, "", "", new(), new());
        Kit.Tip("A company, a battalion, an army: groups and other formations under one name.");
        // One's own first: under all those of the game data they would be out of sight.
        foreach (var formation in forces.Formations.Where(f => GroundDesignUi.Shown(f, forces)).OrderBy(f => !f.Yours))
            if (Row("formation-" + formation.Id, formation.Name, formation.Yours, WithSpeed(SpeedsOf(forces, formation), Contents(forces, formation.Groups, formation.Formations)), _formation && _id == formation.Id))
                Open(formation);
        Kit.Eyebrow("Groups");
        if (Kit.Button("New group", Kit.Tone.Secondary, Kit.Glyph.Plus, height: 28, px: Kit.SmallPx))
            Start(false, "", "", new(), new());
        Kit.Tip("Soldiers and vehicles that stay together on the battlefield, of one design or several.");
        foreach (var group in ObsoleteDesignUi.Visible(forces.GroupDesigns.Where(GroundDesignUi.Shown), g => g.Obsolete, _hideObsolete).OrderBy(g => !g.Yours))
            if (Row("group-" + group.Id, GroundDesignUi.Label(group.Name, group.Obsolete, group.Locked), group.Yours, WithSpeed(SpeedsOf(forces, group), Contents(forces, group)), !_formation && _id == group.Id))
                Open(group);
        ImGui.Dummy(new Vector2(0, 6));
    }

    static bool Row(string id, string name, bool yours, string text, bool selected)
    {
        var size = new Vector2(ImGui.GetContentRegionAvail().X - 4, 44);
        bool clicked = Kit.BeginTile(id, size, out var min, out _, selected: selected);
        Kit.Tip((yours ? "Yours. Click to change it." : "Of the game data. Click to make one of your own from it.") + "\n" + text);
        string mark = yours ? "yours" : "";
        Kit.TextFit(min + new Vector2(14, 5), name, size.X - 80, Kit.Text);
        Kit.TextAt(min + new Vector2(size.X - 12 - Kit.Measure(mark, Kit.SmallPx).X, 7), mark, Kit.Accent, Kit.SmallPx);
        Kit.TextFit(min + new Vector2(14, 24), text, size.X - 28, Kit.Muted, Kit.SmallPx);
        Kit.EndTile(min, size);
        return clicked;
    }

    /// <summary>A speed in a fight as the unit designer has it; empty for nothing.</summary>
    static string Speed(double? ms) => ms is { } speed ? $"{speed * 3.6:0.0} km/h" : "";

    internal static string SpeedOf(GroundForcesView forces, GroundGroupDesignView group) => Speed(forces.Slowest(group.Units.Keys)?.SpeedMs);

    /// <summary>That of its slowest group.</summary>
    internal static string SpeedOf(GroundForcesView forces, GroundFormationView formation)
        => Speed(forces.Slowest(forces.GroupDesigns.Where(g => formation.AllGroups.ContainsKey(g.Id)).SelectMany(g => g.Units.Keys))?.SpeedMs);

    /// <summary>The line on how much faster a group of these units goes when it is not advancing, each time as fast as the slowest of them. Empty when it is no faster.</summary>
    internal static string Faster(GroundForcesView forces, IEnumerable<string> units)
    {
        var designs = forces.Designs.Where(d => units.Contains(d.Id)).ToList();
        if (designs.Count == 0 || designs.Any(d => d.Flies))
            return "";
        double speed = designs.Min(d => d.SpeedMs), leaves = designs.Min(d => d.WithdrawMs), flanks = designs.Min(d => d.FlankMs), fetches = designs.Min(d => d.SupplyMs);
        return Math.Max(leaves, Math.Max(flanks, fetches)) <= speed ? "" : $"Away from the enemy: {Speed(leaves)} withdrawing, {Speed(flanks)} round a flank unseen, {Speed(fetches)} on supply runs.";
    }

    /// <summary>Its speed in a fight and how fast it marches on the map, as "14.4 km/h, 35 km a day".</summary>
    internal static string SpeedsOf(GroundForcesView forces, GroundGroupDesignView group)
        => group.Flies ? SpeedOf(forces, group) : Both(SpeedOf(forces, group), MapSpeed(forces, GroundMarch.Of(forces, new Dictionary<string, long> { [group.Id] = 1 })));

    internal static string SpeedsOf(GroundForcesView forces, GroundFormationView formation)
        => Both(SpeedOf(forces, formation), MapSpeed(forces, GroundMarch.Of(forces, formation.AllGroups)));

    static string Both(string fight, string map) => fight.Length > 0 && map.Length > 0 ? $"{fight}, {map}" : fight + map;

    /// <summary>How fast an army of these groups marches on the map, as "35 km a day"; empty for none.</summary>
    static string MapSpeed(GroundForcesView forces, IReadOnlyCollection<GroundMarchGroup> groups)
        => groups.Count > 0 ? $"{GroundMarch.KmPerDay(groups, forces.MarchKmPerDay, forces.MountedMarchKmPerDay):0} km a day" : "";

    /// <summary>
    /// The line on the map travel of an army of these groups, with why it walks when it does: a group of soldiers with no transport that has
    /// seats for all of it, a group of soldiers and vehicles whose vehicles have too few seats, or guns with no vehicle with an engine to tow them.
    /// </summary>
    internal static string MapTravel(GroundForcesView forces, IReadOnlyCollection<GroundMarchGroup> groups)
    {
        string line = $"Map travel: {MapSpeed(forces, groups)}";
        if (forces.MountedMarchKmPerDay > 0 && GroundMarch.AllRide(groups))
            return line + ", as everybody rides or drives" + (groups.Where(g => g.DriveShare > 0).Select(g => g.DriveShare).Distinct().Count() > 1 ? ", at the pace of the slowest vehicle." : ".");
        var pairs = GroundMarch.Pairs(groups);
        var why = new List<string>();
        if (groups.Where(g => g.OnFoot > 0 && !pairs.ContainsKey(g.Id)).Sum(g => g.OnFoot) is var walking && walking > 0)
            why.Add($"{walking} soldiers have no transport with seats for all of their group");
        foreach (var g in groups.Where(g => g.SoldiersAmongVehicles > 0 && g.SeatsNeeded > g.Seats).DistinctBy(g => (g.SoldiersAmongVehicles, g.SeatsNeeded, g.Seats)))
            why.Add($"{(groups.Count == 1 ? "its" : "in a group with vehicles")} {(g.SoldiersAmongVehicles == 1 ? "1 soldier needs" : $"{g.SoldiersAmongVehicles} soldiers need")} "
                + $"{(g.SeatsNeeded == 1 ? "1 seat" : $"{g.SeatsNeeded} seats")} and its vehicles have {(g.Seats == 0 ? "none" : g.Seats)}");
        if (groups.Where(g => g.OnFoot == 0).Sum(g => g.Tow) < 0)
            why.Add("there are guns with no vehicle with an engine to tow them");
        else if (groups.Any(g => g.SoldiersAmongVehicles > 0 && g.Tow < 0))
            why.Add("a group with soldiers has guns and too few vehicles with an engine of its own to tow them");
        return line + (why.Count > 0 ? ": " + string.Join("; ", why) + "." : ".");
    }

    /// <summary>The line on how far an army of these groups, each of so many of each unit design, gets on full tanks and with its tankers. Empty when none of it has an engine: those on foot need no fuel.</summary>
    internal static string Range(GroundForcesView forces, IReadOnlyCollection<(IReadOnlyDictionary<string, int> Units, long Count)> units, IReadOnlyCollection<GroundMarchGroup> groups)
    {
        if (GroundMarch.RangeKm(forces, units) is not { } km)
            return "";
        if (double.IsInfinity(km))
            return "Range: unlimited, as its vehicles need no fuel.";
        string days = $"{km / GroundMarch.KmPerDay(groups, forces.MarchKmPerDay, forces.MountedMarchKmPerDay):0.#}";
        double tankers = units.Sum(u => u.Count * u.Units.Sum(m => m.Value * (forces.Designs.FirstOrDefault(d => d.Id == m.Key)?.CargoFuelKg ?? 0)));
        return $"Range: {km:N0} km, {(days == "0" ? "less than 0.1 days" : days == "1" ? "about 1 day" : $"about {days} days")} of fuel{(tankers > 0 ? $", with {tankers:N0} kg that its tankers bring" : "")}.";
    }

    static void DrawRange(GroundForcesView forces, IReadOnlyCollection<(IReadOnlyDictionary<string, int> Units, long Count)> units, IReadOnlyCollection<GroundMarchGroup> groups)
    {
        if (Range(forces, units, groups) is not { Length: > 0 } range)
            return;
        Kit.Wrapped(range, Kit.Text, Kit.SmallPx);
        Kit.Tip("On full tanks, until the first of its groups runs out, and in days at its map travel speed. The vehicles of a group share their fuel, and tankers fill up the others. Without fuel it goes on at the pace on foot, until a tanker or a colony of yours fills it up.");
    }

    /// <summary>What these units, so many of each design by id, have room for, in a sentence: soldiers in seats, and on vehicle decks vehicles and guns. Empty for nothing.</summary>
    internal static string Carries(GroundForcesView forces, IEnumerable<KeyValuePair<string, long>> units)
    {
        var designs = units.Select(u => (Design: forces.Designs.FirstOrDefault(d => d.Id == u.Key), u.Value)).Where(u => u.Design != null).ToList();
        long seats = designs.Sum(d => d.Value * d.Design!.Seats);
        double deck = designs.Sum(d => d.Value * d.Design!.DeckKg);
        return deck > 0 ? $"Takes across the sea: {(seats > 0 ? $"{seats:N0} soldiers in seats and " : "")}{GroundForcesWindow.Weight(deck)} of vehicles and guns on its vehicle decks."
            : seats > 0 ? $"Has seats for {seats:N0} soldiers." : "";
    }

    /// <summary>The same for groups.</summary>
    internal static string Carries(GroundForcesView forces, IEnumerable<(GroundGroupDesignView Group, long Count)> groups)
        => Carries(forces, groups.SelectMany(g => g.Group.Units.Select(u => new KeyValuePair<string, long>(u.Key, u.Value * g.Count))));

    /// <summary>
    /// How a group of these units fares over the ground in a fight: a line on the one that holds it back most, and for a tooltip its speed on
    /// each ground, with who is slowest there. Null when the game data do not say how each of them goes.
    /// </summary>
    internal static (string Line, string Tip)? CrossCountry(GroundForcesView forces, IEnumerable<string> units)
    {
        var designs = forces.Designs.Where(d => units.Contains(d.Id)).ToList();
        if (designs.Count == 0 || designs.Any(d => d.Mobility == null))
            return null;
        bool alike = designs.All(d => d.Mobility!.Note == designs[0].Mobility!.Note && d.SpeedMs == designs[0].SpeedMs);
        var slowest = designs.MinBy(d => d.SpeedMs * d.Mobility!.Going.Average(g => g.Share))!;
        return ($"{slowest.Mobility!.Note}{(alike ? "" : $" ({slowest.Name})")}.", string.Join("\n", designs[0].Mobility!.Going.Select((ground, i) =>
        {
            var last = designs.MinBy(d => d.SpeedMs * d.Mobility!.Going[i].Share)!;
            return $"{ground.Ground}: {Speed(last.SpeedMs * last.Mobility!.Going[i].Share)}{(alike ? "" : $", {last.Name}")}";
        })));
    }

    internal static string WithSpeed(string speed, string text) => speed.Length > 0 ? $"{speed}  ·  {text}" : text;

    internal static string Contents(GroundForcesView forces, GroundGroupDesignView group)
        => string.Join(", ", group.Units.Select(u => $"{u.Value} x {forces.Designs.FirstOrDefault(d => d.Id == u.Key)?.Name ?? u.Key}"));

    internal static string Contents(GroundForcesView forces, IReadOnlyDictionary<string, int> groups, IReadOnlyDictionary<string, int> formations)
        => string.Join(", ", formations.Select(f => $"{f.Value} x {forces.Formations.FirstOrDefault(x => x.Id == f.Key)?.Name ?? f.Key}")
            .Concat(groups.Select(g => $"{g.Value} x {forces.GroupDesigns.FirstOrDefault(x => x.Id == g.Key)?.Name ?? g.Key}")));

    // ----- the one on the table -----

    void Table(IGameClient client, GroundForcesView forces, Action<Task<CommandResult>> order, Action<string> raise)
    {
        string what = _formation ? "formation" : "group";
        // One that was deleted since, in the Design panel, is saved as a new one.
        bool saved = _formation ? forces.Formations.Any(f => f.Id == _id) : forces.GroupDesigns.Any(g => g.Id == _id && !g.Deleted);
        Kit.Eyebrow(saved ? $"Change your {what}" : $"A new {what}");
        Kit.BeginCard("formation-save", padding: 12);
        string save = saved ? "Save the changes" : $"Save the {what}";
        const float gap = 10;
        float saveW = Kit.Measure(save, Kit.BodyPx).X + Kit.BodyPx + 32, h = Kit.BodyPx + 14, top = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(top + (h - ImGui.GetFrameHeight()) / 2);
        ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X - saveW - gap, 120, 360));
        if (ImGui.InputTextWithHint("##formation-name", $"Name of the {what}", ref _name, 60))
            _changed = true;
        GroundUnitDesigner.ItemDrawn?.Invoke("group-name");

        // All its groups, with those of the formations in it.
        var all = new Dictionary<string, long>();
        if (_formation)
            foreach (var (id, count) in _parts.Select(p => (p.Key, (long)p.Value)).Concat(_formations.SelectMany(f => Of(forces, f.Key).Select(g => (g.Key, g.Value * f.Value)))))
                all[id] = all.GetValueOrDefault(id) + count;
        var groups = all.Select(g => (Group: forces.GroupDesigns.FirstOrDefault(x => x.Id == g.Key), Count: g.Value)).Where(g => g.Group != null).ToList();
        long number = groups.Sum(g => g.Count);
        int people = _formation ? 0 : _parts.Where(p => Soldier(forces, p.Key)).Sum(p => p.Value), vehicles = _formation ? 0 : _parts.Values.Sum() - people;
        string problem = _formation ? number == 0 ? "Put a group or a formation in it." : ""
            : people + vehicles == 0 ? "Put a unit in it."
            : people > forces.Raising.MostPeopleInGroup ? $"A group has at most {forces.Raising.MostPeopleInGroup} soldiers."
            : vehicles > forces.Raising.MostVehiclesInGroup ? $"A group has at most {forces.Raising.MostVehiclesInGroup} vehicles and guns." : "";
        if (problem.Length == 0 && _name.Trim().Length == 0)
            problem = "Give it a name to save it.";

        // Beside the name, or under it where there is no room.
        Kit.SameLineIfFits(saveW, gap);
        if (ImGui.GetCursorPosY() < top + h)
            ImGui.SetCursorPosY(top);
        if (Kit.Button(save, Kit.Tone.Primary, Kit.Glyph.Check, saveW, h, enabled: problem.Length == 0 && (_changed || !saved)))
            Watch(client, Save(client, saved ? _id : ""), order, id => _savedId = id);
        GroundUnitDesigner.ItemDrawn?.Invoke("group-save");
        if (problem.Length > 0)
            Kit.Wrapped(problem, Kit.Warning, Kit.SmallPx);

        if (_formation)
        {
            int most = forces.Raising.MostGroupsInArmy;
            Kit.Wrapped($"{number:N0} groups, {groups.Sum(g => g.Count * g.Group!.People):N0} people, {GroundForcesWindow.Weight(groups.Sum(g => g.Count * g.Group!.KitKg))} of arms and vehicles.", Kit.Muted, Kit.SmallPx);
            if (groups.Count > 0 && groups.MinBy(g => forces.Slowest(g.Group!.Units.Keys)?.SpeedMs ?? double.MaxValue).Group is { } last && SpeedOf(forces, last) is { Length: > 0 } its)
                Kit.Wrapped($"Speed in a fight: each group goes at its own, the slowest at {its} ({last.Name}).", Kit.Text, Kit.SmallPx);
            if (CrossCountry(forces, groups.SelectMany(g => g.Group!.Units.Keys).Distinct()) is { } country)
            {
                Kit.Wrapped(country.Line, Kit.Text, Kit.SmallPx);
                Kit.Tip(country.Tip);
            }
            // As an army of all its groups, each as many times as it is in it.
            var marching = groups.ToDictionary(g => g.Group!.Id, g => g.Count);
            if (marching.Count > 0)
            {
                var army = GroundMarch.Of(forces, marching);
                Kit.Wrapped(MapTravel(forces, army), Kit.Text, Kit.SmallPx);
                DrawRange(forces, groups.Select(g => (g.Group!.Units, g.Count)).ToList(), army);
            }
            if (Carries(forces, groups.Select(g => (g.Group!, g.Count))) is { Length: > 0 } carries)
                Kit.Wrapped(carries, Kit.Text, Kit.SmallPx);
            if (number > most)
                Kit.Wrapped($"One army has at most {most} groups, so it takes several to raise all of this.", Kit.Warning, Kit.SmallPx);
        }
        else
        {
            Kit.Wrapped($"{people} {(people == 1 ? "soldier" : "soldiers")} (up to {forces.Raising.MostPeopleInGroup}), {vehicles} {(vehicles == 1 ? "vehicle or gun" : "vehicles and guns")} (up to {forces.Raising.MostVehiclesInGroup}). It stays together: it moves as fast as its slowest, sees as far as the best of them, and is seen as easily as the largest.", Kit.Muted, Kit.SmallPx);
            if (forces.Slowest(_parts.Keys) is { } slowest)
            {
                bool alike = forces.Designs.Where(d => _parts.ContainsKey(d.Id)).All(d => d.SpeedMs == slowest.SpeedMs);
                Kit.Wrapped($"Speed in a fight: {Speed(slowest.SpeedMs)}{(alike ? "" : $", held back by its slowest: {slowest.Name}")}.", Kit.Text, Kit.SmallPx);
                Kit.Tip("When it advances on the enemy, with nobody hurt. Where the air has less oxygen than an engine needs, it does not move at all.");
                if (Faster(forces, _parts.Keys) is { Length: > 0 } faster)
                {
                    Kit.Wrapped(faster, Kit.Text, Kit.SmallPx);
                    Kit.Tip("On good level ground, as long as it is not near an enemy. More power for its weight makes its slowest vehicle faster here and on the map.");
                }
                if (CrossCountry(forces, _parts.Keys) is { } country)
                {
                    Kit.Wrapped(country.Line, Kit.Text, Kit.SmallPx);
                    Kit.Tip(country.Tip);
                }
            }
            if (forces.Designs.Any(d => d.Flies && _parts.ContainsKey(d.Id)))
                Kit.Wrapped("It flies: it is raised at an airfield, needs nothing but aircraft in it, and marches with no army.", Kit.Text, Kit.SmallPx);
            else if (people + vehicles > 0)
            {
                var army = new[] { GroundMarch.Of(forces, _parts, 1) };
                Kit.Wrapped(MapTravel(forces, army), Kit.Text, Kit.SmallPx);
                DrawRange(forces, new[] { ((IReadOnlyDictionary<string, int>)_parts, 1L) }, army);
            }
            if (Carries(forces, _parts.Select(p => new KeyValuePair<string, long>(p.Key, p.Value))) is { Length: > 0 } carries)
                Kit.Wrapped(carries, Kit.Text, Kit.SmallPx);
        }

        if (saved)
        {
            if (Kit.Button("Copy", Kit.Tone.Secondary, height: 0))
                (_id, _from, _name, _changed) = ("", "", "", true);
            Kit.Tip("A new one with the same contents, under another name.");
            Kit.SameLineIfFits(120);
            if (Kit.Button("Delete...", Kit.Tone.Ghost))
                _buttons.Ask(_id);
            Kit.Tip("Deletes it, also from the saved profile. You are asked first.");
            // Copy clears _id part-way through this frame, so the saved group may no longer be found here.
            if (!_formation && forces.GroupDesigns.FirstOrDefault(g => g.Id == _id) is { } savedGroup)
            {
                bool obsolete = savedGroup.Obsolete;
                Kit.SameLineIfFits(130);
                if (Kit.Button(ObsoleteDesignUi.ToggleLabel(obsolete), Kit.Tone.Ghost))
                    Watch(client, GroundDesignUi.ToggleObsolete(GroundDesignKind.Group, client.Session.FactionId, _id, obsolete), order, _ => { });
                Kit.Tip(GroundDesignUi.ObsoleteTip(GroundDesignKind.Group, obsolete));
            }
            Kit.SameLineIfFits(190);
            if (Kit.Button("Raise an army with it", Kit.Tone.Secondary, Kit.Glyph.Army, enabled: !_changed))
                raise(_id);
            Kit.Small(_changed ? "Not saved yet." : "Saved. Armies that stand already stay as they are.", _changed ? Kit.Warning : Kit.Success);
        }
        _buttons.Question(client, forces, _ => _name, sent => Watch(sent, order, _ => _deleted = true), _ => { });
        Kit.EndCard();

        if (_formation)
        {
            if (_parts.Count + _formations.Count > 0)
            {
                Kit.Eyebrow("What is in it");
                Kit.BeginCard("formation-tree", padding: 12);
                Tree(forces, _parts, _formations, 0);
                Kit.EndCard();
            }
            Kit.Eyebrow("Formations in it");
            foreach (var formation in forces.Formations.Where(f => GroundDesignUi.Shown(f, forces) || _formations.ContainsKey(f.Id)))
            {
                bool holds = _id.Length > 0 && Holds(forces, formation.Id, _id);
                Part("formation", formation.Id, formation.Name, holds ? formation.Id == _id ? "This is the one on the table." : $"It holds {_name}, so it cannot be in it."
                    : Contents(forces, formation.Groups, formation.Formations), _formations, 60, !holds);
            }
            Kit.Eyebrow("Groups in it");
            // One that is hidden and in it can still be taken out.
            foreach (var group in forces.GroupDesigns.Where(g => GroundDesignUi.Shown(g) && !g.Flies && !(g.Obsolete && _hideObsolete) || _parts.ContainsKey(g.Id)))
                Part("group", group.Id, group.Name, WithSpeed(SpeedOf(forces, group), Contents(forces, group)), _parts, 60, true);
        }
        else
            foreach (bool soldiers in new[] { true, false })
            {
                Kit.Eyebrow(soldiers ? "Soldiers in it" : "Vehicles and guns in it");
                foreach (var design in forces.Designs.Where(d => d.Species != "" == soldiers && (GroundDesignUi.Shown(d) && !(d.Obsolete && _hideObsolete) || _parts.ContainsKey(d.Id))))
                    Part("unit", design.Id, GroundDesignUi.Label(design.Name, design.Obsolete, design.Locked) + (design.Yours ? " (yours)" : ""), soldiers ? "" : Speed(design.SpeedMs), _parts, soldiers ? forces.Raising.MostPeopleInGroup : forces.Raising.MostVehiclesInGroup, true);
            }
        ImGui.Dummy(new Vector2(0, 6));
    }

    GameCommand Save(IGameClient client, string id) => _formation
        ? new SaveGroundFormationCommand(client.Session.FactionId, new GroundFormationSpec(id, _name, new Dictionary<string, int>(_parts), new Dictionary<string, int>(_formations)))
        : new SaveGroundGroupCommand(client.Session.FactionId, new GroundGroupSpec(id, _name, new Dictionary<string, int>(_parts)));

    void Watch(IGameClient client, GameCommand command, Action<Task<CommandResult>> order, Action<string> done) => Watch(client.SubmitCommandAsync(command), order, done);

    void Watch(Task<CommandResult> sent, Action<Task<CommandResult>> order, Action<string> done)
    {
        int table = _table;
        order(sent);
        sent.ContinueWith(s =>
        {
            if (!s.Result.Accepted)
                return;
            GroundForcesSource.Refresh();
            if (table == _table)
                done(s.Result.CommandId ?? "");
        }, TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously);
    }

    static bool Soldier(GroundForcesView forces, string design) => forces.Designs.FirstOrDefault(d => d.Id == design) is { Species.Length: > 0 };

    static IReadOnlyDictionary<string, long> Of(GroundForcesView forces, string formation)
        => forces.Formations.FirstOrDefault(f => f.Id == formation)?.AllGroups ?? new Dictionary<string, long>();

    /// <summary>Whether a formation is another or holds it, directly or through others. The engine keeps those of a faction free of circles.</summary>
    static bool Holds(GroundForcesView forces, string formation, string other)
        => formation == other || forces.Formations.FirstOrDefault(f => f.Id == formation) is { AllGroups.Count: > 0 } its && its.Formations.Keys.Any(f => Holds(forces, f, other));

    /// <summary>One thing there is to put in: how many of it, its name and what it is.</summary>
    void Part(string kind, string id, string name, string text, Dictionary<string, int> into, int most, bool enabled)
    {
        int count = into.GetValueOrDefault(id);
        ImGui.BeginDisabled(!enabled);
        if (Kit.Stepper($"{kind}-{id}", ref count, 0, most))
        {
            into[id] = count;
            if (count == 0)
                into.Remove(id);
            _changed = true;
        }
        ImGui.EndDisabled();
        ImGui.SameLine(0, 12);
        ImGui.BeginGroup();
        if (text.Length == 0)
            ImGui.AlignTextToFramePadding();
        Kit.Label(name, count > 0 ? Kit.Text : Kit.Muted);
        if (text.Length > 0)
            Kit.Small(text, Kit.Faint);
        ImGui.EndGroup();
    }

    /// <summary>A formation as an outline, down to its groups.</summary>
    static void Tree(GroundForcesView forces, IReadOnlyDictionary<string, int> groups, IReadOnlyDictionary<string, int> formations, int depth)
    {
        void Line(string text, Vector4 colour, string more = "")
        {
            ImGui.Dummy(new Vector2(18 * depth, 1));
            ImGui.SameLine(0, 0);
            Kit.Small(text, colour);
            if (more.Length > 0)
            {
                ImGui.SameLine(0, 8);
                Kit.Small(more, Kit.Faint);
            }
        }
        foreach (var (id, count) in formations)
            if (forces.Formations.FirstOrDefault(f => f.Id == id) is { } formation)
            {
                Line($"{count} x {formation.Name}", Kit.Text);
                // One that holds itself, which only game data can have, has nothing counted.
                if (formation.AllGroups.Count > 0)
                    Tree(forces, formation.Groups, formation.Formations, depth + 1);
            }
        foreach (var (id, count) in groups)
            if (forces.GroupDesigns.FirstOrDefault(g => g.Id == id) is { } group)
                Line($"{count} x {group.Name}", Kit.Muted, Contents(forces, group));
    }
}
