using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Damage;

/// <summary>
/// An ordnance magazine's option from its template (<c>ordnance-cargo-hold</c>, "Ejectable", tech <c>tech-ejectable-magazines</c>):
/// an ejectable magazine that is destroyed is thrown clear with its load instead of cooking off (<see cref="MagazineCookOff"/>).
/// </summary>
public class MagazineAtb : IComponentDesignAttribute
{
    [JsonProperty] public bool Ejectable { get; private set; }

    // A save holds Ejectable as a bool; the designer's constructor takes the template's number.
    [JsonConstructor]
    private MagazineAtb() { }

    public MagazineAtb(double ejectable)
    {
        Ejectable = ejectable >= 0.5;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Magazine";

    public string AtbDescription() => Ejectable
        ? "Ejectable: thrown clear with its load if destroyed"
        : "Fixed: cooks off if destroyed while it holds warheads";
}

/// <summary>What a destroyed magazine did: thrown clear, or cooked off with its warheads' explosive.</summary>
/// <param name="SlotId">The magazine's slot.</param>
/// <param name="Name">The magazine's name.</param>
/// <param name="Ejected">Thrown clear with its load (an ejectable magazine): nothing went off aboard.</param>
/// <param name="TntKg">The explosive in the warheads it held, kg TNT; 0 when it held none.</param>
/// <param name="OrdnanceLost">Rounds and missiles it held, all lost (gone off or thrown clear).</param>
/// <param name="ComponentsDestroyed">Other components the blast destroyed (other magazines' own cook-offs not included).</param>
/// <param name="ComponentsDamaged">Other components the blast damaged.</param>
public sealed record MagazineCookOffResult(string SlotId, string Name, bool Ejected, double TntKg, long OrdnanceLost,
    int ComponentsDestroyed, int ComponentsDamaged);

/// <summary>
/// Magazine cook-off (docs/plans/all-in-3d.md, phase C). A magazine (a component that stores ordnance, <c>ordnance-storage</c>)
/// that is destroyed loses its share of the ship's ordnance (by capacity, as <see cref="ShipSceneBuilder.StoredGoods"/> shares a
/// store). An ejectable magazine (<see cref="MagazineAtb.Ejectable"/>) is thrown clear with it and nothing more happens. A fixed
/// one cooks off: the warheads' explosive (<see cref="TntKg"/>) goes off at the magazine. Every other component whose layout
/// centre lies within <see cref="DestroyRadiusPerCubeRootKg"/> × ∛TNT (plan distance) is destroyed, and within
/// <see cref="DamageRadiusPerCubeRootKg"/> × ∛TNT its health falls off linearly to nothing at that edge. A magazine the blast
/// destroys cooks off in turn, so one big magazine, or magazines side by side, can take the whole ship; and when everything that
/// went off would destroy a span as long as the hull (2 × <see cref="DestroyRadiusPerCubeRootKg"/> × ∛ of the total), the ship's
/// back is broken and it is lost.
/// <para>Pulsar's own rule, not the damage engine's: the contract has no internal detonation (a <c>BlastHit</c> is fused on the
/// outer hull), so this is the same for every engine. A request for Marie: an internal detonation event at a module (its
/// explosive mass), so DamageSim3D can resolve the cook-off in its gas and blast model.</para>
/// </summary>
public static class MagazineCookOff
{
    /// <summary>
    /// Everything within this many metres per ∛(kg TNT) of the magazine is destroyed. Larger than an open-air blast's (about 1 m/kg^⅓
    /// for heavy structural damage, verify): the hull holds the gas in. Balance; Jon to tune.
    /// </summary>
    public const double DestroyRadiusPerCubeRootKg = 2.5;

    /// <summary>Damage reaches out to this many metres per ∛(kg TNT). Balance; Jon to tune.</summary>
    public const double DamageRadiusPerCubeRootKg = 5.0;

    /// <summary>The ordnance store type a magazine holds.</summary>
    public const string OrdnanceStoreTypeId = "ordnance-storage";

    /// <summary>A magazine that was just destroyed, its load already taken off the ship's store.</summary>
    internal sealed record Pending(string SlotId, string Name, bool Ejectable, double TntKg, long OrdnanceLost, (double X, double Y)? Centre);

    /// <summary>True when <paramref name="component"/> stores ordnance.</summary>
    public static bool IsMagazine(ComponentInstance component)
        => component.Design.TryGetAttribute<CargoStorageAtb>(out var atb) && atb.StoreTypeID == OrdnanceStoreTypeId;

    /// <summary>
    /// The explosive in one round or missile of <paramref name="design"/>, kg TNT: its warheads' (explosive, shaped, APHE, HESH)
    /// TNT equivalent, and that of the missiles its submunition bays carry (found by <paramref name="lookup"/>). A bomb-pumped
    /// laser's nuclear yield does not cook off.
    /// </summary>
    public static double TntKg(OrdnanceDesign design, Func<string, OrdnanceDesign?> lookup, int depth = 0)
    {
        double kg = 0;
        foreach (var (part, count) in design.Components ?? new List<(ComponentDesign, int)>())
        {
            foreach (var atb in part.AttributesByType.Values)
            {
                kg += count * atb switch
                {
                    OrdnanceExplosivePayload x => x.TntEquivalentMass,
                    OrdnanceShapedPayload x => x.TntEquivalentMass,
                    OrdnanceApHePayload x => x.TntEquivalentMass,
                    OrdnanceHeshPayload x => x.TntEquivalentMass,
                    OrdnanceSubmunitionsPayload x when depth < 4 && lookup(x.DesignId) is { } child => x.Count * TntKg(child, lookup, depth + 1),
                    _ => 0,
                };
            }
        }
        return kg;
    }

    /// <summary>
    /// Called for a magazine that is about to be removed (destroyed): takes its share of the ship's ordnance off the store and
    /// returns what goes off, or null when <paramref name="component"/> is not a magazine. Its plan centre is read from the
    /// ship's layout now, while it is still aboard.
    /// </summary>
    internal static Pending? Take(Entity ship, ComponentInstance component, Func<IReadOnlyDictionary<string, (double X, double Y)>> centres)
    {
        if (!component.Design.TryGetAttribute<CargoStorageAtb>(out var atb) || atb.StoreTypeID != OrdnanceStoreTypeId)
            return null;
        bool ejectable = component.Design.TryGetAttribute<MagazineAtb>(out var magazine) && magazine.Ejectable;
        string slot = component.SlotId ?? "";
        (double X, double Y)? centre = centres().TryGetValue(slot, out var c) ? c : null;
        double tnt = 0;
        long lost = 0;
        if (ship.TryGetDataBlob<CargoStorageDB>(out var cargo) && cargo.TypeStores.TryGetValue(OrdnanceStoreTypeId, out var store) && store.MaxVolume > 0)
        {
            double share = Math.Clamp(atb.MaxVolume / store.MaxVolume, 0, 1);
            var faction = ship.Manager.Game.Factions.TryGetValue(ship.FactionOwnerID, out var f) ? (f.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))) : null;
            OrdnanceDesign? Lookup(string id) => faction != null && faction.MissileDesigns.TryGetValue(id, out var d) ? d : null;
            var cargoables = store.GetCargoables();
            foreach (var (id, units) in store.CurrentStoreInUnits.ToList())
            {
                if (units <= 0 || !cargoables.TryGetValue(id, out var good))
                    continue;
                long take = (long)Math.Round(units * share);
                if (take <= 0)
                    continue;
                long removed = cargo.RemoveCargoByUnit(good, take);
                lost += removed;
                if (good is OrdnanceDesign ordnance)
                    tnt += removed * TntKg(ordnance, Lookup);
            }
        }
        return new Pending(slot, component.GetName(), ejectable, tnt, lost, centre);
    }

    /// <summary>
    /// Sets off the magazines in <paramref name="pending"/> (already removed from the ship) and any magazine their blasts destroy,
    /// in order: each fixed magazine with explosive destroys or damages the live components round it (see the class summary).
    /// Returns what each magazine did; <paramref name="destroyed"/> and <paramref name="damaged"/> count the other components it
    /// hit. Components at 0 health are removed as <see cref="DamageResultApplier.Apply"/> removes them.
    /// </summary>
    internal static List<MagazineCookOffResult> Detonate(Entity ship, ComponentInstancesDB instances, List<Pending> pending,
        Func<IReadOnlyDictionary<string, (double X, double Y)>> centres, out int destroyed, out int damaged)
    {
        destroyed = 0;
        damaged = 0;
        var results = new List<MagazineCookOffResult>();
        var queue = new Queue<Pending>(pending);
        while (queue.Count > 0)
        {
            var cook = queue.Dequeue();
            int killed = 0, hurt = 0;
            if (!cook.Ejectable && cook.TntKg > 0 && cook.Centre is { } at)
            {
                double root = Math.Cbrt(cook.TntKg);
                double kill = DestroyRadiusPerCubeRootKg * root, reach = DamageRadiusPerCubeRootKg * root;
                var positions = centres();
                foreach (var component in instances.BySlot.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value).ToList())
                {
                    if (component.SlotId == null || !positions.TryGetValue(component.SlotId, out var p))
                        continue;
                    double d = Math.Sqrt((p.X - at.X) * (p.X - at.X) + (p.Y - at.Y) * (p.Y - at.Y));
                    if (d >= reach)
                        continue;
                    float health = d <= kill ? 0f : component.HealthPercent * (float)((d - kill) / (reach - kill));
                    if (health > 0f)
                    {
                        if (health < component.HealthPercent)
                        {
                            component.HealthPercent = health;
                            hurt++;
                        }
                        continue;
                    }
                    if (Take(ship, component, centres) is { } chained)
                        queue.Enqueue(chained);
                    component.HealthPercent = 0;
                    ship.RemoveComponent(component);
                    StorageSpaceProcessor.ShrinkAfterHoldLost(ship, component);
                    killed++;
                }
            }
            destroyed += killed;
            damaged += hurt;
            results.Add(new MagazineCookOffResult(cook.SlotId, cook.Name, cook.Ejectable, cook.TntKg, cook.OrdnanceLost, killed, hurt));
        }

        // The ship's back is broken when what went off would destroy everything across a span as long as the hull: all of it goes.
        double total = results.Where(r => !r.Ejected).Sum(r => r.TntKg);
        if (total > 0 && instances.AllComponents.Count > 0 && ship.TryGetDataBlob<ShipInfoDB>(out var info) && info.Design != null
            && 2 * DestroyRadiusPerCubeRootKg * Math.Cbrt(total) >= HullLengthM(ship, info.Design, instances))
        {
            foreach (var component in instances.BySlot.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value).ToList())
            {
                component.HealthPercent = 0;
                ship.RemoveComponent(component);
                destroyed++;
            }
        }
        return results;
    }

    /// <summary>The length of the ship's armour outline, fore to aft, m.</summary>
    static double HullLengthM(Entity ship, ShipDesign design, ComponentInstancesDB instances)
    {
        var bounds = ShipSceneBuilder.LayoutFor(design, instances, ship.Manager.Game.StartingGameData).ArmorOutlineM.Bounds;
        return bounds.MaxX - bounds.MinX;
    }

    /// <summary>Each slot's plan centre on the ship's layout (<see cref="ShipSceneBuilder.LayoutFor"/>), by slot id.</summary>
    internal static IReadOnlyDictionary<string, (double X, double Y)> Centres(Entity ship, ComponentInstancesDB instances)
    {
        var centres = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var info) || info.Design == null)
            return centres;
        var layout = ShipSceneBuilder.LayoutFor(info.Design, instances, ship.Manager.Game.StartingGameData);
        foreach (var slot in instances.BySlot.Keys)
            if (layout.Find(slot) is { } placement)
                centres[slot] = (placement.RectM.Centre.X, placement.RectM.Centre.Y);
        return centres;
    }
}
