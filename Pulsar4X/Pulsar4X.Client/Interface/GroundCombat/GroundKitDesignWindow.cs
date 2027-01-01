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
/// The Design panel's Ground Kit tab, laid out as the ship kit and facility designer is: templates on the left, then the sliders, and on the
/// right what they make, its rounds, and the save button. Under the templates is all the ground kit there is, of the game data and one's own;
/// a click shows what it is, or puts a weapon or engine that has a template on the sliders, one's own or a stock one. The engine works it all out
/// (<see cref="IGameClient.PreviewGroundKit"/>).
/// </summary>
public class GroundKitDesignWindow : UniquePulsarGuiWindow<GroundKitDesignWindow>
{
    static readonly Dictionary<GroundPartKind, string> _kindNames = new()
    {
        // Only in games from before every hull was wrapped round its parts.
        [GroundPartKind.Hull] = "Chassis and armour", [GroundPartKind.WornArmour] = "Armour and clothing", [GroundPartKind.Engine] = "Engine",
        [GroundPartKind.RunningGear] = "Running gear", [GroundPartKind.FuelTank] = "Fuel tank", [GroundPartKind.PowerSupply] = "Power supply", [GroundPartKind.Gun] = "Weapon", [GroundPartKind.Ammunition] = "Ammunition",
        [GroundPartKind.Crew] = "Crew", [GroundPartKind.Cargo] = "Cargo and seats", [GroundPartKind.Sensor] = "Sensor", [GroundPartKind.Equipment] = "Equipment",
        [GroundPartKind.PoweredFrame] = "Powered frame", [GroundPartKind.PowerPack] = "Power pack", [GroundPartKind.Actuators] = "Actuators", [GroundPartKind.PoweredShell] = "Powered shell",
        [GroundPartKind.LifeSupport] = "Life support", [GroundPartKind.WeaponMount] = "Weapon mount",
        [GroundPartKind.Lift] = "Wings, rotors and thrusters", [GroundPartKind.Propulsion] = "Propellers and exhausts", [GroundPartKind.Nerve] = "Nerves",
    };

    readonly DesignerLists _lists = new();
    /// <summary>The game that the draft is of.</summary>
    IGameClient? _client;
    /// <summary>The template on the sliders; empty for none.</summary>
    string _template = "";
    Dictionary<string, double> _values = new();
    /// <summary>The saved design that the sliders began with.</summary>
    string _from = "";
    /// <summary>The weapon or engine whose figures stand beside those of the sliders; empty for none.</summary>
    string _compared = "";
    string _name = "";
    /// <summary>The kit that is shown in place of the sliders; empty for none.</summary>
    string _inspected = "";
    /// <summary>What the sliders make; null when one has moved since.</summary>
    GroundKitStats? _stats;
    /// <summary>What that looks like; null for a template of a mod that is no known weapon or engine.</summary>
    GroundPartShape? _shape;
    readonly GroundPartPicture _picture = new();
    /// <summary>When the engine was last asked, in milliseconds.</summary>
    long _lookedAt;
    /// <summary>What each round did when that was last known, by <see cref="GroundRoundDamageView.Id"/>.</summary>
    readonly Dictionary<string, IReadOnlyList<GroundDamageRowView>> _damage = new();
    /// <summary><see cref="GroundRoundDamageView.Rough"/>, when that was last known.</summary>
    bool _rough;
    Task<CommandResult>? _saving;
    string _saveError = "";
    bool _created;
    readonly GroundDesignButtons _buttons = new(GroundDesignKind.Part);
    /// <summary>Why a design could not be marked or deleted.</summary>
    readonly CommandRefusalNotice _refusal = new();

    GroundKitDesignWindow() { }

    internal static GroundKitDesignWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<GroundKitDesignWindow>(out var window))
            return window;
        return _uiState.AddUniqueWindow(new GroundKitDesignWindow());
    }

    /// <summary>Test hooks: what is on the sliders, and what is shown in their place.</summary>
    internal GroundKitSpec SpecForTest => new(_name, _template, _values);
    internal string InspectedForTest => _inspected;
    internal string ComparedForTest => _compared;
    internal GroundKitStats? StatsForTest => _stats;
    internal GroundPartShape? ShapeForTest => _shape;
    internal GroundPartPicture PictureForTest => _picture;

    /// <summary>Puts a saved weapon or engine on the sliders, or leaves them as they were when the id is null. One that is open already keeps its changes.</summary>
    internal void Open(string? id)
    {
        if (Client() is not { } client)
            return;
        if (id == null || id == _from)
            _inspected = "";
        else
        {
            var forces = GroundForcesSource.Get(client);
            _lists.Reveal(forces.Components.FirstOrDefault(c => c.Id == id)?.Template ?? "");
            Show(id, forces);
        }
    }

    IGameClient? Client()
    {
        if (_uiState.GameClient != _client)
        {
            _client = _uiState.GameClient;
            Clear();
            _lists.ShowAll();
            _created = false;
        }
        return _client;
    }

    void Clear()
    {
        _template = _from = _compared = _name = _inspected = _saveError = "";
        _values = new();
        _stats = null;
        _damage.Clear();
        _saving = null;
    }

    /// <summary>A weapon or engine with a template on the sliders, one's own or a stock one, beside its own figures; anything else as it is. One's own keeps its name, under which it is overwritten; a stock one is only the start of a new design.</summary>
    void Show(string id, GroundForcesView forces)
    {
        if (forces.Components.FirstOrDefault(c => c.Id == id) is not { } kit)
            return;
        if (forces.KitTemplates.All(t => t.Id != kit.Template))
        {
            _inspected = id;
            return;
        }
        Clear();
        (_template, _from, _compared, _name, _values) = (kit.Template, id, id, kit.Yours ? kit.Name : "", new(kit.TemplateValues));
    }

    internal void SelectTemplate(string id)
    {
        _lists.PickTemplate(id);
        // The picked template again brings back its sliders from a look at some kit.
        if (id != _template || _from.Length > 0)
        {
            Clear();
            _template = id;
        }
        _inspected = "";
    }

    internal void Set(string property, double value)
    {
        _values[property] = value;
        _stats = null;
    }

    internal void Rename(string name) => _name = name;

    internal override void Display()
    {
        if (!IsActive)
            return;
        ImGui.SetNextWindowSize(new Vector2(1200, 780), ImGuiCond.FirstUseEver);
        using var w = Window.Scope("Ground Parts Designer", ref IsActive, _flags);
        if (w.Visible)
            DrawEmbedded();
    }

    /// <summary>The designer inside another window (the Design panel).</summary>
    internal void DrawEmbedded()
    {
        if (Client() is not { } client)
            return;
        var forces = GroundForcesSource.Get(client);
        if (forces.Reason.Length > 0)
        {
            Kit.Empty("ground-kit-none", Kit.Glyph.Shield, "No ground parts", forces.Reason);
            return;
        }
        FinishSaving();
        _refusal.Draw(0);
        var room = ImGui.GetContentRegionAvail();
        var templates = forces.KitTemplates.Where(t => !t.OutOfSight).ToList();
        var kits = forces.Components.Where(c => GroundDesignUi.Shown(c) && !c.Superseded && c.Kind is not (GroundPartKind.Engine or GroundPartKind.Propulsion or GroundPartKind.FuelTank or GroundPartKind.PowerSupply)).ToList();
        var names = new Dictionary<string, string>();
        foreach (var t in forces.KitTemplates)
            names[t.Id] = t.Name;
        DesignFilterEntry Describe(GroundComponentView c) => new(c.Name,
            new[] { c.ForSoldiers ? "Soldier" : "Vehicle or gun" }.Concat(c.Yours ? new[] { "Your own" } : c.Stock ? new[] { "Stock design" } : Array.Empty<string>()).ToList(),
            _kindNames[c.Kind], names.TryGetValue(c.Template, out var from) ? from + " " + c.Text : c.Text) { IsObsolete = c.Obsolete };
        DesignerSidebar.Draw("ground-kit-sidebar", new Vector2(DesignerSidebar.Width(room.X), room.Y),
            () => _lists.DrawFilter("##ground-kit-filter", DesignerLists.Entries(templates, DescribeTemplate, kits, Describe)),
            () => Templates(forces, _lists.Templates(templates, DescribeTemplate)),
            () => List(client, forces, kits, Describe));
        ImGui.SameLine();
        if (ImGui.BeginChild("GroundKitDesign", new Vector2(0, room.Y), ImGuiChildFlags.None))
        {
            if (forces.Components.FirstOrDefault(c => c.Id == _inspected) is { } kit)
                Inspect(kit);
            else if (forces.KitTemplates.FirstOrDefault(t => t.Id == _template) is { } template)
                Design(client, forces, template);
            else
                Message(_created ? "The design has been saved. You can put it in a unit under Ground Units." : "Please select a template on the left.");
        }
        ImGui.EndChild();
    }

    // ----- on the left -----

    static DesignFilterEntry DescribeTemplate(GroundKitTemplateView t) => new(t.Name, "", t.Kind, t.Description);

    void Templates(GroundForcesView forces, List<GroundKitTemplateView> filtered)
    {
        DisplayHelpers.Header("Select a Template",
            "Ground part templates act as a framework for designing weapons.\n" +
            "Engines are set up on the unit itself, in the Ground Unit Designer.\n\n" +
            "Select a template and then design its attributes to your specification.\n" +
            "Once the design is saved it can be put in your ground units.");
        foreach (var template in filtered)
        {
            // One that waits for research can be designed with, and what comes of it is built later.
            if (template.Locked.Length > 0)
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            if (ImGui.Selectable(template.Name + (template.Locked.Length > 0 ? GroundDesignUi.NeedsResearchTag : "") + "###ground-template-" + template.Id, _inspected.Length == 0 && template.Id == _template))
                SelectTemplate(template.Id);
            if (template.Locked.Length > 0)
                ImGui.PopStyleColor();
            DisplayHelpers.DescriptiveTooltip(template.Name, template.Kind, (template.Locked.Length > 0 ? template.Locked + "\n\n" : "") + template.Description);
        }
        if (forces.KitTemplates.Count == 0)
            PlainText.Wrapped("The game data have no templates for ground parts.");
    }

    void List(IGameClient client, GroundForcesView forces, List<GroundComponentView> kits, Func<GroundComponentView, DesignFilterEntry> describe)
    {
        var narrowed = _lists.NarrowedTo == null ? null : forces.KitTemplates.FirstOrDefault(t => t.Id == _lists.NarrowedTo);
        if (narrowed == null)
            _lists.ShowAll();
        DisplayHelpers.Header(narrowed != null ? narrowed.Name : "All Ground Parts",
            "What ground units are made of. Click on something to see what it is.\n" +
            "A click on a design of your own, or on a stock weapon,\n" +
            "puts it on the sliders. Your own can be overwritten; from a\n" +
            "stock one, or under another name, you make a new design.\n" +
            "Mark obsolete hides one of your own, and Delete removes it,\n" +
            "also from the saved profile.");
        var current = forces.KitTemplates.FirstOrDefault(t => t.Id == _template && !t.OutOfSight);
        _lists.DrawNarrowing(current?.Id, current?.Name);
        var filtered = _lists.Designs(kits, describe, c => c.Template);
        GroundDesignUi.HideStockBox("hide-stock-kit");
        if (ImGui.BeginChild("GroundKitListRows", new Vector2(0, MathF.Max(1, ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing()))))
        {
            if (filtered.Count == 0)
            {
                if (_lists.NarrowedTo != null)
                    ImGui.TextDisabled("No designs of this template.");
                else
                    ImGui.TextDisabled("No designs match.");
            }
            foreach (var kit in filtered.OrderByDescending(c => c.Yours).ThenByDescending(c => c.Stock).ThenBy(c => _kindNames[c.Kind], StringComparer.CurrentCulture).ThenBy(c => c.Name, StringComparer.CurrentCulture))
            {
                var colour = GroundDesignUi.Colour(kit.Yours, kit.Obsolete, kit.Locked);
                if (colour != null)
                    ImGui.PushStyleColor(ImGuiCol.Text, colour.Value);
                if (ImGui.Selectable(GroundDesignUi.Label(Named(kit), kit.Obsolete, kit.Locked) + "###ground-kit-" + kit.Id, kit.Id == (_inspected.Length > 0 ? _inspected : _from)))
                    Show(kit.Id, forces);
                if (colour != null)
                    ImGui.PopStyleColor();
                DisplayHelpers.DescriptiveTooltip(kit.Name, _kindNames[kit.Kind], (kit.Locked.Length > 0 ? kit.Locked + "\n\n" : "") + kit.Text);
            }
        }
        ImGui.EndChild();
        // Ammunition goes with its weapon.
        var picked = forces.Components.FirstOrDefault(c => c.Id == (_inspected.Length > 0 ? _inspected : _from) && !c.Deleted && !(c.Yours && c.Template.Length == 0));
        _buttons.Draw(client, picked?.Id ?? "", picked?.Yours, picked?.Obsolete == true, Watch);
        _buttons.Question(client, forces, id => forces.Components.FirstOrDefault(c => c.Id == id)?.Name ?? "", Watch, _ => { });
    }

    void Watch(Task<CommandResult> order)
    {
        _refusal.Watch(0, order);
        // A unit on the table of the unit designer may have it.
        order.ContinueWith(_ => GroundForcesSource.KitSaved(), TaskContinuationOptions.ExecuteSynchronously);
    }

    static string Named(GroundComponentView kit) => kit.Name + (kit.Stock ? " (stock)" : "");

    // ----- something as it is -----

    static void Inspect(GroundComponentView kit)
    {
        if (ImGui.BeginChild("GroundKitInspect", Vector2.Zero, ImGuiChildFlags.Borders))
        {
            DisplayHelpers.Header(kit.Name);
            PlainText.Wrapped(kit.Text);
            if (kit.Locked.Length > 0)
                PlainText.Colored(Styles.BadColor, kit.Locked);
            ImGui.NewLine();
            Table("GroundKitInspectTable", "Attribute", "Value", new (string, string)[]
            {
                ("Type", _kindNames[kit.Kind]), ("For", kit.ForSoldiers ? "a soldier" : "a vehicle"), ("Mass", Stringify.Mass(kit.MassKg)),
                ("Worn on", kit.WornOn), ("Size", kit.SizeM.Count == 3 && kit.SizeM.Any(s => s > 0) ? $"{kit.SizeM[0]:0.##} x {kit.SizeM[1]:0.##} x {kit.SizeM[2]:0.##} m" : ""),
                ("Made of", kit.Material.Replace('-', ' ')), ("Hit points", kit.HitPoints > 0 ? $"{kit.HitPoints:0.#}" : ""), ("Supplies for others", kit.SupplyPoints > 0 ? $"{kit.SupplyPoints:0.#}" : ""), ("Food and water", kit.RationsKg > 0 ? Stringify.Mass(kit.RationsKg) : ""),
                ("Medical care", kit.MedicalCare > 0 ? $"for {kit.MedicalCare:0.#} people" : ""), ("Repair skill", kit.RepairSkill > 0 ? $"for {kit.RepairSkill:0.#} vehicles" : ""),
                ("Forward observer", kit.Observer ? "yes" : ""), ("Origin", kit.Yours ? "your own design" : "the game data"),
            }.Where(row => row.Item2.Length > 0));
            ImGui.NewLine();
            if (kit.ComesWithGun)
                PlainText.Wrapped("A unit gets it with its weapon. How much is set in the Ground Unit Designer.");
            if (kit.Kind is GroundPartKind.Engine or GroundPartKind.Propulsion or GroundPartKind.FuelTank or GroundPartKind.PowerSupply)
                PlainText.Wrapped("It is set up on the unit that it is in, in the Ground Unit Designer.");
            if (ImGui.Button("Open Ground Unit Designer"))
                DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, null);
        }
        ImGui.EndChild();
    }

    // ----- a weapon or engine being designed -----

    void Design(IGameClient client, GroundForcesView forces, GroundKitTemplateView template)
    {
        // Again now and then while the engine works out what the rounds do.
        if (_stats == null || (_stats.Damage.Any(d => !d.Ready) && Environment.TickCount64 - _lookedAt >= 100))
        {
            _stats = client.PreviewGroundKit(new GroundKitSpec("", _template, _values));
            _lookedAt = Environment.TickCount64;
            // Without any stats the template itself is at fault, and nobody knows who could carry it.
            _shape = _stats.Stats.Count == 0 ? null : GroundPartShape.Of(template, _values, SizeOf(forces, _stats));
        }
        var stats = _stats;
        var room = ImGui.GetContentRegionAvail();
        // The picture under the sliders, where there is height for both.
        float picture = _shape != null && room.Y >= 360 ? room.Y * 0.36f : 0;
        ImGui.BeginGroup();
        if (ImGui.BeginChild("GroundKitSpecifications", new Vector2(room.X * 0.5f, room.Y - (picture > 0 ? picture + ImGui.GetStyle().ItemSpacing.Y : 0)), ImGuiChildFlags.Borders))
        {
            DisplayHelpers.Header("Specifications",
                "Configure the specifications below.\n\n" +
                "Different settings will determine the statistics and capabilities\n" +
                "of a weapon, and whether a soldier can carry it.");
            Presets(template);
            foreach (var property in template.Properties.Where(p => !stats.Hidden.Contains(p.Id)))
            {
                ImGui.PushID(property.Id);
                Property(property);
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
        if (picture > 0)
            Picture(_shape!, new Vector2(room.X * 0.5f, picture));
        ImGui.EndGroup();
        ImGui.SameLine();

        // Right column: statistics and costs on top, the rounds in the middle, finalize at the bottom.
        var position = ImGui.GetCursorPos();
        if (ImGui.BeginChild("GroundKitStatistics", new Vector2(room.X * 0.49f, room.Y * 0.36f), ImGuiChildFlags.Borders))
        {
            Comparison(forces, template, stats);
            DisplayHelpers.Header("Statistics");
            Table("GroundKitStatsTable", "Attribute", "Value", stats.Stats.Where(s => s.Section != "Rounds").Select(s => (s.Name, s.Value)));
            ImGui.NewLine();
            DisplayHelpers.Header("Resources Required");
            Table("GroundKitCostsTable", "Resource", "Quantity Needed", stats.Goods.Where(g => g.Value > 0).Select(g => (forces.GoodNames.GetValueOrDefault(g.Key, g.Key), Stringify.Mass(g.Value, "0.##"))));
        }
        ImGui.EndChild();

        ImGui.SetCursorPos(new Vector2(position.X, position.Y + room.Y * 0.368f));
        if (ImGui.BeginChild("GroundKitRounds", new Vector2(room.X * 0.49f, room.Y * 0.424f), ImGuiChildFlags.Borders))
        {
            var rounds = stats.Stats.Where(s => s.Section == "Rounds").ToList();
            DisplayHelpers.Header("Rounds",
                "The weapon comes with them.\n\n" +
                "The tables say what a hit from ahead does to a target in the open, by the same rules as in battles.\n" +
                "The first figure is the share of hits that put the target out of the fight, the one after the + that of\n" +
                "hits which only wound somebody, or break a weapon or what it drives on. A second wound puts a soldier out.\n" +
                "The distances are for air as dense as Earth's. How often it hits is not in this.");
            if (rounds.Count == 0)
                PlainText.Wrapped("An engine fires none. It fits any vehicle: the hull is wrapped round it.");
            if (stats.Damage.All(d => d.Ready))
                _rough = stats.Damage.Any(d => d.Rough);
            if (stats.Damage.Any(d => !d.Ready || d.Rows.Count > 0))
                PlainText.Wrapped("Hits that put the target out of the fight, + those that only hurt it." + (_rough ? " Rough: by the simple damage engine, as battles are here." : ""));
            Bursts(stats);
            int n = 0;
            foreach (var line in rounds)
            {
                ImGui.TextUnformatted(line.Name);
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                PlainText.Wrapped(line.Value);
                ImGui.PopStyleColor();
                if (n < stats.Damage.Count)
                    Damage(stats.Damage[n++], stats.DamageTargets);
            }
        }
        ImGui.EndChild();

        ImGui.SetCursorPos(new Vector2(position.X, position.Y + room.Y * 0.8f));
        if (ImGui.BeginChild("GroundKitFinalize", new Vector2(room.X * 0.49f, room.Y * 0.2f), ImGuiChildFlags.Borders))
        {
            var size = ImGui.GetContentRegionAvail();
            DisplayHelpers.Header("Finalize the Design");
            ImGui.Text("Name");
            // The save button is beside the name, or under it where there is no room.
            const float save = 100;
            float gap = ImGui.GetStyle().ItemSpacing.X, beside = size.X - save - gap;
            ImGui.SetNextItemWidth(beside >= 120 ? beside : size.X);
            if (ImGui.InputTextWithHint("###ground-kit-name", _name.Length == 0 && forces.Components.FirstOrDefault(c => c.Id == _from) is { } from ? $"A new design, from {from.Name}" : "Name of the new design", ref _name, 60))
                _saveError = "";
            GroundUnitDesigner.ItemDrawn?.Invoke("kit-name");
            bool Named(GroundComponentView c) => !c.Deleted && string.Equals(c.Name, _name.Trim(), StringComparison.OrdinalIgnoreCase);
            bool stock = forces.Components.Any(c => !c.Yours && Named(c)), own = !stock && forces.Components.Any(c => c.Yours && c.Template.Length > 0 && Named(c));
            string problem = stats.Problem.Length > 0 ? stats.Problem : stock ? $"{_name.Trim()} is the name of a stock part, and those cannot be changed. Give yours another name." : _saveError;
            Kit.SameLineIfFits(save, gap);
            ImGui.BeginDisabled(stats.Problem.Length > 0 || stock || _name.Trim().Length == 0 || _saving != null);
            if (ImGui.Button((own ? "Overwrite" : "Save") + "###ground-kit-save", new Vector2(save, 0)))
                Save(client);
            ImGui.EndDisabled();
            GroundUnitDesigner.ItemDrawn?.Invoke("kit-save");
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip(problem.Length > 0 ? problem : _name.Trim().Length == 0 ? "It needs a name."
                    : own ? $"Replaces your saved {_name.Trim()}, also in the unit designs that have it.\nIf units with it are in the field, in a battle or in a report, those keep the old version, and so do the saved unit designs: this is saved as a new version of the same name."
                    : "Saves a new design. It can be overwritten later, under the same name.");
            if (problem.Length > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                PlainText.Wrapped(problem);
                ImGui.PopStyleColor();
            }
            else if (stats.NeedsResearch.Length > 0)
                Kit.Wrapped(stats.NeedsResearch + " It can be saved and put on a unit now, and built once that is researched.", Kit.Warning, Kit.SmallPx);
        }
        ImGui.EndChild();
    }

    /// <summary>The size of what is on the sliders. A stock part is not quite as large as its template would make it: it has its own until a slider moves.</summary>
    IReadOnlyList<double> SizeOf(GroundForcesView forces, GroundKitStats stats)
        => forces.Components.FirstOrDefault(c => c.Id == _from) is { } from && _values.Count == from.TemplateValues.Count && _values.All(v => from.TemplateValues.TryGetValue(v.Key, out double value) && value == v.Value)
            ? from.SizeM : stats.SizeM;

    void Picture(GroundPartShape shape, Vector2 size)
    {
        if (ImGui.BeginChild("GroundKitPicture", size, ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            DisplayHelpers.Header("Preview",
                "What it looks like, by its sliders. On a unit it looks the same.\n\n" +
                "Right-drag to turn it, drag to move it, wheel to zoom,\n" +
                "double-click to see all of it again.");
            var room = ImGui.GetContentRegionAvail();
            float caption = ImGui.CalcTextSize(shape.Caption, false, room.X).Y + ImGui.GetStyle().ItemSpacing.Y;
            _picture.Display(shape, Vector2.Max(Vector2.One, room - new Vector2(0, caption)));
            PlainText.Wrapped(shape.Caption);
        }
        ImGui.EndChild();
    }

    /// <summary>How far each round that bursts reaches, one below the other, so that high explosive and fragmentation compare at a glance.</summary>
    static void Bursts(GroundKitStats stats)
    {
        var bursts = stats.Stats.Where(s => s.Section == "Rounds").Zip(stats.Damage, (line, damage) => (line.Name, damage.Burst)).Where(b => b.Burst != null).ToList();
        if (bursts.Count == 0 || !ImGui.BeginTable("GroundKitBursts", 5, Styles.TableFlags))
            return;
        ImGui.TableSetupColumn("Effective radius", ImGuiTableColumnFlags.WidthStretch, 2);
        foreach (string column in new[] { "In the open", "Dug in", "Blast", "Fragments" })
            ImGui.TableSetupColumn(column, ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableHeadersRow();
        foreach (var (name, burst) in bursts)
        {
            ImGui.TableNextColumn();
            PlainText.Wrapped(name);
            foreach (var (radiusM, what) in new[]
            {
                (burst!.OpenM, "How far it takes out people in the open, by blast and fragments together."), (burst.DugInM, "The same for people who are dug in as deep as they can."),
                (burst.BlastM, "Of the blast alone. It is strongest close by, gets at people who are dug in, and does far more in a small room."),
                (burst.FragmentsM, "Of the fragments alone. What people have dug and what they wear stops many of them."),
            })
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(GroundBurstView.Metres(radiusM));
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(what);
            }
        }
        ImGui.EndTable();
        ImGui.Spacing();
    }

    /// <summary>What a round does: a row for each target, a column for each stretch of its way. Until it is worked out, what the round did before the last change, in grey.</summary>
    void Damage(GroundRoundDamageView damage, IReadOnlyList<GroundDamageTargetView> targets)
    {
        if (damage.Note.Length > 0)
            PlainText.Wrapped(damage.Note);
        if (damage.Ready)
            _damage[damage.Id] = damage.Rows;
        var ways = _damage.GetValueOrDefault(damage.Id);
        if (ways == null)
            PlainText.Colored(Styles.OkColor, "Working out what it does...");
        else if (ways.Count > 0 && ImGui.BeginTable("GroundKitDamage-" + damage.Id, ways.Count + 1, Styles.TableFlags))
        {
            ImGui.TableSetupColumn(damage.Ready ? "Hit from ahead" : "Working...", ImGuiTableColumnFlags.WidthStretch, 1.3f);
            foreach (var way in ways)
                ImGui.TableSetupColumn(way.When, ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableHeadersRow();
            for (int i = 0; i < targets.Count; i++)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(targets[i].Label);
                foreach (var way in ways)
                {
                    ImGui.TableNextColumn();
                    // Rounded so that the two add up to no more than all.
                    double stops = Math.Round(100 * way.On[i].Out), hurts = Math.Round(100 * (way.On[i].Out + way.On[i].Hurt)) - stops;
                    ImGui.BeginGroup();
                    PlainText.Colored(!damage.Ready || stops + hurts == 0 ? Styles.DescriptiveColor : stops >= 50 ? Styles.GoodColor : stops >= 10 || hurts >= 50 ? Styles.OkColor : Styles.NeutralColor, $"{stops}%");
                    if (hurts > 0)
                    {
                        ImGui.SameLine(0, 4);
                        PlainText.Colored(damage.Ready ? Styles.NeutralColor : Styles.DescriptiveColor, $"+{hurts}%");
                    }
                    ImGui.EndGroup();
                    if (ImGui.IsItemHovered())
                        PlainText.Tooltip($"{targets[i].Name}: {stops}% of hits put it out of the fight, and {hurts}% only wound somebody or break something.");
                }
            }
            ImGui.EndTable();
        }
        ImGui.Spacing();
    }

    /// <summary>What the sliders make beside a stock weapon or engine, or one of one's own, each with the figures it has in the game.</summary>
    void Comparison(GroundForcesView forces, GroundKitTemplateView template, GroundKitStats stats)
    {
        var others = forces.Components.Where(c => !c.Deleted && c.Facts.Count > 0 && c.Kind == GroundPartKind.Engine == (template.Kind == "Engine")).OrderBy(c => c.Yours).ThenBy(c => c.MassKg).ToList();
        var other = others.FirstOrDefault(c => c.Id == _compared);
        DisplayHelpers.Header("Compare With");
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (ImGui.BeginCombo("##ground-kit-compared", other == null ? "Pick a stock design or one of your own..." : Named(other)))
        {
            if (ImGui.Selectable("Nothing", other == null))
                _compared = "";
            foreach (var kit in others)
                if (ImGui.Selectable(Named(kit) + "###compared-" + kit.Id, kit.Id == _compared))
                    _compared = kit.Id;
            ImGui.EndCombo();
        }
        if (other != null)
        {
            if (other.Stock && other.Id == _from)
                PlainText.Wrapped("A stock design cannot be changed. The sliders start as near to it as the template comes; what you save is a new design with the figures of the sliders.");
            if (ImGui.BeginTable("GroundKitComparedTable", 3, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Attribute", ImGuiTableColumnFlags.WidthStretch, 0.26f);
                ImGui.TableSetupColumn("On the sliders", ImGuiTableColumnFlags.WidthStretch, 0.37f);
                ImGui.TableSetupColumn(Named(other), ImGuiTableColumnFlags.WidthStretch, 0.37f);
                ImGui.TableHeadersRow();
                foreach (string name in other.Facts.Concat(stats.Facts).Select(f => f.Name).Distinct())
                {
                    ImGui.TableNextColumn();
                    PlainText.Wrapped(name);
                    foreach (var facts in new[] { stats.Facts, other.Facts })
                    {
                        ImGui.TableNextColumn();
                        PlainText.Wrapped(facts.FirstOrDefault(f => f.Name == name)?.Value ?? "-");
                    }
                }
                ImGui.EndTable();
            }
        }
        ImGui.NewLine();
    }

    internal void Save(IGameClient client)
    {
        _saveError = "";
        _saving = client.SubmitCommandAsync(new SaveGroundKitCommand(client.Session.FactionId, new GroundKitSpec(_name, _template, new Dictionary<string, double>(_values))));
    }

    /// <summary>Once it is saved, the sliders go: a click on the design brings them back as they are saved. Refused, they stay.</summary>
    void FinishSaving()
    {
        if (_saving is not { IsCompleted: true } saving)
            return;
        _saving = null;
        GroundForcesSource.KitSaved();
        if (saving.IsCompletedSuccessfully && saving.Result.Accepted)
        {
            Clear();
            _created = true;
        }
        else
            _saveError = saving.IsCompletedSuccessfully ? CommandRefusalNotice.MessageFor(saving.Result) ?? "" : "The design could not be saved.";
    }

    void Presets(GroundKitTemplateView template)
    {
        if (template.Presets.Count == 0)
            return;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (ImGui.BeginCombo("##ground-kit-preset", "Start from..."))
        {
            foreach (var preset in template.Presets)
                if (ImGui.Selectable(preset.Name))
                {
                    _values = new(preset.Values);
                    _stats = null;
                }
            ImGui.EndCombo();
        }
        ImGui.NewLine();
    }

    void Property(GroundKitPropertyView property)
    {
        double value = _values.GetValueOrDefault(property.Id, property.Default);
        if (property.Toggle)
        {
            bool on = value != 0;
            if (GroundLocks.Toggle(property.Name, property, ref on))
                Set(property.Id, on ? 1 : 0);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip(property.Description);
            GroundLocks.Note(property, value);
            return;
        }

        ImGui.TextUnformatted(property.Unit.Length > 0 ? $"{property.Name} ({property.Unit})" : property.Name);
        ImGui.SameLine();
        ImGui.Text("[?]");
        if (ImGui.IsItemHovered())
            PlainText.Tooltip(property.Description);
        float width = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemWidth(width);
        if (property.Options.Count > 0)
        {
            int selection = (int)value;
            if (GroundLocks.Choice("###Select", property, ref selection))
                Set(property.Id, selection);
        }
        else
        {
            bool slid = property.Log
                ? DotSlider.SliderDoubleLog("##scaler", ref value, property.Min, property.Max, property.Step)
                : DotSlider.SliderDouble("##scaler", ref value, property.Min, property.Max);
            if (slid)
                // To a step; Round takes away the dust of the multiplication.
                Set(property.Id, Math.Clamp(Math.Round(Math.Round(value / property.Step) * property.Step, 6), property.Min, property.Max));
            var io = ImGui.GetIO();
            ImGui.SetNextItemWidth(width);
            if (ImGui.InputDouble("##input", ref value, DesignerModifierStep.Amount(property.Step, io.KeyShift, io.KeyCtrl), DesignerModifierStep.Amount(property.Step, false, true),
                    property.Step % 1 == 0 ? "%.0f" : "%.2f"))
                Set(property.Id, Math.Clamp(value, property.Min, property.Max));
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(DesignerModifierStep.Tooltip);
        }
        GroundLocks.Note(property, value);
        ImGui.NewLine();
    }

    static void Table(string id, string left, string right, IEnumerable<(string Name, string Value)> rows)
    {
        if (!ImGui.BeginTable(id, 2, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn(left, ImGuiTableColumnFlags.WidthStretch, 0.4f);
        ImGui.TableSetupColumn(right, ImGuiTableColumnFlags.WidthStretch, 0.6f);
        ImGui.TableHeadersRow();
        foreach (var (name, value) in rows)
        {
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(name);
            ImGui.TableNextColumn();
            PlainText.Wrapped(value);
        }
        ImGui.EndTable();
    }

    static void Message(string message)
    {
        var size = ImGui.GetContentRegionAvail();
        var text = ImGui.CalcTextSize(message);
        ImGui.SetCursorPos(new Vector2(size.X / 2 - text.X / 2, size.Y / 2 - text.Y / 2));
        ImGui.TextUnformatted(message);
    }
}
