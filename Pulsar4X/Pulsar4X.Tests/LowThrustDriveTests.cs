using System;
using Newtonsoft.Json;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Tweaker's ion and plasma templates, and the Power Draw parse into NewtonionThrustAtb.
/// </summary>
[TestFixture]
public class LowThrustDriveTests
{
    // Tweaker defaults: ion 40 km/s, 0.004 kg/s → 160 N at 70% → 4,571 kW.
    // Plasma 50 km/s, 0.008 kg/s → 400 N at 60% → 16,667 kW.
    const double IonVe = 40000;
    const double IonThrust = 160;
    const double IonBurn = 0.004;
    const double IonPower = IonThrust * IonVe / (2 * 0.70) / 1000;
    const double PlasmaVe = 50000;
    const double PlasmaThrust = 400;
    const double PlasmaBurn = 0.008;
    const double PlasmaPower = PlasmaThrust * PlasmaVe / (2 * 0.60) / 1000;

    static JsonSerializerSettings SaveSettings() => new()
    {
        Formatting = Formatting.Indented,
        PreserveReferencesHandling = PreserveReferencesHandling.Objects,
        TypeNameHandling = TypeNameHandling.Objects,
        ContractResolver = new NonPublicResolver()
    };

    [Test]
    public void OldFormatThrustAtb_DeserializesWithoutPowerDraw()
    {
        // Shape of a pre-PowerDraw save: ExhaustVelocity, FuelType, FuelBurnRate only
        // (RefitStuckWaitingForParts, early-ship-design-starship).
        const string json = """
            {"ExhaustVelocity":3615.0,"FuelType":"methalox","FuelBurnRate":600.0}
            """;
        var atb = JsonConvert.DeserializeObject<NewtonionThrustAtb>(json, SaveSettings());
        Assert.That(atb, Is.Not.Null);
        Assert.That(atb!.ExhaustVelocity, Is.EqualTo(3615.0));
        Assert.That(atb.FuelType, Is.EqualTo("methalox"));
        Assert.That(atb.FuelBurnRate, Is.EqualTo(600.0));
        Assert.That(atb.PowerDraw_kW, Is.EqualTo(0), "missing PowerDraw_kW must default to 0, not throw");
    }

    [Test]
    public void ThrustAtb_RoundTripsPowerDraw()
    {
        var original = new NewtonionThrustAtb(40000, "xenon-propellant", 0.004, 4571.428);
        var settings = SaveSettings();
        string json = JsonConvert.SerializeObject(original, settings);
        Assert.That(json, Does.Contain("PowerDraw_kW"));
        var loaded = JsonConvert.DeserializeObject<NewtonionThrustAtb>(json, settings);
        Assert.That(loaded, Is.Not.Null);
        Assert.That(loaded!.ExhaustVelocity, Is.EqualTo(40000));
        Assert.That(loaded.FuelType, Is.EqualTo("xenon-propellant"));
        Assert.That(loaded.FuelBurnRate, Is.EqualTo(0.004).Within(1e-12));
        Assert.That(loaded.PowerDraw_kW, Is.EqualTo(4571.428).Within(0.001));
    }

    [Test]
    public void ThreeArgConstructor_LeavesPowerDrawZero()
    {
        var atb = new NewtonionThrustAtb(3510, "rp-1", 75);
        Assert.That(atb.PowerDraw_kW, Is.EqualTo(0));
        Assert.That(atb.ExhaustVelocity, Is.EqualTo(3510));
    }

    [Test]
    public void FourArgConstructor_StoresPowerDraw()
    {
        var atb = new NewtonionThrustAtb(IonVe, "xenon-propellant", IonBurn, IonPower);
        Assert.That(atb.PowerDraw_kW, Is.EqualTo(IonPower).Within(0.01));
    }

    [Test]
    public void IonAndPlasmaTemplates_PassPowerDrawIntoTheAtb()
    {
        var (game, faction, _) = StartSol();
        var data = faction.GetDataBlob<FactionInfoDB>().Data;
        UnlockCatalogue(faction);

        ComponentDesigner.StartResearched = true;
        try
        {
            var ion = Design(faction, data, "ion-engine").GetAttribute<NewtonionThrustAtb>();
            Assert.That(ion.ExhaustVelocity, Is.EqualTo(IonVe).Within(1));
            Assert.That(ion.FuelBurnRate, Is.EqualTo(IonBurn).Within(1e-9));
            Assert.That(ion.ExhaustVelocity * ion.FuelBurnRate, Is.EqualTo(IonThrust).Within(0.5));
            Assert.That(ion.PowerDraw_kW, Is.EqualTo(IonPower).Within(1));
            Assert.That(ion.PowerDraw_kW, Is.EqualTo(4571).Within(1));

            var plasma = Design(faction, data, "plasma-engine").GetAttribute<NewtonionThrustAtb>();
            Assert.That(plasma.ExhaustVelocity, Is.EqualTo(PlasmaVe).Within(1));
            Assert.That(plasma.FuelBurnRate, Is.EqualTo(PlasmaBurn).Within(1e-9));
            Assert.That(plasma.ExhaustVelocity * plasma.FuelBurnRate, Is.EqualTo(PlasmaThrust).Within(0.5));
            Assert.That(plasma.PowerDraw_kW, Is.EqualTo(PlasmaPower).Within(2));
            Assert.That(plasma.PowerDraw_kW, Is.EqualTo(16667).Within(2));

            var chemical = Design(faction, data, "conventional-engine").GetAttribute<NewtonionThrustAtb>();
            Assert.That(chemical.PowerDraw_kW, Is.EqualTo(0), "existing 3-arg engines stay at zero");
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    [Test]
    public void IonDriveOnAThousandTonneHull_IsLowThrust()
    {
        Assert.That(Edelbaum.IsLowThrust(IonThrust, 1_000_000), Is.True, "160 N / 1000 t = 1.6e-4 m/s²");
        Assert.That(Edelbaum.IsLowThrust(PlasmaThrust, 1_000_000), Is.True, "400 N / 1000 t = 4e-4 m/s²");
        // The early Starship is about 100 t dry / 1,297 t wet; both drives stay under the cutoff.
        Assert.That(Edelbaum.IsLowThrust(IonThrust, 1_297_000), Is.True);
        Assert.That(IonThrust / 1_000_000, Is.LessThan(Edelbaum.LowThrustAccelerationThreshold));
    }

    static ComponentDesign Design(Entity faction, FactionDataStore data, string templateId)
    {
        var designer = new ComponentDesigner(data.ComponentTemplates[templateId], data, faction.GetDataBlob<FactionTechDB>());
        designer.EvalAll();
        return designer.CreateDesign(faction);
    }

    static (Game game, Entity faction, StarSystem sol) StartSol()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        var faction = FactionFactory.CreateBasicFaction(game, "LowThrust", "LTH", 0);
        faction.FactionOwnerID = faction.Id;
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        return (game, faction, sol);
    }

    static void UnlockCatalogue(Entity faction)
    {
        var data = faction.GetDataBlob<FactionInfoDB>().Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(cargo => cargo.UniqueID).ToList())
            data.Unlock(good);
        foreach (var id in data.LockedComponentTemplates.Keys.ToList())
            data.Unlock(id);
        foreach (var id in data.LockedTechs.Keys.ToList())
            data.Unlock(id);
        foreach (var id in data.Techs.Keys.ToList())
            data.IncrementTechLevel(id);
    }
}
