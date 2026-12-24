using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Movement;
using Pulsar4X.People;

namespace Pulsar4X.GeoSurveys;

/// <summary>
/// What the Flag Officer tells the player on Officer Comms about a system survey: one line a time, so the player can read
/// why the fleet does what it does.
/// </summary>
static class SurveyNotes
{
    /// <summary>"Detaching Sentinel to escort Vigilant; Resolute surveying independently; holding the rest at the Gate." Once an order.</summary>
    public static void TaskGroups(Entity fleet, Goal order, List<Entity> surveying, List<(Entity Warship, Entity Ward)> escorts, Entity? rally,
        OfficerDoctrine doctrine, DateTime now)
    {
        var parts = new List<string>();
        foreach (var ward in surveying)
        {
            var screen = escorts.FindAll(e => e.Ward == ward).ConvertAll(e => e.Warship);
            if (screen.Count > 0)
                parts.Add($"detaching {Names(fleet, screen)} to escort {Name(fleet, ward)}");
        }
        var alone = surveying.FindAll(ship => !escorts.Exists(e => e.Ward == ship));
        if (alone.Count > 0)
            parts.Add($"{Names(fleet, alone)} surveying independently");
        if (rally != null)
            parts.Add($"holding the rest at {Name(fleet, rally)}");
        string body = Sentence(string.Join("; ", parts));
        if (doctrine.Cautious)
            body += " Nobody goes out without a full escort.";
        else if (doctrine.Bold)
            body += " We are spreading out to get this done quickly.";
        if (doctrine.Silent)
            body += " Passive sensors only.";
        else if (doctrine.Active)
            body += " Active sensors on.";
        Post(fleet, order, "groups", "Survey under way", body, null, now);
    }

    /// <summary>The first unexpected contact of a day, and what the officer does about it.</summary>
    public static void Contact(Entity fleet, Goal order, List<Entity> unexpected, List<Entity> recalled, List<(Entity Warship, Entity Ward)> escorts,
        Entity? rally, bool hold, OfficerDoctrine doctrine, DateTime now)
    {
        var contact = unexpected[^1];
        var parts = new List<string>();
        if (recalled.Count > 0)
        {
            var screen = escorts.FindAll(e => recalled.Contains(e.Ward)).ConvertAll(e => e.Warship);
            parts.Add($"pulling the unarmed surveyors back to {Name(fleet, rally!)}" + (screen.Count > 0 ? $", screening with {Names(fleet, screen)}" : ""));
        }
        if (hold)
            parts.Add("nobody starts on a new body while it is there. Give the order again and we go on");
        if (parts.Count == 0)
            parts.Add(doctrine.Bold ? "we are pressing on" : "keeping the surveyors clear of it and carrying on");
        Post(fleet, order, "contact:" + now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), "Unexpected contact",
            Sentence($"unexpected contact{Bearing(fleet, contact)}: {string.Join("; ", parts)}"), contact, now);
    }

    /// <summary>" on bearing 042" from the flagship, clockwise from the top of the map. Empty when there is no flagship.</summary>
    static string Bearing(Entity fleet, Entity contact)
    {
        if (CommandGate.FlagshipOf(fleet) is not { } lead || lead.Manager != contact.Manager
            || !lead.TryGetDataBlob<PositionDB>(out var here) || !contact.TryGetDataBlob<PositionDB>(out var there))
            return "";
        var line = there.AbsolutePosition - here.AbsolutePosition;
        int degrees = (int)Math.Round(Math.Atan2(line.X, line.Y) * 180 / Math.PI + 360) % 360;
        return $" on bearing {degrees:000}";
    }

    static void Post(Entity fleet, Goal order, string topic, string title, string body, Entity? focus, DateTime now)
        => fleet.Manager!.Game.CaptainReports.Add(fleet, title, body, focus ?? CommandGate.FlagshipOf(fleet), now, $"survey-order:{order.Id}:{topic}");

    static string Name(Entity fleet, Entity thing) => thing.GetName(fleet.FactionOwnerID);

    static string Names(Entity fleet, List<Entity> ships)
        => ships.Count == 1 ? Name(fleet, ships[0])
            : string.Join(", ", ships.Take(ships.Count - 1).Select(ship => Name(fleet, ship))) + " and " + Name(fleet, ships[^1]);

    static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..] + ".";
}
