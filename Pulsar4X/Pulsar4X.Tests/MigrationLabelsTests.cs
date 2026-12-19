using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Migration labels 1220: colonists in a hold and the migration offers in a market book say what they are, in the same
/// words everywhere (<see cref="MigrationLabels"/>), and the tutorial has a step that explains how colonists move.
/// </summary>
[TestFixture]
public class MigrationLabelsTests
{
    static MarketGoodView Good(bool relocation)
        => new("7", "Humans", 0, 0, relocation ? 0 : 5, 0, relocation ? 1200 : 0, 0, relocation, relocation ? "1200 leaving for Luna" : "");

    [Test]
    public void AMigrationOffer_IsTaggedAsColonists_AnOrdinaryGoodIsNot()
    {
        Assert.That(MigrationLabels.ListingName(Good(true)), Is.EqualTo("Humans [Colonists]"));
        Assert.That(MigrationLabels.ListingName(Good(false)), Is.EqualTo("Humans"));
    }

    [Test]
    public void TheOfferTooltip_SaysColonistsNotFreight_AndWhatMovesThem()
    {
        string tip = MigrationLabels.ListingTooltip;
        Assert.That(tip, Does.StartWith("Migration offer: colonists, not freight."));
        Assert.That(tip, Does.Contain("Logistics Office"));
        Assert.That(tip, Does.Contain("Passenger Quarters"));
        Assert.That(tip, Does.Contain("Trade order"));
        Assert.That(tip, Does.Contain("same system"));
        Assert.That(MigrationLabels.CargoDescription, Does.Contain("not ordinary freight"));
        Assert.That(MigrationLabels.MarketTabNote, Does.Contain("Shipping tab"));
    }

    [Test]
    public void ColonistsAboard_AreProjectedAsColonists_AndThePickerOffersThatCategory()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        var (game, faction) = (created!.Value.game, created.Value.faction);
        var info = faction.GetDataBlob<FactionInfoDB>();
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var mars = NameLookup.GetFirstEntityWithName(sol, "Mars");
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Freighter");
        design.GetOrCreateLayout(game.StartingGameData);
        var ship = ShipFactory.CreateShip(design, faction, new Vector3(mars.GetDataBlob<MassVolumeDB>().RadiusInM + 250_000, 0, 0), mars, "Freighter");
        var people = new SpeciesCargo(info.Species[0]);
        Assert.That(ship.GetDataBlob<CargoStorageDB>().AddCargoByUnit(people, 50), Is.EqualTo(50));

        var cargo = new GameProjector(game).ProjectEntity(ship, faction.Id).GetView<CargoStorageView>();
        Assert.That(cargo, Is.Not.Null);
        var row = cargo!.Stores.SelectMany(s => s.Items).Single(i => i.Name == people.Name);
        Assert.That(row.ItemKind, Is.EqualTo(MigrationLabels.CargoKind));
        Assert.That(row.Description, Is.EqualTo(MigrationLabels.CargoDescription));
        Assert.That(MigrationLabels.IsColonists(row), Is.True);
        Assert.That(cargo.Stores.SelectMany(s => s.Items).Where(i => i.Name != people.Name).Any(MigrationLabels.IsColonists), Is.False,
            "nothing else in the hold is tagged");
        Assert.That(MoveGoodsCargoUi.Categories(MoveGoodsCargoUi.Rows(cargo)), Has.Member("Colonists"));
    }

    [Test]
    public void TheTutorial_HasAMigrationStep_AfterTheDropPods_BeforeTheEnd()
    {
        var ids = TutorialDirector.Steps.Select(s => s.Id).ToList();
        int step = ids.IndexOf("migration");
        Assert.That(step, Is.EqualTo(ids.IndexOf("cargo-drop-pods") + 1));
        Assert.That(ids.IndexOf("done"), Is.EqualTo(step + 1), "the close still comes last");

        var migration = TutorialDirector.Steps[step];
        Assert.That(migration.Speaker, Is.EqualTo(CommsSpeakerRole.Captain));
        Assert.That(migration.Focus, Is.EqualTo(TutorialFocus.TutorialShip));
        Assert.That(migration.Trigger, Is.EqualTo(TutorialTrigger.Acknowledge), "it explains, it does not wait on an action");
        Assert.That(migration.Body, Does.Contain("not freight to load by hand").And.Contain("migration offers"));
        Assert.That(migration.Body, Does.Contain("Logistics Office").And.Contain("room").And.Contain("same system"));
        Assert.That(migration.Body, Does.Contain("Passenger Quarters").And.Contain("Trade order").And.Contain("trading partner"));
        Assert.That(migration.Body, Does.Contain("Shipping tab").And.Contain(MigrationLabels.Badge));
        Assert.That(migration.Targets, Does.EndWith("colony-tab:Shipping"));
    }
}
