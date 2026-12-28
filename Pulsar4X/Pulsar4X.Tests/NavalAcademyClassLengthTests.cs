using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

[TestFixture]
public class NavalAcademyClassLengthTests
{
    [Test]
    public void ClassLength_SetValueFromInput_DoesNotThrow_AndDescriptionFollowsTheValue()
    {
        var school = OpenNavalAcademyDesigner();
        var length = school.ComponentDesignProperties["Class Length"];

        foreach (var property in school.ComponentDesignProperties.Values)
            _ = property.Description;

        Assert.DoesNotThrow(() =>
        {
            for (int months = 6; months <= 48; months++)
            {
                length.SetValueFromInput(months);
                Assert.That(length.Description,
                    Does.Contain($"Mean experience cap {100 + (months - 24)}"),
                    "the Class Length description must follow the value");
            }
        });

        int afterFirstPass = length.Formula.DependantExpressions.Count;
        for (int i = 0; i < 5; i++)
            _ = length.Description;
        Assert.That(length.Formula.DependantExpressions.Count, Is.EqualTo(afterFirstPass),
            "reading the description must not register temporary Text() expressions as dependants");
    }

    static ComponentDesigner OpenNavalAcademyDesigner()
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
        var sol = game.Systems.Single(system => system.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;
        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        ColonyFactory.CreateFromBlueprint(game, player, species, sol, earth, store.Colonies["colony-earth"]);

        if (!player.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!player.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        return new ComponentDesigner(info.Data.ComponentTemplates["naval-academy"], info.Data, techs);
    }
}
