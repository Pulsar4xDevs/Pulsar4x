using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.Damage;

/// <summary>
/// The health of a ship's damaged armour plates, by plate slot id (<see cref="ShipSceneBuilder.ArmorPrefix"/>, e.g. "armor.3" or
/// "armor.3.1"). Only plates below full health are kept, so a ship with whole armour has no blob at all. A plate at 0 is an open
/// hole: the next hit meets no armour there. Health is not a hit point pool: it never destroys or slows the ship, it only keeps
/// breaches open between hits, shows damage and sets what a repair costs. See <see cref="ShipArmor"/>.
/// </summary>
public class ShipArmorDamageDB : BaseDataBlob
{
    /// <summary>Plate slot id to health in (0, 1); never holds a whole plate.</summary>
    [JsonProperty] public Dictionary<string, float> PlateHealth { get; internal set; } = new();

    /// <summary>True when no plate is damaged.</summary>
    [JsonIgnore] public bool IsEmpty => PlateHealth.Count == 0;

    /// <summary>The plate's health, 1 when it is not damaged.</summary>
    public float GetArmorPlateHealth(string slotId) => PlateHealth.TryGetValue(slotId, out var h) ? h : 1f;

    /// <summary>Sets a plate's health, clamped to 0..1 (a non-number counts as whole); a whole plate is dropped from the list.</summary>
    public void SetArmorPlateHealth(string slotId, float health)
    {
        health = float.IsFinite(health) ? Math.Clamp(health, 0f, 1f) : 1f;
        if (health >= 1f)
            PlateHealth.Remove(slotId);
        else
            PlateHealth[slotId] = health;
    }

    /// <summary>Makes every plate whole again.</summary>
    public void RestoreAllArmorPlates() => PlateHealth.Clear();

    public override object Clone() => new ShipArmorDamageDB { PlateHealth = new Dictionary<string, float>(PlateHealth) };
}

/// <summary>Reads and changes the armour plate damage kept on a ship (<see cref="ShipArmorDamageDB"/>).</summary>
public static class ShipArmor
{
    /// <summary>True for a plate slot id ("armor.&lt;edge&gt;" or "armor.&lt;edge&gt;.&lt;piece&gt;").</summary>
    public static bool IsArmorSlot(string slotId) => slotId.StartsWith(ShipSceneBuilder.ArmorPrefix, StringComparison.Ordinal);

    /// <summary>A plate's health on <paramref name="ship"/>: 1 when it is whole.</summary>
    public static float GetArmorPlateHealth(Entity ship, string slotId)
        => ship.IsValid && ship.TryGetDataBlob<ShipArmorDamageDB>(out var db) ? db.GetArmorPlateHealth(slotId) : 1f;

    /// <summary>Sets a plate's health (see <see cref="ShipArmorDamageDB.SetArmorPlateHealth"/>); the blob is added or removed as needed.</summary>
    public static void SetArmorPlateHealth(Entity ship, string slotId, float health)
    {
        if (!ship.IsValid)
            return;
        if (!ship.TryGetDataBlob<ShipArmorDamageDB>(out var db))
        {
            if (!(float.IsFinite(health) && health < 1f))
                return;
            db = new ShipArmorDamageDB();
            ship.SetDataBlob(db);
        }
        db.SetArmorPlateHealth(slotId, health);
        if (db.IsEmpty)
            ship.RemoveDataBlob<ShipArmorDamageDB>();
    }

    /// <summary>The damaged plates and their health; empty when the armour is whole.</summary>
    public static IReadOnlyDictionary<string, float> DamagedPlates(Entity ship)
        => ship.IsValid && ship.TryGetDataBlob<ShipArmorDamageDB>(out var db) ? db.PlateHealth : new Dictionary<string, float>();

    /// <summary>Closes every hole: all plates back to whole. What a repair of the ship calls.</summary>
    public static void RestoreAllArmorPlates(Entity ship)
    {
        if (ship.IsValid && ship.HasDataBlob<ShipArmorDamageDB>())
            ship.RemoveDataBlob<ShipArmorDamageDB>();
    }

    /// <summary>Every plate of <paramref name="scene"/> with its mass in kg.</summary>
    static IEnumerable<(string Id, double MassKg)> Plates(ShipScene scene)
        => scene.Slices.SelectMany(sl => sl.Blocks).Where(b => b.Contents == BlockContents.Armor).Select(b => (b.SlotId, b.MassKg));

    /// <summary>Armour mass the ship has lost, kg: what a repair has to put back. Plates not in <paramref name="scene"/> are ignored.</summary>
    public static double MissingArmorMassKg(Entity ship, ShipScene scene)
        => Plates(scene).Sum(p => p.MassKg * (1 - GetArmorPlateHealth(ship, p.Id)));

    /// <summary>Share of the armour mass lost, 0 (whole) to 1 (none left).</summary>
    public static double ArmorDamageFraction(Entity ship, ShipScene scene)
    {
        double total = Plates(scene).Sum(p => p.MassKg);
        return total > 0 ? MissingArmorMassKg(ship, scene) / total : 0;
    }

    /// <summary>Armour mass the ship has lost, kg (builds the ship's scene).</summary>
    public static double MissingArmorMassKg(Entity ship) => MissingArmorMassKg(ship, ShipSceneBuilder.Build(ship));
}
