using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>Ground slips and pads take a hull by the climb to orbit of the body they stand on; yards in orbit take what their slip does.</summary>
[TestFixture]
public class SurfaceLimitsTests
{
    const string GroundLine = "ground", OrbitLine = "orbit";

    Game _game = null!;
    Entity _player = null!;

    [OneTimeSetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
    }

    /// <summary>A bare colony on the body: a ground slip and a pad rated for Earth's cap, and a drydock of 1,000 t.</summary>
    Entity ColonyOn(string body)
    {
        var planet = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<MassVolumeDB>())
            .First(e => e.TryGetDataBlob<NameDB>(out var name) && name.DefaultName == body);
        var industry = new IndustryAbilityDB(GroundLine, Line(SurfaceLimits.EarthCap_kg, false));
        industry.ProductionLines[OrbitLine] = Line(1_000_000, true);
        var colony = Entity.Create(_player.Id);
        planet.Manager!.AddEntity(colony, new List<BaseDataBlob>
        {
            new NameDB("Yard"),
            new ColonyInfoDB { PlanetEntity = planet },
            new CargoStorageDB("fuel-storage", 1e8),
            industry,
            new LaunchComplexDB("pad", new LaunchPad { MaxTonnage = (long)SurfaceLimits.EarthCap_kg }),
        });
        return colony;

        static IndustryAbilityDB.ProductionLine Line(double slip, bool orbital) => new()
        {
            Name = "Yard", MaxVolume = slip, Orbital = orbital, IndustryTypeRates = new Dictionary<string, int> { ["ship-assembly"] = 100 },
        };
    }

    [TestCase("Earth", 1, 0.02)]
    [TestCase("Mars", 1.74, 0.03)]
    [TestCase("Luna", 3.75, 0.1)]
    [TestCase("Ceres", 100, 0)]
    public void TheLimitGrowsAsTheClimbGetsEasier(string body, double factor, double within)
    {
        var colony = ColonyOn(body);
        double cap = SurfaceLimits.Limit_kg(colony, 10_000_000);
        TestContext.Out.WriteLine($"{body}: {cap / 1000:N0} t at {SurfaceLaunch.LaunchDv_mps(colony.Blob<ColonyInfoDB>().PlanetEntity):N0} m/s");
        Assert.That(cap / SurfaceLimits.EarthCap_kg, Is.EqualTo(factor).Within(within));
        Assert.That(SurfaceLimits.Limit_kg(colony, 110_000) * 2, Is.EqualTo(cap).Within(1), "a smaller rating scales the same way");
    }

    [TestCase("Earth", false)]
    [TestCase("Luna", true)]
    public void AHullOverEarthsCap_IsBuiltOnLunaOrInOrbit_ButNotOnEarth(string body, bool ground)
    {
        var info = _player.Blob<FactionInfoDB>();
        var part = new ComponentDesign { UniqueID = "surface-limits-part", Name = "Part", MassPerUnit = 300_000, VolumePerUnit = 1, CargoTypeID = "general-storage" };
        var hull = new ShipDesign(info, "Heavy", new List<(ComponentDesign, int)> { (part, 1) }, (info.Data.Armor["stainless-steel-armor"], 0f));
        hull.Initialise(info);
        hull.ResourceCosts.Clear(); // the part is no cargo good
        var colony = ColonyOn(body);
        var translator = new CommandTranslator(_game);

        var onGround = translator.Translate(_player, colony, new QueueIndustryJobCommand(colony.Id, GroundLine, hull.UniqueID, 1, false, false));
        Assert.That(onGround.Accepted, Is.EqualTo(ground), onGround.RejectionReason);
        if (!ground)
            Assert.That(onGround.RejectionReason, Does.Contain("over this slip's 22").And.Contain("in orbit"));
        Assert.That(LaunchComplexProcessor.HoldReason(colony, 300_000) == LaunchComplexProcessor.OverTonnage, Is.EqualTo(!ground));

        var inOrbit = translator.Translate(_player, colony, new QueueIndustryJobCommand(colony.Id, OrbitLine, hull.UniqueID, 1, false, false));
        Assert.That(inOrbit.Accepted, inOrbit.RejectionReason);
    }
}
