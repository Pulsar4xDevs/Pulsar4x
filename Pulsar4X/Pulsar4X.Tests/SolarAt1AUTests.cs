using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// The solar figures the ship designer shows, and the component designer now shows for one solar panel.
/// </summary>
[TestFixture]
public class SolarAt1AUTests
{
    FactionInfoDB _info = null!;
    FactionTechDB _techs = null!;
    StarSystem _sol = null!;
    int _factionId;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        var loader = new ModLoader();
        loader.LoadModManifest("Data/basemod/modInfo.json", store);
        loader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        _sol = game.Systems.Single(system => system.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(_sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;
        var earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        ColonyFactory.CreateFromBlueprint(game, player, species, _sol, earth, store.Colonies["colony-earth"]);

        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        if (!player.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        _techs = factionTechDB;
        _factionId = player.Id;
    }

    ComponentDesigner Designer(string templateId)
        => new(_info.Data.ComponentTemplates[templateId], _info.Data, _techs);

    static (ComponentDesign design, int count)[] Installed(EnergySolarGenerationAtb panel, int count)
    {
        var design = new ComponentDesign();
        design.AttributesByType[typeof(EnergySolarGenerationAtb)] = panel;
        return new[] { (design, count) };
    }

    [Test]
    public void LivePanel_IsBuiltForAFreshSolarTemplate_AndNullForOtherTemplates()
    {
        var panel = SolarAt1AU.LivePanel(Designer("solarArray"));
        Assert.That(panel, Is.Not.Null);
        Assert.That(panel!.Area_m2, Is.EqualTo(100), "the template's default Area");

        Assert.That(SolarAt1AU.LivePanel(Designer("naval-academy")), Is.Null);
    }

    [Test]
    public void LivePanel_FollowsTheAreaSlider()
    {
        var designer = Designer("solarArray");
        var before = SolarAt1AU.LivePanel(designer);

        designer.ComponentDesignProperties["Area"].SetValueFromInput(250);
        var after = SolarAt1AU.LivePanel(designer);

        Assert.That(after, Is.Not.SameAs(before), "a new attribute is how the component designer sees a change");
        Assert.That(after!.Area_m2, Is.EqualTo(250));
        Assert.That(ShipDesign.GetSolarCollectionArea(Installed(after, 1)), Is.EqualTo(250));
    }

    [Test]
    public void Refresh_MeasuresAgainstTheCapitalsMainStar_WhenNoSystemIsViewed()
    {
        var panel = SolarAt1AU.LivePanel(Designer("solarArray"))!;
        var solar = new SolarAt1AU();
        solar.Refresh(null, _info, _factionId, Installed(panel, 1), force: true);

        var star = SolarAt1AU.MainStar(_sol);
        Assert.That(star, Is.Not.Null);
        Assert.That(solar.FromCapital, Is.True);
        Assert.That(solar.StarName, Is.EqualTo(star!.GetName(_factionId)));
        Assert.That(solar.Output, Is.GreaterThan(0));
        Assert.That(double.IsFinite(solar.Output), Is.True);
        Assert.That(solar.Output, Is.EqualTo(SolarAt1AU.AtDistance(star!,
            Pulsar4X.Orbital.UniversalConstants.Units.MetersPerAu, Installed(panel, 1))));
        Assert.That(solar.Label, Is.EqualTo("Solar Output (1 AU, " + solar.StarName + ")"));
    }

    [Test]
    public void OnePanelOutput_TimesCount_IsWhatTheShipDesignerShowsForThatMany()
    {
        var panel = SolarAt1AU.LivePanel(Designer("solarArray"))!;
        var one = new SolarAt1AU();
        one.Refresh(_sol, _info, _factionId, Installed(panel, 1), force: true);
        var three = new SolarAt1AU();
        three.Refresh(_sol, _info, _factionId, Installed(panel, 3), force: true);

        Assert.That(one.FromCapital, Is.False);
        Assert.That(three.Output, Is.EqualTo(one.Output * 3).Within(1e-9 * three.Output));
    }

    [Test]
    public void Refresh_KeepsTheOldFigure_UntilForcedOrTheSystemChanges()
    {
        var designer = Designer("solarArray");
        var small = SolarAt1AU.LivePanel(designer)!;
        var solar = new SolarAt1AU();
        solar.Refresh(_sol, _info, _factionId, Installed(small, 1), force: true);
        double smallOutput = solar.Output;

        designer.ComponentDesignProperties["Area"].SetValueFromInput(200);
        var large = SolarAt1AU.LivePanel(designer)!;
        solar.Refresh(_sol, _info, _factionId, Installed(large, 1), force: false);
        Assert.That(solar.Output, Is.EqualTo(smallOutput), "same system, not forced: cached");

        solar.Refresh(_sol, _info, _factionId, Installed(large, 1), force: true);
        Assert.That(solar.Output, Is.EqualTo(smallOutput * 2).Within(1e-9 * smallOutput),
            "output scales with panel area");
    }

    [Test]
    public void Refresh_WithNoSystem_LeavesOutputUnknown()
    {
        var panel = SolarAt1AU.LivePanel(Designer("solarArray"))!;
        var solar = new SolarAt1AU();
        solar.Refresh(null, new FactionInfoDB(), _factionId, Installed(panel, 1), force: true);

        Assert.That(double.IsNaN(solar.Output), Is.True);
        Assert.That(solar.Label, Is.EqualTo("Solar Output (1 AU)"));
    }
}
