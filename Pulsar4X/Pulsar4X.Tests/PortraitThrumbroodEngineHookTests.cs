using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Fleets;
using Pulsar4X.Ships;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Tests;

/// <summary>
/// docs/plans/thrumbrood.md section 11: a Thrumbrood creature is its own captain, so every captain portrait the
/// projector gives for it (ShipView, ShipSnapshot, the flagship's FleetSnapshot) is the creature, and matches
/// PortraitIdentity.Thrumbrood. Ships of other factions keep their captain, or the empty chair.
/// </summary>
[TestFixture]
[NonParallelizable]
public class PortraitThrumbroodEngineHookTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    [Test]
    public void ACreature_IsItsOwnCaptain_OnEveryCaptainView()
    {
        var created = GameSetup.NewFromScenario("Data", EarlyTech, 1801);
        var game = created.Game;
        var brood = ThrumbroodFactory.CreateFaction(game);
        var queen = ThrumbroodFactory.SeedQueen(brood, created.Body);
        var larva = ThrumbroodFactory.SpawnLarva(brood, created.Body);
        if (!larva.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        thrumbroodDB.Stage = 7;

        var fleet = FleetFactory.Create(created.Body.Manager, brood.Id, "Brood");
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        fleetDB.SetParent(brood);
        fleetDB.AddChild(queen);
        fleetDB.AddChild(larva);
        fleetDB.FlagShipID = queen.Id;

        var projector = new GameProjector(game);
        var queenView = projector.ProjectEntity(queen, brood.Id).GetView<ShipView>()!;
        var larvaView = projector.ProjectEntity(larva, brood.Id).GetView<ShipView>()!;
        Assert.That((queenView.CommanderPortraitSeed, queenView.CommanderPortraitRole, queenView.CommanderPortraitSpecies),
            Is.EqualTo((queen.Id, "queen", "thrumbrood")));
        Assert.That((larvaView.CommanderPortraitSeed, larvaView.CommanderPortraitRole, larvaView.CommanderPortraitSpecies),
            Is.EqualTo((larva.Id, "stage-7", "thrumbrood")));
        Assert.That(PortraitIdentity.Commander(queenView), Is.EqualTo(PortraitIdentity.Thrumbrood(queen.Id, 1, true)));
        Assert.That(PortraitIdentity.Commander(larvaView), Is.EqualTo(PortraitIdentity.Thrumbrood(larva.Id, 7, false)));

        var snapshot = projector.ProjectFleetHierarchy(brood.Id).Fleets.Single(f => f.Id == fleet.Id);
        Assert.That(PortraitIdentity.Commander(snapshot), Is.EqualTo(new PortraitRef(queen.Id, "queen", "thrumbrood")),
            "the fleet's flagship captain is the queen herself");
        Assert.That(snapshot.CommanderId, Is.Null, "a creature has no commander entity");
        var larvaSnapshot = snapshot.Ships.Single(s => s.Id == larva.Id);
        Assert.That(PortraitIdentity.Commander(larvaSnapshot), Is.EqualTo(new PortraitRef(larva.Id, "stage-7", "thrumbrood")));
        Assert.That(PortraitIdentity.Commander(snapshot.Ships.Single(s => s.Id == queen.Id)),
            Is.EqualTo(PortraitIdentity.Thrumbrood(queen.Id, 1, true)));

        // The stage is re-read on every projection, clamped to 1..12 as the client does.
        foreach (int stage in new[] { 1, 2, 6, 11, 12, 0, -3, 13, 40 })
        {
            if (!larva.TryGetDataBlob<ThrumbroodDB>(out var larvaThrumbroodDB)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
            larvaThrumbroodDB.Stage = stage;
            var view = projector.ProjectEntity(larva, brood.Id).GetView<ShipView>()!;
            var ship = projector.ProjectFleetHierarchy(brood.Id).Fleets.Single(f => f.Id == fleet.Id).Ships.Single(s => s.Id == larva.Id);
            var expected = PortraitIdentity.Thrumbrood(larva.Id, stage, false);
            Assert.That(PortraitIdentity.Commander(view), Is.EqualTo(expected), $"ShipView, stage {stage}");
            Assert.That(PortraitIdentity.Commander(ship), Is.EqualTo(expected), $"ShipSnapshot, stage {stage}");
        }
        if (!larva.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB2)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        thrumbroodDB2.Stage = 40;
        Assert.That(projector.ProjectEntity(larva, brood.Id).GetView<ShipView>()!.CommanderPortraitRole, Is.EqualTo("stage-12"));
    }

    [Test]
    public void AnOrdinaryShip_KeepsItsCaptain_OrTheEmptyChair()
    {
        // Warp Tech: Early Tech's Starship I starts with her captain ashore (19 Dec 2026), so no ship there has one.
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 1801);
        var game = created.Game;
        int factionId = created.Faction.Id;
        var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .First(e => e.FactionOwnerID == factionId && (e.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).CommanderID >= 0);
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(ship.Manager!.TryGetGlobalEntityById(info.CommanderID, out var captain), Is.True);

        var projector = new GameProjector(game);
        var view = projector.ProjectEntity(ship, factionId).GetView<ShipView>()!;
        Assert.That((view.CommanderPortraitSeed, view.CommanderPortraitRole, view.CommanderPortraitSpecies),
            Is.EqualTo((Pulsar4X.People.Portraits.SeedOf(captain), PortraitRoles.Captain,
                        Pulsar4X.People.Portraits.PackFor(captain, factionId))));
        Assert.That(view.CommanderPortraitSpecies, Is.Not.EqualTo("thrumbrood"));

        info.CommanderID = -1;
        var empty = projector.ProjectEntity(ship, factionId).GetView<ShipView>()!;
        Assert.That((empty.CommanderPortraitSeed, empty.CommanderPortraitRole, empty.CommanderPortraitSpecies),
            Is.EqualTo((0, "", "")));
    }
}
