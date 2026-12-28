using System;
using System.Collections.Generic;
using System.ComponentModel;
using Newtonsoft.Json;

namespace GameEngine.Engine.Orders;

public enum MemoryKind
{
    // Units and fleets
    Unreachable,
    Failed,
    Dry,
    RouteClosed,
    GoodRoute,
    Danger,

    // Factions
    Raided,
    ShipLost,
    Shortage,
    BuildStarved,

    // Combat intel (CombatIntel). Appended so saved values stay put. OtherId is the enemy faction, Text the system or the weapon.
    HostileSeen,
    WeaponSeen,
    Fought,
    EnemyBeaten,
}

/// <summary>One remembered thing. Keyed by kind, subject, other and text.</summary>
public class MemoryEntry
{
    public MemoryKind Kind;

    /// <summary>Body, depot, colony, or the source of a route.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    [DefaultValue(-1)]
    public int SubjectId = -1;

    /// <summary>Destination of a route, or the attacker's faction.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    [DefaultValue(-1)]
    public int OtherId = -1;

    /// <summary>Cargo id, or a system id when there is no body to name.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    [DefaultValue("")]
    public string Text = "";

    /// <summary>0 to 1, as it was at <see cref="At"/>. Read it with <see cref="MemoryBook.StrengthOf"/>.</summary>
    public float Strength;

    public DateTime At;

    /// <summary>For the text: "failed 3 times".</summary>
    public int Times;
}

/// <summary>
/// What a unit or a faction brain learned lately (docs/design/goals-memory-and-convenience.md). A short list with a
/// linear search. Strength halves every half-life and is worked out when read, so nothing ticks. Pruned on write only.
/// </summary>
public class MemoryBook
{
    /// <summary>At or above this strength a target is left out when a unit or planner chooses one.</summary>
    public const double BlockStrength = 0.5;

    /// <summary>Entries weaker than this are dropped on the next write.</summary>
    public const double ForgetStrength = 0.05;

    public List<MemoryEntry> Entries = new();

    public static double HalfLifeDays(MemoryKind kind) => kind switch
    {
        MemoryKind.Failed => 5,
        MemoryKind.Dry or MemoryKind.RouteClosed => 20,
        MemoryKind.Unreachable => 30,
        MemoryKind.GoodRoute or MemoryKind.Danger => 60,
        MemoryKind.ShipLost or MemoryKind.WeaponSeen or MemoryKind.Fought or MemoryKind.EnemyBeaten => 365,
        _ => 180,
    };

    static double Gain(MemoryKind kind) => kind switch
    {
        MemoryKind.GoodRoute => 0.3,
        MemoryKind.Shortage => 0.4,
        MemoryKind.Unreachable or MemoryKind.Failed or MemoryKind.Dry or MemoryKind.RouteClosed => 0.7,
        _ => 0.5,
    };

    public static double StrengthOf(MemoryEntry entry, DateTime now)
    {
        double days = Math.Max(0, (now - entry.At).TotalDays);
        return entry.Strength * Math.Pow(0.5, days / HalfLifeDays(entry.Kind));
    }

    /// <summary>The day a blocking entry stops blocking.</summary>
    public static DateTime BlocksUntil(MemoryEntry entry)
        => entry.Strength <= BlockStrength
            ? entry.At
            : entry.At.AddDays(HalfLifeDays(entry.Kind) * Math.Log2(entry.Strength / BlockStrength));

    public MemoryEntry? Find(MemoryKind kind, int subjectId, int otherId = -1, string text = "")
    {
        foreach (var entry in Entries)
        {
            if (entry.Kind == kind && entry.SubjectId == subjectId && entry.OtherId == otherId && entry.Text == text)
                return entry;
        }
        return null;
    }

    /// <summary>Strength now, 0 when nothing is remembered.</summary>
    public double Strength(MemoryKind kind, DateTime now, int subjectId, int otherId = -1, string text = "")
        => Find(kind, subjectId, otherId, text) is { } entry ? StrengthOf(entry, now) : 0;

    /// <summary>
    /// The strongest entry of a kind for a subject, whatever its other end or text. Null when there is none.
    /// </summary>
    public MemoryEntry? Strongest(MemoryKind kind, DateTime now, int? subjectId = null, string? text = null)
    {
        MemoryEntry? best = null;
        double bestStrength = 0;
        foreach (var entry in Entries)
        {
            if (entry.Kind != kind || (subjectId != null && entry.SubjectId != subjectId) || (text != null && entry.Text != text))
                continue;
            double strength = StrengthOf(entry, now);
            if (best != null && (strength < bestStrength || (strength == bestStrength && CompareKeys(entry, best) >= 0)))
                continue;
            best = entry;
            bestStrength = strength;
        }
        return best;
    }

    public MemoryEntry Remember(MemoryKind kind, DateTime now, int maxEntries, int subjectId, int otherId = -1, string text = "")
    {
        var entry = Find(kind, subjectId, otherId, text);
        if (entry == null)
        {
            entry = new MemoryEntry { Kind = kind, SubjectId = subjectId, OtherId = otherId, Text = text, At = now };
            Entries.Add(entry);
        }

        double strength = StrengthOf(entry, now);
        entry.Strength = (float)(strength + Gain(kind) * (1 - strength));
        entry.At = now;
        entry.Times++;
        Prune(now, maxEntries);
        return entry;
    }

    public void Forget(MemoryKind kind, int subjectId, int otherId = -1, string text = "")
        => Entries.RemoveAll(entry => entry.Kind == kind && entry.SubjectId == subjectId && entry.OtherId == otherId && entry.Text == text);

    public void ForgetAll(MemoryKind kind)
        => Entries.RemoveAll(entry => entry.Kind == kind);

    void Prune(DateTime now, int maxEntries)
    {
        Entries.RemoveAll(entry => StrengthOf(entry, now) < ForgetStrength);
        while (Entries.Count > maxEntries)
        {
            var weakest = Entries[0];
            foreach (var entry in Entries)
            {
                if (LosesTo(entry, weakest, now))
                    weakest = entry;
            }
            Entries.Remove(weakest);
        }
    }

    /// <summary>Weaker goes first, then older, then the lower key, so a replay prunes the same entry.</summary>
    static bool LosesTo(MemoryEntry a, MemoryEntry b, DateTime now)
    {
        int order = StrengthOf(a, now).CompareTo(StrengthOf(b, now));
        if (order == 0)
            order = a.At.CompareTo(b.At);
        if (order == 0)
            order = CompareKeys(a, b);
        return order < 0;
    }

    static int CompareKeys(MemoryEntry a, MemoryEntry b)
    {
        int order = a.Kind.CompareTo(b.Kind);
        if (order == 0)
            order = a.SubjectId.CompareTo(b.SubjectId);
        if (order == 0)
            order = a.OtherId.CompareTo(b.OtherId);
        return order != 0 ? order : string.CompareOrdinal(a.Text, b.Text);
    }

    public MemoryBook Clone()
    {
        var copy = new MemoryBook();
        foreach (var entry in Entries)
        {
            copy.Entries.Add(new MemoryEntry
            {
                Kind = entry.Kind,
                SubjectId = entry.SubjectId,
                OtherId = entry.OtherId,
                Text = entry.Text,
                Strength = entry.Strength,
                At = entry.At,
                Times = entry.Times,
            });
        }
        return copy;
    }
}
