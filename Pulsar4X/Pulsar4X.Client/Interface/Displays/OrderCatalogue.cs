using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>What an order is for: the headings of the Orders tab's list.</summary>
internal enum OrderGroup
{
    Movement,
    Survey,
    Cargo,
    /// <summary>Plotted moves and burns: queued as given, never replanned.</summary>
    ByHand,
}

/// <summary>An entry that opens a tool beside the map instead of an editor in the tab.</summary>
internal enum OrderTool { None, WarpPicker, BurnPlanner, BurnNow }

/// <summary>One order on the list. Greyed with <see cref="Refusal"/> when the unit cannot take it.</summary>
internal sealed record OrderChoice(OrderGroup Group, string Name, string Does, Kit.Glyph Glyph, FleetWindow.IssueOrderType Type, bool Plot = false)
{
    /// <summary>Unique on the list; the tile's ImGui id.</summary>
    public string Id => $"{Type}{(Plot ? "-plot" : "")}{(PickBody ? "-pick" : "")}{(Tool != OrderTool.None ? "-" + Tool : "")}";
    /// <summary>A plotted geo survey of any body, not of the one the ship orbits.</summary>
    public bool PickBody { get; init; }
    public OrderTool Tool { get; init; }
    public string? Refusal { get; init; }
    /// <summary>Something to know about an order that can still be given (the jump drive is charging).</summary>
    public string? Note { get; init; }
    /// <summary>The tutorial's name for the tile, when a step may point at it.</summary>
    public string? TutorialId { get; init; }
}

/// <summary>What the list of orders depends on, read from the selected ship or fleet.</summary>
internal sealed record OrderFacts
{
    public bool Fleet { get; init; }
    /// <summary>The ship has a captain, or this is a fleet: orders are goals the crew plans. An empty chair only plots.</summary>
    public bool Goals { get; init; } = true;
    public bool GeoSurvey { get; init; }
    public bool GravSurvey { get; init; }
    public bool Mine { get; init; }
    public bool Bootstrap { get; init; }
    public bool Warp { get; init; }
    public bool Thrust { get; init; }
    public bool Fuel { get; init; }
    public bool CanTow { get; init; }
    public bool Towing { get; init; }
    /// <summary>The unsurveyed body or anomaly the ship is at now, by name.</summary>
    public string? GeoSite { get; init; }
    public string? GravSite { get; init; }
    /// <summary>Why the unit takes no orders at all.</summary>
    public string? Refusal { get; init; }
    public string? JumpRefusal { get; init; }
    public string? JumpNote { get; init; }
}

/// <summary>Every order the Orders tab can give a unit, by what it is for. No ImGui, so it can be tested.</summary>
internal static class OrderCatalogue
{
    public static string Title(OrderGroup group) => group switch
    {
        OrderGroup.Movement => "Movement",
        OrderGroup.Survey => "Survey and mining",
        OrderGroup.Cargo => "Cargo and passengers",
        _ => "Fly by hand",
    };

    public static List<OrderChoice> For(OrderFacts f)
    {
        var list = new List<OrderChoice>();
        void Add(OrderGroup group, FleetWindow.IssueOrderType type, string name, string does, Kit.Glyph glyph,
            bool plot = false, bool pickBody = false, OrderTool tool = OrderTool.None, string? note = null, string? refusal = null, string? tutorial = null)
            => list.Add(new OrderChoice(group, name, does, glyph, type, plot)
            {
                PickBody = pickBody, Tool = tool, Note = note, Refusal = refusal ?? f.Refusal,
                TutorialId = tutorial ?? (plot ? null : $"fleet-order:{type}-Ship"),
            });

        if (f.Goals)
        {
            Add(OrderGroup.Movement, FleetWindow.IssueOrderType.MoveTo, "Move to", "Fly to a body, now or at the best window.", Kit.Glyph.ChevronRight);
            Add(OrderGroup.Movement, FleetWindow.IssueOrderType.RefuelAt, "Refuel at", "Go to a colony and fill the tanks.", Kit.Glyph.Bolt);
            Add(OrderGroup.Movement, FleetWindow.IssueOrderType.Jump, "Jump", "Go to a jump point and jump.", Kit.Glyph.Galaxy, note: f.JumpNote, refusal: f.JumpRefusal);
            Add(OrderGroup.Movement, FleetWindow.IssueOrderType.Wait, "Wait", "Hold until a date, for a time or for stock.", Kit.Glyph.Clock);
            if (f.GeoSurvey)
                Add(OrderGroup.Survey, FleetWindow.IssueOrderType.GeoSurvey, "Geo survey", "Go to a body and look for minerals.", Kit.Glyph.Scan);
            if (f.GravSurvey)
                Add(OrderGroup.Survey, FleetWindow.IssueOrderType.GravSurvey, "Grav survey", "Go to an anomaly and look for jump points.", Kit.Glyph.Scan);
            if (f.Mine)
                Add(OrderGroup.Survey, FleetWindow.IssueOrderType.MineAsteroids, "Mine asteroids", "Mine surveyed asteroids and bring the ore in.", Kit.Glyph.Pick);
            Add(OrderGroup.Cargo, FleetWindow.IssueOrderType.MoveGoods, "Move goods", "Take goods you choose from colony to colony.", Kit.Glyph.Box);
            Add(OrderGroup.Cargo, FleetWindow.IssueOrderType.Trade, "Trade", f.Fleet ? "Buy and sell around a body." : "Buy at one colony, sell at another.", Kit.Glyph.Coins);
            Add(OrderGroup.Cargo, FleetWindow.IssueOrderType.Haul, "Haul", "Carry a load our colonies have posted.", Kit.Glyph.Layers);
            Add(OrderGroup.Cargo, FleetWindow.IssueOrderType.Passengers, "Passengers", "Carry colonists who are waiting to move.", Kit.Glyph.Person);
            if (f.Bootstrap)
                Add(OrderGroup.Cargo, FleetWindow.IssueOrderType.Bootstrap, f.Fleet ? "Bootstrap" : "Bootstrap colony", "Carry crates to a colony and mount them.", Kit.Glyph.Factory);
            if (f.Fleet)
                return list;
        }

        // Plotted: with nobody in the chair these are the ship's orders, under the headings they belong to. With a captain they
        // are the ones to give when the captain's own plan is not wanted, all under one heading.
        OrderGroup Under(OrderGroup group) => f.Goals ? OrderGroup.ByHand : group;
        Add(Under(OrderGroup.Movement), FleetWindow.IssueOrderType.MoveTo, f.Goals ? "Plotted trip" : "Go to", "Fly to a body once, as plotted.", Kit.Glyph.ChevronRight, plot: true);
        if (!f.Goals)
        {
            Add(OrderGroup.Movement, FleetWindow.IssueOrderType.Jump, "Jump", "Go to a jump point and jump.", Kit.Glyph.Galaxy, plot: true, note: f.JumpNote, refusal: f.JumpRefusal);
            Add(OrderGroup.Movement, FleetWindow.IssueOrderType.Wait, "Wait", "Hold until a date, for a time or for stock.", Kit.Glyph.Clock, plot: true);
        }
        if (f.Fuel)
            Add(Under(OrderGroup.Movement), FleetWindow.IssueOrderType.RefuelAt, "Refuel here", "Fill the tanks at a colony in cargo range.", Kit.Glyph.Bolt, plot: true);
        if (f.CanTow || f.Towing)
            Add(OrderGroup.Movement, FleetWindow.IssueOrderType.PlotTow, f.Towing ? "Release tow" : "Tow",
                f.Towing ? "Let go of what it has in tow." : "Take a ship, station or wreck in tow.", Kit.Glyph.Step, plot: true);

        if (!f.Goals && f.GeoSurvey)
            Add(OrderGroup.Survey, FleetWindow.IssueOrderType.GeoSurvey, "Geo survey", "Plot the trip to a body and its survey.", Kit.Glyph.Scan, plot: true, pickBody: true, tutorial: "fleet-plot:GeoSurvey");
        if (f.GeoSite != null)
            Add(Under(OrderGroup.Survey), FleetWindow.IssueOrderType.GeoSurvey, "Geo survey " + f.GeoSite, "Survey the body it orbits now.", Kit.Glyph.Scan, plot: true);
        if (f.GravSite != null)
            Add(Under(OrderGroup.Survey), FleetWindow.IssueOrderType.GravSurvey, "Grav survey " + f.GravSite, "Survey the anomaly it is at now.", Kit.Glyph.Scan, plot: true);

        Add(Under(OrderGroup.Cargo), FleetWindow.IssueOrderType.MoveGoods, f.Goals ? "Plotted cargo run" : "Move goods", "Take goods from colony to colony once, as plotted.", Kit.Glyph.Box, plot: true);
        Add(Under(OrderGroup.Cargo), FleetWindow.IssueOrderType.LoadGoods, "Load here", "Load from a colony in cargo range.", Kit.Glyph.Up, plot: true);
        Add(Under(OrderGroup.Cargo), FleetWindow.IssueOrderType.UnloadGoods, "Unload here", "Unload onto a colony in cargo range.", Kit.Glyph.Down, plot: true);

        if (f.Warp)
            Add(OrderGroup.ByHand, FleetWindow.IssueOrderType.PlotWarpTo, "Warp to a body", "Warp there and circularise.", Kit.Glyph.Play, plot: true);
        if (f.Thrust)
        {
            Add(OrderGroup.ByHand, FleetWindow.IssueOrderType.PlotCircularise, "Circularise", "Round off the orbit at this height.", Kit.Glyph.Globe, plot: true);
            Add(OrderGroup.ByHand, FleetWindow.IssueOrderType.PlotChangeAltitude, "Change altitude", "Go to a round orbit at another height.", Kit.Glyph.Top, plot: true);
            Add(OrderGroup.ByHand, FleetWindow.IssueOrderType.PlotMatchOrbit, "Match orbit", "Meet another body on its orbit.", Kit.Glyph.Globe, plot: true);
        }
        if (f.Warp)
            Add(OrderGroup.ByHand, FleetWindow.IssueOrderType.PlotWarpTo, "Warp to an orbit", "Pick the new orbit on the map.", Kit.Glyph.Expand, plot: true, tool: OrderTool.WarpPicker);
        if (f.Thrust)
        {
            Add(OrderGroup.ByHand, FleetWindow.IssueOrderType.PlotCircularise, "Burn planner", "Plan burns beside the map.", Kit.Glyph.Timeline, plot: true, tool: OrderTool.BurnPlanner);
            Add(OrderGroup.ByHand, FleetWindow.IssueOrderType.PlotCircularise, "Burn now", "Prograde and radial burn from this orbit.", Kit.Glyph.Rocket, plot: true, tool: OrderTool.BurnNow);
        }
        return list;
    }

    /// <summary>The orders whose name or description has every word of <paramref name="search"/>, name matches first.</summary>
    public static List<OrderChoice> Search(IEnumerable<OrderChoice> choices, string search)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        static bool Has(string text, string word) => text.Contains(word, StringComparison.CurrentCultureIgnoreCase);
        return choices.Where(c => words.All(w => Has(c.Name, w) || Has(c.Does, w)))
            .OrderBy(c => words.All(w => Has(c.Name, w)) ? 0 : 1)
            .ToList();
    }

    /// <summary>A goal's name as the player reads it: the engine's "MoveTo" is "Move to".</summary>
    public static string GoalTitle(string name)
    {
        var text = new System.Text.StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            bool starts = i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1]);
            text.Append(starts ? " " + char.ToLowerInvariant(name[i]) : name[i].ToString());
        }
        return text.ToString();
    }

    /// <summary>The list's entry for the open editor; null when the unit no longer offers it.</summary>
    public static OrderChoice? Find(IEnumerable<OrderChoice> choices, FleetWindow.IssueOrderType type, bool plot, bool pickBody)
        => choices.FirstOrDefault(c => c.Tool == OrderTool.None && c.Type == type && c.Plot == plot
            && (type != FleetWindow.IssueOrderType.GeoSurvey || c.PickBody == (plot && pickBody)));
}
