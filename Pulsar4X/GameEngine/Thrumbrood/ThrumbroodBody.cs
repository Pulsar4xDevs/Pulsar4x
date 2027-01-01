using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// A creature's body (docs/plans/thrumbrood-combat-plan.md, slices A and B): when it is dead (the kill rule), its death, and its own
/// hidden body design, laid out again only at growth steps.
/// </summary>
public static class ThrumbroodBody
{
    /// <summary>The organ that is the body's armour (from slice B), not a part: it cannot be lost, and its damage is plate damage.</summary>
    public const string Carapace = "carapace";

    /// <summary>
    /// The kill rule (Jon's Q4). A creature is dead when:
    /// 1. no organ is left alive; or
    /// 2. the lost organs weigh at least <see cref="ThrumbroodSettings.KillLostOrganShare"/> of all the organ mass it has grown; or
    /// 3. with <paramref name="checkStarving"/>: it has no living power organ (solar-skin, solar-fins, reactor-organ) and no living energy store.
    ///    A store that never grew counts as lost, so a young creature that loses its skin starves.
    /// Rules 1 and 2 count only the organs that can be lost: the carapace is armour and is left out.
    /// </summary>
    public static bool IsDead(Entity creature, ThrumbroodDB db, bool checkStarving)
    {
        var settings = ThrumbroodFactory.FactionDBOf(creature).Settings;
        var losable = db.Organs.Where(o => o.Id != Carapace).ToList();
        if (losable.All(o => o.Lost))
            return true;
        double recorded = losable.Sum(o => o.Mass_kg);
        if (recorded > 0 && db.LostOrganMass_kg >= settings.KillLostOrganShare * recorded)
            return true;
        if (checkStarving)
        {
            bool power = db.Organs.Any(o => !o.Lost && (o.Id == ThrumbroodGrowth.SolarSkin || o.Id == ThrumbroodGrowth.SolarWings || o.Id == ThrumbroodGrowth.ReactorOrgan));
            bool store = db.Organs.Any(o => !o.Lost && o.Id == "energy-store");
            if (!power && !store)
                return true;
        }
        return false;
    }

    /// <summary>An organ was newly marked lost (by a hit, or found gone in the daily pass): a growth step, so the body closes up.</summary>
    public static void OrganLost(Entity creature, ThrumbroodDB db)
    {
        Step(creature, db, ThrumbroodFactory.FactionDBOf(creature).Settings);
    }

    /// <summary>A dead creature goes and leaves a wreck of its organs, as a wrecked ship does (<see cref="Pulsar4X.Salvage.Wrecks.WreckAndDestroy"/>), and its body with it.</summary>
    public static void Kill(Entity creature)
    {
        Pulsar4X.Salvage.Wrecks.WreckAndDestroy(creature, "it starved");
    }

    /// <summary>Takes a dying creature's body off its faction's list.</summary>
    public static void ForgetBody(Entity creature)
    {
        ThrumbroodFactory.FactionDBOf(creature).Bodies.Remove(creature.Id);
    }

    /// <summary>The creature's body design, or null before its first step.</summary>
    public static ShipDesign? BodyOf(Entity creature)
        => ThrumbroodFactory.FactionDBOf(creature).Bodies.TryGetValue(creature.Id, out var body) ? body : null;

    /// <summary>
    /// One growth step (Q2): each living organ's part is sized to its mass, the body design gets the living organs (not the
    /// carapace, which is its armour, as thick as the carapace's mass makes it) and is laid out again from its previous layout, the
    /// parts get the body's slot ids, the plates are carried over (Q10) and the mass is worked out again.
    /// </summary>
    public static void Step(Entity creature, ThrumbroodDB db, ThrumbroodSettings settings)
    {
        var factionDB = ThrumbroodFactory.FactionDBOf(creature);
        if (!creature.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!creature.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var armour = info.Data.Armor[settings.ArmorId];

        // The old plates, to carry their damage over when the outline changes (read before anything moves).
        Dictionary<string, float>? oldPlates = null;
        if (creature.TryGetDataBlob<ShipArmorDamageDB>(out var damage) && !damage.IsEmpty && BodyOf(creature) != null)
            oldPlates = PlateHealth(creature);

        // A slice-A creature still has its carapace as a part: it goes, and is armour from now on.
        var carapace = db.Organs.FirstOrDefault(o => o.Id == Carapace);
        if (carapace != null && ThrumbroodOrgans.ComponentOf(creature, carapace) is { } carapacePart)
            creature.RemoveComponent(carapacePart);
        if (carapace != null)
            carapace.ComponentId = "";

        ThrumbroodOrgans.ResizeAll(creature, db, settings);

        if (!factionDB.Bodies.TryGetValue(creature.Id, out var body))
        {
            if (!creature.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            body = new ShipDesign(info, nameDB.OwnersName + " body", new List<(ComponentDesign design, int count)>(),
                (armour, 0f), id: "thrumbrood-body-" + creature.Id)
            {
                SupportMaterialId = settings.ArmorId, // chitin struts
            };
            factionDB.Bodies[creature.Id] = body;
        }
        var outlineBefore = body.Layout?.ArmorOutlineM;

        var living = db.Organs
            .Where(o => !o.Lost && o.Id != Carapace)
            .Select(o => ThrumbroodOrgans.ComponentOf(creature, o))
            .Where(p => p != null)
            .Select(p => p!)
            .ToList();
        body.Components = living.Select(p => (p.Design, 1)).ToList();
        body.LayoutStyleOverrides = settings.BodyStyle;
        body.SupportMaterialId = settings.ArmorId;
        double carapaceKg = carapace?.Mass_kg ?? 0;
        // The thickness reads the outline the last layout left. The layout (and the mandibles' pin) can change the outline: then the
        // thickness is worked out again for the new one and set without another layout, as a few mm hardly move the parts. A layout
        // of a big body costs about a second (the solver), so a step lays out once, twice when the mandibles move.
        var outlineUsed = body.Layout?.ArmorOutlineM;
        body.Armor = (armour, Thickness(body, carapaceKg, armour, info, settings));
        body.Recalculate(info);
        PinMandibles(body, living, info);
        if (carapaceKg > 0 && (outlineUsed == null || !outlineUsed.Equals(body.Layout!.ArmorOutlineM)))
            body.Armor = (armour, Thickness(body, carapaceKg, armour, info, settings));

        // Each living part takes its body slot id.
        for (int row = 0; row < living.Count; row++)
            living[row].SlotId = ShipFactory.SlotIdFor(body.Components, row, 0);
        instances.ReKeySlots();

        if (!creature.TryGetDataBlob<ShipInfoDB>(out var shipInfo)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        if (!ReferenceEquals(shipInfo.Design, body))
            shipInfo.SetDesign(body);

        // Q10: when the outline changed, every new plate starts at the old plates' average health.
        if (oldPlates != null && outlineBefore != null && !outlineBefore.Equals(body.Layout!.ArmorOutlineM))
        {
            float mean = oldPlates.Count > 0 ? oldPlates.Values.Average() : 1f;
            ShipArmor.RestoreAllArmorPlates(creature);
            if (mean < 1f)
                foreach (var plate in PlateHealth(creature).Keys)
                    ShipArmor.SetArmorPlateHealth(creature, plate, mean);
        }

        ThrumbroodGrowth.UpdateMass(creature, db, settings);
        db.OrganMassAtLastStep_kg = db.OrganMass_kg;
        db.StepsTaken++;
        ThrumbroodWeapons.Wire(creature);
    }

    /// <summary>Gap (m) between the mandibles and the part behind them.</summary>
    const double MandibleGapM = 0.5;

    /// <summary>
    /// Slice C: the mandibles go fore. Unless they already lead on the centreline, their slot is pinned at the nose, ahead of every
    /// other part, and the body is laid out round them again.
    /// </summary>
    static void PinMandibles(ShipDesign body, List<ComponentInstance> living, FactionInfoDB info)
    {
        int row = living.FindIndex(p => p.Design.HasAttribute<ThrumbroodMandiblesAtb>());
        if (row < 0 || body.Layout == null)
            return;
        string slot = ShipFactory.SlotIdFor(body.Components, row, 0);
        var mandibles = body.Layout.Find(slot);
        if (mandibles == null)
            return;
        var others = body.Layout.Slots.Where(s => s.SlotId != slot).ToList();
        if (others.Count == 0)
            return;
        double front = others.Max(s => s.RectM.MaxX);
        if (mandibles.RectM.MinX >= front && Math.Abs(mandibles.RectM.Centre.Y) < 1e-6)
            return;
        double length = mandibles.RotationDeg % 180 == 0 ? mandibles.RectM.Length : mandibles.RectM.Width;
        if (body.PinSlot(slot, front + MandibleGapM + length / 2, 0, mandibles.RotationDeg))
            body.Recalculate(info);
    }

    /// <summary>
    /// The armour thickness (mm) that holds <paramref name="carapaceKg"/> of chitin round the body's current outline: the plates' mass
    /// in the damage scene is the outline's perimeter × thickness × slice depth × density. 0 with no carapace; otherwise within the
    /// settings' floor and cap. Before the first layout the floor.
    /// </summary>
    static float Thickness(ShipDesign body, double carapaceKg, Pulsar4X.Blueprints.ArmorBlueprint armour, FactionInfoDB info, ThrumbroodSettings settings)
    {
        if (!(carapaceKg > 0))
            return 0f;
        var layout = body.Layout;
        double density = ShipDesign.ArmorDensity(armour, info.Data.CargoGoods, ShipDesignLayout.DataFor(info));
        double perimeter = 0;
        if (layout != null)
        {
            var v = layout.ArmorOutlineM.Vertices;
            for (int i = 0; i < v.Count; i++)
            {
                var p = v[i];
                var q = v[(i + 1) % v.Count];
                perimeter += Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
            }
        }
        double area = perimeter * (layout?.SliceDepthM ?? 0);
        double mm = area > 0 && density > 0 ? carapaceKg / (area * density) * 1000 : settings.CarapaceThicknessFloor_mm;
        return (float)Math.Clamp(mm, settings.CarapaceThicknessFloor_mm, settings.CarapaceThicknessCap_mm);
    }

    /// <summary>
    /// Every armour plate of the creature's body, as its saved layout places them, with its health (1 when whole). Read from the body
    /// design, not the ship: an organ that grew in since the last step is not in that layout yet.
    /// </summary>
    static Dictionary<string, float> PlateHealth(Entity creature)
        => Plates(creature).ToDictionary(p => p.Id, p => ShipArmor.GetArmorPlateHealth(creature, p.Id));

    /// <summary>The body's armour plates and their mass (kg), from its saved layout; empty before the first step or with no carapace.</summary>
    internal static List<(string Id, double MassKg)> Plates(Entity creature)
    {
        var body = BodyOf(creature);
        if (body == null || !(body.Armor.thickness > 0))
            return new List<(string, double)>();
        return ShipSceneBuilder.BuildForDesign(body, creature.Manager!.Game.StartingGameData)!.Slices.SelectMany(s => s.Blocks)
            .Where(b => b.Contents == Pulsar4X.Damage.Abstractions.BlockContents.Armor)
            .GroupBy(b => b.SlotId)
            .Select(g => (g.Key, g.Sum(b => b.MassKg)))
            .ToList();
    }
}
