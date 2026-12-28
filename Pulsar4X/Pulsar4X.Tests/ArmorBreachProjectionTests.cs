using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests;

/// <summary>
/// On the Sol Flashpoint ships: armour plate ids from the outline match the plates the damage scene builds, and a destroyed
/// component's external parts drop out of the ship's view while an intact ship keeps its design's shared parts array.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ArmorBreachProjectionTests
{
    [Test, Timeout(600_000)]
    public void PlateIdsMatchTheScene_AndDestroyedExternalPartsDropOutOfTheView()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        created.Game.Settings.EnforceSingleThread = true;
        created.System.IncrementExternalObserver(true);
        var game = created.Game;
        var system = created.System;
        var projector = new Pulsar4X.Engine.Api.GameProjector(game);
        var medina = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.DebuggerDisplay.Contains("OPAS Medina"));
        int faction = medina.FactionOwnerID;

        // 1. The outline's plate ids are the scene's armour blocks (ids and the stretch of outline each lines).
        int compared = 0;
        foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
        {
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            var design = shipInfoDB.Design;
            var outline = design?.Layout?.ArmorOutlineM;
            if (outline == null || design!.Armor.type == null || design.Armor.thickness <= 0)
                continue;
            var scene = ShipSceneBuilder.Build(ship);
            var slice = scene.Slices.Single();
            if (slice.ArmorOutlineM.Count != outline.Vertices.Count)
                continue;   // the scene had to lay the ship out afresh
            var sceneIds = slice.Blocks.Where(b => b.Contents == BlockContents.Armor).Select(b => b.SlotId).OrderBy(s => s, StringComparer.Ordinal).ToList();
            var plates = ShipArmorBreaches.Plates(outline, BayDoorSpans.Of(design.Layout!, ShipDesignLayout.SlotInputs(design, game.StartingGameData),
                ShipDesignLayout.StyleFor(design).ArmorClearanceM));
            Assert.That(plates.Select(p => p.Id).OrderBy(s => s, StringComparer.Ordinal), Is.EqualTo(sceneIds), $"{ship.DebuggerDisplay}: plate ids");
            foreach (var plate in plates)
            {
                var block = slice.Blocks.Single(b => b.SlotId == plate.Id);
                double mx = (plate.X0 + plate.X1) / 2, my = (plate.Y0 + plate.Y1) / 2;
                Assert.That(block.BoundsM.X - 1e-6, Is.LessThanOrEqualTo(mx), plate.Id);
                Assert.That(mx, Is.LessThanOrEqualTo(block.BoundsM.X + block.BoundsM.Width + 1e-6), plate.Id);
                Assert.That(block.BoundsM.Y - 1e-6, Is.LessThanOrEqualTo(my), plate.Id);
                Assert.That(my, Is.LessThanOrEqualTo(block.BoundsM.Y + block.BoundsM.Height + 1e-6), plate.Id);
            }
            compared++;
        }
        Assert.That(compared, Is.GreaterThan(0), "some ship has armour plates to compare");

        // 2. Intact ships: no breaches, the design's shared parts array, every part tied to a layout slot.
        var intact = projector.ProjectSystem(system, faction);
        var medinaView = intact.Entities.Single(e => e.Id == medina.Id).GetView<ShipView>()!;
        Assert.That(medinaView.ArmorBreaches, Is.Null, "no damaged plates, nothing carried");
        var allParts = medinaView.ExternalParts!;
        Assert.That(allParts, Is.Not.Empty);
        if (!medina.TryGetDataBlob<ShipInfoDB>(out var medinaShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        var layout = medinaShipInfoDB.Design!.Layout!;
        Assert.That(allParts.All(p => layout.Find(p.SlotId) != null), Is.True, "each external part names its layout slot");
        var again = projector.ProjectSystem(system, faction).Entities.Single(e => e.Id == medina.Id).GetView<ShipView>()!;
        Assert.That(ReferenceEquals(again.ExternalParts, allParts), Is.True, "intact: the shared array");

        // 3. Blow off Medina's nose sensor if she has one outside the hull, else any part that shows.
        var target = allParts.FirstOrDefault(p => p.Kind == ExternalPartKind.Sensor) ?? allParts.First();
        string slotId = target.SlotId;
        int removedParts = allParts.Count(p => p.SlotId == slotId);
        if (!medina.TryGetDataBlob<ComponentInstancesDB>(out var parts)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(parts.BySlot.ContainsKey(slotId), Is.True);
        var kill = new DamageResult(DamageStatus.Completed, "test",
            new[] { new ComponentDamage(slotId, 1f, 0f, true) }, Array.Empty<Breach>(), Array.Empty<DebrisBody>());
        DamageResultApplier.Apply(medina, kill);
        Assert.That(parts.BySlot.ContainsKey(slotId), Is.False, "the component is gone");

        var after = projector.ProjectSystem(system, faction).Entities.Single(e => e.Id == medina.Id).GetView<ShipView>()!;
        Assert.That(after.ExternalParts, Has.Count.EqualTo(allParts.Count - removedParts));
        Assert.That(after.ExternalParts!.Any(p => p.SlotId == slotId), Is.False, "the blown-off part is not drawn");
        Assert.That(after.ExternalParts!.All(p => allParts.Contains(p)), Is.True, "the rest are the very same parts");
        Assert.That(ReferenceEquals(after.ExternalParts, allParts), Is.False);
        var afterAgain = projector.ProjectSystem(system, faction).Entities.Single(e => e.Id == medina.Id).GetView<ShipView>()!;
        Assert.That(ReferenceEquals(afterAgain.ExternalParts, after.ExternalParts), Is.True, "same loss, same array, so the snapshot does not change tick to tick");
        Assert.That(ReferenceEquals(afterAgain.HullOutlineM, medinaView.HullOutlineM), Is.True);

        // The design's shared array itself is untouched, and a sister ship of the design still has all her parts.
        var sister = system.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .FirstOrDefault(s => s.Id != medina.Id && ReferenceEquals((s.TryGetDataBlob<ShipInfoDB>(out var sShipInfoDB) ? sShipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design?.Layout, layout));
        if (sister != null)
        {
            var sisterParts = projector.ProjectSystem(system, sister.FactionOwnerID).Entities.SingleOrDefault(e => e.Id == sister.Id)?.GetView<ShipView>()?.ExternalParts;
            if (sisterParts != null)
                Assert.That(ReferenceEquals(sisterParts, allParts), Is.True, "an intact sister keeps the shared array");
        }
        // 4. Persisted armour plate damage (ShipArmorDamageDB) flows into ShipView.ArmorBreaches, is cached across projections, and clears on repair.
        var firstPlate = ShipArmorBreaches.Plates(layout.ArmorOutlineM!, Array.Empty<BayDoorSpan>()).First();
        ShipArmor.SetArmorPlateHealth(medina, firstPlate.Id, 0f);
        var breached = projector.ProjectSystem(system, faction).Entities.Single(e => e.Id == medina.Id).GetView<ShipView>()!;
        Assert.That(breached.ArmorBreaches, Is.Not.Null.And.Length.EqualTo(1));
        Assert.That(breached.ArmorBreaches![0].Health, Is.EqualTo(0f));
        var breachedAgain = projector.ProjectSystem(system, faction).Entities.Single(e => e.Id == medina.Id).GetView<ShipView>()!;
        Assert.That(ReferenceEquals(breachedAgain.ArmorBreaches, breached.ArmorBreaches), Is.True, "unchanged breaches keep the same array");
        ShipArmor.RestoreAllArmorPlates(medina);
        var repaired = projector.ProjectSystem(system, faction).Entities.Single(e => e.Id == medina.Id).GetView<ShipView>()!;
        Assert.That(repaired.ArmorBreaches, Is.Null, "repaired armour clears breaches");

        TestContext.Out.WriteLine($"{medinaView.DesignName}: {allParts.Count} external parts, {removedParts} of slot {slotId} ({target.Kind}) removed -> {after.ExternalParts!.Count}; plates compared on {compared} ship(s)");
    }
}
