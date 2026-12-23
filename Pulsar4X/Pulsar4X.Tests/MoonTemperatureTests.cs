using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// A moon is as far from the sun as its planet (20 Dec 2026): its base temperature comes from the planet's orbit around
/// the sun, not from its own orbit around the planet taken as a sun distance (Luna was 5,481 C, Phobos 36,599 C).
/// </summary>
[TestFixture]
public class MoonTemperatureTests
{
    static Game SolGame()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        return game;
    }

    static SystemBodyInfoDB Body(Game game, string name)
        => NameLookup.GetFirstEntityWithName(game.Systems.Single(s => s.ID == "system-sol"), name).TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB));

    [Test]
    public void SolMoons_TakeTheirPlanetsSunDistance()
    {
        var game = SolGame();
        float earth = Body(game, "Earth").BaseTemperature;
        Assert.That(Body(game, "Luna").BaseTemperature, Is.EqualTo(earth).Within(0.01), "Luna is as warm as Earth's blackbody");
        Assert.That(Body(game, "Luna").BaseTemperature, Is.InRange(-20f, 20f));
        Assert.That(Body(game, "Phobos").BaseTemperature, Is.EqualTo(Body(game, "Mars").BaseTemperature).Within(0.01));
        Assert.That(Body(game, "Titan").BaseTemperature, Is.EqualTo(Body(game, "Saturn").BaseTemperature).Within(0.01));
    }

    [Test]
    public void SaveLoad_CorrectsAMoonSavedWithItsOldTemperature()
    {
        var game = SolGame();
        float earth = Body(game, "Earth").BaseTemperature;
        float mars = Body(game, "Mars").BaseTemperature;
        Body(game, "Luna").BaseTemperature = 5481;
        Body(game, "Phobos").BaseTemperature = 36599;

        var loaded = Game.Load(Game.Save(game));

        Assert.That(Body(loaded, "Luna").BaseTemperature, Is.EqualTo(earth).Within(0.01));
        Assert.That(Body(loaded, "Phobos").BaseTemperature, Is.EqualTo(mars).Within(0.01));
        Assert.That(Body(loaded, "Earth").BaseTemperature, Is.EqualTo(earth), "a planet is left alone");
    }
}
