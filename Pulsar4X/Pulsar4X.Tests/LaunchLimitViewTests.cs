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

    [TestCase("Earth", 220, 1)]
    [TestCase("Mars", 380, 8)]
    [TestCase("Luna", 820, 20)]
    public void A220TonnePad_LaunchesMoreWhereTheClimbIsEasier(string name, double tonnes, double within)
    {
        var body = Body(name);
        var pad = new LaunchPad { MaxTonnage = 220_000, RatedDv_mps = 14_000 };
        var limit = Limit(Colony(body, new ColonyInfoDB { PlanetEntity = body }, new IndustryAbilityDB("ground", Line(85_000, false)), new LaunchComplexDB("pad", pad)));
        Assert.That(limit.Pad_kg / 1000, Is.EqualTo(tonnes).Within(within));
        Assert.That(LaunchLimitUi.SideBySide(limit), Does.EndWith("<- slip limits"));
    }

    [TestCase(85, 64.6, true, LaunchLimitUi.Cap.Pads, "Slip 85 t | Pads 64.6 t  <- pads limit")]
    [TestCase(85, 100, true, LaunchLimitUi.Cap.Slip, "Slip 85 t | Pads 100 t  <- slip limits")]
    [TestCase(100, 100, true, LaunchLimitUi.Cap.None, "Slip 100 t | Pads 100 t")]
    [TestCase(85, 0, true, LaunchLimitUi.Cap.Pads, "Slip 85 t | Pads none  <- pads limit")]
    [TestCase(85, 100, false, LaunchLimitUi.Cap.Pads, "Slip 85 t | Pads out of reach  <- pads limit")]
    public void SlipAndPads_AreShownSideBySide_WithTheLimitingOneMarked(double slip, double pads, bool reaches, LaunchLimitUi.Cap cap, string text)
    {
        var limit = new LaunchLimitView(true) { BodyName = "Earth", HasGroundYard = true, Slip_kg = slip * 1000, Pad_kg = pads * 1000, ReachesOrbit = reaches };
        Assert.That(LaunchLimitUi.Limiting(limit), Is.EqualTo(cap));
        Assert.That(LaunchLimitUi.SideBySide(limit), Is.EqualTo(text));
        Assert.That(LaunchLimitUi.Tip(limit), Does.Contain(text));
        Assert.That(LaunchLimitUi.PadsNote(limit).Length > 0, Is.EqualTo(cap == LaunchLimitUi.Cap.Pads), "a yard names the pads only when they lift less");
        var smallYard = LaunchLimitUi.ForSlip(limit, 20_000);
        Assert.That(LaunchLimitUi.SideBySide(smallYard), Does.StartWith("Slip 20 t | "), "a yard's own slip in its header");
    }

    [TestCase(85, 0, true, true, "Spaceport to launch")]
    [TestCase(85, 100, false, true, "rated for 9,800 m/s")]
    [TestCase(220, 100, true, false, "shipyard on the ground")]
    [TestCase(85, 100, true, true, "bigger slip.")]
    [TestCase(100, 85, true, true, "bigger launch pads.")]
    [TestCase(100, 100, true, true, "bigger slip and bigger launch pads")]
    [TestCase(220, 220, true, true, "in orbit")]
    public void TheTip_IsShort_AndSaysWhatToBuild(double slip, double pads, bool reaches, bool yard, string advice)
    {
        var limit = new LaunchLimitView(true)
        {
            BodyName = "Earth", HasGroundYard = yard, Slip_kg = slip * 1000, Pad_kg = pads * 1000, ReachesOrbit = reaches, BodyCap_kg = 220_000, LowOrbitDv_mps = 9800,
        };
        Assert.That(LaunchLimitUi.Advice(limit), Does.Contain(advice));
        var lines = LaunchLimitUi.Tip(limit).Split('\n');
        Assert.That(lines, Has.Length.EqualTo(4));
        Assert.That(lines.Max(l => l.Length), Is.LessThan(100));
    }

    /// <summary>A big payload class on a pad that does not reach orbit adds nothing, though a better Spaceport beside it does reach.</summary>
    [Test]
    public void APadRatedBelowTheClimb_LaunchesNoShips()
    {
        var earth = Body("Earth");
        var launch = new LaunchComplexDB("short", new LaunchPad { MaxTonnage = 220_000, RatedDv_mps = 2_500 });
        var colony = Colony(earth, new ColonyInfoDB { PlanetEntity = earth }, new IndustryAbilityDB("ground", Line(150_000, false)), launch);
        var limit = Limit(colony);
        Assert.That(limit.ReachesOrbit, Is.False);
        Assert.That(limit.Largest_kg, Is.Zero);
        Assert.That(LaunchComplexProcessor.HoldReason(colony, 60_000), Is.EqualTo(LaunchComplexProcessor.OutOfReach));

        launch.Pads["far"] = new LaunchPad { MaxTonnage = 64_600, RatedDv_mps = 10_000 };
        limit = Limit(colony);
        Assert.That(limit.ReachesOrbit);
        Assert.That(limit.Pad_kg, Is.EqualTo(64_600).Within(1), "the pad that reaches orbit, not the larger one");
        Assert.That(LaunchComplexProcessor.HoldReason(colony, 100_000), Is.EqualTo(LaunchComplexProcessor.OverTonnage));

        var luna = Body("Luna");
        var small = new LaunchComplexDB("cheap", new LaunchPad { MaxTonnage = 50_000, RatedDv_mps = 2_500 });
        limit = Limit(Colony(luna, new ColonyInfoDB { PlanetEntity = luna }, new IndustryAbilityDB("ground", Line(85_000, false)), small));
        Assert.That(limit.ReachesOrbit);
        Assert.That(limit.Pad_kg, Is.EqualTo(50_000 * limit.Factor).Within(1), "the same rating counts on Luna");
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
