using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The component designer's "Preview at" world: the dropdown's list and default, and the statistics rows for solar panels, cargo
/// transfer parts and drop pods at Earth, Luna, Mars and Mercury.
/// </summary>
[TestFixture]
public class TargetBodyPreviewTests
{
    Game _game = null!;
    FactionInfoDB _info = null!;
    FactionTechDB _techs = null!;
    StarSystem _sol = null!;
    Entity _player = null!;
    Entity _species = null!;
    int _factionId;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        var loader = new ModLoader();
        loader.LoadModManifest("Data/basemod/modInfo.json", store);
        loader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(_game, store.Systems["system-sol"]);

        _player = FactionFactory.CreateBasicFaction(_game, "United Earth Corp", "UEC", 0);
        _player.FactionOwnerID = _player.Id;
        _sol = _game.Systems.Single(system => system.ID == "system-sol");
        _species = SpeciesFactory.CreateFromBlueprint(_sol, store.Species["species-human"]);
        _species.FactionOwnerID = _player.Id;
        ColonyFactory.CreateFromBlueprint(_game, _player, _species, _sol, Body("Earth"), store.Colonies["colony-earth"]);

        if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        if (!_player.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        _techs = factionTechDB;
        _factionId = _player.Id;
    }

    Entity Body(string name) => NameLookup.GetFirstEntityWithName(_sol, name);

    ComponentDesigner Designer(string templateId)
        => new(_info.Data.ComponentTemplates[templateId], _info.Data, _techs);

    static (ComponentDesign design, int count)[] Installed(EnergySolarGenerationAtb panel)
    {
        var design = new ComponentDesign();
        design.AttributesByType[typeof(EnergySolarGenerationAtb)] = panel;
        return new[] { (design, 1) };
    }

    static PreviewRow Row(System.Collections.Generic.IEnumerable<PreviewRow> rows, string labelStart)
        => rows.Single(r => r.Label.StartsWith(labelStart));

    // ---- the dropdown ----

    [Test]
    public void ColoniesOnly_ListsTheColonies_HomeworldFirst()
    {
        ColonyFactory.CreateColony(_player, _species, Body("Mars"));

        var options = TargetBodyPreview.Options(_info, _factionId, _sol, allBodies: false);

        Assert.That(options.Select(o => o.Label), Is.EqualTo(new[] { "Earth (homeworld)", "Mars" }));
        Assert.That(options[0].Body, Is.EqualTo(Body("Earth")));
        Assert.That(options.All(o => o.Colony != null), Is.True);
    }

    [Test]
    public void AllBodies_ListsPlanetsByDistance_MoonsAfterTheirPlanet_ColoniesMarked()
    {
        ColonyFactory.CreateColony(_player, _species, Body("Mars"));

        var options = TargetBodyPreview.Options(_info, _factionId, null, allBodies: true);
        var labels = options.Select(o => o.Label).ToList();

        Assert.That(options.Count, Is.GreaterThan(2));
        Assert.That(labels.IndexOf("Mercury"), Is.LessThan(labels.IndexOf("Venus")));
        Assert.That(labels.IndexOf("Venus"), Is.LessThan(labels.IndexOf("Earth (homeworld)")));
        Assert.That(labels.IndexOf("    Luna"), Is.EqualTo(labels.IndexOf("Earth (homeworld)") + 1), "Luna, indented, right after Earth");
        Assert.That(labels, Does.Contain("Mars (colony)"));
        Assert.That(options.Any(o => (o.Body.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType == BodyType.Comet), Is.False);
        Assert.That(options.Select(o => o.Body).Distinct().Count(), Is.EqualTo(options.Count));
    }

    [Test]
    public void DefaultBody_IsTheHomeworld_ElseEarthInView_ElseNone()
    {
        Assert.That(TargetBodyPreview.DefaultBody(_info, null), Is.EqualTo(Body("Earth")));

        var noColonies = new FactionInfoDB();
        Assert.That(TargetBodyPreview.DefaultBody(noColonies, _sol), Is.EqualTo(Body("Earth")));
        Assert.That(TargetBodyPreview.DefaultBody(noColonies, null), Is.Null);
        Assert.That(TargetBodyPreview.Options(noColonies, _factionId, _sol, allBodies: false), Is.Empty);
        Assert.That(TargetBodyPreview.Options(noColonies, _factionId, _sol, allBodies: true), Is.Not.Empty);
    }

    [TestCase("solarArray", true)]
    [TestCase("solar-farm", true)]
    [TestCase("cargo-Shuttlebay", true)]
    [TestCase("spaceport", true)]
    [TestCase("automine", true)]
    [TestCase("naval-academy", false)]
    public void IsBodyDependent_OnlyForSolarTransferAndDropPods(string templateId, bool expected)
        => Assert.That(TargetBodyPreview.IsBodyDependent(Designer(templateId)), Is.EqualTo(expected));

    // ---- {Body} and {Star} in the naming rule ----

    [Test]
    public void NamePlaces_AreThePickedBodyAndItsStar_OrTheLightPreset()
    {
        string sun = TargetBodyPreview.StarOf(Body("Luna"))!.GetName(_factionId);
        var preset = SensorDesignPreview.Presets[1];
        var solar = Designer("solarArray");
        Assert.That(sun, Is.Not.Empty);
        Assert.That(TargetBodyPreview.NamePlaces(solar, Body("Luna"), _factionId, null), Is.EqualTo(("Luna", sun)), "a moon's star is its planet's");
        Assert.That(TargetBodyPreview.NamePlaces(solar, Body("Mars"), _factionId, preset), Is.EqualTo(("Mars", preset.Name)));
        Assert.That(TargetBodyPreview.NamePlaces(solar, null, _factionId, preset), Is.EqualTo(("", "")), "nothing to preview at");
    }

    [Test]
    public void NamePlaces_IgnorePicksTheTemplateDoesNotShow()
    {
        string sun = TargetBodyPreview.StarOf(Body("Mars"))!.GetName(_factionId);
        var preset = SensorDesignPreview.Presets[1];
        Assert.That(TargetBodyPreview.NamePlaces(Designer("spaceport"), Body("Mars"), _factionId, preset), Is.EqualTo(("Mars", sun)),
            "a spaceport has no Light dropdown: the body's own star");
        Assert.That(TargetBodyPreview.NamePlaces(Designer("naval-academy"), Body("Mars"), _factionId, preset), Is.EqualTo(("", "")),
            "no Preview at dropdown");
    }

    // ---- solar ----

    [Test]
    public void Solar_FallsWithTheSquareOfTheDistanceFromTheBodysStar()
    {
        var panel = Installed(SolarAt1AU.LivePanel(Designer("solarArray"))!);
        var star = TargetBodyPreview.StarOf(Body("Mars"))!;
        Assert.That(star, Is.EqualTo(SolarAt1AU.MainStar(_sol)));

        double atAu = SolarAt1AU.AtDistance(star, Pulsar4X.Orbital.UniversalConstants.Units.MetersPerAu, panel);
        foreach (var name in new[] { "Earth", "Mars", "Mercury" })
        {
            double au = TargetBodyPreview.StarDistance_m(Body(name)) / Pulsar4X.Orbital.UniversalConstants.Units.MetersPerAu;
            double there = SolarAt1AU.AtDistance(star, TargetBodyPreview.StarDistance_m(Body(name)), panel);
            Assert.That(there, Is.EqualTo(atAu / (au * au)).Within(0.02 * there), name);
        }
        double au_mars = TargetBodyPreview.StarDistance_m(Body("Mars")) / Pulsar4X.Orbital.UniversalConstants.Units.MetersPerAu;
        Assert.That(au_mars, Is.InRange(1.3, 1.7));

        var rows = TargetBodyPreview.SolarRows(Body("Mars"), _factionId, panel, surface: false);
        Assert.That(Row(rows, "Solar Output").Label, Is.EqualTo("Solar Output (" + au_mars.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " AU)"));
    }

    [Test]
    public void Solar_OnTheSurface_IsHalfADay_TimesTheAtmosphereFactor()
    {
        foreach (var name in new[] { "Earth", "Mars" })
        {
            var body = Body(name);
            if (!body.TryGetDataBlob<AtmosphereDB>(out var atmosphereDB)) throw new KeyNotFoundException(nameof(AtmosphereDB));
            double pressure = atmosphereDB.Pressure;
            Assert.That(TargetBodyPreview.SurfaceFactor(body), Is.EqualTo(0.5 / (1 + 1.5 * pressure)).Within(1e-9), name);
        }
        Assert.That(TargetBodyPreview.SurfaceFactor(Body("Luna")), Is.EqualTo(0.5).Within(1e-9), "airless: half a day only");
        Assert.That(TargetBodyPreview.SurfaceFactor(Body("Earth")), Is.EqualTo(0.2).Within(0.01), "Earth: about a 20% capacity factor");
    }

    [Test]
    public void Rows_SolarFarmShowsTheSurface_SolarArrayOnlyTheOrbit()
    {
        var earth = Body("Earth");
        var farm = TargetBodyPreview.Rows(Designer("solar-farm"), earth, _factionId);
        var space = Row(farm, "Solar Output (");
        var ground = Row(farm, "On the surface");
        Assert.That(space.Value, Is.Not.EqualTo("unknown"));
        Assert.That(ground.Tooltip, Does.Contain("half a day"));

        var array = TargetBodyPreview.Rows(Designer("solarArray"), earth, _factionId);
        Assert.That(array.Count(r => r.Label.StartsWith("Solar Output (")), Is.EqualTo(1));
        Assert.That(array.Any(r => r.Label.StartsWith("On the surface")), Is.False);
    }

    [TestCase("solarArray")]
    [TestCase("solar-farm")]
    public void Solar_TunedToAStar_GivesMoreUnderIt_AndThePickedLightLightsTheRows(string templateId)
    {
        var dwarf = SensorDesignPreview.Presets.Single(p => p.Name.StartsWith("Red dwarf"));
        var designer = Designer(templateId);
        double Output() => SolarAt1AU.Under(dwarf, Installed(SolarAt1AU.LivePanel(designer)!));
        _info.Data.Unlock("solar-cell-ingaas");
        designer.ComponentDesignProperties["Layer 1 Material"].SetValueFromDictionaryExpression("Indium gallium arsenide");
        double untuned = Output();

        designer.ComponentDesignProperties["Star Temperature"].SetValueFromInput(dwarf.Temperature_K);
        designer.ComponentDesignProperties["Tuned For"].SetValueFromDictionaryExpression("This star");

        Assert.That(Output(), Is.GreaterThan(untuned));
        var rows = TargetBodyPreview.Rows(designer, Body("Mars"), _factionId, dwarf);
        Assert.That(Row(rows, "Lit by").Value, Does.StartWith("Red dwarf"));
        Assert.That(Row(rows, "Solar Output (").Label, Is.EqualTo("Solar Output (1.00 AU)"), "a preset is at 1 AU, wherever the body is");
        Assert.That(Row(rows, "Solar Output (").Value, Is.EqualTo(Pulsar4X.Api.Stringify.Power(Output())));
    }

    [Test]
    public void Solar_UnderABodysOwnStar_IsTheSameWorkedOutEitherWay()
    {
        var panel = Installed(SolarAt1AU.LivePanel(Designer("solarArray"))!);
        var mars = Body("Mars");
        double live = SolarAt1AU.AtDistance(TargetBodyPreview.StarOf(mars)!, TargetBodyPreview.StarDistance_m(mars), panel);
        Assert.That(SolarAt1AU.Under(SensorDesignPreview.StarFor(mars, _factionId)!, panel), Is.EqualTo(live).Within(0.01 * live));
    }

    // ---- cargo transfer ----

    [TestCase("Luna", 3000, PreviewVerdict.Yes, PreviewVerdict.Yes)]
    [TestCase("Earth", 3000, PreviewVerdict.No, PreviewVerdict.No)]
    [TestCase("Mars", 3000, PreviewVerdict.No, PreviewVerdict.No)]
    [TestCase("Earth", 10000, PreviewVerdict.Yes, PreviewVerdict.No)] // lands, but only a Spaceport lifts off Earth
    [TestCase("Mars", 5000, PreviewVerdict.Yes, PreviewVerdict.No)]
    public void Shuttlebay_LandsWithinRange_LiftsOnlyWhereNoSpaceportIsNeeded(string name, double range, PreviewVerdict lands, PreviewVerdict lifts)
    {
        var rows = TargetBodyPreview.TransferRows(Body(name), _factionId, new CargoTransferAtb(10, range), groundInstallation: false);
        Assert.That(Row(rows, "Lands cargo").Verdict, Is.EqualTo(lands));
        Assert.That(Row(rows, "Lifts cargo").Verdict, Is.EqualTo(lifts));
        Assert.That(Row(rows, "Transfer rate").Value, Is.EqualTo(lands == PreviewVerdict.Yes ? "10 kg/s" : "0 (out of reach)"));
        Assert.That(Row(rows, "Ground to low orbit").Value, Does.StartWith(SurfaceLaunch.LaunchDv_mps(Body(name)).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m/s"));
    }

    [TestCase("Earth", PreviewVerdict.No, "yes (air)")]
    [TestCase("Mars", PreviewVerdict.Yes, "yes (air)")]
    [TestCase("Luna", PreviewVerdict.Yes, "no")]
    public void Spaceport_ReachesOrbitWithinRange_AndSaysWhereOneIsNeeded(string name, PreviewVerdict reaches, string needed)
    {
        var rows = TargetBodyPreview.TransferRows(Body(name), _factionId, new CargoTransferAtb(50, 7000), groundInstallation: true);
        Assert.That(Row(rows, "Reaches orbit").Verdict, Is.EqualTo(reaches));
        Assert.That(Row(rows, "Spaceport needed").Value, Is.EqualTo(needed));
    }

    /// <summary>The rate shown is the bay's own at the world's default low orbit, beside its 1 kg range; the world picked never changes the design.</summary>
    [Test]
    public void Spaceport_ShowsItsRateAtTheWorldsLowOrbit_AndItsOneKgRange_LeavingTheDesignAlone()
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var designer = Designer("spaceport");
        designer.ComponentDesignProperties["Rated Delta-v"].SetValueFromInput(9000);
        foreach (var name in new[] { "Earth", "Mars", "Luna" })
        {
            var body = Body(name);
            var rows = TargetBodyPreview.Rows(designer, body, _factionId);
            var transfer = TargetBodyPreview.Live<CargoTransferAtb>(designer)!;
            double rate = transfer.Bay.RateAt(SpaceportFuel.LowOrbitDv_mps(body).Up_mps);
            Assert.That(Row(rows, "Transfer rate").Value, Is.EqualTo(rate.ToString("0.###", inv) + " kg/s"), name);
            Assert.That(rate, name == "Earth" ? Is.LessThan(transfer.TransferRate_kgs) : Is.GreaterThan(transfer.TransferRate_kgs), name);
            Assert.That(Row(rows, "Max range (1 kg)").Value, Is.EqualTo(transfer.TransferRange_ms.ToString("0", inv) + " m/s"), name);
            Assert.That(designer.ComponentDesignProperties["Rated Delta-v"].Value, Is.EqualTo(9000), name);
        }
    }

    /// <summary>Cargo drop pods 1219: a shuttlebay's last row says whether cargo packed in drop pods lands there, its shuttles' reach aside; no drop shuttles.</summary>
    [TestCase("Earth", PreviewVerdict.Yes, "lands, chutes")]
    [TestCase("Mars", PreviewVerdict.Yes, "lands, chutes")]
    [TestCase("Luna", PreviewVerdict.Yes, "lands, retro-rockets")]
    public void Shuttlebay_SaysWhereCargoInDropPodsLands(string name, PreviewVerdict lands, string value)
    {
        var rows = TargetBodyPreview.TransferRows(Body(name), _factionId, new CargoTransferAtb(10, 500), groundInstallation: false);
        Assert.That(Row(rows, "Cargo in drop pods").Verdict, Is.EqualTo(lands));
        Assert.That(Row(rows, "Cargo in drop pods").Value, Is.EqualTo(value));
        Assert.That(rows.Any(r => (r.Label + r.Value + r.Tooltip).Contains("rop shuttle")), Is.False, "nothing left of drop shuttles");
        var port = TargetBodyPreview.TransferRows(Body(name), _factionId, new CargoTransferAtb(50, 7000), groundInstallation: true);
        Assert.That(port.Any(r => r.Label == "Cargo in drop pods"), Is.False, "a Spaceport has no such row");
    }

    [Test]
    public void Rows_ForTheTemplates_PickShipOrGroundRules()
    {
        var luna = Body("Luna");
        var bay = TargetBodyPreview.Rows(Designer("cargo-Shuttlebay"), luna, _factionId);
        Assert.That(bay.Any(r => r.Label == "Lands cargo"), Is.True);
        var port = TargetBodyPreview.Rows(Designer("spaceport"), luna, _factionId);
        Assert.That(port.Any(r => r.Label == "Reaches orbit"), Is.True);
        var prefab = TargetBodyPreview.Rows(Designer("planetary-spaceport-crate"), luna, _factionId);
        Assert.That(prefab.Any(r => r.Label == "Reaches orbit"), Is.True, "a prefab spaceport is a colony installation");
        Assert.That(prefab.Any(r => r.Label == "Drop pods land"), Is.True, "and a drop pod");
    }

    // ---- drop pods ----

    [TestCase("Earth", PreviewVerdict.Yes, "yes, aerobrake + chutes")]
    [TestCase("Mars", PreviewVerdict.Yes, "yes, aerobrake + chutes")]
    [TestCase("Luna", PreviewVerdict.Yes, "yes, retro-rockets")]
    [TestCase("Mercury", PreviewVerdict.No, "no, ")]
    public void DropPods_AerobrakeWithAir_RetroLandOnLightAirlessWorlds(string name, PreviewVerdict drops, string valueStart)
    {
        var row = Row(TargetBodyPreview.DropPodRows(Body(name), _factionId, new DropPodAtb(750, 12), 2000), "Drop pods land");
        Assert.That(row.Verdict, Is.EqualTo(drops));
        Assert.That(row.Value, Does.StartWith(valueStart));
    }

    [Test]
    public void DropPods_CountIsTheUnitsMassOverThePodSize()
    {
        var rows = TargetBodyPreview.DropPodRows(Body("Earth"), _factionId, new DropPodAtb(750, 12), 2000);
        Assert.That(Row(rows, "Drop pods per unit").Value, Is.EqualTo("3 (750 kg each)"));
        rows = TargetBodyPreview.DropPodRows(Body("Earth"), _factionId, new DropPodAtb(750, 12), 100_000);
        Assert.That(Row(rows, "Drop pods per unit").Value, Does.StartWith("12 "), "capped at MaxPods");

        var designer = Designer("automine");
        var atb = TargetBodyPreview.Live<DropPodAtb>(designer)!;
        var fromDesigner = TargetBodyPreview.Rows(designer, Body("Luna"), _factionId);
        Assert.That(Row(fromDesigner, "Drop pods per unit").Value, Does.StartWith(atb.PodsFor(designer.MassValue) + " "));
    }
}
