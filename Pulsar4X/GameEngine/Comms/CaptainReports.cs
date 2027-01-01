using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Engine;

namespace Pulsar4X.Comms;

/// <summary>
/// What the player's captains report about their orders (<see cref="CommsBriefings"/> has the texts). Ships plan on their
/// systems' threads, so a report waits here until the systems have run, then goes to the inbox in ship order. Not saved: the
/// clock posts at the end of each step and the server after each command.
/// </summary>
internal sealed class CaptainReports
{
    /// <summary>One ship reports at most once in this many days.</summary>
    public const double DaysBetween = 30;

    readonly record struct Report(Entity Ship, string Title, string Body, Entity? Focus, DateTime At, string? Key);

    readonly List<Report> _waiting = new();

    /// <summary>Only human players' ships report (<see cref="Game.IsHumanFaction"/>). A computer faction's reasons stay in the dev
    /// panel and the SpaceMaster log.</summary>
    public static bool Reports(Entity ship)
        => ship.Manager?.Game is { } game && game.IsHumanFaction(ship.FactionOwnerID);

    /// <summary>
    /// A report with a <paramref name="key"/> is posted once for that key, however lately the ship reported. A fleet reports
    /// through its Flag Officer.
    /// </summary>
    public void Add(Entity ship, string title, string body, Entity? focus, DateTime at, string? key = null)
    {
        if (!Reports(ship))
            return;
        lock (_waiting)
            _waiting.Add(new Report(ship, title, body, focus, at, key));
    }

    /// <summary>Posts what is waiting. True when the inbox changed.</summary>
    public bool Post(Game game)
    {
        List<Report> reports;
        lock (_waiting)
        {
            if (_waiting.Count == 0)
                return false;
            // One ship's reports come from one thread, so they are already in order.
            reports = _waiting.OrderBy(r => r.Ship.Id).ToList();
            _waiting.Clear();
        }

        bool posted = false;
        foreach (var report in reports)
        {
            if (!report.Ship.IsValid || !game.Factions.TryGetValue(report.Ship.FactionOwnerID, out var faction))
                continue;
            string ship = $"captain-report:{report.Ship.Id}:";
            if (report.Key != null)
            {
                if (FactionComms.Of(faction).Messages.Any(m => m.DedupeKey == report.Key))
                    continue;
            }
            else if (FactionComms.Of(faction).Messages.Any(m => m.DedupeKey?.StartsWith(ship, StringComparison.Ordinal) == true
                    && (report.At - m.PostedOn).TotalDays < DaysBetween))
                continue;
            FactionComms.PostFromCaptain(faction, CommsCategory.Event, report.Title, report.Body, report.At, report.Ship, report.Focus,
                report.Key ?? $"{ship}{report.At:yyyy-MM}");
            posted = true;
        }
        return posted;
    }
}
