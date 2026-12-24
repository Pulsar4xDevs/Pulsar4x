using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Salvage;
using Pulsar4X.Storage;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Salvage;

/// <summary>
/// The player's path to salvage (docs/plans/wrecks-salvage-spec.md): the views a faction gets of wrecks, lifeboats and crates, the
/// collect and salvage commands through the translator, and the entity card's wording (SalvageUi).
/// </summary>
[TestFixture]
[NonParallelizable]
public class SalvageApiTests : SalvageTestBase
{
    [Test]
    public void TheOwner_SeesItsWreck_AndItsLifeboats_WithWhatIsLeft()
    {
        var wreck = WreckByBridge(NewShip(_faction, "Ajax"));
        var other = NewShip(_faction, "Bounty", 200);
        int crew = ShipCrew.CrewAboard(other);
        Destroy(other, Power(other));
        var projector = new GameProjector(_game);

        var view = projector.ProjectEntity(wreck, _faction.Id).GetView<WreckView>();
        Assert.That(view, Is.Not.Null);
        if (!wreck.TryGetDataBlob<WreckDB>(out var db)) throw new KeyNotFoundException(nameof(WreckDB));
        Assert.That(view!.FormerShipName, Is.EqualTo("Ajax"));
        Assert.That(view.IntactParts + view.BrokenParts, Is.EqualTo(db.Parts.Count));
        Assert.That(view.BrokenParts, Is.EqualTo(1), "the bridge");
        Assert.That(view.HullIntegrity, Is.EqualTo(1).Within(1e-9));
        Assert.That(view.HullClaimable, Is.True);
        Assert.That(view.CrewAboard, Is.EqualTo(db.CrewAboard));
        Assert.That(view.MassKg, Is.EqualTo(Wrecks.MassKg(wreck)));
        Assert.That(SalvageUi.IsSalvage(projector.ProjectEntity(wreck, _faction.Id)), Is.True);

        var boat = projector.ProjectEntity(Lifeboats().Single(), _faction.Id).GetView<LifeboatView>();
        Assert.That(boat, Is.Not.Null);
        Assert.That(boat!.Crew, Is.EqualTo(crew));
        Assert.That(boat.FactionId, Is.EqualTo(_faction.Id));
    }

    [Test]
    public void CollectCargo_NeedsAShuttlebay_AndACrateOrAWreck()
    {
        var hauler = NewShip(_faction, "Hauler");
        var ore = _info.Data.CargoGoods.GetAll().Values.Where(c => c.CargoTypeID == General && c.MassPerUnit > 0 && c.VolumePerUnit > 0).OrderBy(c => c.ID).First();
        if (!hauler.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(ore, 500);
        Destroy(hauler, Parts(hauler, d => d.TryGetAttribute<CargoStorageAtb>(out var a) && a.StoreTypeID == General).Single());
        var crate = _sol.GetAllEntitiesWithDataBlob<CargoCrateDB>().First();
        var crateView = new GameProjector(_game).ProjectEntity(crate, _faction.Id).GetView<CrateView>();
        Assert.That(crateView, Is.Not.Null);
        if (!crate.TryGetDataBlob<CargoCrateDB>(out var cargoCrateDB)) throw new KeyNotFoundException(nameof(CargoCrateDB));
        Assert.That(crateView!.ExpiresAt, Is.EqualTo(cargoCrateDB.CreatedAt.AddDays(WreckRules.CrateLifetimeDays)));

        var translator = new CommandTranslator(_game);
        var plain = NewShip(_faction, "Plain", 100);
        Assert.That(translator.Translate(_faction, plain, new CollectCargoCommand(plain.Id, crate.Id)).RejectionReason, Is.EqualTo(SalvageOps.NoShuttlebay));
        var collector = NewShip(_faction, "Collector", 100);
        collector.AddComponent(new ComponentInstance(_shuttlebay));
        Assert.That(translator.Translate(_faction, collector, new CollectCargoCommand(collector.Id, _earth.Id)).Accepted, Is.False, "a planet is not a crate");

        var result = translator.Translate(_faction, collector, new CollectCargoCommand(collector.Id, crate.Id));

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(collector.HasDataBlob<CargoTransferDB>() || (collector.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB) ? actionQueueDB : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.Count > 0, Is.True, "a transfer is under way");
    }

    [Test]
    public void SalvageCommands_StartAndStopAJob_AndSayWhyWhenRefused()
    {
        var wreck = WreckByBridge(NewShip(_faction, "Ajax"));
        var salvor = NewShip(_faction, "Salvor", 100);
        var translator = new CommandTranslator(_game);
        var projector = new GameProjector(_game);

        Assert.That(translator.Translate(_faction, salvor, new SalvageCommand(salvor.Id, SalvageAction.Salvage, wreck.Id)).RejectionReason,
            Is.EqualTo(SalvageOps.NoSalvageModule));

        salvor.AddComponent(new ComponentInstance(DesignFrom(_faction, "salvage-module", "Salvager")));
        var started = translator.Translate(_faction, salvor, new SalvageCommand(salvor.Id, SalvageAction.Salvage, wreck.Id));
        Assert.That(started.Accepted, Is.True, started.RejectionReason);
        var job = projector.ProjectEntity(salvor, _faction.Id).GetView<SalvageJobView>();
        Assert.That(job, Is.Not.Null);
        Assert.That(job!.WreckId, Is.EqualTo(wreck.Id));
        Assert.That(SalvageUi.JobText(job), Does.StartWith("Salvaging Wreck of Ajax"));

        Assert.That(translator.Translate(_faction, salvor, new SalvageCommand(salvor.Id, SalvageAction.StopSalvage, 0)).Accepted, Is.True);
        Assert.That(projector.ProjectEntity(salvor, _faction.Id).GetView<SalvageJobView>(), Is.Null);
    }

    [Test]
    public void AForeignPart_IsListed_AndStudiedByCommand()
    {
        var rival = Rival();
        var lab = NewShip(rival, "Lab", 100);
        AddHold(lab, 5_000);
        var surveyor = _design.Components.Select(c => c.design).Single(d => d.HasAttribute<Pulsar4X.GeoSurveys.GeoSurveyAtb>());
        var part = new ComponentInstance(surveyor);
        if (!lab.TryGetDataBlob<CargoStorageDB>(out var labCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        labCargoStorageDB.AddCargoByUnit(part, 1);
        var projector = new GameProjector(_game);

        var row = projector.ProjectEntity(lab, rival.Id).GetView<ForeignPartsView>()!.Parts.Single();
        Assert.That(row.ComponentId, Is.EqualTo(part.ID));
        Assert.That(row.Refusal, Is.Null);
        Assert.That(projector.ProjectEntity(NewShip(_faction, "Own", 200), _faction.Id).GetView<ForeignPartsView>(), Is.Null, "own parts are not listed");

        var result = new CommandTranslator(_game).Translate(rival, lab, new SalvageCommand(lab.Id, SalvageAction.Study, part.ID));

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(projector.ProjectEntity(lab, rival.Id).GetView<ForeignPartsView>(), Is.Null, "studying destroyed it");
    }

    [Test]
    public void TheCard_SaysWhyAHullCannotBeClaimed()
    {
        var view = new WreckView("Ajax", "Raptor", 1, default, 1000, 0.59, 3, 2, 0, 0, 0, false);
        Assert.That(SalvageUi.ClaimNote(view), Does.Contain("too broken"));
        Assert.That(SalvageUi.ClaimNote(view with { HullIntegrity = 0.6 }), Is.Null);
        Assert.That(SalvageUi.ClaimNote(view with { HullIntegrity = 1, Organic = true }), Does.Contain("creature"));
        Assert.That(SalvageUi.WreckTitle(view with { Organic = true }), Does.StartWith("Body of Ajax"));
        Assert.That(SalvageUi.WreckState(view with { CrewAboard = 4, Heat = 0.8 }), Is.EqualTo("Crew aboard 4  ·  hot"));
    }
}
