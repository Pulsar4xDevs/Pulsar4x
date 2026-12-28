using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Playtest 10 Dec 2026: a component designed but not researched (a prototype) is marked in the designers with
/// " (P)", a colour, a tooltip, and a ship designer warning line. Display only.
/// </summary>
[TestFixture]
public class PrototypeDesignUiTests
{
    [Test]
    public void Label_AddsTheP_OnlyForAPrototype_AndObsoleteStillFollows()
    {
        Assert.That(PrototypeDesignUi.Label("Tank", true), Is.EqualTo("Tank (P)"));
        Assert.That(PrototypeDesignUi.Label("Tank", false), Is.EqualTo("Tank"));
        Assert.That(ObsoleteDesignUi.Label(PrototypeDesignUi.Label("Tank", true), true), Is.EqualTo("Tank (P) (obsolete)"));
        Assert.That(PrototypeDesignUi.Tooltip, Does.Contain("not researched").And.Contain("cannot be built"));
    }

    [Test]
    public void PartsWarning_CountsEachPrototypeDesignOnce()
    {
        var parts = new[] { ("a", true), ("b", false), ("a", true), ("c", true) };
        Assert.That(PrototypeDesignUi.PartsWarning(parts, p => p.Item1, p => p.Item2),
            Is.EqualTo("Uses 2 prototype components that are not researched yet."));
        Assert.That(PrototypeDesignUi.PartsWarning(new[] { ("a", true) }, p => p.Item1, p => p.Item2),
            Is.EqualTo("Uses 1 prototype component that is not researched yet."));
        Assert.That(PrototypeDesignUi.PartsWarning(new[] { ("b", false) }, p => p.Item1, p => p.Item2), Is.Null);
    }

    [Test]
    public void ANewDesign_IsAPrototype_UntilItsDesignResearchIsDone()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.Data.Unlock("fuel-tank");

        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var design = new ComponentDesigner(info.Data.ComponentTemplates["fuel-tank"], info.Data,
            factionTechDB, "prototype-tank-" + Guid.NewGuid().ToString("N"))
        {
            Name = "Prototype Tank",
        }.CreateDesign(faction);
        Assume.That(design.ResearchCostValue, Is.GreaterThan(0), "the design must need research");

        Assert.That(design.DesignVersion, Is.EqualTo(0));
        Assert.That(DesignerWidgetHelper.IsPrototype(info.Data, design), Is.True);

        info.Data.IncrementTechLevel(design.TechID);

        Assert.That(design.DesignVersion, Is.EqualTo(1));
        Assert.That(DesignerWidgetHelper.IsPrototype(info.Data, design), Is.False, "researched: no longer a prototype");
    }

    /// <summary>The mark reads DesignVersion == 0, the same rule as a ship design, not the locked goods.</summary>
    [Test]
    public void IsPrototype_ReadsDesignVersion()
    {
        var data = new FactionDataStore();
        var design = new ComponentDesign { UniqueID = "version-only" };
        Assert.That(design.DesignVersion, Is.EqualTo(0));
        Assert.That(DesignerWidgetHelper.IsPrototype(data, design), Is.True, "version 0, though not in the locked goods");
        design.DesignVersion = 1;
        data.LockedCargoGoods.Add(design);
        Assert.That(DesignerWidgetHelper.IsPrototype(data, design), Is.False, "version 1, though in the locked goods");
    }
}
