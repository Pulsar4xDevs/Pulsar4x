using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Industry;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;

namespace Pulsar4X.Storage;

/// <summary>
/// Prefab drop pods 1219: prefab facilities (<see cref="DropPodAtb"/>) are packed as drop pods. Any ship (or other store) in orbit can
/// kick them out of its cargo bay one way down onto a colony on the body below, with no Spaceport on the colony and no special
/// shuttles on the ship:
/// <list type="bullet">
/// <item>A world with an atmosphere (Earth, Mars): the pods aerobrake and come down on parachutes, when the deorbit burn
/// (<see cref="SurfaceLaunch.Leg.DeorbitDv_mps"/>) is at most <see cref="MaxDeorbitDv_mps"/>.</item>
/// <item>An airless world (Luna, Ceres, asteroids): the pods retro-land on their own rockets when the whole way down
/// (<see cref="SurfaceLaunch.Leg.Dv_mps"/>, the climb from the surface plus the Hohmann) is at most <see cref="MaxRetroLandingDv_mps"/>,
/// the low-gravity cap a ship's shuttles can lift off (<see cref="SurfaceLaunch.SpaceportNeededAboveDv_mps"/>).</item>
/// </list>
/// The ship pushes them out at its own transfer rate (<see cref="EjectionRate"/>). Nothing changes going up: a drop pod is lifted off
/// a world like any other cargo, so off Earth or Mars only by a Spaceport. Drop pods use the better of the two ways down, the
/// ordinary one and this one.
/// <para>Construction bay seeding 1219: colonists (passengers, <see cref="SpeciesCargo"/>) ride drop pods down too, by the same rules,
/// <see cref="DefaultKgPerPod"/> of people to a pod. A self-deploying prefab (<see cref="DropPodAtb.SelfDeploys"/>: Prefab
/// Infrastructure, the Prefab Construction Office) dropped by drop pod sets itself up where it lands; every other prefab lands packed: in the colony's
/// warehouse, or on the ground beside it when the warehouse is full or missing (kept in the colony's store over its capacity), a
/// crate for a construction office on the colony to assemble (<see cref="Land"/>).</para>
/// <para>Cargo drop pods 1219: ordinary cargo packed in drop pods as it was loaded (<see cref="PackedCargo"/>) comes down the same way,
/// <see cref="DefaultKgPerPod"/> of goods to a pod, and unpacks into the colony's stores where it lands (<see cref="Unpack"/>).</para>
/// </summary>
public static class DropPods
{
    /// <summary>The longest deorbit burn (m/s) drop pods aerobrake from.</summary>
    public const double MaxDeorbitDv_mps = 1500;

    /// <summary>The most (m/s) drop pods retro-land on an airless world, orbit to ground: the low-gravity cap.</summary>
    public const double MaxRetroLandingDv_mps = SurfaceLaunch.SpaceportNeededAboveDv_mps;

    /// <summary>Most one drop pod carries when the template does not say (kg).</summary>
    public const double DefaultKgPerPod = Pulsar4X.Api.DropPodPacking.KgPerPod;

    /// <summary>Most pods one unit is packed into when the template does not say.</summary>
    public const int DefaultMaxPods = 12;

    /// <summary>The design behind a cargo item: a component instance's design, a design itself, or null.</summary>
    public static ComponentDesign? DesignOf(ICargoable? item) => item switch
    {
        ComponentInstance instance => instance.Design,
        ComponentDesign design => design,
        _ => null,
    };

    /// <summary>True when <paramref name="item"/> goes down by drop pod: a prefab facility packed as drop pods, colonists, or packed cargo.</summary>
    public static bool IsDropPod(ICargoable? item)
        => item is SpeciesCargo or PackedCargo || DesignOf(item)?.HasAttribute<DropPodAtb>() == true;

    /// <summary>True when <paramref name="item"/> is a prefab facility that sets itself up where it lands (<see cref="DropPodAtb.SelfDeploys"/>).</summary>
    public static bool SelfDeploys(ICargoable? item) => DesignOf(item) is { } design && SelfDeploys(design);

    /// <summary>True when <paramref name="design"/> sets itself up where it lands (<see cref="DropPodAtb.SelfDeploys"/>).</summary>
    public static bool SelfDeploys(ComponentDesign? design) => design != null && design.TryGetAttribute<DropPodAtb>(out var atb) && atb.SelfDeploys;

    /// <summary>
    /// Pods <paramref name="units"/> of <paramref name="item"/> go down in: colonists and packed cargo <see cref="DefaultKgPerPod"/> (of
    /// people, of goods) to a pod, a prefab <see cref="PodsPerUnit(ICargoable?)"/> each.
    /// </summary>
    public static long PodsFor(ICargoable? item, long units)
    {
        if (units <= 0 || item == null)
            return 0;
        if (item is SpeciesCargo)
            return Math.Max(1, (long)Math.Ceiling(units * (double)item.MassPerUnit / DefaultKgPerPod - 1e-9));
        if (item is PackedCargo packed)
            return Pulsar4X.Api.DropPodPacking.Pods(units * packed.UnitsPerPack, packed.Contents.MassPerUnit);
        return units * Math.Max(1, PodsPerUnit(item));
    }

    /// <summary>True when the design is a prefab facility packed as drop pods.</summary>
    public static bool IsDropPod(ComponentDesign? design) => design?.HasAttribute<DropPodAtb>() == true;

    /// <summary>
    /// Prefab audit 1219: true when <paramref name="design"/> is a genuine prefab facility: it mounts on a colony, rides in a ship's
    /// hold as a crate, and packs as drop pods (<see cref="DropPodAtb"/>). What the Prefab filters select; a site-built facility, or a
    /// crate-able part with no drop pods (a sensor, a fuel tank), is not one.
    /// </summary>
    public static bool IsPrefab(ComponentDesign? design)
        => design != null && LocalConstructionJob.IsCrate(design) && IsDropPod(design);

    /// <summary>Prefab audit 1219: true when designs from <paramref name="template"/> are prefab facilities (<see cref="IsPrefab(ComponentDesign?)"/>).</summary>
    public static bool IsPrefab(ComponentTemplateBlueprint? template)
        => template != null
           && template.MountType.HasFlag(ComponentMountType.PlanetInstallation)
           && template.MountType.HasFlag(ComponentMountType.ShipCargo)
           && template.Properties?.Any(p => p.AttributeType == typeof(DropPodAtb).FullName) == true;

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
    /// range (the pods fly themselves; the shuttles only take them out of the hold). A store with no working bay has
    /// <see cref="CargoStorageDB.DefaultTransferRate"/>.
    /// </summary>
    public static double EjectionRate(CargoStorageDB store)
        => Math.Max(store.TransferRate, CargoStorageDB.DefaultTransferRate);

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
        return $"Only drop pods (prefab facilities, colonists and cargo packed in drop pods) can land on {to.GetName(factionId)} from here: "
               + $"{names} cannot. Transfer the drop pods on their own. " + blocked;
    }

    /// <summary>
    /// True when <paramref name="item"/> arriving at <paramref name="dest"/> is never refused for want of room: a drop-pod facility (a
    /// component instance) arriving at a colony. It sets itself up there (<see cref="SelfDeploys(ICargoable?)"/>) or lands packed (<see cref="Land"/>).
    /// </summary>
    public static bool DeploysOn(ICargoable? item, Entity? dest)
        => item is ComponentInstance && DesignOf(item)?.HasAttribute<DropPodAtb>() == true && dest is { IsValid: true } && dest.HasDataBlob<ColonyInfoDB>();

    /// <summary>
    /// Lands <paramref name="units"/> of a drop-pod facility on <paramref name="colony"/> (<see cref="DeploysOn"/>). A self-deploying one
    /// sets itself up (is installed) when it came down by drop pod (<paramref name="dropped"/>); brought down by shuttle or Spaceport it
    /// goes into the warehouse as far as there is room, and sets itself up only when there is none. Any other goes packed into
    /// <paramref name="ground"/>, the colony's store: its warehouse as far as there is room, and the rest on the ground beside it (kept
    /// over capacity, in a store of no room when the colony has none for that cargo type), where a construction office can mount it.
    /// Returns (packed, set up).
    /// </summary>
    internal static (long Packed, long SetUp) Land(Entity colony, CargoStorageDB ground, ICargoable item, long units, bool dropped)
    {
        if (units <= 0 || item is not ComponentInstance instance)
            return (0, 0);
        if (SelfDeploys(item))
        {
            long stored = dropped ? 0 : ground.AddCargoByUnit(item, units);
            long setUp = units - stored;
            if (setUp > 0)
                colony.AddComponent(instance);
            if (setUp > 1)
                colony.AddComponent(instance.Design, (int)Math.Min(int.MaxValue, setUp - 1));
            return (stored, setUp);
        }
        if (!ground.TypeStores.ContainsKey(item.CargoTypeID))
            ground.TypeStores.Add(item.CargoTypeID, new TypeStore(0));
        return (ground.AddCargoByUnitUnbounded(item, units), 0);
    }

    /// <summary>
    /// Cargo drop pods 1222: true when goods loaded onto <paramref name="ship"/> for <paramref name="dest"/> must go packed to get there:
    /// a colony (anyone's) unpacked cargo cannot go down onto from this ship (<see cref="SurfaceLaunch.ReceivesUnpacked"/>). With a
    /// destination named, the goods are packed when this says so or when packing was asked for; with none (a load to wait aboard, a
    /// transfer between ships), only when it was asked for, so pre-packed cargo can be carried anywhere and dropped later.
    /// </summary>
    internal static bool PacksFor(Entity ship, Entity? dest)
        => dest is { IsValid: true } && dest.HasDataBlob<ColonyInfoDB>() && !SurfaceLaunch.ReceivesUnpacked(ship, dest);

    /// <summary>
    /// Drop pod parts 1224: the pod shell, as a share of the goods' mass, that <paramref name="packer"/>'s faction packs goods for
    /// <paramref name="dest"/> in. A world with air: <see cref="Pulsar4X.Api.DropPodPacking.AerobrakeShare"/>, lighter with Composite
    /// Materials. An airless one: <see cref="Pulsar4X.Api.DropPodPacking.RetroShare"/> over the climb from the surface, less with the
    /// Rocket Engine Exhaust Velocity and Fuel Consumption techs (the exhaust velocity counts as the Conventional Engine's does). With
    /// no destination, or one drop pods cannot land on (Mercury), as for thick air.
    /// <para>The share is fixed when the goods are packed. Packs are not tied to that destination: they can be dropped wherever drop
    /// pods can. Prefab facilities and colonists use no parts and keep their own mass: a prefab's pods are in its design.</para>
    /// </summary>
    internal static double ShellShare(Entity packer, Entity? dest)
    {
        bool composites = false;
        double exhaust = Pulsar4X.Api.DropPodPacking.RetroExhaustVelocity_mps;
        if (packer.Manager?.Game is { } game && game.Factions.TryGetValue(packer.FactionOwnerID, out var faction)
            && faction.TryGetDataBlob<FactionInfoDB>(out var info))
        {
            composites = info.Data.Techs.TryGetValue("tech-composite-materials", out var materials) && materials.Level > 0;
            if (info.Data.Techs.TryGetValue("tech-conventional-engine-exhaust-velocity", out var velocity))
                exhaust += velocity.TechDataFormula();
            if (info.Data.Techs.TryGetValue("tech-conventional-engine-fuel-consumption", out var consumption))
                exhaust /= consumption.TechDataFormula();
        }
        var body = dest is { IsValid: true } ? SurfaceLaunch.SurfaceBodyOf(dest) : null;
        if (body != null && !SurfaceLaunch.HasAtmosphere(body) && SurfaceLaunch.LaunchDv_mps(body) is var dv && dv <= MaxRetroLandingDv_mps)
            return Pulsar4X.Api.DropPodPacking.RetroShare(dv, exhaust);
        double pressure = body != null && SurfaceLaunch.HasAtmosphere(body) ? SurfaceLaunch.PressureAtm(body) : 1;
        return Pulsar4X.Api.DropPodPacking.AerobrakeShare(pressure, composites);
    }

    /// <summary>Drop pod parts as <paramref name="holder"/>'s faction knows them, or null when it does not.</summary>
    internal static ICargoable? PartsGood(Entity? holder)
        => holder?.Manager?.Game is { } game && game.Factions.TryGetValue(holder.FactionOwnerID, out var faction)
            && faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info.Data.CargoGoods.GetAny(Pulsar4X.Api.DropPodPacking.PartsId) : null;

    /// <summary>Drop pod parts in <paramref name="store"/>, kg (units).</summary>
    internal static long PartsIn(CargoStorageDB store)
        => PartsGood(store.OwningEntity) is { } parts ? store.GetUnitsStored(parts, false) : 0;

    /// <summary>Uses up <paramref name="units"/> of the parts in <paramref name="store"/> for goods packed there.</summary>
    internal static void TakeParts(CargoStorageDB store, long units)
    {
        if (units > 0 && PartsGood(store.OwningEntity) is { } parts)
            store.RemoveCargoByUnit(parts, units);
    }

    /// <summary>Puts back the parts of packs that did not leave <paramref name="store"/> after all, over its capacity if need be.</summary>
    internal static void ReturnParts(CargoStorageDB store, long units)
    {
        if (units > 0 && PartsGood(store.OwningEntity) is { } parts)
            store.AddCargoByUnitUnbounded(parts, units);
    }

    /// <summary>Why nothing packs at <paramref name="source"/>: packing takes <paramref name="needed"/> parts, more than it has. Says when more are being made.</summary>
    internal static string PartsShortReason(Entity source, long needed)
        => string.Format(CultureInfo.InvariantCulture, "Not enough Drop Pod Parts at {0}: packing takes {1:N0}, it has {2:N0}.{3}",
            source.GetName(source.FactionOwnerID), needed, PartsIn(source.TryGetDataBlob<CargoStorageDB>(out var store) ? store : throw new KeyNotFoundException(nameof(CargoStorageDB))),
            PartsGood(source) is { } parts && Pulsar4X.Logistics.LoadStock.IsInProduction(source, parts) ? " More are being made there." : "");

    /// <summary>True when <paramref name="item"/> is packed cargo arriving at a colony (<paramref name="dest"/>), where it unpacks (<see cref="Unpack"/>).</summary>
    public static bool UnpacksOn(ICargoable? item, Entity? dest)
        => item is PackedCargo && dest is { IsValid: true } && dest.HasDataBlob<ColonyInfoDB>();

    /// <summary>
    /// Cargo drop pods 1219: unpacks <paramref name="packs"/> of <paramref name="packed"/> into <paramref name="colony"/>'s store: the
    /// goods go in as far as there is room and the rest is kept over capacity (on the ground in their opened pods, as a packed
    /// prefab), in a store of no room when the colony has none for that cargo type. The pod shells are expended: a pack that was dropped
    /// leaves scrap (<see cref="ScrapShells"/>), one carried down by shuttle leaves nothing. <paramref name="goods"/>: the goods as the colony's faction knows them, when it is not the packer's
    /// (a sale to another faction's market); null unpacks <see cref="PackedCargo.Contents"/>. Returns the packs unpacked (all of them).
    /// <para>
    /// Fuel drops: fuel packs like any goods (crates in the general hold, <see cref="PackedCargo"/>), so it unpacks here into the
    /// colony's fuel store, which is made (with no room, the fuel kept over capacity) when the colony has none.
    /// </para>
    /// </summary>
    internal static long Unpack(CargoStorageDB colony, PackedCargo packed, long packs, ICargoable? goods = null)
    {
        if (packs <= 0)
            return 0;
        goods ??= packed.Contents;
        if (!colony.TypeStores.ContainsKey(goods.CargoTypeID))
            colony.TypeStores.Add(goods.CargoTypeID, new TypeStore(0));
        long units = colony.AddCargoByUnitUnbounded(goods, packs * packed.UnitsPerPack);
        return units / packed.UnitsPerPack;
    }

    /// <summary>
    /// Drop pod scrap 1224: the shells of <paramref name="packs"/> of <paramref name="packed"/> that were dropped on
    /// <paramref name="colony"/> become scrap in its store, with the mix Drop Pod Parts are made of: the dry shell only
    /// (<see cref="Pulsar4X.Api.DropPodPacking.ScrapKgPerPack"/>). Kept over capacity if need be, as the goods are. Only packed cargo
    /// leaves scrap: a prefab's pods become part of the facility, and colonists' pods have no parts or mass of their own.
    /// </summary>
    internal static void ScrapShells(Entity colony, PackedCargo packed, long packs, bool atmosphere)
    {
        if (packs <= 0 || colony.Manager?.Game is not { } game || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
            || !faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.Data.CargoGoods.GetAny(ScrapRecycling.ScrapId) is not { MassPerUnit: > 0 } scrap)
            return;
        long kg = packs * Pulsar4X.Api.DropPodPacking.ScrapKgPerPack(packed.Contents.MassPerUnit, packed.ShellKg, atmosphere);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!store.TypeStores.ContainsKey(scrap.CargoTypeID))
            store.TypeStores.Add(scrap.CargoTypeID, new TypeStore(0));
        var mix = ScrapRecycling.MeltParts(info, new Dictionary<string, double> { [Pulsar4X.Api.DropPodPacking.PartsId] = kg });
        long before = store.GetUnitsStored(scrap, false);
        long added = store.AddCargoByUnitUnbounded(scrap, kg / scrap.MassPerUnit);
        Blends.Received(store, scrap, before, added, Pulsar4X.Api.BlendMath.Cap(mix));
    }

    /// <summary>
    /// Keeps a record of drop pods that came down on <paramref name="colony"/>, for the colony view's landing animation. Packed cargo
    /// is recorded as its goods, in the goods' units.
    /// </summary>
    internal static void RecordLanding(Entity colony, ICargoable item, long units, bool deployed, SurfaceLaunch.Leg leg)
    {
        if (units <= 0 || !colony.IsValid)
            return;
        if (!colony.TryGetDataBlob<DropPodLandingsDB>(out var landings))
        {
            landings = new DropPodLandingsDB();
            colony.SetDataBlob(landings);
        }
        int pods = (int)Math.Min(int.MaxValue, PodsFor(item, units));
        if (item is PackedCargo packed)
            landings.Add(colony.StarSysDateTime, packed.Contents.Name, units * packed.UnitsPerPack, pods, leg.Atmosphere, deployed, cargo: true);
        else
            landings.Add(colony.StarSysDateTime, DesignOf(item)?.Name ?? item.Name, units, pods, leg.Atmosphere, deployed, item is SpeciesCargo);
    }
}

/// <summary>Prefab drop pods 1219: the last few drop-pod landings on a colony, newest last, for the colony view's animation.</summary>
public class DropPodLandingsDB : Pulsar4X.Datablobs.BaseDataBlob
{
    /// <summary>
    /// One landing: <paramref name="Units"/> of <paramref name="Name"/> in <paramref name="Pods"/> pods at <paramref name="At"/>;
    /// <paramref name="Deployed"/> when it set itself up, <paramref name="People"/> when colonists came down, <paramref name="Cargo"/>
    /// when packed cargo came down and unpacked into the colony's stores.
    /// </summary>
    public sealed record Landing(int Seq, DateTime At, string Name, long Units, int Pods, bool Atmosphere, bool Deployed, bool People = false,
        bool Cargo = false);

    /// <summary>Landings kept.</summary>
    public const int Kept = 8;

    [Newtonsoft.Json.JsonProperty]
    public List<Landing> Landings { get; private set; } = new();

    [Newtonsoft.Json.JsonProperty]
    int _nextSeq = 1;

    internal void Add(DateTime at, string name, long units, int pods, bool atmosphere, bool deployed, bool people = false, bool cargo = false)
    {
        // Several units of one design landing in the same pass are one salvo.
        if (Landings.Count > 0 && Landings[^1] is { } last && last.Name == name && last.Atmosphere == atmosphere && last.At == at)
        {
            Landings[^1] = last with { Units = last.Units + units, Pods = last.Pods + pods, Deployed = last.Deployed || deployed };
            return;
        }
        Landings.Add(new Landing(_nextSeq++, at, name, units, pods, atmosphere, deployed, people, cargo));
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
