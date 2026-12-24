using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Movement;
using Pulsar4X.People;

namespace Pulsar4X.GeoSurveys;

/// <summary>
/// What the Flag Officer tells the player on Officer Comms about a system survey, so the player can read why the fleet does
/// what it does: the first sweep and the first task groups of an order, and one note a day about unexpected contacts.
/// </summary>
static class SurveyNotes
{
    /// <summary>What a planning pass decided.</summary>
    internal sealed record Situation(List<Entity> Surveying, List<(Entity Warship, Entity Ward)> Escorts, List<Entity> Sweeping, List<Entity> Picket,
        List<Entity> Recalled, List<Entity> Unexpected, List<(Entity Ship, Goal Share)> Handed, Entity? Rally, bool Hold,
        OfficerDoctrine Doctrine, ExpectedThreat Threat);

    public static void Report(Entity fleet, Goal order, Situation now, DateTime at)
    {
        if (now.Handed.Find(h => h.Share.Type == GoalType.Scout).Share is { } sweep)
            Sweep(fleet, order, now, sweep, at);
        if (now.Handed.Exists(h => h.Share.Type is GoalType.ServeyBodies or GoalType.ScanAnomalies))
            TaskGroups(fleet, order, now, at);
        if (now.Unexpected.Count > 0)
            Contact(fleet, order, now, at);
    }

    /// <summary>"Sending Sentinel ahead to sweep Outer and Middle before committing the survey ships."</summary>
    static void Sweep(Entity fleet, Goal order, Situation now, Goal sweep, DateTime at)
    {
        var bodies = new List<Entity>();
        foreach (int id in (sweep.SweepRoute ?? new List<int>()).Prepend(sweep.TargetEntityID))
        {
            if (fleet.Manager!.TryGetEntityById(id, out var body))
                bodies.Add(body);
        }
        Post(fleet, order, "sweep", "Sweeping ahead",
            $"Sending {Names(fleet, now.Sweeping)} ahead to sweep {Names(fleet, bodies)} before committing the survey ships." + Why(now), bodies[0], at);
    }

    /// <summary>"Detaching Sentinel to escort Vigilant; Resolute surveying independently; Guardian holding the Gate."</summary>
    static void TaskGroups(Entity fleet, Goal order, Situation now, DateTime at)
    {
        var parts = new List<string>();
        foreach (var ward in now.Surveying)
        {
            var screen = now.Escorts.FindAll(e => e.Ward == ward).ConvertAll(e => e.Warship);
            if (screen.Count > 0)
                parts.Add($"detaching {Names(fleet, screen)} to escort {Name(fleet, ward)}");
        }
        var alone = now.Surveying.FindAll(ship => !now.Escorts.Exists(e => e.Ward == ship));
        if (alone.Count > 0)
            parts.Add($"{Names(fleet, alone)} surveying independently");
        if (now.Picket.Count > 0)
            parts.Add($"{Names(fleet, now.Picket)} holding {Name(fleet, now.Rally!)}");

        string body = Sentence(string.Join("; ", parts));
        if (now.Doctrine.Cautious)
            body += " Nobody goes out without a full escort.";
        else if (now.Doctrine.Bold)
            body += " We are spreading out to get this done quickly.";
        if (now.Doctrine.Silent)
            body += " Passive sensors only.";
        else if (now.Doctrine.Active)
            body += " Active sensors on.";
        Post(fleet, order, "groups", "Survey under way", body + Why(now), null, at);
    }

    static string Why(Situation now) => now.Threat.Reason.Length > 0 ? $" {now.Threat.Reason}, so I am keeping a closer screen." : "";

    /// <summary>The first unexpected contact of a day, and what the officer does about it.</summary>
    static void Contact(Entity fleet, Goal order, Situation now, DateTime at)
    {
        var contact = now.Unexpected[^1];
        var parts = new List<string>();
        if (now.Recalled.Count > 0)
        {
            var screen = now.Escorts.FindAll(e => now.Recalled.Contains(e.Ward)).ConvertAll(e => e.Warship);
            parts.Add($"pulling {Names(fleet, now.Recalled)} back to {Name(fleet, now.Rally!)}" + (screen.Count > 0 ? $", screening with {Names(fleet, screen)}" : ""));
        }
        var moved = now.Handed.FindAll(h => h.Share.Type is GoalType.ServeyBodies or GoalType.ScanAnomalies).ConvertAll(h => h.Ship);
        if (now.Hold)
            parts.Add("nobody starts on a new body while it is there. Give the order again and we go on");
        else if (now.Doctrine.Bold)
            parts.Add("we are pressing on");
        else if (moved.Count > 0)
            parts.Add($"sending {Names(fleet, moved)} where it is clear");
        else if (parts.Count == 0)
            parts.Add("keeping the surveyors clear of it and carrying on");
        Post(fleet, order, "contact:" + at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "Unexpected contact",
            Sentence($"unexpected contact{Bearing(fleet, contact)}: {string.Join("; ", parts)}"), contact, at);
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

    static void Post(Entity fleet, Goal order, string topic, string title, string body, Entity? focus, DateTime at)
        => fleet.Manager!.Game.CaptainReports.Add(fleet, title, body, focus ?? CommandGate.FlagshipOf(fleet), at, $"survey-order:{order.Id}:{topic}");

    static string Name(Entity fleet, Entity thing) => thing.GetName(fleet.FactionOwnerID);

    static string Names(Entity fleet, List<Entity> ships)
        => ships.Count == 1 ? Name(fleet, ships[0])
            : string.Join(", ", ships.Take(ships.Count - 1).Select(ship => Name(fleet, ship))) + " and " + Name(fleet, ships[^1]);

    static string Sentence(string text) => char.ToUpperInvariant(text[0]) + text[1..] + ".";
}
