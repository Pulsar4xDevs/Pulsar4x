using System;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Industry;
using Pulsar4X.Industry.Orders;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>A site-only facility (a Solar Farm) is assembled only once its design is researched, as a crate is.</summary>
[TestFixture]
public class SiteAssemblyResearchTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _colony = null!;
    ComponentDesign _farm = null!;

    FactionInfoDB Info => _faction.GetDataBlob<FactionInfoDB>();

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        _game = created!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        _faction = created.Value.faction;
        _colony = Info.Colonies.First(c => c.TryGetDataBlob<LocalConstructionDB>(out var site) && site.PointsPerDay > 0);

        Info.Data.Unlock("solar-farm");
        var made = new CommandTranslator(_game).Translate(_faction, _faction,
            new CreateComponentDesignCommand(_faction.Id, "solar-farm", "New Solar Farm", Array.Empty<DesignerInput>()));
        Assert.That(made.Accepted, Is.True, made.RejectionReason);
        _farm = Info.ComponentDesigns.Values.Single(d => d.Name == "New Solar Farm");
        Assert.That(LocalConstructionJob.IsSiteOnly(_farm), Is.True);
        Assert.That(Info.IndustryDesigns.ContainsKey(_farm.UniqueID), Is.False, "not researched yet");
    }

    CommandResult Assemble()
        => new CommandTranslator(_game).Translate(_faction, _colony, new AddToConstructionQueueCommand(_colony.Id, _farm.UniqueID));

    bool Offered()
        => new GameProjector(_game).ProjectEntity(_colony, _faction.Id)!.GetView<ConstructionView>()!.SiteDesigns.Any(s => s.DesignId == _farm.UniqueID);

    ComponentDesignSummary Summary()
        => new GameProjector(_game).ProjectComponentDesigns(_faction.Id)!.Designs.Single(d => d.Id == _farm.UniqueID);

    [Test]
    public void AnUnresearchedSiteDesign_IsRefusedAndNotOffered_UntilItsResearchIsDone()
    {
        int queued = _colony.GetDataBlob<LocalConstructionDB>().BuildQueue.Count;
        var refused = Assemble();
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Is.EqualTo("New Solar Farm has not been researched yet."));
        Assert.That(AddToConstructionQueueOrder.CreateAssemble(_colony, _farm).IsValidCommand(_game), Is.False, "nor by an order of the engine's own");
        Assert.That(_colony.GetDataBlob<LocalConstructionDB>().BuildQueue, Has.Count.EqualTo(queued));
        Assert.That(Offered(), Is.False);
        Assert.That(Summary().NeedsResearch, Is.True);

        ResearchProcessor.RegisterConstructableDesign(Info, _farm);

        Assert.That(Offered(), Is.True);
        Assert.That(Summary().NeedsResearch, Is.False);
        var accepted = Assemble();
        Assert.That(accepted.Accepted, Is.True, accepted.RejectionReason);
        Assert.That(_colony.GetDataBlob<LocalConstructionDB>().BuildQueue.Any(j => j.Design == _farm), Is.True);
    }

    [Test]
    public void AnAiFaction_DoesNotPickAnUnresearchedDesign()
    {
        foreach (var design in Info.ComponentDesigns.Values.Where(d => d.TemplateID == "solar-farm" && d != _farm))
            design.IsObsolete = true;
        Assert.That(FactionAiTools.DesignOfTemplate(Info, "solar-farm"), Is.Null);

        ResearchProcessor.RegisterConstructableDesign(Info, _farm);
        Assert.That(FactionAiTools.DesignOfTemplate(Info, "solar-farm"), Is.SameAs(_farm));
    }
}
