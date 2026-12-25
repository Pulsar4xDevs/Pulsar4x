using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Damage;

/// <summary>What applying a damage result did to the ship.</summary>
/// <param name="ComponentsDamaged">Components whose health went down.</param>
/// <param name="ComponentsDisabled">Components that were working and no longer are (<see cref="Pulsar4X.Components.ComponentInstance.IsWorking"/>).</param>
/// <param name="ComponentsDestroyed">Components removed at 0 health.</param>
/// <param name="ShipDestroyed">The ship was wrecked (docs/plans/wrecks-salvage-spec.md) or its last component went, and it is gone.</param>
/// <param name="ResourcesLostKg">Stored resources (cargo id) taken off the ship for the result's <see cref="DamageResult.ContentsLost"/>, kg;
/// null when none were.</param>
/// <param name="StructureLostKg">Structure the result reports burned (<see cref="DamageResult.StructureLost"/>, metal fire), kg. Information only:
/// fire does not take mass off the ship (docs/plans/all-in-3d.md, phase A).</param>
/// <param name="CookOffs">Magazines destroyed by the result: thrown clear, or cooked off (<see cref="MagazineCookOff"/>); null when none was.
/// Their blasts' kills are in the component counts.</param>
public sealed record DamageApplication(DamageResult Result, int ComponentsDamaged, int ComponentsDisabled, int ComponentsDestroyed, bool ShipDestroyed,
    IReadOnlyDictionary<string, double>? ResourcesLostKg = null, double StructureLostKg = 0, IReadOnlyList<MagazineCookOffResult>? CookOffs = null);

/// <summary>Writes an engine's <see cref="DamageResult"/> onto the ship's components.</summary>
public static class DamageResultApplier
{
    /// <summary>
    /// Sets each reported slot's health (slots the ship does not have are ignored, except armour plates, "armor.*", and structural supports, "support.*", which go to <see cref="ShipArmorDamageDB"/>), removes components at 0 health,
    /// wrecks the ship when a wreck trigger fires (<see cref="Pulsar4X.Salvage.Wrecks.WreckReason"/>: its last bridge, all its power supply,
    /// all its crew, or its last part; for a Thrumbrood creature its kill rule, <see cref="ThrumbroodBody.IsDead"/>), else recalculates it.
    /// Crew bunked in destroyed quarters die (<see cref="Pulsar4X.Salvage.Wrecks.KillCrewInLostQuarters"/>). A cancelled or failed result changes nothing.
    /// First, while every tank is still aboard, the contents the engine reports lost come off the ship's stores (<see cref="TakeContentsLost"/>).
    /// The structure it reports burned is counted (<see cref="DamageApplication.StructureLostKg"/>) but not taken off the ship: a fire
    /// damages components through their health, and the ship keeps its dry mass.
    /// </summary>
    public static DamageApplication Apply(Entity ship, DamageResult result)
    {
        if (result.Status is DamageStatus.Cancelled or DamageStatus.Failed
            || !ship.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return new DamageApplication(result, 0, 0, 0, false);

        // What the ship had before the hit: the wreck triggers compare with it (docs/plans/wrecks-salvage-spec.md).
        var before = Pulsar4X.Salvage.Wrecks.StateOf(ship);
        var officers = OfficerSeatsDB.OfficersOn(ship);
        var lost = TakeContentsLost(ship, instances, result.ContentsLost);
        double structureLost = result.StructureLost?.Where(l => l.LostKg > 0).Sum(l => l.LostKg) ?? 0;
        int damaged = 0, disabled = 0, destroyed = 0;
        List<ComponentDamage>? plates = null;
        // A destroyed magazine loses its load before it goes, then cooks off (or is thrown clear) once the result is applied.
        List<MagazineCookOff.Pending>? magazines = null;
        IReadOnlyDictionary<string, (double X, double Y)>? centres = null;
        IReadOnlyDictionary<string, (double X, double Y)> Centres() => centres ??= MagazineCookOff.Centres(ship, instances);
        foreach (var change in result.Components)
        {
            if (!instances.BySlot.TryGetValue(change.SlotId, out var component))
            {
                // An armour plate or a structural support: kept on the ship below, never counted as a component.
                if (ShipArmor.IsArmorSlot(change.SlotId) || ShipSupports.IsSupportSlot(change.SlotId))
                    (plates ??= new List<ComponentDamage>()).Add(change);
                continue;
            }
            float health = float.IsFinite(change.NewHealth) ? Math.Clamp(change.NewHealth, 0f, 1f) : component.HealthPercent;
            bool wasWorking = component.IsWorking;
            if (health < component.HealthPercent)
                damaged++;
            component.HealthPercent = health;
            if (wasWorking && !component.IsWorking)
                disabled++;
            if (change.Destroyed || health <= 0)
            {
                if (MagazineCookOff.Take(ship, component, Centres) is { } magazine)
                    (magazines ??= new List<MagazineCookOff.Pending>()).Add(magazine);
                component.HealthPercent = 0;
                ship.RemoveComponent(component);
                // A destroyed hold takes its volume with it; what no longer fits is thrown clear as salvage crates.
                Pulsar4X.Storage.StorageSpaceProcessor.ShrinkAfterHoldLost(ship, component);
                destroyed++;
            }
        }

        List<MagazineCookOffResult>? cookOffs = null;
        if (magazines != null)
        {
            cookOffs = MagazineCookOff.Detonate(ship, instances, magazines, Centres, out int blastDestroyed, out int blastDamaged);
            destroyed += blastDestroyed;
            damaged += blastDamaged;
        }

        // A Thrumbrood creature marks the organs this hit took as lost, then dies by its kill rule as a ship dies with its last part.
        bool creatureDead = false, organLost = false;
        if (ship.TryGetDataBlob<ThrumbroodDB>(out var creature))
        {
            organLost = ThrumbroodOrgans.MarkLost(ship, creature);
            creatureDead = ThrumbroodBody.IsDead(ship, creature, checkStarving: false);
        }

        // Crew bunked in destroyed quarters die with them.
        if (destroyed > 0 && ship.HasDataBlob<ShipInfoDB>())
            Pulsar4X.Salvage.Wrecks.KillCrewInLostQuarters(ship, before);

        // A colony outlives its installations. A ship is wrecked by its last bridge, its power supply or its crew going (or its
        // last part); a creature by its kill rule. Either leaves a wreck (docs/plans/wrecks-salvage-spec.md).
        if (!ship.HasDataBlob<Pulsar4X.Colonies.ColonyInfoDB>())
        {
            string? wrecked = creatureDead ? "it was killed" : Pulsar4X.Salvage.Wrecks.WreckReason(ship, before);
            if (wrecked != null)
            {
                if (plates != null)
                    foreach (var plate in plates)
                        if (float.IsFinite(plate.NewHealth))
                            ShipArmor.SetArmorPlateHealth(ship, plate.SlotId, plate.Destroyed ? 0f : plate.NewHealth);
                // Officers unseated by this same hit go down with the ship, as those still in a seat do.
                foreach (int id in officers.Except(OfficerSeatsDB.OfficersOn(ship)))
                    if (ship.Manager.TryGetGlobalEntityById(id, out var officer) && officer.IsValid)
                        Pulsar4X.People.CommanderFactory.DestroyCommander(officer);
                Pulsar4X.Salvage.Wrecks.WreckAndDestroy(ship, wrecked, structureLost > 0);
                return new DamageApplication(result, damaged, disabled, destroyed, true, lost, structureLost, cookOffs);
            }
            if (instances.AllComponents.Count == 0)
            {
                ship.Destroy();
                return new DamageApplication(result, damaged, disabled, destroyed, true, lost, structureLost, cookOffs);
            }
        }

        // Armour health keeps breaches open until repaired. It has no effect on the ship's parts or its survival.
        if (plates != null)
            foreach (var plate in plates)
                if (float.IsFinite(plate.NewHealth))
                    ShipArmor.SetArmorPlateHealth(ship, plate.SlotId, plate.Destroyed ? 0f : plate.NewHealth);

        if (damaged > 0 || destroyed > 0 || lost != null || cookOffs != null)
        {
            ReCalcProcessor.ReCalcAbilities(ship);
            ship.Manager.Game.ProcessorManager.RecalcEntity(ship);
            // The bridge may be disabled: a working backup takes over the ship.
            OfficerSeatsDB.RefreshCaptain(ship);
            OfficerSeatsDB.GrantWorkXp(ship, OfficerSeatRole.Engineering, ship.StarSysDateTime);
        }
        // A creature that lost an organ and lives closes up: a growth step, once the whole result is on.
        if (organLost)
            ThrumbroodBody.OrganLost(ship, creature!);
        // A creature that was hit and lives is in a fight (slice E); a queen calls her guard.
        if (creature != null && (damaged > 0 || destroyed > 0))
            ThrumbroodAI.Provoked(ship);
        return new DamageApplication(result, damaged, disabled, destroyed, false, lost, structureLost, cookOffs);
    }

    /// <summary>
    /// Takes what the engine reports lost from tanks and holds (<see cref="DamageResult.ContentsLost"/>) off the ship's stores, and
    /// returns it by resource (cargo id), kg; null when nothing was taken. Ships only: a colony's contents blocks hold the goods of
    /// several installations under one slot.
    /// <para>The rule (docs/plans/material-data-tidy.md, split bipropellant tanks): each loss is matched to the slot's contents block
    /// of that material, as the scene builder makes them now (<see cref="ShipSceneBuilder.StoredGoods"/>), giving the share f of the
    /// block lost (at most 1). A resource in that slot loses f times its mass there, the largest f of the blocks holding it. So a
    /// plain good loses its block's share, and a bipropellant (methalox, hydrolox, RP-1: its fuel in one block, its LOX in the
    /// other) loses max(fuel lost / fuel mass, LOX lost / LOX mass) of the mix in that tank: losing either part makes the matching
    /// share of the mix unusable. Slots add up. The mass is taken in whole units (rounded), never more than the store holds.</para>
    /// </summary>
    internal static IReadOnlyDictionary<string, double>? TakeContentsLost(Entity ship, ComponentInstancesDB instances, IReadOnlyList<ContentsLoss>? contentsLost)
    {
        if (contentsLost == null || contentsLost.Count == 0 || !ship.HasDataBlob<ShipInfoDB>() || !ship.TryGetDataBlob<CargoStorageDB>(out var cargo))
            return null;
        var table = new MaterialTable(ship.Manager?.Game?.StartingGameData ?? new ModDataStore());
        // Work out every slot from the stores as they are, then take.
        var byResource = new Dictionary<string, (ICargoable Good, double Kg)>(StringComparer.Ordinal);
        foreach (var slot in contentsLost.GroupBy(l => l.SlotId, StringComparer.Ordinal))
        {
            if (!instances.BySlot.TryGetValue(slot.Key, out var component)
                || !component.Design.TryGetAttribute<CargoStorageAtb>(out var atb)
                || !cargo.TypeStores.TryGetValue(atb.StoreTypeID, out var store)
                || ShipSceneBuilder.StoredGoods(table, cargo, component.Design, 1) is not { } parts)
                continue;
            var share = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var loss in slot)
            {
                var part = parts.FirstOrDefault(p => p.Material.Key == loss.MaterialKey);
                if (part == null || !(part.Mass > 0) || !(loss.LostKg > 0))
                    continue;
                double f = Math.Min(1, loss.LostKg / part.Mass);
                foreach (var id in part.Resources.Keys)
                    share[id] = Math.Max(share.GetValueOrDefault(id), f);
            }
            var cargoables = store.GetCargoables().Values;
            foreach (var (id, f) in share)
            {
                double kg = f * parts.Where(p => p.Resources.ContainsKey(id)).Max(p => p.Resources[id]);
                var good = cargoables.FirstOrDefault(c => c.UniqueID == id);
                if (kg > 0 && good != null)
                    byResource[id] = (good, byResource.GetValueOrDefault(id).Kg + kg);
            }
        }

        var taken = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (id, (good, kg)) in byResource.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            long units = good.MassPerUnit > 0 ? (long)Math.Round(kg / good.MassPerUnit) : 0;
            long removed = units > 0 ? cargo.RemoveCargoByUnit(good, units) : 0;
            if (removed > 0)
                taken[id] = removed * good.MassPerUnit;
        }
        return taken.Count > 0 ? taken : null;
    }
}
