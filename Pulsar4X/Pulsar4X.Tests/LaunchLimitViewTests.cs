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
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>The launch limits a player sees on a colony (<see cref="LaunchLimitView"/>) are the engine's own (<see cref="SurfaceLimits"/>).</summary>
[TestFixture]
public class LaunchLimitViewTests
{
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

    static IndustryAbilityDB.ProductionLine Line(double slip, bool orbital, string industryType = "ship-assembly") => new()
    {
        Name = "Yard", MaxVolume = slip, Orbital = orbital, IndustryTypeRates = new Dictionary<string, int> { [industryType] = 100 },
    };

    /// <summary>A bare colony in the body's system, with these blobs of its own.</summary>
    Entity Colony(Entity body, params BaseDataBlob[] blobs)
    {
        var entity = Entity.Create(_player.Id);
        var all = new List<BaseDataBlob> { new NameDB("Yard"), new CargoStorageDB("fuel-storage", 1e8) };
        all.AddRange(blobs);
        body.Manager!.AddEntity(entity, all);
        return entity;
    }

    Entity Body(string name) => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<MassVolumeDB>())
        .First(e => e.TryGetDataBlob<NameDB>(out var n) && n.DefaultName == name);

    LaunchLimitView Limit(Entity entity) => new GameProjector(_game).ProjectEntity(entity, _player.Id).GetView<IndustryView>()!.LaunchLimit!;

    [TestCase("Earth", 220_000)]
    [TestCase("Luna", 825_000)]
    public void AColony_ShowsItsScaledSlipAndPad_AndTheSmallerOfTheTwo(string name, double cap)
    {
        var body = Body(name);
        var industry = new IndustryAbilityDB("ground", Line(SurfaceLimits.EarthCap_kg, false));
        industry.ProductionLines["small"] = Line(50_000, false);
        industry.ProductionLines["orbit"] = Line(5_000_000, true);
        var launch = new LaunchComplexDB("pad", new LaunchPad { MaxTonnage = 100_000 });
        launch.Pads["small"] = new LaunchPad { MaxTonnage = 20_000 };
        var colony = Colony(body, new ColonyInfoDB { PlanetEntity = body }, industry, launch);

        var limit = Limit(colony);
        TestContext.Out.WriteLine(LaunchLimitUi.Tip(limit));
        Assert.That(limit.OnSurface);
        Assert.That(limit.BodyName, Is.EqualTo(name));
        Assert.That(limit.BodyCap_kg, Is.EqualTo(cap).Within(3).Percent);
        Assert.That(limit.ClimbDv_mps, Is.EqualTo(SurfaceLaunch.LaunchDv_mps(body)));
        Assert.That(limit.Factor, Is.EqualTo(SurfaceLimits.Factor(colony)));
        Assert.That(limit.Slip_kg, Is.EqualTo(limit.BodyCap_kg), "the largest ground slip, not the drydock");
        Assert.That(limit.OrbitalSlip_kg, Is.EqualTo(5_000_000), "not scaled, not capped");
        Assert.That(limit.Pad_kg, Is.EqualTo(100_000 * limit.Factor).Within(1), "the best pad");
        Assert.That(limit.Largest_kg, Is.EqualTo(limit.Pad_kg), "the pad is the smaller");
        Assert.That(LaunchLimitUi.LargestNote(limit), Does.Contain("launch pads"));

        // The engine holds a hull just over the figure shown, and not one just under it.
        Assert.That(LaunchComplexProcessor.HoldReason(colony, (long)limit.Largest_kg - 1), Is.Not.EqualTo(LaunchComplexProcessor.OverTonnage));
        Assert.That(LaunchComplexProcessor.HoldReason(colony, (long)limit.Largest_kg + 1), Is.EqualTo(LaunchComplexProcessor.OverTonnage));
    }

    [Test]
    public void AColonyWithNoYardAndNoPad_ShowsTheBodysCap_AndNoShip()
    {
        var body = Body("Luna");
        var factory = new IndustryAbilityDB("factory", Line(double.PositiveInfinity, false, "component-construction"));
        var limit = Limit(Colony(body, new ColonyInfoDB { PlanetEntity = body }, factory));
        Assert.That(limit.HasGroundYard, Is.False);
        Assert.That(limit.Slip_kg, Is.EqualTo(limit.BodyCap_kg));
        Assert.That(limit.Pad_kg, Is.Zero);
        Assert.That(limit.Largest_kg, Is.Zero);
        Assert.That(LaunchLimitUi.Largest(limit), Is.EqualTo("none"));
    }

    [Test]
    public void APlaceWithNoSurface_HasNoSurfaceCap()
    {
        var limit = Limit(Colony(Body("Luna"), new ColonyInfoDB(), new IndustryAbilityDB("orbit", Line(5_000_000, true))));
        Assert.That(limit.OnSurface, Is.False);
        Assert.That(limit.OrbitalSlip_kg, Is.EqualTo(5_000_000));
        Assert.That(limit.Largest_kg, Is.Zero);
        Assert.That(LaunchLimitUi.Tip(limit), Is.EqualTo(LaunchLimitUi.NoSurfaceCap));
    }

    [Test]
    public void TheInstallationsList_SaysWhatEarthsSpaceportAndShipyardTake()
    {
        var earth = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<LaunchComplexDB>())
            .First(e => e.FactionOwnerID == _player.Id && e.HasDataBlob<ComponentInstancesDB>());
        var view = new GameProjector(_game).ProjectEntity(earth, _player.Id).GetView<InstallationsView>()!;
        var limit = view.LaunchLimit!;
        foreach (var group in view.Installations.Where(g => LaunchLimitUi.Row(g, limit).Length > 0))
            TestContext.Out.WriteLine(group.Name + ": " + LaunchLimitUi.Row(group, limit));

        Assert.That(limit, Is.EqualTo(Limit(earth)));
        var port = view.Installations.First(g => g.PadLimit_kg > 0);
        Assert.That(port.PadLimit_kg, Is.EqualTo(limit.Pad_kg));
        Assert.That(LaunchLimitUi.Row(port, limit), Does.StartWith("launches ships up to ").And.EndsWith(" t from Earth"));
        var yards = view.Installations.Where(g => g.SlipLimit_kg > 0 && !g.Orbital).ToList();
        Assert.That(yards.Max(g => g.SlipLimit_kg), Is.EqualTo(limit.Slip_kg));
        Assert.That(LaunchLimitUi.Row(yards[0], limit), Does.StartWith("builds hulls up to ").And.EndsWith(" t on Earth"));
        Assert.That(LaunchLimitUi.Row(view.Installations.First(g => g.PadLimit_kg == 0 && g.SlipLimit_kg == 0), limit), Is.Empty);
    }
}
