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
/// The designer of ground units (<see cref="GroundUnitDesignWindow"/>), laid out much as the Ship Designer is: the sidebar with the parts on offer, the inspected
/// part and all the saved designs; the picture in the middle; and on the right the name, the save button, the world and what is wrong, over the design's own
/// parts, its figures, the test fire and the check as tabs. The hull of a vehicle is wrapped round its parts (<see cref="GroundHullEditor"/>).
/// The engine works it all out (<see cref="IGameClient.PreviewGroundDesign"/>); this only holds the list.
/// </summary>
internal sealed class GroundUnitDesigner
{
    /// <summary>The design in 3D, and the shots of the test fire in it.</summary>
    internal interface IPicture
    {
        /// <param name="against">The other design of the test fire.</param>
        /// <param name="hull">For a click on a part of a custom hull, and to move it.</param>
        /// <param name="forces">Has the weapons and engines with their templates, which say what they look like.</param>
        void Draw(GroundDesignSpec spec, string against, GroundHullEditor hull, GroundForcesView forces);
        /// <summary>Fires a shot of the test fire, and shows it in the picture.</summary>
        void Fire();
        /// <summary>Who fires what from where in the picture, and what the shot did.</summary>
        void DrawShot();
    }

    /// <summary>Set by the executable that has the damage engine; null: no picture.</summary>
    internal static IPicture? Picture;

    /// <summary>Test hook: told the name of each control after it was drawn, so that a test can click on it.</summary>
    internal static Action<string>? ItemDrawn;

    /// <summary>From this width on there is room for the picture between the sidebar and the tabs.</summary>
    const float ThreePanels = 800;
    const string AllParts = "All", SpeciesPart = "Species", AmmunitionPart = "Ammunition";
    static readonly (string Title, Predicate<GroundComponentView> Has)[] _soldierParts =
    {
        (SpeciesPart, _ => false), ("Weapons", Are(GroundPartKind.Gun)), (AmmunitionPart, Are(GroundPartKind.Ammunition)),
        ("Worn Armour", Are(GroundPartKind.WornArmour)), ("Equipment", Are(GroundPartKind.Equipment, GroundPartKind.Sensor)),
    };
    static readonly (string Title, Predicate<GroundComponentView> Has)[] _poweredParts =
    {
        (SpeciesPart, _ => false), ("Frame", Are(GroundPartKind.PoweredFrame)), ("Power Pack", Are(GroundPartKind.PowerPack)), ("Actuators", Are(GroundPartKind.Actuators)), ("Shell", Are(GroundPartKind.PoweredShell)),
        ("Weapons", Are(GroundPartKind.Gun)), ("Weapon Mounts", Are(GroundPartKind.WeaponMount)), (AmmunitionPart, Are(GroundPartKind.Ammunition)),
        ("Equipment", Are(GroundPartKind.Equipment, GroundPartKind.Sensor, GroundPartKind.LifeSupport)),
    };
    static readonly (string Title, Predicate<GroundComponentView> Has)[] _vehicleParts = InVehicles(("Ground Engines", c => Are(GroundPartKind.Engine)(c) && !ForTheAir(c)), ("Fuel & Power", Are(GroundPartKind.FuelTank, GroundPartKind.PowerSupply)), ("Running Gear", c => Are(GroundPartKind.RunningGear)(c) || Are(GroundPartKind.Propulsion)(c) && c.ForWater)),
        _aircraftParts = InVehicles(("Air Engines", c => Are(GroundPartKind.Engine)(c) && (ForTheAir(c) || c.Drive == GroundDrive.None)), ("Propeller Engines", c => Are(GroundPartKind.Engine)(c) && !ForTheAir(c) && c.Drive != GroundDrive.None), ("Fuel & Power", Are(GroundPartKind.FuelTank, GroundPartKind.PowerSupply)),
            ("Propellers & Exhausts", c => Are(GroundPartKind.Propulsion)(c) && !c.ForWater), ("Lift", Are(GroundPartKind.Lift)));

    static (string, Predicate<GroundComponentView>)[] InVehicles(params (string, Predicate<GroundComponentView>)[] movedBy) => movedBy.Prepend(("Crew", Are(GroundPartKind.Crew))).Concat(new[]
    {
        ("Guns", Are(GroundPartKind.Gun)), (AmmunitionPart, Are(GroundPartKind.Ammunition)), ("Cargo & Seats", Are(GroundPartKind.Cargo)), ("Equipment", Are(GroundPartKind.Equipment, GroundPartKind.Sensor)),
    }).ToArray();

    static Predicate<GroundComponentView> Are(params GroundPartKind[] kinds) => c => kinds.Contains(c.ComesWithGun ? GroundPartKind.Ammunition : c.Kind);

    static bool ForTheAir(GroundComponentView engine) => engine.Drive is GroundDrive.Jet or GroundDrive.Turboshaft or GroundDrive.Rocket;

    /// <summary>A soldier's; empty for a vehicle. Null until the first design is put on the table.</summary>
    string? _species;
    /// <summary>An aircraft: it is offered wings, rotors, fan pods and thrusters with what pushes it, and no tracks, wheels or legs.</summary>
    bool _flies;
    /// <summary>Power armour: a person in a powered frame.</summary>
    bool _powered;
    string _name = "";
    /// <summary>The design that was put on the table last, whose changes stay when it is opened again.</summary>
    string _from = "";
    List<string> _parts = new();
    /// <summary>The guns whose ammunition the player has set: they have what is among the parts, even when that is none. Another gun without any gets its standard load.</summary>
    readonly SortedSet<string> _ammoPicked = new(StringComparer.Ordinal);
    /// <summary>What is set on the parts, by part and property (<see cref="GroundDesignSpec.Fittings"/>). A part that is taken off and put on again has it still.</summary>
    Dictionary<string, Dictionary<string, double>> _fittings = new();
    /// <summary>Wrapped round the parts of a vehicle or an aircraft.</summary>
    readonly GroundHullEditor _hull = new();
    /// <summary>The planet or moon that the figures are for; empty, the homeworld.</summary>
    string _world = "";
    string _worldFilter = "";

    string _category = AllParts, _search = "";
    /// <summary>The component whose stats are in the Inspect tab.</summary>
    string _inspect = "";
    /// <summary>One was picked: the Inspect tab comes to the front.</summary>
    bool _showInspect;

    /// <summary>What the stats are of, and the stats.</summary>
    GroundDesignSpec? _shown;
    GroundDesignStats _stats = GroundDesignStats.None("");

    string _against = "";
    (GroundDesignSpec Spec, Task<GroundDesignStats> Result)? _test;
    /// <summary>The design saved last, while nothing on the table was changed since.</summary>
    string _saved = "";
    /// <summary>What was sent to be saved, until there is an answer.</summary>
    (GroundDesignSpec Spec, Task<CommandResult> Result)? _saving;
    /// <summary><see cref="GroundForcesSource.KitSaves"/> when the stats were asked for.</summary>
    int _kitSaves;
    /// <summary>What the design needed when it was last looked at (<see cref="GroundPartRules"/>). Null for one that was just put on the table, which stays as it is.</summary>
    HashSet<string>? _needs;
    readonly DesignFilterWidget _filter = new();
    bool _hideObsoleteParts = true;
    readonly GroundDesignButtons _buttons = new(GroundDesignKind.Unit);

    bool Soldier => _species != "";
    (string Title, Predicate<GroundComponentView> Has)[] Categories => _powered ? _poweredParts : Soldier ? _soldierParts : _flies ? _aircraftParts : _vehicleParts;

    internal const string PowerArmour = "Power Armour";

    /// <summary>"Soldier", "Power Armour", "Vehicle" or "Aircraft". A gun on a carriage is a vehicle too.</summary>
    internal static string KindOf(GroundDesignView design) => KindOf(design.Species, design.Flies, design.PowerArmour);
    /// <summary>The class of what is on the table.</summary>
    string Unit => KindOf(_species!, _flies, _powered);
    static string KindOf(string species, bool flies, bool powered) => powered ? PowerArmour : species != "" ? "Soldier" : flies ? "Aircraft" : "Vehicle";

    /// <summary>Draws it. <paramref name="order"/> sends a command, and <paramref name="group"/> begins a group with a design in it.</summary>
    public void Draw(IGameClient client, GroundForcesView forces, Action<Task<CommandResult>> order, Action<string> group)
    {
        if (forces.Components.All(c => c.Deleted) || forces.Designs.All(d => d.Deleted))
        {
            Kit.Empty("designer-none", Kit.Glyph.Wrench, "Nothing to design with", "The game data have no ground components.");
            return;
        }
        if (_species == null)
            StartFrom(forces.Designs.Where(d => !d.Deleted).OrderBy(d => d.OutOfSight).First(), forces);
        if (forces.Designs.All(d => d.Id != _against || d.Deleted))
            _against = (forces.Designs.FirstOrDefault(d => d.Id == "tank") ?? forces.Designs.FirstOrDefault(d => !d.Deleted && d.Species == "") ?? forces.Designs.First(d => !d.Deleted)).Id;

        Refresh(client, forces);
        if (_hull.JustPicked && (_hull.Picked?.Place.Component ?? _hull.Outside) is { Length: > 0 } picked)
            (_inspect, _showInspect) = (picked, true);
        _hull.JustPicked = false;
        // Not in the middle of a drag either: the part in hand would be put back.
        if (ImGui.IsKeyPressed(ImGuiKey.Delete, false) && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
            && !ImGui.IsAnyItemActive() && !ImGui.GetIO().WantTextInput && !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup)
            && OnTable(forces).FirstOrDefault(t => t.Component.Id == _inspect).Component is { } selected)
        {
            Remove(selected, forces);
            Refresh(client, forces);
        }

        var room = ImGui.GetContentRegionAvail();
        float gap = ImGui.GetStyle().ItemSpacing.X;
        // In a very narrow window everything is a tab of one panel.
        bool sidebar = room.X >= 640, middle = room.X >= ThreePanels;
        float left = sidebar ? SidebarWidth(room.X) : 0, right = middle ? Math.Clamp(room.X * 0.3f, 300, 480) : 0;
        if (sidebar)
        {
            DesignerSidebar.Draw("ground-unit-sidebar", new Vector2(left, room.Y), DesignerSidebar.PartsTopShare, () =>
            {
                if (!ImGui.BeginTabBar("##ground-unit-left-tabs"))
                    return;
                LeftTabs(forces);
                ImGui.EndTabBar();
            }, () => AllUnits(client, forces, order));
            ImGui.SameLine();
            // Another design may have been put on the table.
            Refresh(client, forces);
        }
        if (middle)
        {
            if (ImGui.BeginChild("ground-unit-middle", new Vector2(room.X - left - right - 2 * gap, room.Y)))
                Picture?.Draw(_shown!, _against, _hull, forces);
            ImGui.EndChild();
            ImGui.SameLine();
        }
        ImGui.BeginGroup();
        DesignBar(client, forces, order, worlds: middle && forces.Worlds.Count > 0);
        if (ImGui.BeginChild("ground-unit-right", Vector2.Zero, ImGuiChildFlags.Borders) && ImGui.BeginTabBar("##ground-unit-right-tabs", ImGuiTabBarFlags.FittingPolicyScroll))
        {
            if (!sidebar)
            {
                LeftTabs(forces);
                Tab("Units", () => AllUnits(client, forces, order));
            }
            if (!middle)
                Tab("View", () => Picture?.Draw(_shown!, _against, _hull, forces));
            Tab("Design", () => Design(forces));
            Tab("Stats", () => Statistics(forces, worlds: !middle));
            Tab("Test Fire", () =>
            {
                if (!middle)
                {
                    if (ImGui.BeginChild("ground-unit-shot", new Vector2(0, ImGui.GetContentRegionAvail().Y * 0.5f)))
                        Picture?.Draw(_shown!, _against, _hull, forces);
                    ImGui.EndChild();
                }
                TestFire(client, forces);
            });
            var problems = Problems(forces);
            Tab(problems.Count > 0 ? $"Check ({problems.Count})###tab-Check" : "Check###tab-Check", () => Check(client, forces, problems, order, group), name: "Check");
            ImGui.EndTabBar();
        }
        ImGui.EndChild();
        ImGui.EndGroup();
    }

    /// <summary>The figures of what is on the table now.</summary>
    void Refresh(IGameClient client, GroundForcesView forces)
    {
        FinishSaving();
        if (_kitSaves != GroundForcesSource.KitSaves)
        {
            _kitSaves = GroundForcesSource.KitSaves;
            DropLostAmmo(forces);
            (_shown, _test) = (null, null);
        }
        AddOnlyOptions(forces);
        DropAmmoWithoutGun(forces);
        // What only one had that is gone: the next one that is put on has what all have.
        foreach (var (id, values) in _fittings)
            foreach (string own in values.Keys.Where(k => GroundDesignSpec.NumberIn(k) is > 0 and var n && n > _parts.Count(p => p == id)).ToList())
                values.Remove(own);
        // A new name, the same numbers.
        var spec = Spec("");
        // The same design put on the table afresh has no hull yet.
        if (_shown != null && Same(_shown, spec) && (!_hull.On || _hull.Made == _stats.Hull))
            return;
        if (_shown != null && !Same(_shown with { World = _world }, spec))
            _saved = "";
        _shown = spec;
        _stats = client.PreviewGroundDesign(_shown);
        if (_hull.Show(_stats.Hull))
            Refresh(client, forces);
    }

    /// <summary>A tab whose content scrolls under it.</summary>
    static void Tab(string label, Action draw, bool select = false, string? name = null)
    {
        bool open = TabItem.Begin(label, select ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None);
        ItemDrawn?.Invoke("tab-" + (name ?? label));
        if (!open)
            return;
        if (ImGui.BeginChild("##tab-content"))
            draw();
        ImGui.EndChild();
        ImGui.EndTabItem();
    }

    /// <summary>As that of the Ship Designer: its two buttons fit side by side.</summary>
    static float SidebarWidth(float roomX)
    {
        var style = ImGui.GetStyle();
        return MathF.Max(DesignerSidebar.Width(roomX), ImGui.CalcTextSize("Create New Design").X + ImGui.CalcTextSize("Copy Design").X
            + 4 * style.FramePadding.X + style.ItemSpacing.X + 2 * style.WindowPadding.X + 2 * style.ChildBorderSize + 4);
    }

    /// <summary>Puts a copy of a design on the table. One that is there already stays, with its changes.</summary>
    public void Open(string design, GroundForcesView forces)
    {
        if (design != _from && forces.Designs.FirstOrDefault(d => d.Id == design) is { } found)
            StartFrom(found, forces);
    }

    /// <summary>But for their names, two that are the same have the same stats and look the same.</summary>
    internal static bool Same(GroundDesignSpec a, GroundDesignSpec b) => a.Species == b.Species && a.Components.SequenceEqual(b.Components) && a.AmmoPickedFor.SequenceEqual(b.AmmoPickedFor)
        && a.World == b.World && GroundCustomHullSpec.Same(a.CustomHull, b.CustomHull) && a.Fittings.Count == b.Fittings.Count
        && a.Fittings.All(f => b.Fittings.TryGetValue(f.Key, out var other) && f.Value.Count == other.Count && f.Value.All(v => other.TryGetValue(v.Key, out double value) && value == v.Value));

    /// <summary>What is on the table now.</summary>
    GroundDesignSpec Spec(string name) => new(name, _species!, _parts.ToList(), 0) { AmmoPickedFor = _ammoPicked.ToList(), CustomHull = _hull.On ? _hull.Spec : null, World = _world,
        Fittings = _fittings.Where(f => f.Value.Count > 0).ToDictionary(f => f.Key, f => (IReadOnlyDictionary<string, double>)new Dictionary<string, double>(f.Value)) };

    /// <summary>
    /// When the design begins to need a kind of part, by its class or by a part that it got, and there is only one of that kind, that one is added, also when it waits for
    /// research. One that the player takes off stays off. Nothing obsolete is added.
    /// </summary>
    void AddOnlyOptions(GroundForcesView forces)
    {
        var needs = NeedsNow();
        if (_needs != null)
            while (needs.FirstOrDefault(n => !_needs.Contains(n.Name)) is { } appeared)
            {
                _needs.Add(appeared.Name);
                var options = appeared.Met ? new() : forces.Components.Where(c => c is { Deleted: false, Superseded: false, OutOfSight: false, Obsolete: false } && Fits(c) && appeared.Serves(c)).Take(2).ToList();
                if (options.Count == 1)
                    Add(options[0], forces);
                needs = NeedsNow();
            }
        // One that is needed no more can come up again.
        _needs = needs.Select(n => n.Name).ToHashSet();

        IReadOnlyList<GroundPartRules.Need> NeedsNow() => GroundPartRules.Needs(Unit, forces.Components.Where(c => _parts.Contains(c.Id)).ToList());
    }

    /// <summary>The ammunition of a gun goes with it when it is taken off.</summary>
    void DropAmmoWithoutGun(GroundForcesView forces)
    {
        var guns = forces.Components.Where(c => c.Kind == GroundPartKind.Gun && _parts.Contains(c.Id)).ToList();
        _parts.RemoveAll(p => forces.Components.Any(c => c.Id == p && c.ComesWithGun) && !guns.Any(g => g.Ammunition.Contains(p)));
        _ammoPicked.RemoveWhere(g => !_parts.Contains(g));
    }

    /// <summary>A weapon that was overwritten may not have all the kinds of ammunition any more that it had. A gun that is left without any gets its standard load.</summary>
    void DropLostAmmo(GroundForcesView forces)
    {
        var known = forces.Components.Select(c => c.Id).ToHashSet();
        if (_parts.RemoveAll(p => !known.Contains(p)) > 0)
            foreach (var gun in forces.Components.Where(c => c.Kind == GroundPartKind.Gun && !c.Ammunition.Any(_parts.Contains)))
                _ammoPicked.Remove(gun.Id);
    }

    /// <summary>With the ammunition that it has, and the parts that were moved by hand where they are. The chassis of a design from an old game is left out: its parts get a hull of their own.</summary>
    void StartFrom(GroundDesignView design, GroundForcesView forces)
    {
        var chassis = forces.Components.Where(c => c.Kind == GroundPartKind.Hull).Select(c => c.Id).ToHashSet();
        Start(design.Species, design.Flies, design.PowerArmour, design.Components.Where(c => !chassis.Contains(c)), design.CustomHull, forces);
        _fittings = design.Fittings.ToDictionary(f => f.Key, f => new Dictionary<string, double>(f.Value));
        _from = design.Id;
        // One's own is overwritten under its name. A stock one is the start of a new design.
        _name = design.Yours ? design.Name : "";
    }

    void StartNew(string kind, GroundForcesView forces)
    {
        Start(kind is not ("Soldier" or PowerArmour) ? "" : Soldier ? _species! : forces.Species.FirstOrDefault().Id ?? "", kind == "Aircraft", kind == PowerArmour, Array.Empty<string>(), null, forces);
        _needs = new();
    }

    void Start(string species, bool flies, bool powered, IEnumerable<string> parts, GroundCustomHullSpec? hull, GroundForcesView forces)
    {
        (_species, _flies, _powered, _parts, _name, _saved, _from, _inspect) = (species, flies, powered, parts.ToList(), "", "", "", "");
        _ammoPicked.Clear();
        _needs = null;
        _fittings = new();
        if (Soldier)
            _hull.StartWithout();
        else
            _hull.Start(hull, flies, forces);
        if (Categories.All(c => c.Title != _category))
            _category = AllParts;
    }

    // ----- the bar -----

    /// <summary>Over the tabs on the right, in view whichever is open: the name beside the save button, and under them the world that the design is for and what is wrong with it or whether it is saved.</summary>
    void DesignBar(IGameClient client, GroundForcesView forces, Action<Task<CommandResult>> order, bool worlds)
    {
        const float save = 100, gap = 10;
        float width = ImGui.GetContentRegionAvail().X, h = Kit.BodyPx + 14, top = ImGui.GetCursorPosY(), inset = (h - ImGui.GetFrameHeight()) / 2;
        ImGui.SetCursorPosY(top + inset);
        NameField("##designer-name", MathF.Max(80, width - save - gap));
        ItemDrawn?.Invoke("name-bar");
        ImGui.SameLine(0, gap);
        ImGui.SetCursorPosY(top);
        SaveButton(client, forces, order, "bar", save, h);

        top += h + 6;
        if (worlds)
        {
            ImGui.SetCursorPosY(top + inset);
            TargetWorld(forces, MathF.Min(210, width * 0.45f));
            ItemDrawn?.Invoke("world");
            ImGui.SameLine(0, gap);
        }
        ImGui.SetCursorPosY(top);

        bool named = _name.Trim().Length > 0;
        string from = forces.Designs.FirstOrDefault(d => d.Id == _from)?.Name ?? "";
        var same = OfSameName(forces);
        var (state, colour) = _stats.Problem.Length > 0 ? ("Not ready: " + _stats.Problem.TrimEnd('.'), Kit.Danger) : _saved.Length > 0 ? ("Saved", Kit.Success)
            : same is { Yours: false } ? ($"{same.Name} is a stock design: give yours another name", Kit.Danger) : same != null ? ($"Overwrites your saved {same.Name}", Kit.Muted)
            : (named ? "Unsaved design" : from.Length > 0 ? $"A copy of {from}: name it to save it" : "Name it to save it", Kit.Muted);
        if (_stats.Problem.Length == 0 && _stats.NeedsResearch.Length > 0 && same is not { Yours: false })
            (state, colour) = ($"{state}. {GroundDesignUi.TechOf(_stats.NeedsResearch)}", Kit.Warning);
        float say = MathF.Max(40, ImGui.GetContentRegionAvail().X);
        var p = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(say, h));
        // There is not always room for all of it.
        Kit.Tip(state + (state.EndsWith('.') ? "\n" : ".\n") + (_stats.Problem.Length > 0 ? "It cannot be saved like this: see Check." : _stats.NeedsResearch.Length > 0 ? _stats.NeedsResearch + " It can be saved now, and raised once that is researched." : _saved.Length > 0 ? "It can be put in the groups that armies are made of: see Check." : "Under the name of a design of your own it replaces that one. Under a new name it is a new design. Stock designs are never changed."));
        ImGui.GetWindowDrawList().AddCircleFilled(p + new Vector2(5, h / 2), 4, Kit.U32(colour));
        Kit.TextFit(p + new Vector2(16, (h - Kit.BodyPx) / 2), state, say - 16, colour);
    }

    void NameField(string id, float width)
    {
        ImGui.SetNextItemWidth(width);
        // Under another name it can be saved once more, as a new design.
        if (ImGui.InputTextWithHint(id, "Name of the new design", ref _name, 60))
            _saved = "";
    }

    /// <summary>The saved design that has the name in the name field, a stock one first; null when it is a new name.</summary>
    GroundDesignView? OfSameName(GroundForcesView forces)
        => forces.Designs.Where(d => !d.Deleted && string.Equals(d.Name, _name.Trim(), StringComparison.OrdinalIgnoreCase)).OrderBy(d => d.Yours).FirstOrDefault();

    void SaveButton(IGameClient client, GroundForcesView forces, Action<Task<CommandResult>> order, string id, float width, float height)
    {
        bool ready = _stats.Problem.Length == 0 && _name.Trim().Length > 0;
        var same = OfSameName(forces);
        bool stock = same is { Yours: false }, overwrite = same is { Yours: true } && _saved.Length == 0;
        if (Kit.Button((overwrite ? "Overwrite" : "Save") + "##ground-unit-save-" + id, Kit.Tone.Primary, null, width, height, enabled: ready && !stock && _saved.Length == 0 && _saving == null))
        {
            var spec = Spec(_name);
            var saving = client.SubmitCommandAsync(new SaveGroundDesignCommand(client.Session.FactionId, spec));
            _saving = (spec, saving);
            order(saving);
        }
        ItemDrawn?.Invoke("save-" + id);
        Kit.Tip(stock ? $"{same!.Name} is a stock design, and those cannot be changed. Give yours another name." : !ready ? "It needs a name, and nothing wrong with it."
            : _saved.Length > 0 ? "It is saved. Change something, and you can overwrite it."
            : overwrite ? $"Replaces your saved {same!.Name}. If units of it are in the field, in a battle or in a report, those keep the old version, and so do the groups that you put it in: this is saved as a new version of the same name."
            : "A saved design is kept with the game, and can be put in the groups that armies are made of. It can be overwritten later, under the same name.");
    }

    /// <summary>What is on the table is the saved design from now on, unless it was changed before the answer came.</summary>
    void FinishSaving()
    {
        if (_saving is not { Result.IsCompleted: true } saving)
            return;
        _saving = null;
        if (saving.Result.IsCompletedSuccessfully && saving.Result.Result is { Accepted: true, CommandId: { } id } && _name == saving.Spec.Name && Same(Spec("") with { World = saving.Spec.World }, saving.Spec))
            _saved = _from = id;
    }

    // ----- the sidebar -----

    void LeftTabs(GroundForcesView forces)
    {
        Tab("Parts", () => Parts(forces));
        Tab("Inspect", () => Inspect(forces), select: _showInspect);
        _showInspect = false;
    }

    void AllUnits(IGameClient client, GroundForcesView forces, Action<Task<CommandResult>> order)
    {
        DisplayHelpers.Header("All Ground Units",
            "Every saved unit design. A click puts a copy on the table, in place of what is there.\n" +
            "One of your own is overwritten when you save it under its name; under another name it is a new design.\n" +
            "Stock designs are never changed: what you make of one is a new design.\n" +
            "Designs of your own are green; designs that came with the game data are white.\n" +
            "Mark obsolete hides one of your own, and Delete removes it, also from the saved profile.");
        _filter.Draw("##ground-unit-filter", forces.Designs.Where(GroundDesignUi.Shown).ToList(), d => new DesignFilterEntry(d.Name, d.Yours ? "Your own" : "Stock design", KindOf(d)) { IsObsolete = d.Obsolete }, out var filtered);
        Kit.SameLineIfFits(95);
        GroundDesignUi.HideStockBox("hide-stock-units");
        if (ImGui.BeginChild("##ground-unit-list", new Vector2(0, MathF.Max(1, ImGui.GetContentRegionAvail().Y - 2 * ImGui.GetFrameHeightWithSpacing() - 3 * ImGui.GetStyle().ItemSpacing.Y))))
            foreach (var design in filtered.OrderByDescending(d => d.Yours).ThenBy(KindOf, StringComparer.CurrentCulture).ThenBy(d => d.Name, StringComparer.CurrentCulture))
            {
                var colour = GroundDesignUi.Colour(design.Yours, design.Obsolete, design.Locked);
                if (colour != null)
                    ImGui.PushStyleColor(ImGuiCol.Text, colour.Value);
                if (ImGui.Selectable($"{GroundDesignUi.Label(design.Name, design.Obsolete, design.Locked)}###ground-unit-{design.Id}", design.Id == (_saved.Length > 0 ? _saved : _from)))
                    StartFrom(design, forces);
                if (colour != null)
                    ImGui.PopStyleColor();
                ItemDrawn?.Invoke("unit-" + design.Id);
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip($"{design.Name}: {KindOf(design)}, {(design.Yours ? "your own design" : "from the game data")}\n{(design.Locked == "" ? "" : design.Locked + "\n")}{(design.Yours ? "Click to change it, or to start a new design from it under another name." : "Click to start a new design from a copy of it.")}");
                if (design.Yours && ImGui.BeginPopupContextItem())
                {
                    if (ImGui.MenuItem(ObsoleteDesignUi.ToggleLabel(design.Obsolete) + "###obsolete-" + design.Id))
                        order(client.SubmitCommandAsync(GroundDesignUi.ToggleObsolete(GroundDesignKind.Unit, client.Session.FactionId, design.Id, design.Obsolete)));
                    if (ImGui.MenuItem("Delete...##" + design.Id))
                        _buttons.Ask(design.Id);
                    ImGui.EndPopup();
                }
            }
        ImGui.EndChild();

        ImGui.Separator();
        if (ImGui.Button("Create New Design"))
            ImGui.OpenPopup("ground-unit-new");
        ItemDrawn?.Invoke("create-new");
        if (ImGui.BeginPopup("ground-unit-new"))
        {
            foreach (string kind in new[] { "Soldier", PowerArmour, "Vehicle", "Aircraft" })
            {
                if (ImGui.MenuItem(kind))
                    StartNew(kind, forces);
                ItemDrawn?.Invoke("new-" + kind);
            }
            ImGui.EndPopup();
        }
        var original = forces.Designs.FirstOrDefault(d => d.Id == (_saved.Length > 0 ? _saved : _from) && !d.Deleted);
        ImGui.SameLine();
        ImGui.BeginDisabled(original == null);
        if (ImGui.Button("Copy Design"))
        {
            StartFrom(original!, forces);
            _name = original!.Name + " copy";
        }
        ImGui.EndDisabled();
        ItemDrawn?.Invoke("copy-design");
        if (original != null)
            Kit.Tip($"Starts afresh from {original.Name}, under a name of its own.");
        _buttons.Draw(client, original?.Id ?? "", original?.Yours, original?.Obsolete == true, order);
        _buttons.Question(client, forces, id => forces.Designs.FirstOrDefault(d => d.Id == id)?.Name ?? "", order, id =>
        {
            // What is on the table stays there, and can be saved as a new design.
            if (id == _saved)
                _saved = "";
        });
    }

    // ----- the components -----

    void Parts(GroundForcesView forces)
    {
        DisplayHelpers.Header("Available Components");
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        bool combo = ImGui.BeginCombo("##ground-unit-category", _category, ImGuiComboFlags.HeightLarge);
        ItemDrawn?.Invoke("category");
        if (combo)
        {
            foreach (string title in Categories.Select(c => c.Title).Prepend(AllParts))
            {
                if (ImGui.Selectable(title, title == _category))
                    _category = title;
                ItemDrawn?.Invoke("category-" + title);
            }
            ImGui.EndCombo();
        }
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.InputTextWithHint("##ground-unit-search", "Search name...", ref _search, 60);
        ItemDrawn?.Invoke("part-search");
        GroundDesignUi.HideStockBox("hide-stock-parts", GroundDesignUi.HideStockTip + "\nHere only stock weapons: of all the rest, such as crew, armour and engines, there are only stock ones.");
        if (forces.Components.Any(c => c.Obsolete && !c.Deleted))
        {
            Kit.SameLineIfFits(130);
            ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-parts", ref _hideObsoleteParts);
        }
        if (!ImGui.BeginTable("##ground-unit-parts", 2, Styles.TableFlags))
            return;
        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("+ Add").X + 2 * ImGui.GetStyle().FramePadding.X);
        ImGui.TableHeadersRow();
        bool found = false;
        var hidden = Usable(_ => true, forces).Where(c => RivalOf(c, forces) != null).ToList();
        foreach (var (title, has) in Categories.Where(c => _category == AllParts || c.Title == _category))
        {
            if (title == SpeciesPart && (_category == SpeciesPart || forces.Species.Count > 1))
                foreach (var (id, name) in forces.Species.Where(s => Matches(s.Name)))
                {
                    found = true;
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(name);
                    ImGui.TableNextColumn();
                    if (AddButton("species-" + id, id == _species ? "On" : "Pick", id != _species))
                        _species = id;
                }
            foreach (var component in OnOffer(has, forces).Where(c => Matches(c.Name)))
            {
                found = true;
                ImGui.TableNextColumn();
                if (ImGui.Selectable($"{ObsoleteDesignUi.Label(component.Name, component.Obsolete)}###part-{component.Id}", component.Id == _inspect))
                    InspectPart(component.Id);
                ItemDrawn?.Invoke("part-" + component.Id);
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip($"{component.Name}, {Mass(component.MassKg)}\n{(component.Locked == "" ? "" : component.Locked + "\n")}{component.Text}\n{string.Concat(component.Techs.Select(t => $"{t.Name}: {t.Value}\n"))}Click to see its stats in the Inspect tab.");
                if (component.Locked != "")
                    Kit.Wrapped(component.Locked, Kit.Warning, Kit.SmallPx);
                ImGui.TableNextColumn();
                if (_parts.Contains(component.Id) && hidden.Any(h => GroundPartRules.Rivals(Unit, component, h)))
                {
                    if (AddButton(component.Id, "Swap", true))
                        _parts.RemoveAll(p => p == component.Id);
                    Kit.Tip("Takes it off, and lists the others that can go in its place.");
                    continue;
                }
                bool more = CanAdd(component, forces);
                if (AddButton(component.Id, more || component.ComesWithGun ? "+ Add" : "On", more))
                    Add(component, forces);
            }
        }
        ImGui.EndTable();
        if (_category == AmmunitionPart && _stats.Ammo.Count == 0)
            Kit.Wrapped("Put a gun on first: its ammunition is listed here.", Kit.Muted, Kit.SmallPx);
        else if (!found)
            Kit.Wrapped(hidden.FirstOrDefault(h => Matches(h.Name)) is { } waits ? $"{waits.Name} is hidden while {RivalOf(waits, forces)!.Name} is in its place. Take that off first." : "Nothing of that name.", Kit.Muted, Kit.SmallPx);
        if (_powered)
            Kit.Wrapped("It has one part of a kind, and others are hidden until that is taken off. A gun of a vehicle goes on a mount, beside the weapon in the hands.", Kit.Muted, Kit.SmallPx);
        else if (Soldier)
            Kit.Wrapped("What is put on last goes over the rest. It has one weapon, and others are hidden until that is taken off.", Kit.Muted, Kit.SmallPx);

        bool Matches(string name) => name.Contains(_search.Trim(), StringComparison.CurrentCultureIgnoreCase);
        static bool AddButton(string id, string label, bool enabled)
        {
            ImGui.BeginDisabled(!enabled);
            bool clicked = ImGui.SmallButton(label + "###add-" + id);
            ImGui.EndDisabled();
            ItemDrawn?.Invoke("add-" + id);
            return clicked;
        }
    }

    static string Mass(double kg) => kg < 1000 ? $"{kg:0.#} kg" : $"{kg / 1000:0.##} t";

    /// <summary>It is for a soldier, for power armour, or for a vehicle or an aircraft, as what is on the table is.</summary>
    bool Fits(GroundComponentView c) => _powered ? c.ForPowerArmour : c.ForSoldiers == Soldier && c.Kind is < GroundPartKind.PoweredFrame or GroundPartKind.FuelTank or GroundPartKind.PowerSupply;

    /// <summary>What is on the table in the place that a part would need; null when that is free, or the part is on the table itself.</summary>
    GroundComponentView? RivalOf(GroundComponentView part, GroundForcesView forces)
        => _parts.Contains(part.Id) ? null : forces.Components.FirstOrDefault(c => GroundPartRules.Rivals(Unit, c, part) && _parts.Contains(c.Id));

    /// <summary>What is listed in a category: no others beside a part of which there can be only one.</summary>
    IEnumerable<GroundComponentView> OnOffer(Predicate<GroundComponentView> has, GroundForcesView forces) => Usable(has, forces).Where(c => RivalOf(c, forces) == null);

    /// <summary>What there is in a category for what is on the table; of ammunition, only what its guns fire.</summary>
    IEnumerable<GroundComponentView> Usable(Predicate<GroundComponentView> has, GroundForcesView forces)
    {
        var fired = _stats.Ammo.SelectMany(a => a.Packs).Select(p => p.Id).ToHashSet();
        // A gun that is on the table is listed, and offered its ammunition, whatever is hidden.
        return forces.Components.Where(c => !c.Deleted && !c.Superseded && Fits(c) && has(c) && (c.ComesWithGun ? fired.Contains(c.Id)
                : !c.OutOfSight && (_parts.Contains(c.Id) || !(c.Obsolete && _hideObsoleteParts) && !(GroundDesignUi.HideStock && c is { Kind: GroundPartKind.Gun, Yours: false }))))
            // Armour by where it is worn: one area first, then what covers several.
            .OrderBy(c => c.WornOn.Contains(' ')).ThenBy(c => c.WornOn, StringComparer.Ordinal).ThenBy(c => c.SupplyPoints > 0).ThenBy(c => c.Observer).ThenBy(c => c.MassKg);
    }

    /// <summary>What is on the table, with how many there are of each, in the order of the categories: also the standard load that a gun came with.</summary>
    List<(GroundComponentView Component, int Count)> OnTable(GroundForcesView forces)
    {
        var ammo = _stats.Ammo.SelectMany(a => a.Packs).Where(p => p.Count > 0).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Count);
        return forces.Components.Select(c => (c, c.ComesWithGun ? ammo.GetValueOrDefault(c.Id) : _parts.Count(p => p == c.Id))).Where(c => c.Item2 > 0)
            .OrderBy(c => Array.FindIndex(Categories, k => k.Has(c.c))).ThenByDescending(c => c.c.MassKg).ToList();
    }

    /// <summary>What is worn or held is there once: one pair of field glasses is enough, but supplies add up. Of ammunition there can be as much as finds room.</summary>
    bool CanAdd(GroundComponentView component, GroundForcesView forces)
    {
        if (component.OutOfSight)
            return false;
        if (FittingOf(component, forces)?.Most is { } most && _parts.Count(p => p == component.Id) >= most)
            return false;
        if (component.ComesWithGun)
            return _stats.Ammo.SelectMany(a => a.Packs).Any(p => p.Id == component.Id && p.Count < p.Most);
        return component.Kind is GroundPartKind.FuelTank or GroundPartKind.PowerSupply || component.Kind is not (>= GroundPartKind.PoweredFrame or GroundPartKind.WornArmour or GroundPartKind.Gun or GroundPartKind.Equipment) || component.SupplyPoints > 0 || !_parts.Contains(component.Id);
    }

    void Add(GroundComponentView component, GroundForcesView forces)
    {
        if (component.ComesWithGun)
        {
            ChangeAmmo(component.Id, 1);
            return;
        }
        // From the Inspect tab one can still be picked that is not listed: it takes the place of what is there.
        _parts.RemoveAll(p => forces.Components.Any(c => c.Id == p && GroundPartRules.Rivals(Unit, c, component)));
        // What a soldier puts on goes over the rest. The first of a track is all of it, as it comes.
        _parts.InsertRange(0, Enumerable.Repeat(component.Id, FittingOf(component, forces) is { PairOnly: true, Standard: var standard } && !_parts.Contains(component.Id) ? standard : 1));
    }

    void ChangeAmmo(string pack, int by)
    {
        if (_stats.Ammo.FirstOrDefault(a => a.Packs.Any(p => p.Id == pack)) is { } ammo)
            SetAmmo(ammo, pack, Math.Max(0, ammo.Packs.First(p => p.Id == pack).Count + by));
    }

    /// <summary>Its stats are in the Inspect tab, and the first of its kind is picked in the picture.</summary>
    internal void InspectPart(string component)
    {
        _inspect = component;
        if (component == GroundHullEditor.MountId)
            _hull.PickMount();
        else
            _hull.PickFirst(component);
    }

    /// <summary>The part of the Inspect tab where it is picked in the hull; null when it has no place there.</summary>
    GroundPlacedPartView? Placed => _hull.Picked is { } picked && picked.Place.Component == _inspect ? picked : null;

    /// <summary>Takes the part of the Inspect tab off the table: of several, the one that is picked. A track goes as a whole.</summary>
    void Remove(GroundComponentView part, GroundForcesView forces)
    {
        if (part.ComesWithGun)
            ChangeAmmo(part.Id, -1);
        else if (FittingOf(part, forces) is { PairOnly: true })
            _parts.RemoveAll(p => p == part.Id);
        else
            _parts.Remove(part.Id);
        if (Placed is not { } placed)
            return;
        _hull.TakeOut(placed.Place);
        // Those after it keep what is set for them alone.
        if (_fittings.TryGetValue(part.Id, out var values))
            _fittings[part.Id] = values.Where(v => GroundDesignSpec.NumberIn(v.Key) != placed.Place.Number)
                .ToDictionary(v => GroundDesignSpec.NumberIn(v.Key) is var n && n > placed.Place.Number ? GroundDesignSpec.OwnKey(v.Key[..v.Key.IndexOf('.')], n - 1) : v.Key, v => v.Value);
    }

    /// <summary>The stats of a part, and of one on the table what can be done with it: where it stands in the hull, and the ammunition of a gun.</summary>
    void Inspect(GroundForcesView forces)
    {
        var table = OnTable(forces);
        var part = forces.Components.FirstOrDefault(c => c.Id == _inspect);
        var placed = Placed;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (ImGui.BeginCombo("##ground-unit-inspect", _hull.MountPicked ? "Gun mount" : placed != null ? _hull.NameOf(placed) : part?.Name ?? "Pick a part"))
        {
            if (_hull.Mount != null && ImGui.Selectable("Gun mount###inspect-mount", _hull.MountPicked))
                InspectPart(GroundHullEditor.MountId);
            // Each part in the hull by itself, and what is outside or worn once.
            foreach (var one in _hull.Made?.Parts ?? Array.Empty<GroundPlacedPartView>())
                if (ImGui.Selectable($"{_hull.NameOf(one)}###inspect-{one.SlotId}", one.SlotId == placed?.SlotId))
                    _hull.Pick(one.SlotId);
            foreach (var (component, _) in table.Where(t => _hull.Made?.Parts.Any(p => p.Place.Component == t.Component.Id) != true))
                if (ImGui.Selectable($"{component.Name}###inspect-{component.Id}", component.Id == _inspect))
                    InspectPart(component.Id);
            ImGui.EndCombo();
        }
        if (_hull.MountPicked)
        {
            _hull.MountSettings();
            DisplayHelpers.Header("Place", "Where the main gun is. All that is on the mount moves with it, here and by the arrows in the picture.");
            _hull.Place(_hull.Handle!);
            return;
        }
        if (part == null)
        {
            Kit.Wrapped("Click a part in the picture, in the Parts list or in the design's own list to see its stats here" + (Soldier ? "." : ", and to move it."), Kit.Muted, Kit.SmallPx);
            return;
        }
        int count = table.FirstOrDefault(t => t.Component.Id == part.Id).Count;
        Kit.Wrapped(part.Text, Kit.Muted, Kit.SmallPx);
        if (part.Locked != "")
            Kit.Wrapped(part.Locked, Kit.Warning, Kit.SmallPx);
        if (count > 0)
        {
            if (Kit.Button("Remove##inspect-remove", Kit.Tone.Danger, px: Kit.SmallPx))
                Remove(part, forces);
            ItemDrawn?.Invoke("inspect-remove");
            Kit.Tip("Takes it off the design. Shortcut: Delete, also in the picture.");
        }
        else if (part.Kind != GroundPartKind.Hull && Fits(part) && !part.Deleted)
        {
            if (Kit.Button("+ Add##inspect-add", enabled: CanAdd(part, forces), px: Kit.SmallPx))
                Add(part, forces);
        }
        if (count > 0 && FittingOf(part, forces) is { } fitting)
            Fitting(part, fitting, count);
        if (placed != null && _hull.Mount?.SlotIds.Contains(placed.SlotId) == true)
        {
            if (Kit.Link("On the gun mount: set or move that##inspect-to-mount"))
                InspectPart(GroundHullEditor.MountId);
            ItemDrawn?.Invoke("to-mount");
        }
        if (count > 0 && placed != null)
        {
            DisplayHelpers.Header("Place", "Where the middle of it is. The hull is wrapped round it wherever it stands. It can be dragged by its arrows in the picture too.");
            _hull.Place(placed);
        }
        if (count > 0 && _stats.Fitted.FirstOrDefault(f => f.Id == part.Id) is { } fitted)
            Section("As it is on this unit", fitted.Facts);
        if (count > 0 && _stats.Ammo.FirstOrDefault(a => a.GunId == part.Id || a.Packs.Any(p => p.Id == part.Id)) is { } ammo)
            Ammunition(ammo);
        Section(count > 0 && _stats.Fitted.Any(f => f.Id == part.Id) ? "As it comes" : "Component", ComponentStats(part, FittingOf(part, forces) is { PairOnly: true } ? Math.Min(count, 2) : count));
        if (part.Techs.Count > 0)
            Section("Technology", part.Techs);
    }

    static GroundKitTemplateView? FittingOf(GroundComponentView part, GroundForcesView forces) => part.Fitting == "" ? null : forces.Fittings.FirstOrDefault(f => f.Id == part.Fitting);

    /// <summary>What can be set on a part of this design, and what it is like then: the picture and all the figures follow.</summary>
    void Fitting(GroundComponentView part, GroundKitTemplateView fitting, int count)
    {
        // One of several can have a setting of its own: the one that is picked.
        var picked = Placed;
        var own = fitting.Properties.Where(p => picked != null && p.Each).ToList();
        // Of several, only the picked one is reset or gets a preset, and what all share stays.
        bool alone = own.Count > 0 && (own.Count == fitting.Properties.Count || count > 1);
        DisplayHelpers.Header("On this unit", fitting.Description + "\nWhat is set here is saved with the design, and goes for " + (own.Count == 0 ? "every " + part.Name + " of it."
            : (own.Count == fitting.Properties.Count ? "" : "every " + part.Name + " of it, but for " + string.Join(", ", own.Select(p => p.Name.ToLowerInvariant())) + ": those are of ") + "the one that is picked. Pick another in the picture or in the list above."));
        if (fitting.PairOnly || fitting.CountName != "")
        {
            Kit.Label(fitting.CountName != "" ? fitting.CountName : "Length: " + (_stats.Fitted.FirstOrDefault(f => f.Id == part.Id)?.Text ?? ""));
            Kit.Tip(fitting.CountName != "" ? fitting.CountText : "A longer track has more road wheels, on both sides alike. They spread the weight: it sinks in less on soft ground. It gets heavier, and the hull longer.");
            int set = Math.Max(count, fitting.Least);
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            if (DotSlider.SliderInt("##fitting-count", ref set, fitting.Least, fitting.Most ?? 1, "%d", ImGuiSliderFlags.AlwaysClamp) && set != count)
            {
                _parts.RemoveAll(p => p == part.Id);
                _parts.InsertRange(0, Enumerable.Repeat(part.Id, set));
            }
            ItemDrawn?.Invoke("fitting-count");
        }
        var values = _fittings.GetValueOrDefault(part.Id);
        var properties = PropertiesOf(part, fitting);
        int? NumberFor(GroundKitPropertyView property) => property.Each ? picked?.Place.Number : null;
        double Now(GroundKitPropertyView property) => ValueOf(values, property, NumberFor(property) ?? 0);
        var each = properties.Where(p => NumberFor(p) != null).ToList();
        if (fitting.Presets.Count > 0)
        {
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            bool open = ImGui.BeginCombo("##fitting-preset", "Start from...");
            ItemDrawn?.Invoke("fitting-preset");
            if (open)
            {
                foreach (var preset in fitting.Presets)
                {
                    if (ImGui.Selectable(preset.Name))
                        foreach (var (property, usual) in properties.Zip(fitting.Properties).Where(p => !alone || p.First.Each))
                            SetFitting(part.Id, property, preset.Values.GetValueOrDefault(property.Id, usual.Default), NumberFor(property));
                    ItemDrawn?.Invoke("fitting-preset-" + preset.Name);
                }
                ImGui.EndCombo();
            }
        }
        foreach (var property in properties)
        {
            double value = Now(property), now = value;
            string label = property.Name + (NumberFor(property) != null && count > 1 ? " of the " + _hull.NameOf(picked!).ToLowerInvariant() : "");
            if (property.Toggle)
            {
                bool on = value != 0;
                if (GroundLocks.Toggle($"{property.Name}##fitting-{property.Id}", property, ref on))
                    now = on ? 1 : 0;
                ItemDrawn?.Invoke("fitting-" + property.Id);
                Kit.Tip(property.Description);
            }
            else if (property.Options.Count > 0)
            {
                Kit.Label(label);
                Kit.Tip(property.Description);
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                int chosen = (int)value;
                if (GroundLocks.Choice("##fitting-" + property.Id, property, ref chosen))
                    now = chosen;
                ItemDrawn?.Invoke("fitting-" + property.Id);
            }
            else
            {
                Kit.Label(label);
                Kit.Tip(property.Description);
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                double slides = value;
                string format = (property.Step >= 1 ? "%.0f" : property.Step >= 0.1 ? "%.1f" : "%.2f") + (property.Unit == "%" ? " %%" : property.Unit == "" ? "" : " " + property.Unit);
                if (property.Log ? DotSlider.SliderDoubleLog("##fitting-" + property.Id, ref slides, property.Min, property.Max, property.Step, format, ImGuiSliderFlags.AlwaysClamp)
                    : DotSlider.SliderDouble("##fitting-" + property.Id, ref slides, property.Min, property.Max, format, ImGuiSliderFlags.AlwaysClamp))
                    // To a step; the outer Round takes away the dust of the multiplication.
                    now = Math.Clamp(Math.Round(property.Min + Math.Round((slides - property.Min) / property.Step) * property.Step, 6), property.Min, property.Max);
                ItemDrawn?.Invoke("fitting-" + property.Id);
            }
            GroundLocks.Note(property, now);
            if (now != value)
                SetFitting(part.Id, property, now, NumberFor(property));
            // One button under the last of what each has for itself.
            if (count > 1 && each.Count > 0 && property == each[^1])
            {
                ImGui.BeginDisabled(each.All(p => Enumerable.Range(1, count).All(n => ValueOf(values, p, n) == Now(p))));
                if (ImGui.Button("The same for all##fitting-all-" + property.Id))
                    foreach (var one in each)
                        SetFitting(part.Id, one, Now(one));
                ImGui.EndDisabled();
                ItemDrawn?.Invoke("fitting-all-" + property.Id);
                Kit.Tip($"Gives every {part.Name} of this unit what this one has, and those that you add later too.");
            }
        }
        ImGui.BeginDisabled(alone ? each.All(p => Now(p) == p.Default) : values is not { Count: > 0 });
        if (ImGui.Button("As it comes##fitting-reset"))
        {
            if (alone)
                foreach (var property in each)
                    SetFitting(part.Id, property, property.Default, NumberFor(property));
            else
                _fittings.Remove(part.Id);
        }
        ImGui.EndDisabled();
        ItemDrawn?.Invoke("fitting-reset");
        ImGui.Spacing();
    }

    /// <summary>What can be set on a part, with what it comes with: an engine and a large fuel tank have values of their own.</summary>
    static List<GroundKitPropertyView> PropertiesOf(GroundComponentView part, GroundKitTemplateView fitting)
        => fitting.Properties.Select(p => p with { Default = part.TemplateValues.GetValueOrDefault(p.Id, p.Default) }).ToList();

    /// <summary>What is as it comes is not kept, so that a design with nothing set is the same as one that was never touched.</summary>
    /// <param name="number">For only that one of the part, from 1. Null: for all, also for those that had a value of their own.</param>
    internal void SetFitting(string part, GroundKitPropertyView property, double value, int? number = null)
    {
        if (!_fittings.TryGetValue(part, out var values))
            _fittings[part] = values = new();
        if (number == null)
            foreach (string own in OwnKeys(values, property))
                values.Remove(own);
        string key = number is { } n ? GroundDesignSpec.OwnKey(property.Id, n) : property.Id;
        if (value == (number == null ? property.Default : ValueOf(values, property, 0)))
            values.Remove(key);
        else
            values[key] = value;
    }

    /// <summary>What a property is set to for one of a part.</summary>
    /// <param name="number">From 1; 0 for what all have that have none of their own.</param>
    static double ValueOf(Dictionary<string, double>? values, GroundKitPropertyView property, int number)
    {
        double all = values?.GetValueOrDefault(property.Id, property.Default) ?? property.Default;
        return values?.GetValueOrDefault(GroundDesignSpec.OwnKey(property.Id, number), all) ?? all;
    }

    static List<string> OwnKeys(Dictionary<string, double> values, GroundKitPropertyView property)
        => values.Keys.Where(k => GroundDesignSpec.NumberIn(k) > 0 && k.StartsWith(property.Id + ".", StringComparison.Ordinal)).ToList();

    /// <summary>What is set on a part, for the list of parts: "posture reclining", or "posture 1 reclining, 3 sitting" and "length 0.82 / 1.2 m" when they are not alike.</summary>
    IEnumerable<string> Settings(GroundComponentView part, GroundKitTemplateView fitting, int count)
    {
        if (!_fittings.TryGetValue(part.Id, out var values))
            yield break;
        foreach (var property in PropertiesOf(part, fitting))
            if (property.Options.Count > 0 && OwnKeys(values, property).Count > 0)
                yield return property.Name.ToLowerInvariant() + " " + string.Join(", ", Enumerable.Range(1, count).GroupBy(n => (int)ValueOf(values, property, n)).OrderBy(g => g.Key)
                    .Select(g => $"{g.Count()} {property.Options[Math.Clamp(g.Key, 0, property.Options.Count - 1)].ToLowerInvariant()}"));
            else if (OwnKeys(values, property).Count > 0)
                yield return $"{property.Name.ToLowerInvariant()} {string.Join(" / ", Enumerable.Range(1, count).Select(n => ValueOf(values, property, n).ToString("0.##")))} {property.Unit}".TrimEnd();
            else if (values.TryGetValue(property.Id, out double value))
                yield return Setting(property, value);
    }

    /// <summary>What a property is set to, in a word or two for the list of parts.</summary>
    static string Setting(GroundKitPropertyView property, double value)
    {
        string name = property.Name.ToLowerInvariant();
        return property.Toggle ? value != 0 ? name : "no " + name
            : property.Options.Count > 0 ? $"{name} {property.Options[Math.Clamp((int)value, 0, property.Options.Count - 1)].ToLowerInvariant()}" : $"{name} {value:0.##} {property.Unit}".TrimEnd();
    }

    static IEnumerable<GroundStatView> ComponentStats(GroundComponentView part, int count)
    {
        GroundStatView Row(string name, string value) => new("", name, value);
        if (count > 1)
            yield return Row("In the design", count.ToString());
        yield return Row("Mass", Mass(part.MassKg) + (count > 1 ? $", together {Mass(count * part.MassKg)}" : ""));
        if (part.SizeM.Any(m => m > 0))
            yield return Row("Size", string.Join(" x ", part.SizeM.Select(m => m.ToString("0.0#"))) + " m");
        if (part.WornOn.Length > 0)
            yield return Row("Worn on", part.WornOn);
        if (part.HitPoints > 0)
            yield return Row("Hit points", part.HitPoints.ToString("0.#"));
        if (part.Material.Length > 0)
            yield return Row("Material", part.Material.Replace('-', ' '));
        if (part.SupplyPoints > 0)
            yield return Row("Supplies for others", part.SupplyPoints.ToString("0.#"));
        if (part.RationsKg > 0)
            yield return Row("Food and water", Mass(part.RationsKg));
        if (part.MedicalCare > 0)
            yield return Row("People looked after", part.MedicalCare.ToString("0.#"));
        if (part.RepairSkill > 0)
            yield return Row("Vehicles looked after", part.RepairSkill.ToString("0.#"));
        foreach (var fact in part.Facts)
            yield return fact;
    }

    /// <summary>How much ammunition of each kind a gun has, with a slider for each.</summary>
    void Ammunition(GroundAmmoView ammo)
    {
        static string Weight(double kg) => kg < 1000 ? $"{kg:0.#} kg" : $"{kg / 1000:0.##} t";
        static string Space(double m3) => m3 > 0 ? $", {m3:0.00} m\u00b3" : "";
        string Lasts(int rounds) => $"{ammo.BeatsOf(rounds):0.#} beats";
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
            else if (Soldier && pack.Count == pack.Most && pack.Most < GroundAmmoPackView.MostShown)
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
        }
        ImGui.EndDisabled();
        ImGui.Spacing();
    }

    /// <summary>The gun keeps what it has of the other kinds, also when that was its standard load until now.</summary>
    internal void SetAmmo(GroundAmmoView ammo, string pack, int count)
    {
        _parts.RemoveAll(p => ammo.Packs.Any(k => k.Id == p));
        foreach (var kind in ammo.Packs)
            _parts.AddRange(Enumerable.Repeat(kind.Id, kind.Id == pack ? count : kind.Count));
        _ammoPicked.Add(ammo.GunId);
    }

    // ----- the design -----

    /// <summary>What it is made of, how its parts are arranged, and its armour.</summary>
    void Design(GroundForcesView forces)
    {
        Kit.Label(KindOf(_species!, _flies, _powered) + (Soldier ? $", {forces.Species.FirstOrDefault(s => s.Id == _species).Name}" : ""));
        if (_hull.On)
        {
            DisplayHelpers.Header("Arrangement", "The parts find their places by themselves, and the armour is wrapped round them.\nPick a part to move it: in the list below, or in the picture.");
            _hull.Arrangement();
        }
        DisplayHelpers.Header("Components", "What it is made of. Click one to see its stats" + (_hull.On ? " and move it.\nRed ones are in the way of another part; blue ones stay where they are." : "."));
        var table = OnTable(forces);
        if (table.Count == 0)
            Kit.Wrapped("None yet. Add some from the Parts list.", Kit.Muted, Kit.SmallPx);
        else if (ImGui.BeginTable("##ground-unit-design", 4, Styles.TableFlags))
        {
            var style = ImGui.GetStyle();
            float button = ImGui.CalcTextSize("+").X + 2 * style.FramePadding.X;
            ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Count", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("99").X + 2 * button + 2 * style.ItemSpacing.X);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, button);
            ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("99.99 t").X);
            ImGui.TableHeadersRow();
            if (_hull.Mount is { } mount)
            {
                ImGui.TableNextColumn();
                if (ImGui.Selectable("Gun mount", _hull.MountPicked))
                {
                    InspectPart(GroundHullEditor.MountId);
                    _showInspect = true;
                }
                ItemDrawn?.Invoke("row-" + GroundHullEditor.MountId);
                Kit.Tip("What the guns turn on, with the crew that serves them. It comes with the first gun. Click it to set its firing arc and who is on it, and to move it.");
                Kit.Wrapped(_hull.MountText, Kit.Muted, Kit.SmallPx);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("1");
                ImGui.TableNextColumn();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Mass(mount.MassKg));
                Kit.Tip("Its bearing, ring and drive, which are in the weight of the hull.");
            }
            foreach (var (component, count) in table)
            {
                var places = _hull.Made?.Parts.Where(p => p.Place.Component == component.Id).ToList() ?? new();
                ImGui.PushID(component.Id);
                ImGui.TableNextColumn();
                // A deleted one that came with the design is there to be taken off: no new design can have it.
                ImGui.PushStyleColor(ImGuiCol.Text, component.Deleted || places.Any(p => p.Overlaps) ? Kit.Danger : places.Any(p => p.Moved) ? Kit.Accent : Kit.Text);
                if (ImGui.Selectable(component.Name, component.Id == _inspect))
                {
                    InspectPart(component.Id);
                    _showInspect = true;
                }
                ImGui.PopStyleColor();
                ItemDrawn?.Invoke("row-" + component.Id);
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip($"{component.Name}\n{component.Text}");
                string has = string.Join(", ", new[] { _stats.Fitted.FirstOrDefault(f => f.Id == component.Id)?.Text ?? "" }
                    .Concat(FittingOf(component, forces) is { } adjusted ? Settings(component, adjusted, count) : Array.Empty<string>()).Where(t => t != ""));
                if (has.Length > 0)
                    Kit.Wrapped(has, Kit.Muted, Kit.SmallPx);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(count.ToString());
                ImGui.SameLine();
                var pair = FittingOf(component, forces) is { PairOnly: true } fitting ? fitting : null;
                ImGui.BeginDisabled(!CanAdd(component, forces) || component.Deleted);
                if (ImGui.SmallButton("+"))
                    Add(component, forces);
                ImGui.EndDisabled();
                ItemDrawn?.Invoke("more-" + component.Id);
                ImGui.SameLine();
                if (ImGui.SmallButton("-"))
                {
                    if (component.ComesWithGun)
                        ChangeAmmo(component.Id, -1);
                    else if (count <= pair?.Least)
                        // It cannot be shorter.
                        _parts.RemoveAll(p => p == component.Id);
                    else
                        _parts.Remove(component.Id);
                }
                ItemDrawn?.Invoke("less-" + component.Id);
                ImGui.TableNextColumn();
                if (ImGui.SmallButton("x"))
                {
                    if (component.ComesWithGun)
                        ChangeAmmo(component.Id, -count);
                    else
                        _parts.RemoveAll(p => p == component.Id);
                }
                ItemDrawn?.Invoke("remove-" + component.Id);
                Kit.Tip("Takes all of them out");
                ImGui.TableNextColumn();
                var fitted = _stats.Fitted.FirstOrDefault(f => f.Id == component.Id);
                ImGui.TextUnformatted(Mass(fitted?.MassKg ?? count * component.MassKg));
                Kit.Tip(fitted == null ? Mass(component.MassKg) + " each" : string.Join("\n", fitted.Facts.Select(f => $"{f.Name}: {f.Value}")));
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (Soldier && _stats.Stats.FirstOrDefault(s => s.Name == "A soldier can carry") is { } carries)
            Kit.Wrapped($"{carries.Name}: {carries.Value}.", Kit.Muted, Kit.SmallPx);
        if (_hull.On)
        {
            ImGui.Spacing();
            DisplayHelpers.Header("Armour", "Wrapped round the parts wherever they are. The same thickness goes on the hull and the turret.");
            _hull.ArmourSliders(forces);
        }
        ImGui.Dummy(new Vector2(0, 6));
    }

    void Statistics(GroundForcesView forces, bool worlds)
    {
        if (worlds)
            TargetWorld(forces, ImGui.GetContentRegionAvail().X);
        GroundStatSheet.Draw(_stats);
        if (_stats.Problem.Length > 0)
            return;
        DisplayHelpers.Header("Resources Required", "What one of it takes.");
        Table("GroundUnitCostsTable", "Resource", "Quantity Needed", _stats.Goods.Where(g => g.Value > 0)
            .Select(g => new GroundStatView("", forces.GoodNames.GetValueOrDefault(g.Key, g.Key), GroundForcesWindow.Weight(g.Value))).Prepend(new GroundStatView("", "People", _stats.People.ToString())));
    }

    /// <summary>The planet or moon that the figures are worked out for.</summary>
    void TargetWorld(GroundForcesView forces, float width)
    {
        if (forces.Worlds.Count == 0)
            return;
        ImGui.SetNextItemWidth(width);
        var chosen = forces.Worlds.FirstOrDefault(w => w.Id == _world) ?? forces.Worlds[0];
        string Air(GroundWorldView w) => w.AirKgM3 <= 0 ? "no air" : $"air {w.AirKgM3:0.0##} kg/m\u00b3" + (w.OxygenKPa <= 0 ? ", no oxygen" : "");
        bool open = ImGui.BeginCombo("##designer-world", "For " + chosen.Name);
        Kit.Tip("The planet or moon that the design is meant for. It changes the figures in Stats and nothing else: a unit can be sent anywhere, and what it meets there counts in its fights.");
        if (open)
        {
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            ImGui.InputTextWithHint("##designer-world-filter", "Find a planet or moon", ref _worldFilter, 40);
            foreach (var world in forces.Worlds.Where(w => w.Name.Contains(_worldFilter, StringComparison.CurrentCultureIgnoreCase)))
                if (ImGui.Selectable($"{world.Name}: {world.GravityMs2:0.0#} m/s\u00b2, {Air(world)}###designer-world-{world.Id}", world == chosen))
                    _world = world.Id;
            ImGui.EndCombo();
        }
    }

    /// <summary>What is wrong with it, and what it cannot do on the world that it is for.</summary>
    List<(string Text, bool Stops)> Problems(GroundForcesView forces)
    {
        var problems = new List<(string, bool)>();
        if (_stats.Problem.Length > 0)
            problems.Add((_stats.Problem, true));
        if (_stats.NeedsResearch.Length > 0 && _stats.NeedsResearch != _stats.Problem)
            problems.Add((_stats.NeedsResearch + " It can be saved, and raised once that is researched.", false));
        if (ObsoleteDesignUi.PartsWarning(OnTable(forces).Where(t => !t.Component.ComesWithGun).Select(t => t.Component), c => c.Name, c => c.Obsolete) is { } obsolete)
            problems.Add((obsolete, false));
        foreach (var stat in _stats.Stats.Where(s => s.Section.StartsWith("On ") && (s.Value.StartsWith("NO.") || s.Value.StartsWith("DOES NOT"))))
            problems.Add(($"{stat.Section}. {stat.Name}: {stat.Value}", false));
        return problems;
    }

    void Check(IGameClient client, GroundForcesView forces, List<(string Text, bool Stops)> problems, Action<Task<CommandResult>> order, Action<string> group)
    {
        DisplayHelpers.Header("Problems", "Red: it cannot be saved like this. Yellow: it can, but it waits for research, has an obsolete part, or will be of little use on the world that it is for.");
        foreach (var (text, stops) in problems)
            Kit.Wrapped(text, stops ? Kit.Danger : Kit.Warning);
        if (problems.Count == 0)
            Kit.Wrapped("Nothing is wrong with it.", Kit.Success);
        foreach (var part in _hull.Made?.Parts.Where(p => p.Overlaps) ?? Array.Empty<GroundPlacedPartView>())
        {
            if (Kit.Link($"Move {_hull.NameOf(part)}##check-{part.SlotId}"))
                _hull.Pick(part.SlotId);
            ItemDrawn?.Invoke("check-" + part.SlotId);
        }
        ImGui.Spacing();
        DisplayHelpers.Header("Finalize the Design");
        ImGui.TextUnformatted("Name");
        float width = ImGui.GetContentRegionAvail().X;
        NameField("##designer-name-check", width);
        SaveButton(client, forces, order, "check", width, 0);
        if (Kit.Button("Put it in a group", enabled: _saved.Length > 0, width: width))
            group(_saved);
        ItemDrawn?.Invoke("group");
        Kit.Tip(_saved.Length > 0 ? "Groups of units are what armies are raised from." : "Save it first.");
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
        DisplayHelpers.Header("Test Fire", "Against another design. A shot of it is shown in the picture.");
        ImGui.SetNextItemWidth(MathF.Min(220, ImGui.GetContentRegionAvail().X - 80 - ImGui.GetStyle().ItemSpacing.X));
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
        ItemDrawn?.Invoke("fire");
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
