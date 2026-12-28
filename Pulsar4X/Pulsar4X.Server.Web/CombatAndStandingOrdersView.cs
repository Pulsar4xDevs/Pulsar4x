using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Server.Web;

/// <summary>One quick order the browser's fleet panel offers. <paramref name="Target"/>: what the player picks with it, one of
/// <c>none</c>, <c>optional-body</c>, <c>body</c>, <c>colony</c> or <c>ship</c>.</summary>
public sealed record QuickOrderTemplate(string Id, string Name, string Description, string Target);

/// <summary>Ask for a quick order for a fleet. <paramref name="TargetId"/>: the body, colony or ship picked, -1 for none.
/// <paramref name="Existing"/>: the fleet's standing orders as the browser sees them, which a quick order adds to.</summary>
public sealed record QuickOrderRequest(string Template, int FleetId, int TargetId = -1, IReadOnlyList<StandingOrder>? Existing = null);

/// <summary>The game commands a quick order is, in the order to send them, and one line for the fleet's status;
/// or only <paramref name="Refusal"/>, which says why there are none.</summary>
public sealed record QuickOrderPlan(string Template, string Status, IReadOnlyList<GameCommand> Commands, string Refusal);

/// <summary>
/// The browser's quick fleet orders (combat-tactical.js): which there are, and what game commands each one is. It reads no game
/// state, so it can be asked over plain HTTP without a token: the commands it gives back go over the player's own socket, where
/// the game checks them as it checks every command (the fleet is ours, the target is seen, the ships can do it).
/// </summary>
public static class CombatAndStandingOrdersView
{
    /// <summary>The prefix of the standing orders a quick order adds, so they can be told from the player's own and cleared.</summary>
    public const string QuickPrefix = "Quick: ";
    public const string RefuelWhenLow = QuickPrefix + "refuel when low";
    public const string ResupplyWhenLow = QuickPrefix + "resupply when low";

    public static readonly IReadOnlyList<QuickOrderTemplate> Templates = new QuickOrderTemplate[]
    {
        new("survey-system", "Survey system", "Geo-survey the bodies of this system (or those round a body), and go home to refuel when fuel is under 25%.", "optional-body"),
        new("patrol-orbit", "Patrol orbit", "Go into orbit of a body and hold there.", "body"),
        new("escort-fleet", "Escort fleet", "Fly to where another fleet's flagship is.", "ship"),
        new("refuel-at-colony", "Refuel at colony", "Fly to a colony and fill up, and from now on go to refuel when fuel is under 25%.", "colony"),
        new("guard-colony", "Guard colony", "Orbit the body a colony is on, and go to refuel and resupply when fuel is under 30%.", "body"),
        new("auto-refuel", "Refuel when low", "Standing order only: when fuel is under 25%, go to the nearest colony and refuel.", "none"),
        new("clear-quick", "Clear quick orders", "Take away the standing orders that quick orders added; the player's own stay.", "none"),
    };

    /// <summary>What the quick order is for this fleet and target, or why it cannot be given.</summary>
    public static QuickOrderPlan Plan(QuickOrderRequest request)
    {
        var template = Templates.FirstOrDefault(t => t.Id == request.Template);
        if (template == null) return Refuse(request.Template, $"There is no quick order \"{request.Template}\".");
        if (request.FleetId <= 0) return Refuse(template.Id, "Choose a fleet first.");
        bool needsTarget = template.Target is "body" or "colony" or "ship";
        if (needsTarget && request.TargetId <= 0) return Refuse(template.Id, $"{template.Name} needs a {template.Target} to go to.");
        if (template.Target == "ship" && request.TargetId == request.FleetId) return Refuse(template.Id, "A fleet cannot escort itself.");

        int fleet = request.FleetId, target = request.TargetId;
        var existing = request.Existing ?? Array.Empty<StandingOrder>();
        var refuel = new StandingOrder(RefuelWhenLow, new[] { new StandingOrderCondition(StandingOrderTypes.FuelCondition, StandingOrderComparison.LessThan, 25) },
            new[] { StandingOrderTypes.MoveToNearestColony, StandingOrderTypes.Refuel });
        var resupply = new StandingOrder(ResupplyWhenLow, new[] { new StandingOrderCondition(StandingOrderTypes.FuelCondition, StandingOrderComparison.LessThan, 30) },
            new[] { StandingOrderTypes.MoveToNearestColony, StandingOrderTypes.Refuel, StandingOrderTypes.Resupply });

        return template.Id switch
        {
            "survey-system" => Give(template, "Surveying" + (target > 0 ? $" round body {target}" : " the system") + ", refuels when low.",
                new SurveySystemCommand(fleet, target > 0 ? target : -1), WithStanding(fleet, existing, refuel)),
            "patrol-orbit" => Give(template, $"Patrolling in orbit of body {target}.", new MoveToBodyCommand(fleet, target)),
            "escort-fleet" => Give(template, $"Escorting ship {target}.", new MoveToBodyCommand(fleet, target)),
            "refuel-at-colony" => Give(template, $"Refuelling at colony {target}, refuels when low from now on.",
                new RefuelAtCommand(fleet, target), WithStanding(fleet, existing, refuel)),
            "guard-colony" => Give(template, $"Guarding body {target}, refuels and resupplies when low.",
                new MoveToBodyCommand(fleet, target), WithStanding(fleet, existing, resupply)),
            "auto-refuel" => Give(template, "Refuels when fuel is under 25%.", WithStanding(fleet, existing, refuel)),
            _ => Give(template, "Quick standing orders cleared.",
                new SetStandingOrdersCommand(fleet, existing.Where(o => !o.Name.StartsWith(QuickPrefix, StringComparison.Ordinal)).ToList())),
        };
    }

    /// <summary>The fleet's standing orders with this one added, in place of one of the same name.</summary>
    private static SetStandingOrdersCommand WithStanding(int fleet, IReadOnlyList<StandingOrder> existing, StandingOrder order)
        => new(fleet, existing.Where(o => o.Name != order.Name).Append(order).ToList());

    private static QuickOrderPlan Give(QuickOrderTemplate template, string status, params GameCommand[] commands)
        => new(template.Id, status, commands, "");

    private static QuickOrderPlan Refuse(string template, string why) => new(template, "", Array.Empty<GameCommand>(), why);
}
