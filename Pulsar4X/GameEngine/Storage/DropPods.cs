using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;

namespace Pulsar4X.Storage;

/// <summary>
/// Prefab drop pods 1219: prefab facilities (<see cref="DropPodAtb"/>) are packed as drop pods. Any ship (or other store) in orbit can
/// kick them out of its cargo bay one way down onto a colony on the body below, with no Spaceport on the colony and no drop shuttles
/// on the ship:
/// <list type="bullet">
/// <item>A world with an atmosphere (Earth, Mars): the pods aerobrake and come down on parachutes, when the deorbit burn
/// (<see cref="SurfaceLaunch.Leg.DeorbitDv_mps"/>) is at most <see cref="MaxDeorbitDv_mps"/>, as drop shuttles.</item>
/// <item>An airless world (Luna, Ceres, asteroids): the pods retro-land on their own rockets when the whole way down
/// (<see cref="SurfaceLaunch.Leg.Dv_mps"/>, the climb from the surface plus the Hohmann) is at most <see cref="MaxRetroLandingDv_mps"/>,
/// the low-gravity cap a ship's shuttles can lift off (<see cref="SurfaceLaunch.SpaceportNeededAboveDv_mps"/>).</item>
/// </list>
/// The ship pushes them out at its own transfer rate (<see cref="EjectionRate"/>). Nothing changes going up: a drop pod is lifted off
/// a world like any other cargo, so off Earth or Mars only by a Spaceport. Drop pods use the better of the two ways down, the
/// ordinary one and this one. A drop pod that lands on a colony with no room in its warehouse for it (a bare colony has none) sets
/// itself up there: it is installed where it lands.
/// </summary>
public static class DropPods
{
    /// <summary>The longest deorbit burn (m/s) drop pods aerobrake from: as drop shuttles.</summary>
    public const double MaxDeorbitDv_mps = 1500;

    /// <summary>The most (m/s) drop pods retro-land on an airless world, orbit to ground: the low-gravity cap.</summary>
    public const double MaxRetroLandingDv_mps = SurfaceLaunch.SpaceportNeededAboveDv_mps;

    /// <summary>Most one drop pod carries when the template does not say (kg).</summary>
    public const double DefaultKgPerPod = 750;

    /// <summary>Most pods one unit is packed into when the template does not say.</summary>
    public const int DefaultMaxPods = 12;

    /// <summary>The design behind a cargo item: a component instance's design, a design itself, or null.</summary>
    public static ComponentDesign? DesignOf(ICargoable? item) => item switch
    {
        ComponentInstance instance => instance.Design,
        ComponentDesign design => design,
        _ => null,
    };

    /// <summary>True when <paramref name="item"/> is a prefab facility packed as drop pods.</summary>
    public static bool IsDropPod(ICargoable? item) => DesignOf(item)?.HasAttribute<DropPodAtb>() == true;

    /// <summary>True when the design is a prefab facility packed as drop pods.</summary>
    public static bool IsDropPod(ComponentDesign? design) => design?.HasAttribute<DropPodAtb>() == true;

    /// <summary>Pods one unit of <paramref name="item"/> is packed into (by its mass); 0 when it is not a drop pod.</summary>
    public static int PodsPerUnit(ICargoable? item)
        => DesignOf(item) is { } design ? PodsPerUnit(design) : 0;

    /// <summary>Pods one unit of <paramref name="design"/> is packed into (by its mass); 0 when it is not a drop pod.</summary>
    public static int PodsPerUnit(ComponentDesign? design)
        => design != null && design.TryGetAttribute<DropPodAtb>(out var atb) ? atb.PodsFor(design.MassPerUnit) : 0;

    /// <summary>
    /// True when drop pods can come down across <paramref name="leg"/> onto its surface colony: aerobraking within
    /// <see cref="MaxDeorbitDv_mps"/> on a world with air, retro-landing within <see cref="MaxRetroLandingDv_mps"/> on an airless one.
    /// </summary>
    public static bool Allows(SurfaceLaunch.Leg leg)
    {
        if (leg.Surface == null || leg.Body == null)
            return false;
        if (leg.Atmosphere)
            return !double.IsNaN(leg.DeorbitDv_mps) && leg.DeorbitDv_mps <= MaxDeorbitDv_mps;
        return !double.IsNaN(leg.Dv_mps) && leg.Dv_mps <= MaxRetroLandingDv_mps;
    }

    /// <summary>True when the leg from <paramref name="from"/> to <paramref name="to"/> goes down onto a colony on the ground.</summary>
    static bool GoesDown(Entity from, Entity to, SurfaceLaunch.Leg leg)
        => leg.Surface != null && leg.Surface == to && leg.Surface != from && !double.IsInfinity(leg.Dv_mps);

    /// <summary>True when <paramref name="from"/> (in orbit) can drop drop pods onto <paramref name="to"/> (a colony on the body below) now.</summary>
    public static bool CanDrop(Entity from, Entity to)
    {
        if (!from.HasDataBlob<CargoStorageDB>())
            return false;
        var leg = SurfaceLaunch.LegOf(from, to);
        return GoesDown(from, to, leg) && Allows(leg);
    }

    /// <summary>
    /// The rate (kg/s, before crew) a store in orbit pushes drop pods out of its hold: all its working bays together, whatever their
    /// range (the pods fly themselves; the shuttles only take them out of the hold), drop-shuttle bays included. A store with no
    /// working bay has <see cref="CargoStorageDB.DefaultTransferRate"/>.
    /// </summary>
    public static double EjectionRate(CargoStorageDB store)
    {
        double rate = store.TransferRate;
        if (store.DropBays != null)
            foreach (var (r, _) in store.DropBays)
                rate += r;
        return Math.Max(rate, CargoStorageDB.DefaultTransferRate);
    }

    /// <summary>
    /// One end's own rate (kg/s, before crew) for drop pods going from <paramref name="from"/> to <paramref name="to"/> across
    /// <paramref name="leg"/> by drop pod: the ejection rate of the end in orbit when the leg goes down and <see cref="Allows"/> it; 0
    /// otherwise (the colony's end, going up, between ships). Compare with <see cref="SurfaceLaunch.EndRate"/>: drop pods take the better.
    /// </summary>
    public static double EndRate(Entity end, CargoStorageDB store, Entity from, Entity to, SurfaceLaunch.Leg leg)
        => end == from && GoesDown(from, to, leg) && Allows(leg) ? EjectionRate(store) : 0;

    /// <summary>The rate (kg/s, before crew) drop pods go from <paramref name="from"/> to <paramref name="to"/>: the better of the ordinary way and the drop.</summary>
    public static double Rate(Entity from, Entity to)
    {
        double ordinary = SurfaceLaunch.Rate(from, to);
        if (!from.TryGetDataBlob<CargoStorageDB>(out var store))
            return ordinary;
        var leg = SurfaceLaunch.LegOf(from, to);
        return Math.Max(ordinary, EndRate(from, store, from, to, leg));
    }

    /// <summary>
    /// Why drop pods cannot be dropped from <paramref name="from"/> onto <paramref name="to"/> now, or null when they can or the pair is
    /// not orbit to ground. Names as <paramref name="factionId"/> knows them.
    /// </summary>
    public static string? WhyNot(Entity from, Entity to, int factionId)
    {
        var leg = SurfaceLaunch.LegOf(from, to);
        if (!GoesDown(from, to, leg) || Allows(leg))
            return null;
        string colony = to.GetName(factionId);
        if (leg.Atmosphere)
            return string.Format(CultureInfo.InvariantCulture,
                "Drop pods need a lower orbit over {0}: the deorbit burn is {1:0} m/s, drop pods aerobrake from up to {2:0} m/s.",
                colony, leg.DeorbitDv_mps, MaxDeorbitDv_mps);
        if (SurfaceLaunch.LaunchDv_mps(leg.Body!) > MaxRetroLandingDv_mps)
            return string.Format(CultureInfo.InvariantCulture,
                "Drop pods cannot land on {0}: there is no air to brake in and the way down takes {1:0} m/s, more than their retro-rockets' {2:0} m/s. Build a Spaceport on {0}.",
                colony, leg.Dv_mps, MaxRetroLandingDv_mps);
        return string.Format(CultureInfo.InvariantCulture,
            "Drop pods need a lower orbit over {0}: the way down takes {1:0} m/s, their retro-rockets manage {2:0} m/s.",
            colony, leg.Dv_mps, MaxRetroLandingDv_mps);
    }

    /// <summary>
    /// The cargo-transfer command's answer when the ordinary way from <paramref name="from"/> to <paramref name="to"/> is blocked
    /// (<paramref name="blocked"/>, from <see cref="SurfaceLaunch.BlockedReason"/>): null when every item is a drop pod and they can
    /// be dropped; else why not. Mixed cargo is refused, naming what cannot land, so nothing waits in the hold for ever.
    /// </summary>
    public static string? TransferRejection(Entity from, Entity to, IReadOnlyCollection<ICargoable> items, string blocked, int factionId)
    {
        var leg = SurfaceLaunch.LegOf(from, to);
        if (!GoesDown(from, to, leg) || items.Count == 0)
            return blocked;
        var pods = items.Where(IsDropPod).ToList();
        if (pods.Count == 0)
            return blocked;
        if (!Allows(leg))
            return WhyNot(from, to, factionId) ?? blocked;
        if (pods.Count == items.Count)
            return null;
        var others = items.Where(i => !IsDropPod(i)).Select(i => i.Name).Distinct().ToList();
        string names = others.Count <= 3 ? string.Join(", ", others) : string.Join(", ", others.Take(3)) + $" and {others.Count - 3} more";
        return $"Only drop pods (prefab facilities) can land on {to.GetName(factionId)} from here: {names} cannot. "
               + "Transfer the drop pods on their own. " + blocked;
    }

    /// <summary>
    /// True when <paramref name="item"/> landing on <paramref name="dest"/> sets itself up when the warehouse has no room for it: a
    /// drop-pod facility (a component instance) arriving at a colony.
    /// </summary>
    public static bool DeploysOn(ICargoable? item, Entity? dest)
        => item is ComponentInstance && IsDropPod(item) && dest is { IsValid: true } && dest.HasDataBlob<ColonyInfoDB>();

    /// <summary>
    /// Sets <paramref name="units"/> of a drop-pod facility up on <paramref name="colony"/> where they landed (installs them); returns
    /// how many.
    /// </summary>
    internal static long Deploy(Entity colony, ICargoable item, long units)
    {
        if (units <= 0 || item is not ComponentInstance instance)
            return 0;
        colony.AddComponent(instance);
        if (units > 1)
            colony.AddComponent(instance.Design, (int)Math.Min(int.MaxValue, units - 1));
        return units;
    }

    /// <summary>Keeps a record of drop pods that came down on <paramref name="colony"/>, for the colony view's landing animation.</summary>
    internal static void RecordLanding(Entity colony, ICargoable item, long units, bool deployed, SurfaceLaunch.Leg leg)
    {
        if (units <= 0 || !colony.IsValid)
            return;
        if (!colony.TryGetDataBlob<DropPodLandingsDB>(out var landings))
        {
            landings = new DropPodLandingsDB();
            colony.SetDataBlob(landings);
        }
        int pods = (int)Math.Min(int.MaxValue, units * Math.Max(1, PodsPerUnit(item)));
        landings.Add(colony.StarSysDateTime, DesignOf(item)?.Name ?? item.Name, units, pods, leg.Atmosphere, deployed);
    }
}

/// <summary>Prefab drop pods 1219: the last few drop-pod landings on a colony, newest last, for the colony view's animation.</summary>
public class DropPodLandingsDB : Pulsar4X.Datablobs.BaseDataBlob
{
    /// <summary>One landing: <paramref name="Units"/> of <paramref name="Name"/> in <paramref name="Pods"/> pods at <paramref name="At"/>.</summary>
    public sealed record Landing(int Seq, DateTime At, string Name, long Units, int Pods, bool Atmosphere, bool Deployed);

    /// <summary>Landings kept.</summary>
    public const int Kept = 8;

    [Newtonsoft.Json.JsonProperty]
    public List<Landing> Landings { get; private set; } = new();

    [Newtonsoft.Json.JsonProperty]
    int _nextSeq = 1;

    internal void Add(DateTime at, string name, long units, int pods, bool atmosphere, bool deployed)
    {
        // Several units of one design landing in the same pass are one salvo.
        if (Landings.Count > 0 && Landings[^1] is { } last && last.Name == name && last.Atmosphere == atmosphere && last.At == at)
        {
            Landings[^1] = last with { Units = last.Units + units, Pods = last.Pods + pods, Deployed = last.Deployed || deployed };
            return;
        }
        Landings.Add(new Landing(_nextSeq++, at, name, units, pods, atmosphere, deployed));
        while (Landings.Count > Kept)
            Landings.RemoveAt(0);
    }

    public override object Clone()
    {
        var clone = new DropPodLandingsDB { _nextSeq = _nextSeq };
        clone.Landings.AddRange(Landings);
        return clone;
    }
}
