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
/// The designer of ground units (<see cref="GroundUnitDesignWindow"/>): components on the left, and on the right what they make, what it costs, and a test fire
/// against another design. The engine works it all out (<see cref="IGameClient.PreviewGroundDesign"/>); this only holds the list.
/// </summary>
internal sealed class GroundUnitDesigner
{
    /// <summary>The design in 3D, and the shots of the test fire in it.</summary>
    internal interface IPicture
    {
        /// <param name="against">The other design of the test fire.</param>
        void Draw(GroundDesignSpec spec, string against);
        /// <summary>Fires a shot of the test fire, and shows it in the picture.</summary>
        void Fire();
        /// <summary>Who fires what from where in the picture, and what the shot did.</summary>
        void DrawShot();
    }

    /// <summary>Set by the executable that has the damage engine; null: no picture.</summary>
    internal static IPicture? Picture;

    static readonly (GroundPartKind Kind, string Title)[] _soldierParts =
    {
        (GroundPartKind.Gun, "Weapon"), (GroundPartKind.WornArmour, "Armour and clothing"), (GroundPartKind.Equipment, "Equipment"),
    };
    static readonly (GroundPartKind Kind, string Title)[] _vehicleParts =
    {
        (GroundPartKind.Hull, "Chassis and armour"), (GroundPartKind.Gun, "Guns"), (GroundPartKind.Equipment, "Equipment"),
        (GroundPartKind.Engine, "Engine"), (GroundPartKind.RunningGear, "Tracks and wheels"), (GroundPartKind.Lift, "Wings, rotors and thrusters"),
(GroundPartKind.Crew, "Crew"), (GroundPartKind.Cargo, "Cargo and seats"),
    };
    static readonly string[] _kinds = { "Soldier", "Vehicle or gun" };

    /// <summary>A soldier's; empty for a vehicle. Null until the first design is put on the table.</summary>
    string? _species;
    string _name = "";
    /// <summary>The design that was put on the table last, whose changes stay when it is opened again.</summary>
    string _from = "";
    List<string> _parts = new();
    /// <summary>The guns whose ammunition the player has set: they have what is among the parts, even when that is none. Another gun without any gets its standard load.</summary>
    readonly SortedSet<string> _ammoPicked = new(StringComparer.Ordinal);

    /// <summary>What the stats are of, and the stats.</summary>
    GroundDesignSpec? _shown;
    GroundDesignStats _stats = GroundDesignStats.None("");

    string _against = "";
    (GroundDesignSpec Spec, Task<GroundDesignStats> Result)? _test;
    /// <summary>The design saved last, for the button that puts it in a group.</summary>
    string _saved = "";

    bool Soldier => _species != "";

    /// <summary>Draws it. <paramref name="order"/> sends a command, and <paramref name="group"/> begins a group with a design in it.</summary>
    public void Draw(IGameClient client, GroundForcesView forces, Action<Task<CommandResult>> order, Action<string> group)
    {
        if (forces.Components.All(c => c.Deleted) || forces.Designs.All(d => d.Deleted))
        {
            Kit.Empty("designer-none", Kit.Glyph.Wrench, "Nothing to design with", "The game data have no ground components.");
            return;
        }
        if (_species == null)
            StartFrom(forces.Designs.First(d => !d.Deleted));
        DropAmmoWithoutGun(forces);
        // A new name, the same numbers.
        var spec = Spec("");
        if (_shown == null || !Same(_shown, spec))
        {
            _shown = spec;
            _stats = client.PreviewGroundDesign(_shown);
        }

        var room = ImGui.GetContentRegionAvail();
        bool beside = room.X >= 820;
        float left = beside ? MathF.Floor(room.X * 0.52f) : room.X;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        if (ImGui.BeginChild("##designer-parts", new Vector2(left, beside ? 0 : room.Y * 0.5f)))
            Parts(forces);
        ImGui.EndChild();
        if (beside)
            ImGui.SameLine(0, 12);
        if (ImGui.BeginChild("##designer-result", Vector2.Zero))
            Result(client, forces, order, group);
        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    /// <summary>Puts a copy of a design on the table. One that is there already stays, with its changes.</summary>
    public void Open(string design, GroundForcesView forces)
    {
        if (design != _from && forces.Designs.FirstOrDefault(d => d.Id == design) is { } found)
            StartFrom(found);
    }

    static bool Same(GroundDesignSpec a, GroundDesignSpec b) => a.Species == b.Species && a.Components.SequenceEqual(b.Components) && a.AmmoPickedFor.SequenceEqual(b.AmmoPickedFor);

    /// <summary>What is on the table now.</summary>
    GroundDesignSpec Spec(string name) => new(name, _species!, _parts.ToList(), 0) { AmmoPickedFor = _ammoPicked.ToList() };

    /// <summary>The ammunition of a gun goes with it when it is taken off.</summary>
    void DropAmmoWithoutGun(GroundForcesView forces)
    {
        var guns = forces.Components.Where(c => c.Kind == GroundPartKind.Gun && _parts.Contains(c.Id)).ToList();
        _parts.RemoveAll(p => forces.Components.Any(c => c.Id == p && c.ComesWithGun) && !guns.Any(g => g.Ammunition.Contains(p)));
        _ammoPicked.RemoveWhere(g => !_parts.Contains(g));
    }

    /// <summary>With the ammunition that it has.</summary>
    void StartFrom(GroundDesignView design)
    {
        _species = design.Species;
        _parts = design.Components.ToList();
        _ammoPicked.Clear();
        _name = "";
        _saved = "";
        _from = design.Id;
    }

    // ----- the components -----

    void Parts(GroundForcesView forces)
    {
        int kind = Soldier ? 0 : 1;
        if (Kit.Segmented("designer-kind", ref kind, _kinds, new[] { Kit.Glyph.Person, Kit.Glyph.Army }) && forces.Designs.FirstOrDefault(d => !d.Deleted && d.Species != "" == (kind == 0)) is { } first)
            StartFrom(first);
        Kit.SameLineIfFits(220, 12);
        ImGui.SetNextItemWidth(220);
        if (ImGui.BeginCombo("##designer-from", forces.Designs.FirstOrDefault(d => d.Id == _from) is { } from ? "From: " + from.Name : "Start from a design..."))
        {
            foreach (var design in forces.Designs.Where(d => !d.Deleted && d.Species != "" == Soldier))
                if (ImGui.Selectable($"{design.Name}{(design.Yours ? " (yours)" : "")}##{design.Id}"))
                    StartFrom(design);
            ImGui.EndCombo();
        }
        Kit.Tip("Puts a copy of a design on the table, to change. The design itself stays as it is.");
        if (Soldier && forces.Species.Count > 1)
            foreach (var (id, name) in forces.Species)
            {
                Kit.SameLineIfFits(120);
                if (Kit.Chip($"{name}##{id}", id == _species))
                    _species = id;
            }

        foreach (var (part, title) in Soldier ? _soldierParts : _vehicleParts)
        {
            // A deleted one that came with the design on the table is shown, to be taken off: no new design can have it.
            var choice = forces.Components.Where(c => c.Kind == part && c.ForSoldiers == Soldier && !c.ComesWithGun && (!c.Deleted || _parts.Contains(c.Id))).OrderBy(c => c.SupplyPoints > 0).ThenBy(c => c.Observer).ThenBy(c => c.MassKg).ToList();
            if (choice.Count == 0)
                continue;
            // One hull, and one weapon in a soldier's hands: another takes its place. What is worn is worn once.
            bool one = part == GroundPartKind.Hull || Soldier && part == GroundPartKind.Gun, once = one || part is GroundPartKind.WornArmour or GroundPartKind.Gun or GroundPartKind.Equipment;
            // Armour by where it is worn: one area first, then what covers several.
            foreach (var area in choice.GroupBy(c => c.WornOn).OrderBy(g => g.Key.Contains(' ')).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                Kit.Eyebrow(area.Key.Length > 0 ? "Armour: " + area.Key.ToLowerInvariant() : title + (one ? ": pick one" : ""));
                foreach (var component in area)
                    // One pair of field glasses is enough, but supplies add up.
                    Part(component, choice, one, once && component.SupplyPoints <= 0);
                if (part == GroundPartKind.Gun)
                    foreach (var ammo in _stats.Ammo)
                        Ammunition(ammo);
                if (part == GroundPartKind.Equipment)
                    foreach (var stat in _stats.Stats.Where(s => s.Section == "Equipment" && s.Name is "A soldier can carry" or "Room left for"))
                        Kit.Wrapped($"{stat.Name}: {stat.Value}.", Kit.Muted, Kit.SmallPx);
            }
        }
        if (Soldier)
            Kit.Small("What is put on last goes over the rest.");
        ImGui.Dummy(new Vector2(0, 6));
    }

    void Part(GroundComponentView component, List<GroundComponentView> choice, bool one, bool once)
    {
        int count = _parts.Count(p => p == component.Id);
        const float height = 44;
        float width = ImGui.GetContentRegionAvail().X - 4, buttons = once ? 0 : 92;
        var size = new Vector2(width, height);
        bool clicked = Kit.BeginTile("part-" + component.Id, size, out var min, out _, selected: count > 0, fill: count > 0 ? Vector4.Lerp(Kit.Surface, Kit.Accent, 0.10f) : null);
        Kit.Tip(component.Text);
        var dl = ImGui.GetWindowDrawList();
        var mark = min + new Vector2(20, height / 2);
        if (once)
        {
            dl.AddCircle(mark, 8, Kit.U32(count > 0 ? Kit.Accent : Kit.Faint), 24, 1.5f);
            if (count > 0)
                Kit.DrawGlyph(dl, Kit.Glyph.Check, mark, 10, Kit.U32(Kit.Accent));
        }
        else
            Kit.TextAt(mark - Kit.Measure(count.ToString(), Kit.TitlePx) / 2, count.ToString(), count > 0 ? Kit.Accent : Kit.Faint, Kit.TitlePx);
        string mass = component.MassKg < 1000 ? $"{component.MassKg:0.#} kg" : $"{component.MassKg / 1000:0.#} t";
        float massWidth = Kit.Measure(mass, Kit.SmallPx).X;
        Kit.TextFit(min + new Vector2(42, 5), component.Name, width - 42 - buttons - massWidth - 20, Kit.Text);
        Kit.TextAt(min + new Vector2(width - buttons - massWidth - 12, 7), mass, Kit.Muted, Kit.SmallPx);
        Kit.TextFit(min + new Vector2(42, 24), component.Text, width - 42 - buttons - 12, Kit.Muted, Kit.SmallPx);
        int change = 0;
        if (!once)
        {
            ImGui.SetCursorScreenPos(min + new Vector2(width - 72, 8));
            if (Kit.IconButton("##less-" + component.Id, Kit.Glyph.Minus, "One less", size: 28, enabled: count > 0))
                change = -1;
            clicked &= !ImGui.IsItemHovered();
            ImGui.SetCursorScreenPos(min + new Vector2(width - 38, 8));
            if (Kit.IconButton("##more-" + component.Id, Kit.Glyph.Plus, "One more", size: 28))
                change = 1;
            clicked &= !ImGui.IsItemHovered();
        }
        Kit.EndTile(min, size);
        if (clicked)
            change = once && count > 0 ? one ? 0 : -1 : 1;
        if (change > 0 && one)
            _parts.RemoveAll(p => choice.Any(c => c.Id == p));
        if (change > 0)
            // What a soldier puts on goes over the rest.
            _parts.Insert(0, component.Id);
        if (change < 0)
            _parts.Remove(component.Id);
        if (change != 0)
            _saved = "";
    }

    /// <summary>How much ammunition of each kind a gun has, with a slider for each.</summary>
    void Ammunition(GroundAmmoView ammo)
    {
        static string Weight(double kg) => kg < 1000 ? $"{kg:0.#} kg" : $"{kg / 1000:0.##} t";
        static string Space(double m3) => m3 > 0 ? $", {m3:0.00} m\u00b3" : "";
        string Lasts(int rounds) => $"{ammo.BeatsOf(rounds):0.#} beats";
        Kit.Eyebrow("Ammunition: " + ammo.GunName);
        Kit.BeginCard("ammo-" + ammo.GunId, padding: 12);
        foreach (var pack in ammo.Packs)
        {
            Kit.Label(pack.Name, pack.Count > 0 ? Kit.Text : Kit.Muted);
            Kit.Tip($"{pack.Round}: {pack.RoundsEach} in each, {Weight(pack.MassKg)}{Space(pack.SpaceM3)}. The standard load has {pack.Standard}.");
            int count = pack.Count, most = Math.Max(pack.Most, pack.Count);
            ImGui.BeginDisabled(most == 0);
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            if (DotSlider.SliderInt("##ammo-" + pack.Id, ref count, 0, Math.Max(most, 1), "%d", ImGuiSliderFlags.AlwaysClamp))
                SetAmmo(ammo, pack.Id, count);
            ImGui.EndDisabled();
            string has = pack.Count == 0 ? "None" : $"{pack.Rounds} rounds, {Lasts(pack.Rounds)}, {Weight(pack.Count * pack.MassKg)}{Space(pack.Count * pack.SpaceM3)}";
            if (pack.Count > pack.Most)
                Kit.Wrapped($"{has}. Too many: {(pack.Most == 0 ? "none fits" : $"{pack.Most} would fit")} with all the rest.", Kit.Danger, Kit.SmallPx);
            else if (pack.Count == pack.Most && pack.Most < GroundAmmoPackView.MostShown)
                Kit.Wrapped($"{has}. There is no room for {(pack.Count == 0 ? "any" : "more")}.", Kit.Warning, Kit.SmallPx);
            else
                Kit.Wrapped(has + ".", Kit.Muted, Kit.SmallPx);
        }
        Kit.Wrapped($"Together {ammo.Rounds} rounds, {Weight(ammo.MassKg)}{Space(ammo.SpaceM3)}: {Lasts(ammo.Rounds)} of steady fire, {ammo.BeatsOf(ammo.Rounds) * ammo.BeatMinutes:0} minutes.", ammo.Rounds > 0 ? Kit.Text : Kit.Danger, Kit.SmallPx);
        Kit.Tip($"A beat of a fight is {ammo.BeatMinutes:0.#} minutes, and the gun fires {ammo.RoundsPerBeat:0.#} aimed rounds in it. It fires fewer when it moves or is under fire, and its ammunition then lasts longer.");
        if (_stats.AmmoRoom.Length > 0)
            Kit.Wrapped(_stats.AmmoRoom, Kit.Muted, Kit.SmallPx);
        if (Kit.Button("Standard load##" + ammo.GunId, height: 26, px: Kit.SmallPx, enabled: ammo.Packs.Any(p => p.Count != p.Standard)))
        {
            // As a gun that was just put on: as much of it as finds room.
            _parts.RemoveAll(p => ammo.Packs.Any(k => k.Id == p));
            _ammoPicked.Remove(ammo.GunId);
            _saved = "";
        }
        Kit.EndCard();
    }

    /// <summary>The gun keeps what it has of the other kinds, also when that was its standard load until now.</summary>
    internal void SetAmmo(GroundAmmoView ammo, string pack, int count)
    {
        _parts.RemoveAll(p => ammo.Packs.Any(k => k.Id == p));
        foreach (var kind in ammo.Packs)
            _parts.AddRange(Enumerable.Repeat(kind.Id, kind.Id == pack ? count : kind.Count));
        _ammoPicked.Add(ammo.GunId);
        _saved = "";
    }

    // ----- what they make -----

    void Result(IGameClient client, GroundForcesView forces, Action<Task<CommandResult>> order, Action<string> group)
    {
        if (forces.Designs.All(d => d.Id != _against || d.Deleted))
            _against = (forces.Designs.FirstOrDefault(d => !d.Deleted && d.Species == "") ?? forces.Designs.First(d => !d.Deleted)).Id;
        Picture?.Draw(_shown!, _against);
        // Right under the picture, or a shot would be fired out of sight.
        TestFire(client, forces);
        ImGui.Dummy(new Vector2(0, 2));
        Kit.BeginCard("designer-save", padding: 12);
        ImGui.SetNextItemWidth(MathF.Min(260, ImGui.GetContentRegionAvail().X));
        ImGui.InputTextWithHint("##designer-name", "Name of the new design", ref _name, 60);
        if (_stats.Problem.Length > 0)
            Kit.Wrapped(_stats.Problem, Kit.Danger);
        else
        {
            string goods = string.Join(", ", _stats.Goods.Where(g => g.Value > 0).Select(g => $"{GroundForcesWindow.Weight(g.Value)} {forces.GoodNames.GetValueOrDefault(g.Key, g.Key)}"));
            Kit.Wrapped($"One of it takes {(_stats.People == 1 ? "one person" : $"{_stats.People} people")}{(goods.Length > 0 ? " and " + goods : "")}.", Kit.Muted, Kit.SmallPx);
        }
        bool ready = _stats.Problem.Length == 0 && _name.Trim().Length > 0;
        if (Kit.Button("Save the design", Kit.Tone.Primary, Kit.Glyph.Check, enabled: ready && _saved.Length == 0))
        {
            var saving = client.SubmitCommandAsync(new SaveGroundDesignCommand(client.Session.FactionId, Spec(_name)));
            order(saving);
            saving.ContinueWith(s => _saved = s.Result.Accepted ? s.Result.CommandId ?? "" : "", TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously);
        }
        Kit.Tip(ready ? "A saved design is kept with the game, and can be put in the groups that armies are made of. It is never changed again: a better one is a new design." : "It needs a name, and nothing wrong with it.");
        if (_stats.Problem.Length == 0 && _name.Trim().Length == 0)
            Kit.Small("Give it a name to save it.", Kit.Warning);
        if (_saved.Length > 0)
        {
            ImGui.SameLine();
            if (Kit.Button("Put it in a group", Kit.Tone.Secondary, Kit.Glyph.Army))
                group(_saved);
            Kit.Small("Saved.", Kit.Success);
        }
        Kit.EndCard();

        foreach (var section in _stats.Stats.GroupBy(s => s.Section))
            Section(section.Key, section);
        ImGui.Dummy(new Vector2(0, 6));
    }

    static void Section(string title, IEnumerable<GroundStatView> stats)
    {
        Kit.Eyebrow(title);
        float names = MathF.Min(190, ImGui.GetContentRegionAvail().X * 0.45f);
        foreach (var stat in stats)
        {
            Kit.Small(stat.Name);
            ImGui.SameLine(names);
            Kit.Wrapped(stat.Value, px: Kit.SmallPx);
            Kit.Tip(stat.Tip);
        }
    }

    void TestFire(IGameClient client, GroundForcesView forces)
    {
        Kit.Eyebrow("Test fire");
        ImGui.SetNextItemWidth(220);
        if (ImGui.BeginCombo("##designer-against", forces.Designs.First(d => d.Id == _against).Name))
        {
            foreach (var design in forces.Designs.Where(d => !d.Deleted))
                if (ImGui.Selectable($"{design.Name}##{design.Id}", design.Id == _against))
                    _against = design.Id;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        var spec = _shown! with { TestAgainst = _against };
        bool testing = _test is { Result.IsCompleted: false }, ready = _stats.Problem.Length == 0;
        if (Kit.Button(testing ? "Firing...##designer-test" : "Fire##designer-test", Kit.Tone.Primary, Kit.Glyph.Play, height: 28, px: Kit.SmallPx, enabled: !testing && ready))
        {
            // Some thousand shots in 3D the first time: not in this frame.
            _test = (spec, Task.Run(() => client.PreviewGroundDesign(spec)));
            Picture?.Fire();
        }
        Kit.Tip("Both shoot at each other from close by, a good many times with each round. One of the shots is shown in the picture, and the shares say how often one hit puts the target out of the fight.");
        if (ready)
            Picture?.DrawShot();
        if (_test is not { } test)
            return;
        if (test.Result.IsFaulted)
            Kit.Wrapped("The test fire failed: " + test.Result.Exception!.GetBaseException().Message, Kit.Danger, Kit.SmallPx);
        else if (test.Result.IsCompleted)
        {
            if (!Same(test.Spec, spec) || test.Spec.TestAgainst != _against)
                Kit.Small("The design or the target has changed since. Fire again.", Kit.Warning);
            else
                foreach (var section in test.Result.Result.Stats.Skip(_stats.Stats.Count).GroupBy(s => s.Section))
                    Section(section.Key, section);
        }
    }
}
