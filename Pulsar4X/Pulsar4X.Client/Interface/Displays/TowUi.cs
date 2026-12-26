using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>The words and picks of towing (docs/design/towing.md), shared by the entity card and Fleets &amp; Orders.</summary>
public static class TowUi
{
    public const string ReleaseTip = "The towed hull stays on the orbit the tug is on.";

    /// <summary>True for either end of a tow.</summary>
    public static bool InTow(TowView? tow) => tow?.TowingEntityId != null || tow?.TowedByEntityId != null;

    /// <summary>"Towing Hulk, 25 t", "In tow behind Tug", "Rig free: holds 5,000 t"; null for a hull with no part in towing.</summary>
    public static string? Status(TowView? tow)
        => tow switch
        {
            { TowingEntityId: not null } => $"Towing {tow.TowingName}, {Stringify.Mass(tow.TowedMassKg)}",
            { TowedByEntityId: not null } => "In tow behind " + tow.TowedByName,
            { RatingKg: > 0 } => "Rig free: holds " + Stringify.Mass(tow.RatingKg),
            _ => null
        };

    /// <summary>One of our ships or stations, or a wreck, that is not part of a tow already.</summary>
    public static bool IsTowable(EntitySnapshot entity)
        => (entity.HasView<WreckView>() || (entity.Relation == OwnerRelation.Owned && entity.Kind == BodyKind.Ship))
           && !InTow(entity.GetView<TowView>());

    /// <summary>Our ships in the system with a free rig that could take <paramref name="hull"/> in tow, by name.</summary>
    public static IReadOnlyList<EntitySnapshot> Tugs(IClientSystem? system, EntitySnapshot hull)
        => IsTowable(hull)
            ? SalvageUi.OwnShips(system, hull.Id).Where(s => s.GetView<TowView>() is { RatingKg: > 0 } tow && !InTow(tow)).ToList()
            : Array.Empty<EntitySnapshot>();
}
