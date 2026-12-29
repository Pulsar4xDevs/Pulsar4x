using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>The air view of Ground Forces: each airfield with its air groups, how far and how soon they fly, and the form that raises another.</summary>
internal sealed class GroundAirbases
{
    /// <summary>The group design that the forms have picked; empty for none yet.</summary>
    public string Picked { get; set; } = "";
    /// <summary>By colony, the name typed in for a new group. By colony and number, the base picked for one to go to.</summary>
    readonly Dictionary<int, string> _names = new();
    readonly Dictionary<(int, int), int> _goals = new();

    public void Draw(GroundForcesView forces, Action<GameCommand> order)
    {
        if (forces.Airbases.Count == 0)
        {
            Kit.Empty("ground-no-airfield", Kit.Glyph.Rocket, "No airfield", "Aircraft are raised at a colony that has an Airfield, and fly from there to the battles in their reach. Design one under Facilities, and build it like any other installation.");
            return;
        }
        foreach (var airbase in forces.Airbases)
        {
            ImGui.PushID(airbase.ColonyId);
            Kit.Eyebrow($"{airbase.Name} on {airbase.BodyName}");
            Kit.Small($"{airbase.Taken} of {airbase.Stands} aircraft stands taken. {GroundForcesWindow.Weight(airbase.FuelKg)} of {airbase.Fuel} in stock.", airbase.Taken > airbase.Stands ? Kit.Danger : Kit.Muted);
            Kit.Tip("Fuel and munitions are taken from the colony's stock each time a group is rearmed.");
            foreach (var group in airbase.Groups)
                Group(airbase, group, order);
            Raise(forces, airbase, order);
            ImGui.PopID();
        }
    }

    void Group(GroundAirbaseView airbase, GroundAirGroupView group, Action<GameCommand> order)
    {
        ImGui.PushID(group.Number);
        bool flying = !group.Ready && group.ReadyAt == null && group.Rating.Problem.Length == 0;
        var colour = flying ? Kit.Danger : group.Ready ? group.StandsBy ? Kit.Success : Kit.Faint : Kit.Warning;
        Kit.BeginCard("air" + group.Number, colour, padding: 12);
        Kit.Label(group.Name, px: Kit.TitlePx);
        Kit.SameLineIfFits(110, 10);
        Kit.Pill(flying ? "In battle" : group.Ready ? group.StandsBy ? "Standing by" : "Grounded" : group.ReadyAt != null ? "Getting ready" : "Cannot fly", colour);
        Kit.Wrapped($"{group.Aircraft} aircraft, {group.Design}. It {group.Doing}.", Kit.Text, Kit.SmallPx);
        Kit.Small(Task(group.Role, group.Band));
        if (group.Rating.Problem.Length > 0)
            Kit.Wrapped(group.Rating.Problem, Kit.Warning, Kit.SmallPx);
        else
            Kit.Small($"{Rating(group.Rating)}. Stored: {group.Loads} full {(group.Loads == 1 ? "load" : "loads")}.", group.Loads == 0 ? Kit.Warning : Kit.Muted);
        Kit.Tip("What the base holds for it: " + string.Join(", ", group.Stores.Select(s => $"{s.Count:N0} x {s.Name}")) + ".\nEach sortie takes one load, or less for a battle that is near.");
        if (group.Battles.Count > 0)
            Kit.Wrapped("In reach: " + string.Join(", ", group.Battles), Kit.Text, Kit.SmallPx);

        bool stands = group.StandsBy;
        if (Kit.Toggle("stands-by", "Flies to battles in reach", ref stands))
            order(new SetAirGroupStandbyCommand(airbase.ColonyId, group.Number, stands));
        Kit.Tip("When the fighting of a battle begins it is over the field. " + group.Role switch
        {
            GroundAirRole.Fighter => "It circles there, and fights the enemy's fighters, his scouts, and what comes to attack your troops.",
            GroundAirRole.Recon => "It circles there, finds enemies that your troops do not see, and directs artillery and air attacks at them until it is driven off.",
            _ => "It attacks what your troops there have spotted. Forward observers and scouts bring it in more exactly.",
        });
        if (group.Bases.Count > 0)
        {
            Kit.SameLineIfFits(290, 12);
            int goal = GroundForcesWindow.Pick("##base", group.Bases.Select(b => (b.ColonyId, b.Name)).ToList(), _goals.GetValueOrDefault((airbase.ColonyId, group.Number), -1), 180);
            _goals[(airbase.ColonyId, group.Number)] = goal;
            string refusal = group.Bases.First(b => b.ColonyId == goal).Refusal;
            ImGui.SameLine();
            if (Kit.Button("Move", Kit.Tone.Secondary, Kit.Glyph.ChevronRight, height: 28, px: Kit.SmallPx, enabled: refusal.Length == 0))
                order(new MoveAirGroupCommand(airbase.ColonyId, group.Number, goal));
            Kit.Tip("It flies there to stay, and is rearmed there." + (refusal.Length > 0 ? "\n" + refusal : ""));
        }
        Kit.EndCard();
        ImGui.PopID();
    }

    void Raise(GroundForcesView forces, GroundAirbaseView airbase, Action<GameCommand> order)
    {
        if (airbase.Offers.Count == 0)
        {
            Kit.Wrapped("There is no group of aircraft to raise. Design an aircraft under Ground Units.", Kit.Faint, Kit.SmallPx);
            return;
        }
        Kit.BeginCard("raise-air", padding: 12);
        Kit.Label("Raise an air group");
        string name = _names.GetValueOrDefault(airbase.ColonyId, "");
        if (name.Length == 0)
            name = Enumerable.Range(1, airbase.Groups.Count + 1).Select(n => $"{airbase.Name} Flight {n}").First(n => airbase.Groups.All(g => g.Name != n));
        ImGui.SetNextItemWidth(240);
        if (ImGui.InputText("Name", ref name, 60))
            _names[airbase.ColonyId] = name;

        var designs = airbase.Offers.Select(o => (Offer: o, Design: forces.GroupDesigns.First(d => d.Id == o.GroupDesignId))).ToList();
        int picked = GroundForcesWindow.Pick("Aircraft", designs.Select((d, i) => (i, $"{d.Design.Members} x {d.Design.Name}{(d.Design.Yours ? " (yours)" : "")}")).ToList(), designs.FindIndex(d => d.Design.Id == Picked), 240, "pick an aircraft");
        if (picked < 0)
        {
            Kit.Wrapped("Pick an aircraft to see what it takes.", Kit.Muted, Kit.SmallPx);
            Kit.Button("Raise the air group", Kit.Tone.Primary, Kit.Glyph.Plus, enabled: false);
            Kit.EndCard();
            return;
        }
        var (offer, design) = designs[picked];
        Picked = design.Id;
        Kit.Small(Task(offer.Role, offer.Band));
        if (offer.Rating.Problem.Length == 0)
            Kit.Small(Rating(offer.Rating));
        if (!forces.Raising.Free)
        {
            Kit.Wrapped($"Takes {design.People} people, " + string.Join(", ", design.GoodsKg.Where(g => g.Value > 0).Select(g => $"{GroundForcesWindow.Weight(g.Value)} of {forces.GoodNames.GetValueOrDefault(g.Key, g.Key)}"))
                + $", and {forces.Raising.Days(design.KitKg):0.0} days.", Kit.Muted, Kit.SmallPx);
        }
        if (offer.Refusal.Length > 0)
            Kit.Wrapped(offer.Refusal, Kit.Warning, Kit.SmallPx);
        if (Kit.Button("Raise the air group", Kit.Tone.Primary, Kit.Glyph.Plus, enabled: offer.Refusal.Length == 0))
        {
            order(new RaiseAirGroupCommand(airbase.ColonyId, name, design.Id));
            _names.Remove(airbase.ColonyId);
        }
        Kit.EndCard();
    }

    static string Task(GroundAirRole role, GroundAirBand band)
        => $"Role: {GroundSymbols.RoleName(role)}. Flies {GroundSymbols.BandName(band)} over a battlefield" + band switch
        {
            GroundAirBand.Low => ", where anti-aircraft guns and missiles reach it.",
            GroundAirBand.Medium => ", where missiles reach it, and guns only just.",
            _ => ", where only missiles reach it.",
        };

    static string Rating(GroundAirRating rating)
        => $"Flies to battles up to {rating.RadiusKm:N0} km away at {rating.SpeedMs * 3.6:N0} km/h" + (Math.Abs(rating.Load - 1) > 0.005 ? $", with {rating.Load:P0} of its usual munitions" : "");
}
