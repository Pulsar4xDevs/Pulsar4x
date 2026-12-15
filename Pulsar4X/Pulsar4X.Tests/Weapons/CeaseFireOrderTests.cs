using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Cease fire on each fire control of a ship that is firing: the first stands the ship's weapons down and removes its
/// <see cref="GenericFiringWeaponsDB"/>; the next ones must not throw because it is gone (found by the dev autotest).
/// </summary>
[TestFixture]
public class CeaseFireOrderTests
{
    [Test]
    public void CeaseFire_OnEveryFireControlOfAFiringShip_DoesNotThrow()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint.MCRN", 12345);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        var ship = created.System.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Where(s => s.HasDataBlob<GenericFiringWeaponsDB>())
            .First(s => s.GetDataBlob<ComponentInstancesDB>().BySlot.Values.Count(c => c.HasAblity<FireControlAbilityState>()) >= 2);
        var fireControls = ship.GetDataBlob<ComponentInstancesDB>().BySlot.Values.Where(c => c.HasAblity<FireControlAbilityState>()).ToList();

        foreach (var fc in fireControls)
            Assert.DoesNotThrow(() => SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.UniqueID,
                SetOpenFireControlOrder.FireModes.CeaseFire), ship.GetDataBlob<NameDB>().DefaultName);

        Assert.That(ship.HasDataBlob<GenericFiringWeaponsDB>(), Is.False);
        Assert.That(fireControls.All(fc => !fc.GetAbilityState<FireControlAbilityState>().IsEngaging), Is.True);
    }
}
