using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The Early Tech tutorial past the survey order, on a fresh quickstart per test (the steps move the clock and change the
/// faction): the survey finishing hands over to seating a captain, the captain then speaks; a saved cargo design, a cargo
/// ship (built, or Starship I refit at Earth), Colonize, a Prefab Warehouse design of the player's own, a queued job for
/// it and, last, a refuel order each finish their step.
/// </summary>
[TestFixture]
[NonParallelizable]
public class TutorialEarlyTechFlowTests
{
    Game _game = null!;
    Entity _player = null!;
    EngineGameServer _server = null!;
    PlayerSession _session;

    [SetUp]
    public void CreateGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _game = created.game;
        _game.Settings.EnforceSingleThread = true;
        _player = created.faction;
        _server = new EngineGameServer(_game);
        var connect = _server.Connect(new ConnectRequest { FactionId = _player.Id });
        Assert.That(connect.Success, Is.True, connect.FailureReason);
        _session = connect.Session;
    }

    [TearDown]
    public void Dispose() => _server.Dispose();

    CommandResult Submit(GameCommand command) => _server.SubmitCommand(_session, command);

    CommsSnapshot Projected() => new GameProjector(_game).ProjectComms(_player.Id);

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    Entity Earth => Info.Colonies.First(c => c.IsValid);

    CommsMessageSnapshot Message(string stepId) => Projected().Messages.Single(m => m.TutorialStepId == stepId);

    void RunTo(string stepId)
    {
        Assert.That(Submit(new StartTutorialCommand(_player.Id)).Accepted, Is.True);
        while (Projected().TutorialStepId is { } current && current != stepId)
            Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, current)).Accepted, Is.True, current);
        Assert.That(Projected().TutorialStepId, Is.EqualTo(stepId));
    }

    void Step(TimeSpan length)
    {
        _game.TimePulse.TimeStep(Now + length);
        _game.TimePulse.WaitUntilStopped();
        Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
    }

    [Test, Timeout(300000)]
    public void SurveyFinished_ThenTheColonyHeadAsksForACaptain_ThenTheCaptainLeadsToTheEnd()
    {
        var ship = TutorialDirector.TutorialShip(_player)!;
        var moon = TutorialDirector.HomeMoon(_player)!;
        RunTo("survey");
        var order = Submit(new GeoSurveyCommand(ship.Id, moon.Id));
        Assert.That(order.Accepted, Is.True, order.RejectionReason);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("time"));

        // The captainless Starship flies the plotted trip and survey; the step waits for the survey, not the clock.
        var start = Now;
        while (!(moon.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB) ? geoSurveyableDB : throw new KeyNotFoundException(nameof(GeoSurveyableDB))).HasLevel(_player.Id, 1) && Now < start + TimeSpan.FromDays(200))
        {
            Assert.That(TutorialDirector.Current(FactionComms.Of(_player))!.Id, Is.EqualTo("time"));
            Step(TimeSpan.FromDays(5));
            TutorialDirector.Check(_player, Now);
        }
        if (!moon.TryGetDataBlob<GeoSurveyableDB>(out var moonGeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(moonGeoSurveyableDB.HasLevel(_player.Id, 1), Is.True, "the captainless survey of Luna finishes");
        Assert.That(Projected().TutorialStepId, Is.EqualTo("captain"), "the finished survey hands over to seating a captain");

        var comms = Projected();
        var captainStep = Message("captain");
        Assert.That(captainStep.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Administrator), "the Colony Head asks for the captain");
        Assert.That(captainStep.SpeakerEntityId, Is.GreaterThanOrEqualTo(0));
        Assert.That(comms.TutorialTargets, Does.Contain("captain-seat:" + ship.Id).And.EndWith("assign-confirm"));

        // She is at Luna now, outside the reach of Earth's yard: the refit path has to bring her home first.
        Assert.That(LocalConstructionProcessor.InTransferRange(Earth, ship), Is.False, "Earth's yard does not reach Starship I at Luna");

        var officer = Info.Commanders.First(c => (c.TryGetDataBlob<CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).Type == Pulsar4X.DataStructures.CommanderTypes.Navy
            && (c.TryGetDataBlob<CommanderDB>(out var cCommanderDB) ? cCommanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).AssignedTo < 0);
        Assert.That(Submit(new AssignCaptainCommand(ship.Id, officer.Id)).Accepted, Is.True);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("design"), "seating the captain finishes the step; the ship design comes next");

        // From here the captain speaks.
        var design = Message("design");
        Assert.That(design.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Captain));
        Assert.That(design.SpeakerEntityId, Is.EqualTo(officer.Id), "Starship I's new captain");
        Assert.That(design.SpeakerTitle, Does.Contain("Starship I"));
        Assert.That(Projected().TutorialTargets, Is.EqualTo("function:Design > design-new:ship-design > shipdesign-save"));
        Assert.That(TutorialDirector.Check(_player, Now), Is.False, "no starting design carries cargo");
        var starship = Info.ShipDesigns["early-ship-design-starship"];
        var components = starship.Components.Select(c => new ShipComponentCount(c.design.UniqueID, c.count)).ToList();
        components.Add(new ShipComponentCount("default-design-cargo-hold-1t", 1));
        components.Add(new ShipComponentCount("default-design-crew-quarters-1", 1)); // a berth for the hold's crew
        var saved = Submit(new SaveShipDesignCommand(_player.Id, null, "Starship Cargo", components,
            starship.Armor.type.UniqueID, starship.Armor.thickness, false));
        Assert.That(saved.Accepted, Is.True, saved.RejectionReason);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("build"), "saving a cargo design finishes the step");

        TutorialDirector.ShipyardLine(_player, out var yardLineId);
        Assert.That(Projected().TutorialTargets, Does.Contain("production-new-job:" + yardLineId).And.Contain("production-refit:" + yardLineId));
        Assert.That(Message("build").Body, Does.Contain("Ship Yard").And.Contain("Move to").And.Not.Contain("{"));
        var refitAtLuna = Submit(new QueueShipRefitCommand(Earth.Id, yardLineId, ship.Id, Array.Empty<int>(), Array.Empty<int>()));
        Assert.That(refitAtLuna.Accepted, Is.False);
        Assert.That(refitAtLuna.RejectionReason, Does.Contain(ShipRefitJob.OutOfRange), "as the step says: a refit waits until she is home");
        Assert.That(TutorialDirector.Check(_player, Now), Is.False, "the design alone does not finish the build step");
        // What a finished build job leaves: a new ship of the design at Earth (the job itself is the shipyard's, tested elsewhere).
        var cargoDesign = Info.ShipDesigns.Values.Single(d => d.Name == "Starship Cargo");
        Assert.That(cargoDesign.CrewBerths, Is.GreaterThanOrEqualTo(cargoDesign.CrewReq), "the added berth covers the hold's crew");
        Assert.That(cargoDesign.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>()), Is.False, "no shuttle bay needed");
        if (!Earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        ShipFactory.CreateShip(cargoDesign, _player, colonyInfoDB.PlanetEntity, "Starship II");
        Assert.That(TutorialDirector.Check(_player, Now), Is.True, "a newly built cargo ship finishes the step");
        Assert.That(Projected().TutorialStepId, Is.EqualTo("colonise"), "the colony comes after the ship that can carry for it");

        var colonise = Message("colonise");
        Assert.That(colonise.SpeakerEntityId, Is.EqualTo(officer.Id));
        Assert.That(colonise.Title, Is.EqualTo("Colonise Luna"));
        Assert.That(Projected().TutorialTargets, Does.EndWith("card-colonize:" + moon.Id));
        Assert.That(Submit(new CreateColonyCommand(_player.Id, moon.Id)).Accepted, Is.True);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("colony-design"), "founding the colony finishes the step");

        // Designing for the colony: a Prefab Warehouse of the player's own, which needs no research.
        var colonyDesign = Message("colony-design");
        Assert.That(colonyDesign.SpeakerEntityId, Is.EqualTo(officer.Id));
        Assert.That(colonyDesign.Body, Does.Contain("Component Designer").And.Contain("Prefab Warehouse").And.Not.Contain("{"));
        Assert.That(Projected().TutorialTargets, Is.EqualTo("function:Design > design-new:component-design > componentdesign-template:"
            + TutorialDirector.TutorialPrefabTemplateId + " > componentdesign-save"));
        Assert.That(TutorialDirector.Check(_player, Now), Is.False, "the stock Prefab Warehouse is not the player's design");
        var created = Submit(new CreateComponentDesignCommand(_player.Id, TutorialDirector.TutorialPrefabTemplateId, "Luna Warehouse",
            new[] { new DesignerInput("Storage Volume", 1000) }));
        Assert.That(created.Accepted, Is.True, created.RejectionReason);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("prefabs"), "saving the design finishes the step");
        var lunaWarehouse = TutorialDirector.OwnPrefabDesign(_player)!;
        Assert.That(lunaWarehouse.Name, Is.EqualTo("Luna Warehouse"));
        Assert.That(Info.IndustryDesigns.ContainsKey(lunaWarehouse.UniqueID), Is.True, "no research: it can be built at once");

        var prefabLine = TutorialDirector.TutorialLine(_player, lunaWarehouse.UniqueID, out var prefabLineId);
        Assert.That(prefabLine, Is.Not.Null, "Earth has a line that builds the new warehouse");
        Assert.That(Message("prefabs").Body, Does.Contain("Luna Warehouse").And.Not.Contain("{"));
        Assert.That(Projected().TutorialTargets, Does.Contain("production-new-job:" + prefabLineId)
            .And.EndWith("production-queue:" + lunaWarehouse.UniqueID));
        var queued = Submit(new QueueIndustryJobCommand(Earth.Id, prefabLineId, lunaWarehouse.UniqueID, 1, false, false));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("colony-essentials"), "queuing the warehouse finishes the step");
        Assert.That(Message("colony-essentials").Body, Does.Contain("Luna").And.Not.Contain("{"));
        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "colony-essentials")).Accepted, Is.True);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("refuel"));

        // The refuel is the last thing the captain asks for.
        Assert.That(Message("refuel").SpeakerEntityId, Is.EqualTo(officer.Id));
        Assert.That(Projected().TutorialTargets, Does.Contain("fleet-order:RefuelAt-Ship").And.EndWith("refuelAt-button:" + Earth.Id));
        var refuel = Submit(new RefuelAtCommand(ship.Id, Earth.Id));
        Assert.That(refuel.Accepted, Is.True, refuel.RejectionReason);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("cargo-drop-pods"), "the refuel order finishes the step");

        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "cargo-drop-pods")).Accepted, Is.True);
        Assert.That(Message("migration").SpeakerEntityId, Is.EqualTo(officer.Id), "the captain explains migration");
        Assert.That(Projected().TutorialTargets, Does.EndWith("stock-section:hauls"));
        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "migration")).Accepted, Is.True);
        Assert.That(Message("done").SpeakerRole, Is.EqualTo(CommsSpeakerRole.Administrator));
        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "done")).Accepted, Is.True);
        Assert.That(Projected().TutorialState, Is.EqualTo(TutorialState.Completed));
        Assert.That(Projected().Messages.Where(m => m.Category == CommsCategory.Tutorial && !m.Dismissed).Select(m => m.TutorialStepId),
            Is.EqualTo(new[] { TutorialLessonIds.FluidTanks }), "the first steps are put away; a fluid tanks lesson that waited for them is shown now");
    }

    /// <summary>
    /// Playtest 1224: every part the essentials step names can be had on day one, and what it says of them is so.
    /// </summary>
    [Test]
    public void TheEssentialsStep_NamesPartsTheStartHas_AndSaysWhatTheyDo()
    {
        string body = TutorialDirector.Steps.Single(s => s.Id == "colony-essentials").Body;
        ComponentDesign Of(string templateId, string named)
        {
            Assert.That(Info.Data.ComponentTemplates[templateId].Name, Is.EqualTo(named));
            Assert.That(body, Does.Contain(named));
            var design = Info.ComponentDesigns.Values.First(d => d.TemplateID == templateId);
            Assert.That(Info.IndustryDesigns.ContainsKey(design.UniqueID), Is.True, named + " needs no research");
            TutorialDirector.TutorialLine(_player, design.UniqueID, out var line);
            Assert.That(line, Is.Not.Empty, "Earth has a line that makes a " + named);
            return design;
        }

        var infrastructure = Of("infrastructure", "Prefab Infrastructure");
        var office = Of("local-construction", "Prefab Construction Office");
        var packed = new[]
        {
            Of("prefab-power", "Prefab Power Generator"), Of("ice-harvester", "Prefab Ice Harvester"), Of("water-works", "Prefab Water Works"),
            Of("waste-water-treatment", "Waste Water Treatment Plant"), Of("farm", "Prefab Farm"), Of("planetary-spaceport-crate", "Prefab Spaceport"),
        };
        Assert.That(Pulsar4X.Storage.DropPods.SelfDeploys(infrastructure) && Pulsar4X.Storage.DropPods.SelfDeploys(office), Is.True, "the first two set themselves up");
        Assert.That(packed.Any(Pulsar4X.Storage.DropPods.SelfDeploys), Is.False, "the rest land packed");
        Assert.That(packed.All(LocalConstructionJob.IsCrate), Is.True, "and can be carried");
        Assert.That(infrastructure.GetAttribute<PopulationSupportAtbDB>().PopulationCapacity, Is.EqualTo(200));

        // The infrastructure we start with is for Earth; one for Luna can be designed at once.
        var luna = TutorialDirector.HomeMoon(_player)!;
        double gravity = luna.Blob<SystemBodyInfoDB>().Gravity;
        Assert.That(infrastructure.GetAttribute<GravityToleranceAtb>().SupportsBodyGravity(gravity), Is.False);
        var designer = new ComponentDesigner(Info.Data.ComponentTemplates["infrastructure"], Info.Data, _player.Blob<FactionTechDB>());
        var low = designer.ComponentDesignProperties["Min Gravity"];
        low.SetMin();
        Assert.That(low.MinValue, Is.LessThan(gravity), "the gravity range reaches down to Luna's");
        Assert.That(luna.Blob<MineralsDB>().Minerals.ContainsKey(Info.Data.CargoGoods.GetAny("water")!.ID), Is.True, "and there is ice in the ground");
    }

    [Test, Timeout(300000)]
    public void EveryStep_IsPosted_InEarlyTech_NoneIsPassedOver()
    {
        Assert.That(Submit(new StartTutorialCommand(_player.Id)).Accepted, Is.True);
        var seen = new List<string>();
        while (Projected().TutorialStepId is { } current)
        {
            seen.Add(current);
            Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, current)).Accepted, Is.True, current);
        }
        Assert.That(seen, Is.EqualTo(TutorialDirector.Steps.Select(s => s.Id).ToList()), "nothing in the Early Tech start already meets a step");
        Assert.That(Projected().Messages.Count(m => m.Category == CommsCategory.Tutorial), Is.EqualTo(TutorialDirector.Steps.Count));
    }

    // Playtest 1222: a cargo design saved before the captain was seated passed the design step over, so the captain's first
    // message was the build step's "can make that design real". The design step is posted and waits for Next instead.
    [Test, Timeout(300000)]
    public void ACargoDesignSavedEarly_TheCaptainStillOpensWithTheDesignStep_ThenTheBuildStep()
    {
        var ship = TutorialDirector.TutorialShip(_player)!;
        RunTo("captain");
        var starship = Info.ShipDesigns["early-ship-design-starship"];
        var components = starship.Components.Select(c => new ShipComponentCount(c.design.UniqueID, c.count)).ToList();
        components.Add(new ShipComponentCount("default-design-cargo-hold-1t", 1));
        var saved = Submit(new SaveShipDesignCommand(_player.Id, null, "Early Cargo", components,
            starship.Armor.type.UniqueID, starship.Armor.thickness, false));
        Assert.That(saved.Accepted, Is.True, saved.RejectionReason);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("captain"), "a design does not seat the captain");

        var officer = Info.Commanders.First(c => (c.TryGetDataBlob<CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).Type == Pulsar4X.DataStructures.CommanderTypes.Navy
            && (c.TryGetDataBlob<CommanderDB>(out var commanderDB2) ? commanderDB2 : throw new KeyNotFoundException(nameof(CommanderDB))).AssignedTo < 0);
        Assert.That(Submit(new AssignCaptainCommand(ship.Id, officer.Id)).Accepted, Is.True);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("design"), "the early design does not pass the design step over");
        Assert.That(TutorialDirector.Check(_player, Now), Is.False, "met when posted: it waits for Next, it does not flash past");
        Step(TimeSpan.FromHours(1));
        Assert.That(Projected().TutorialStepId, Is.EqualTo("design"), "the clock running does not finish it either");
        Assert.That(Message("design").ActionHint, Does.Contain("Next"));

        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "design")).Accepted, Is.True);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("build"));
        var captainLines = Projected().Messages
            .Where(m => m.Category == CommsCategory.Tutorial && m.SpeakerRole == CommsSpeakerRole.Captain)
            .OrderBy(m => m.Id).Select(m => m.TutorialStepId).ToList();
        Assert.That(captainLines, Is.EqualTo(new[] { "design", "build" }), "the captain introduces the design before 'that design'");
        Assert.That(Message("design").Body, Does.StartWith("Captain here"));
    }

    // With a ship that carries already in the fleet, the design and build steps go together: build never comes without design.
    [Test, Timeout(300000)]
    public void ACargoShipAlready_PassesOverDesignAndBuildTogether()
    {
        var ship = TutorialDirector.TutorialShip(_player)!;
        RunTo("captain");
        var starship = Info.ShipDesigns["early-ship-design-starship"];
        var components = starship.Components.Select(c => new ShipComponentCount(c.design.UniqueID, c.count)).ToList();
        components.Add(new ShipComponentCount("default-design-cargo-hold-1t", 1));
        Assert.That(Submit(new SaveShipDesignCommand(_player.Id, null, "Early Cargo", components,
            starship.Armor.type.UniqueID, starship.Armor.thickness, false)).Accepted, Is.True);
        ShipFactory.CreateShip(Info.ShipDesigns.Values.Single(d => d.Name == "Early Cargo"), _player,
            (Earth.TryGetDataBlob<ColonyInfoDB>(out var earthColonyInfoDB) ? earthColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity, "Early Hauler");

        var officer = Info.Commanders.First(c => (c.TryGetDataBlob<CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).Type == Pulsar4X.DataStructures.CommanderTypes.Navy
            && (c.TryGetDataBlob<CommanderDB>(out var commanderDB2) ? commanderDB2 : throw new KeyNotFoundException(nameof(CommanderDB))).AssignedTo < 0);
        Assert.That(Submit(new AssignCaptainCommand(ship.Id, officer.Id)).Accepted, Is.True);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("colonise"));
        Assert.That(Projected().Messages.Any(m => m.TutorialStepId is "design" or "build"), Is.False);
    }

    [Test, Timeout(300000)]
    public void AShuttlebayAlone_DoesNotFinishTheDesignOrBuildStep()
    {
        RunTo("design");
        var starship = Info.ShipDesigns["early-ship-design-starship"];
        var components = starship.Components.Select(c => new ShipComponentCount(c.design.UniqueID, c.count)).ToList();
        components.Add(new ShipComponentCount("default-design-shuttlebay-light-1", 1));
        var saved = Submit(new SaveShipDesignCommand(_player.Id, null, "Bay Only", components,
            starship.Armor.type.UniqueID, starship.Armor.thickness, false));
        Assert.That(saved.Accepted, Is.True, saved.RejectionReason);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("design"), "a shuttle bay stores no cargo");

        if (!Earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        ShipFactory.CreateShip(Info.ShipDesigns.Values.Single(d => d.Name == "Bay Only"), _player, colonyInfoDB.PlanetEntity, "Bay Only");
        Assert.That(TutorialDirector.Check(_player, Now), Is.False);
        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "design")).Accepted, Is.True);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("build"));
        Assert.That(TutorialDirector.Check(_player, Now), Is.False, "a ship with only a shuttle bay carries nothing");
    }

    [Test, Timeout(300000)]
    public void BuildStep_AlsoFinishes_WhenStarshipIIsRefitWithACargoHold()
    {
        var ship = TutorialDirector.TutorialShip(_player)!;
        RunTo("build");
        Assert.That(TutorialDirector.Check(_player, Now), Is.False, "no ship carries cargo at the start");

        // Starship I at home (as after Move to Earth): a Cargo Hold crate in Earth's warehouse, mounted on her by Earth's shipyard.
        Assert.That(LocalConstructionProcessor.InTransferRange(Earth, ship), Is.True, "in Earth orbit the yard reaches her");
        var earth = Earth;
        var yard = TutorialDirector.ShipyardLine(_player, out var yardLineId)!;
        Assert.That(yard, Is.Not.Null);
        var crate = new ComponentInstance((ComponentDesign)Info.IndustryDesigns["default-design-cargo-hold-1t"]);
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(crate, 1), Is.EqualTo(1));
        var refit = Submit(new QueueShipRefitCommand(earth.Id, yardLineId, ship.Id, Array.Empty<int>(), new[] { crate.ID }));
        Assert.That(refit.Accepted, Is.True, refit.RejectionReason);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("build"), "a queued refit is not a finished one");

        for (int day = 0; day < 60 && ShipRefitJob.JobsOf(earth).Any(); day++)
            new IndustryProcessor().ProcessEntity(earth, 0);
        Assert.That(ShipRefitJob.OnShip(ship, crate.ID), Is.True, "the refit finished");
        Assert.That(TutorialDirector.Check(_player, Now), Is.True, "a refit that adds a cargo hold finishes the step");
        Assert.That(Projected().TutorialStepId, Is.EqualTo("colonise"));
    }
}
