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
/// The designer of ground units (<see cref="GroundUnitDesignWindow"/>), laid out as the other designers are: the sidebar with the kinds of unit and all the saved
/// designs, then the parts, and what they make: the picture with a test fire against another design, the figures and the cost, and the save button.
/// The engine works it all out (<see cref="IGameClient.PreviewGroundDesign"/>); this only holds the list.
/// </summary>
internal sealed class GroundUnitDesigner
{
    /// <summary>The design in 3D, and the shots of the test fire in it.</summary>
    internal interface IPicture
    {
        /// <param name="against">The other design of the test fire.</param>
        /// <param name="hull">For a click on a part of a custom hull, and to move it.</param>
        void Draw(GroundDesignSpec spec, string against, GroundHullEditor hull);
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
    static readonly string[] _hullTabs = { "Components", "Hull and places" };
    static readonly string[] _kinds = { "Soldier", "Vehicle or gun", "Vehicle with a custom hull" };

    /// <summary>A soldier's; empty for a vehicle. Null until the first design is put on the table.</summary>
    string? _species;
    string _name = "";
    /// <summary>The design that was put on the table last, whose changes stay when it is opened again.</summary>
    string _from = "";
    List<string> _parts = new();
    /// <summary>The guns whose ammunition the player has set: they have what is among the parts, even when that is none. Another gun without any gets its standard load.</summary>
    readonly SortedSet<string> _ammoPicked = new(StringComparer.Ordinal);
    /// <summary>In place of a chassis among the parts.</summary>
    readonly GroundHullEditor _hull = new();
    /// <summary>With a custom hull: its shape is shown, and not the list of components.</summary>
    int _hullTab;
    /// <summary>The planet or moon that the figures are for; empty, the homeworld.</summary>
    string _world = "";
    string _worldFilter = "";

    /// <summary>What the stats are of, and the stats.</summary>
    GroundDesignSpec? _shown;
    GroundDesignStats _stats = GroundDesignStats.None("");

    string _against = "";
    (GroundDesignSpec Spec, Task<GroundDesignStats> Result)? _test;
    /// <summary>The design saved last, for the button that puts it in a group.</summary>
    string _saved = "";
    readonly DesignFilterWidget _filter = new();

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
        if (forces.Designs.All(d => d.Id != _against || d.Deleted))
            _against = (forces.Designs.FirstOrDefault(d => !d.Deleted && d.Species == "") ?? forces.Designs.First(d => !d.Deleted)).Id;

        var all = ImGui.GetContentRegionAvail();
        DesignerSidebar.Draw("ground-unit-sidebar", new Vector2(DesignerSidebar.Width(all.X), all.Y), () => Kinds(forces), () => AllUnits(forces));
        ImGui.SameLine();

        // After the sidebar, which may have put another design on the table.
        DropAmmoWithoutGun(forces);
        // A new name, the same numbers.
        var spec = Spec("");
        if (_shown == null || !Same(_shown, spec))
        {
            if (!GroundCustomHullSpec.Same(_shown?.CustomHull, spec.CustomHull))
                _saved = "";
            _shown = spec;
            _stats = client.PreviewGroundDesign(_shown);
            _hull.Show(_stats.Hull);
        }

        if (ImGui.BeginChild("GroundUnitDesign", new Vector2(0, all.Y)))
        {
            var room = ImGui.GetContentRegionAvail();
            var gap = ImGui.GetStyle().ItemSpacing;
            float finalize = MathF.Max(150, room.Y * 0.2f);
            if (room.X >= 1200)
            {
                // The view in the middle, as in the ship designer.
                float width = MathF.Floor((room.X - 2 * gap.X) / 3);
                Panel("GroundUnitParts", width, room.Y, () => Parts(forces));
                ImGui.SameLine();
                Panel("GroundUnitPreview", width, room.Y, () =>
                {
                    DisplayHelpers.Header("Preview");
                    Preview(client, forces);
                });
                ImGui.SameLine();
                ImGui.BeginGroup();
                Panel("GroundUnitStatistics", width, room.Y - finalize - gap.Y, () =>
                {
                    DisplayHelpers.Header("Statistics");
                    Statistics(forces);
                });
                Panel("GroundUnitFinalize", width, finalize, () => Finalize(client, order, group));
                ImGui.EndGroup();
            }
            else
            {
                // One under the other in a narrow window, which scrolls.
                bool beside = room.X >= 630;
                float width = beside ? MathF.Floor((room.X - gap.X) / 2) : room.X;
                Panel("GroundUnitParts", width, beside ? room.Y : room.Y * 0.5f, () => Parts(forces));
                if (beside)
                    ImGui.SameLine();
                ImGui.BeginGroup();
                Panel("GroundUnitResult", width, room.Y - finalize - gap.Y, () => ResultTabs(client, forces));
                Panel("GroundUnitFinalize", width, finalize, () => Finalize(client, order, group));
                ImGui.EndGroup();
            }
        }
        ImGui.EndChild();
    }

    static void Panel(string id, float width, float height, Action draw)
    {
        if (ImGui.BeginChild(id, new Vector2(width, MathF.Max(80, height)), ImGuiChildFlags.Borders))
            draw();
        ImGui.EndChild();
    }

    /// <summary>Puts a copy of a design on the table. One that is there already stays, with its changes.</summary>
    public void Open(string design, GroundForcesView forces)
    {
        if (design != _from && forces.Designs.FirstOrDefault(d => d.Id == design) is { } found)
            StartFrom(found);
    }

    static bool Same(GroundDesignSpec a, GroundDesignSpec b) => a.Species == b.Species && a.Components.SequenceEqual(b.Components) && a.AmmoPickedFor.SequenceEqual(b.AmmoPickedFor)
        && a.World == b.World && GroundCustomHullSpec.Same(a.CustomHull, b.CustomHull);

    /// <summary>What is on the table now.</summary>
    GroundDesignSpec Spec(string name) => new(name, _species!, _parts.ToList(), 0) { AmmoPickedFor = _ammoPicked.ToList(), CustomHull = _hull.On ? _hull.Spec : null, World = _world };

    /// <summary>The ammunition of a gun goes with it when it is taken off.</summary>
    void DropAmmoWithoutGun(GroundForcesView forces)
    {
        var guns = forces.Components.Where(c => c.Kind == GroundPartKind.Gun && _parts.Contains(c.Id)).ToList();
        _parts.RemoveAll(p => forces.Components.Any(c => c.Id == p && c.ComesWithGun) && !guns.Any(g => g.Ammunition.Contains(p)));
        _ammoPicked.RemoveWhere(g => !_parts.Contains(g));
    }

    /// <summary>With the ammunition that it has, and its parts where they are.</summary>
    void StartFrom(GroundDesignView design)
    {
        _species = design.Species;
        _parts = design.Components.ToList();
        _hull.Start(design.CustomHull);
        _hullTab = 0;
        _ammoPicked.Clear();
        _name = "";
        _saved = "";
        _from = design.Id;
    }

    // ----- the sidebar -----

    void Kinds(GroundForcesView forces)
    {
        DisplayHelpers.Header("Select a Kind",
            "Puts the first saved design of that kind on the table, to change. A vehicle with a custom hull begins with nothing: pick its parts, and the hull is wrapped round them.\n" +
            "To begin with another one, click it in the list below.");
        int now = KindOf(_species!, _hull.On);
        for (int kind = 0; kind < _kinds.Length; kind++)
            if (ImGui.Selectable(_kinds[kind], kind == now) && kind != now)
            {
                if (kind == 2)
                    StartEmptyHull();
                else if (forces.Designs.FirstOrDefault(d => !d.Deleted && KindOf(d.Species, d.CustomHull != null) == kind) is { } first)
                    StartFrom(first);
            }
        if (!Soldier || forces.Species.Count <= 1)
            return;
        ImGui.NewLine();
        DisplayHelpers.Header("Species");
        foreach (var (id, name) in forces.Species)
            if (ImGui.Selectable($"{name}###ground-unit-species-{id}", id == _species) && id != _species)
            {
                _species = id;
                _saved = "";
            }
    }

    /// <summary>A place in <see cref="_kinds"/>.</summary>
    static int KindOf(string species, bool customHull) => species != "" ? 0 : customHull ? 2 : 1;

    void StartEmptyHull()
    {
        (_species, _parts, _name, _saved, _from, _hullTab) = ("", new(), "", "", "", 0);
        _ammoPicked.Clear();
        _hull.Start(new());
    }

    void AllUnits(GroundForcesView forces)
    {
        DisplayHelpers.Header("All Ground Units",
            "Every saved unit design. A click puts a copy on the table, in place of what is there.\n" +
            "The design itself is never changed: what you save is a new one.\n" +
            "Designs of your own are green; designs that came with the game data are white.\n" +
            "Your own can be deleted under All designs.");
        string Kind(GroundDesignView d) => _kinds[KindOf(d.Species, d.CustomHull != null)];
        _filter.Draw("##ground-unit-filter", forces.Designs.Where(d => !d.Deleted).ToList(), d => new DesignFilterEntry(d.Name, d.Yours ? "Your own" : "Stock design", Kind(d)), out var filtered);
        foreach (var design in filtered.OrderByDescending(d => d.Yours).ThenBy(Kind, StringComparer.CurrentCulture).ThenBy(d => d.Name, StringComparer.CurrentCulture))
        {
            if (design.Yours)
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.GoodColor);
            if (ImGui.Selectable($"{design.Name}###ground-unit-{design.Id}", design.Id == _from))
                StartFrom(design);
            if (design.Yours)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                PlainText.Tooltip($"{design.Name}: {Kind(design)}, {(design.Yours ? "your own design" : "from the game data")}\nClick to start a new design from a copy of it.");
        }
    }

    // ----- the components -----

    void Parts(GroundForcesView forces)
    {
        DisplayHelpers.Header("Parts",
            "What the unit is made of. Click a part to put it on or take it off, or set how many there are of it.\n" +
            "The figures and the picture follow at once.");
        if (forces.Designs.FirstOrDefault(d => d.Id == _from) is { } from)
            PlainText.Wrapped($"Started from a copy of {from.Name}. Saving makes a new design; {from.Name} stays as it is.");
        if (_hull.On)
        {
            if (_hull.JustPicked)
                _hullTab = 1;
            Kit.Segmented("hull-tab", ref _hullTab, _hullTabs);
            if (_hullTab == 1)
            {
                _hull.Draw(forces);
                return;
            }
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
                ImGui.Spacing();
                DisplayHelpers.Header(area.Key.Length > 0 ? "Armour: " + area.Key.ToLowerInvariant() : title + (one ? ": pick one" : ""));
                if (part == GroundPartKind.Hull && Tile("custom-hull", "Custom hull", "Wrapped round the parts, which can be moved. Its armour is up to you.", _hull.Made is { } made && _hull.On ? made.MassKg : 0, _hull.On ? 1 : 0, true) && !_hull.On)
                {
                    _parts.RemoveAll(p => choice.Any(c => c.Id == p));
                    _hull.TurnOn(forces.Components.Any(c => c.Kind == GroundPartKind.Lift && _parts.Contains(c.Id)));
                    _saved = "";
                }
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
        int change = 0;
        if (Tile(component.Id, component.Name, component.Text, component.MassKg, count, once, n => change = n))
            change = once && count > 0 ? one ? 0 : -1 : 1;
        if (change > 0 && one)
        {
            _parts.RemoveAll(p => choice.Any(c => c.Id == p));
            if (component.Kind == GroundPartKind.Hull)
                _hull.TurnOff();
        }
        if (change > 0)
            // What a soldier puts on goes over the rest.
            _parts.Insert(0, component.Id);
        if (change < 0)
            _parts.Remove(component.Id);
        if (change != 0)
            _saved = "";
    }

    /// <summary>A part with how many there are of it, or whether it is there at all. Returns true when it was clicked, and not one of its buttons.</summary>
    /// <param name="step">What its buttons change: one more or one less.</param>
    static bool Tile(string id, string name, string text, double massKg, int count, bool once, Action<int>? step = null)
    {
        const float height = 44;
        float width = ImGui.GetContentRegionAvail().X - 4, buttons = once ? 0 : 92;
        var size = new Vector2(width, height);
        bool clicked = Kit.BeginTile("part-" + id, size, out var min, out _, selected: count > 0, fill: count > 0 ? Vector4.Lerp(Kit.Surface, Kit.Accent, 0.10f) : null);
        Kit.Tip(text);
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
        string mass = massKg <= 0 ? "" : massKg < 1000 ? $"{massKg:0.#} kg" : $"{massKg / 1000:0.#} t";
        float massWidth = Kit.Measure(mass, Kit.SmallPx).X;
        Kit.TextFit(min + new Vector2(42, 5), name, width - 42 - buttons - massWidth - 20, Kit.Text);
        Kit.TextAt(min + new Vector2(width - buttons - massWidth - 12, 7), mass, Kit.Muted, Kit.SmallPx);
        Kit.TextFit(min + new Vector2(42, 24), text, width - 42 - buttons - 12, Kit.Muted, Kit.SmallPx);
        if (!once)
        {
            ImGui.SetCursorScreenPos(min + new Vector2(width - 72, 8));
            if (Kit.IconButton("##less-" + id, Kit.Glyph.Minus, "One less", size: 28, enabled: count > 0))
                step!(-1);
            clicked &= !ImGui.IsItemHovered();
            ImGui.SetCursorScreenPos(min + new Vector2(width - 38, 8));
            if (Kit.IconButton("##more-" + id, Kit.Glyph.Plus, "One more", size: 28))
                step!(1);
            clicked &= !ImGui.IsItemHovered();
        }
        Kit.EndTile(min, size);
        return clicked;
    }

    /// <summary>How much ammunition of each kind a gun has, with a slider for each.</summary>
    void Ammunition(GroundAmmoView ammo)
    {
        static string Weight(double kg) => kg < 1000 ? $"{kg:0.#} kg" : $"{kg / 1000:0.##} t";
        static string Space(double m3) => m3 > 0 ? $", {m3:0.00} m\u00b3" : "";
        string Lasts(int rounds) => $"{ammo.BeatsOf(rounds):0.#} beats";
        ImGui.Spacing();
        DisplayHelpers.Header("Ammunition: " + ammo.GunName);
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
            else if (!_hull.On && pack.Count == pack.Most && pack.Most < GroundAmmoPackView.MostShown)
                Kit.Wrapped($"{has}. There is no room for {(pack.Count == 0 ? "any" : "more")}.", Kit.Warning, Kit.SmallPx);
            else
                Kit.Wrapped(has + ".", Kit.Muted, Kit.SmallPx);
        }
        Kit.Wrapped($"Together {ammo.Rounds} rounds, {Weight(ammo.MassKg)}{Space(ammo.SpaceM3)}: {Lasts(ammo.Rounds)} of steady fire, {ammo.BeatsOf(ammo.Rounds) * ammo.BeatMinutes:0} minutes.", ammo.Rounds > 0 ? Kit.Text : Kit.Danger, Kit.SmallPx);
        Kit.Tip($"A beat of a fight is {ammo.BeatMinutes:0.#} minutes, and the gun fires {ammo.RoundsPerBeat:0.#} aimed rounds in it. It fires fewer when it moves or is under fire, and its ammunition then lasts longer.");
        if (_stats.AmmoRoom.Length > 0)
            Kit.Wrapped(_stats.AmmoRoom, Kit.Muted, Kit.SmallPx);
        ImGui.BeginDisabled(ammo.Packs.All(p => p.Count == p.Standard));
        if (ImGui.Button("Standard load##" + ammo.GunId))
        {
            // As a gun that was just put on: as much of it as finds room.
            _parts.RemoveAll(p => ammo.Packs.Any(k => k.Id == p));
            _ammoPicked.Remove(ammo.GunId);
            _saved = "";
        }
        ImGui.EndDisabled();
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

    /// <summary>The picture and the figures as two tabs, where there is no width for both.</summary>
    void ResultTabs(IGameClient client, GroundForcesView forces)
    {
        if (!ImGui.BeginTabBar("##ground-unit-tabs"))
            return;
        if (ImGui.BeginTabItem("Preview##tab-preview"))
        {
            Preview(client, forces);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Stats##tab-stats"))
        {
            Statistics(forces);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    void Preview(IGameClient client, GroundForcesView forces)
    {
        Picture?.Draw(_shown!, _against, _hull);
        // Right under the picture, or a shot would be fired out of sight.
        TestFire(client, forces);
    }

    void Statistics(GroundForcesView forces)
    {
        TargetWorld(forces);
        foreach (var section in _stats.Stats.GroupBy(s => s.Section))
            Section(section.Key, section);
        if (_stats.Problem.Length > 0)
            return;
        DisplayHelpers.Header("Resources Required", "What one of it takes.");
        Table("GroundUnitCostsTable", "Resource", "Quantity Needed", _stats.Goods.Where(g => g.Value > 0)
            .Select(g => new GroundStatView("", forces.GoodNames.GetValueOrDefault(g.Key, g.Key), GroundForcesWindow.Weight(g.Value))).Prepend(new GroundStatView("", "People", _stats.People.ToString())));
    }

    /// <summary>The planet or moon that the figures are worked out for.</summary>
    void TargetWorld(GroundForcesView forces)
    {
        if (forces.Worlds.Count == 0)
            return;
        ImGui.TextUnformatted("Designed for");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        var chosen = forces.Worlds.FirstOrDefault(w => w.Id == _world) ?? forces.Worlds[0];
        string Air(GroundWorldView w) => w.AirKgM3 <= 0 ? "no air" : $"air {w.AirKgM3:0.0##} kg/m\u00b3" + (w.OxygenKPa <= 0 ? ", no oxygen" : "");
        bool open = ImGui.BeginCombo("##designer-world", chosen.Name);
        Kit.Tip("The planet or moon that the design is meant for. It changes the figures under \"On ...\" and nothing else: a unit can be sent anywhere, and what it meets there counts in its fights.");
        if (open)
        {
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            ImGui.InputTextWithHint("##designer-world-filter", "Find a planet or moon", ref _worldFilter, 40);
            foreach (var world in forces.Worlds.Where(w => w.Name.Contains(_worldFilter, StringComparison.CurrentCultureIgnoreCase)))
                if (ImGui.Selectable($"{world.Name}: {world.GravityMs2:0.0#} m/s\u00b2, {Air(world)}###designer-world-{world.Id}", world == chosen))
                    _world = world.Id;
            ImGui.EndCombo();
        }
        ImGui.Spacing();
    }

    void Finalize(IGameClient client, Action<Task<CommandResult>> order, Action<string> group)
    {
        var size = ImGui.GetContentRegionAvail();
        float bottom = ImGui.GetCursorPosY() + size.Y;
        DisplayHelpers.Header("Finalize the Design");
        ImGui.TextUnformatted("Name");
        ImGui.SetNextItemWidth(size.X);
        ImGui.InputTextWithHint("##designer-name", "Name of the new design", ref _name, 60);
        bool named = _name.Trim().Length > 0, ready = _stats.Problem.Length == 0 && named;
        var (say, colour) = _stats.Problem.Length > 0 ? (_stats.Problem, Styles.BadColor) : _saved.Length > 0 ? ("Saved.", Styles.GoodColor) : named ? ("", default) : ("Give it a name to save it.", Styles.OkColor);
        if (say.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, colour);
            PlainText.Wrapped(say);
            ImGui.PopStyleColor();
        }
        ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY(), bottom - ImGui.GetFrameHeight()));
        // Saved, the way on into a group stands beside the button.
        float width = _saved.Length > 0 ? (size.X - ImGui.GetStyle().ItemSpacing.X) / 2 : size.X;
        ImGui.BeginDisabled(!ready || _saved.Length > 0);
        if (ImGui.Button("Save", new Vector2(width, 0)))
        {
            var saving = client.SubmitCommandAsync(new SaveGroundDesignCommand(client.Session.FactionId, Spec(_name)));
            order(saving);
            saving.ContinueWith(s => _saved = s.Result.Accepted ? s.Result.CommandId ?? "" : "", TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously);
        }
        ImGui.EndDisabled();
        Kit.Tip(ready ? "A saved design is kept with the game, and can be put in the groups that armies are made of. It is never changed again: a better one is a new design." : "It needs a name, and nothing wrong with it.");
        if (width < size.X)
        {
            ImGui.SameLine();
            if (ImGui.Button("Put it in a group", new Vector2(width, 0)))
                group(_saved);
        }
    }

    static void Section(string title, IEnumerable<GroundStatView> stats)
    {
        DisplayHelpers.Header(title);
        Table("GroundUnitStats-" + title, "Attribute", "Value", stats);
        ImGui.Spacing();
    }

    static void Table(string id, string left, string right, IEnumerable<GroundStatView> rows)
    {
        if (!ImGui.BeginTable(id, 2, Styles.TableFlags))
            return;
        ImGui.TableSetupColumn(left, ImGuiTableColumnFlags.WidthStretch, 0.4f);
        ImGui.TableSetupColumn(right, ImGuiTableColumnFlags.WidthStretch, 0.6f);
        ImGui.TableHeadersRow();
        foreach (var row in rows)
        {
            ImGui.TableNextColumn();
            PlainText.Wrapped(row.Name);
            Kit.Tip(row.Tip);
            ImGui.TableNextColumn();
            PlainText.Wrapped(row.Value);
            Kit.Tip(row.Tip);
        }
        ImGui.EndTable();
    }

    void TestFire(IGameClient client, GroundForcesView forces)
    {
        ImGui.Spacing();
        DisplayHelpers.Header("Test Fire");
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
        ImGui.BeginDisabled(testing || !ready);
        if (ImGui.Button(testing ? "Firing...###designer-test" : "Fire###designer-test", new Vector2(80, 0)))
        {
            // Some thousand shots in 3D the first time: not in this frame.
            _test = (spec, Task.Run(() => client.PreviewGroundDesign(spec)));
            Picture?.Fire();
        }
        ImGui.EndDisabled();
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
