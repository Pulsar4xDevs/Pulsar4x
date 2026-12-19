using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Decision and formatting logic for wrecks, lifeboats and crates on the entity card, and for a ship's salvage job and the
/// foreign parts it holds (docs/plans/wrecks-salvage-spec.md). No ImGui.
/// </summary>
public static class SalvageUi
{
    /// <summary>True for an entity the card shows salvage lines and orders for: a wreck, lifeboats or a crate.</summary>
    public static bool IsSalvage(EntitySnapshot entity)
        => entity.HasView<WreckView>() || entity.HasView<LifeboatView>() || entity.HasView<CrateView>();

    /// <summary>The player's ships in the system that could act on <paramref name="targetId"/>, by name.</summary>
    public static IReadOnlyList<EntitySnapshot> OwnShips(IClientSystem? system, int targetId)
    {
        if (system == null)
            return Array.Empty<EntitySnapshot>();
        return system.Entities
            .Where(e => e.Id != targetId && e.Relation == OwnerRelation.Owned && e.Kind == BodyKind.Ship)
            .OrderBy(e => e.GetView<NameView>()?.Name ?? "", StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>"Wreck of the Gunship 'Ajax' (Raptor), died 2050-01-02".</summary>
    public static string WreckTitle(WreckView wreck)
        => (wreck.Organic ? "Body of " : "Wreck of ") + wreck.FormerShipName
           + (wreck.DesignName.Length > 0 ? $" ({wreck.DesignName})" : "") + $", died {wreck.DiedAt:yyyy-MM-dd}";

    /// <summary>"4 intact parts, 3 broken · hull 72 % · cargo 1.2 t".</summary>
    public static string WreckContents(WreckView wreck)
    {
        string text = $"{wreck.IntactParts} intact parts, {wreck.BrokenParts} broken  ·  hull {wreck.HullIntegrity * 100:0} %";
        if (wreck.CargoKg > 0)
            text += $"  ·  cargo {Stringify.Mass(wreck.CargoKg)}";
        return text;
    }

    /// <summary>"Crew aboard 12 · warm" (cold, cool, warm, hot from <see cref="WreckView.Heat"/>).</summary>
    public static string WreckState(WreckView wreck)
    {
        string heat = wreck.Heat >= 0.5 ? "hot" : wreck.Heat >= 0.2 ? "warm" : wreck.Heat > 0.02 ? "cool" : "cold";
        return (wreck.CrewAboard > 0 ? $"Crew aboard {wreck.CrewAboard}  ·  " : "No one aboard  ·  ") + heat;
    }

    /// <summary>Why the hull cannot be claimed, or null when it can be tried (the order checks the prize crew and range).</summary>
    public static string? ClaimNote(WreckView wreck)
    {
        if (wreck.Organic)
            return "A creature's body cannot be claimed.";
        if (!wreck.HullClaimable)
            return $"The hull is too broken to claim (under {WreckView.ClaimHullIntegrity * 100:0} %).";
        return null;
    }

    public static string LifeboatText(LifeboatView boat)
        => $"Lifeboats from {boat.ShipName}: {boat.Crew} crew, launched {boat.LaunchedAt:yyyy-MM-dd}";

    public static string CrateText(CrateView crate)
        => $"Cargo crate: {Stringify.Mass(crate.CargoKg)}, gone {crate.ExpiresAt:yyyy-MM-dd}";

    /// <summary>"Salvaging Wreck of Ajax" or "Salvaging Wreck of Ajax: The hold is full."</summary>
    public static string JobText(SalvageJobView job)
        => "Salvaging " + (job.WreckName.Length > 0 ? job.WreckName : "a wreck")
           + (string.IsNullOrEmpty(job.WaitReason) ? "" : ": " + job.WaitReason);
}
