using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Ellie on Earth (docs/plans/colony-impact.md §7): the normal end-of-life start sets her from the scenario data, her impact strikes
/// every colony on Earth at its own distance, and the global effects go through <see cref="GlobalImpactOutputs"/> to the famine toll,
/// which takes only the people the direct effects left.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DoomAsteroidStrikeTests
{
    static NewGameResult DoomScenario()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.DoomAsteroidImpact", 12345);
        created.Game.Settings.EnforceSingleThread = true;
        created.Game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        created.Game.Damage.ResetEngines();
        return created;
    }

    static long People(Entity colony) => colony.GetDataBlob<ColonyInfoDB>().Population.Values.Sum();

    [Test]
    public void TheFiftyYearStart_SetsEllie_FromTheWarpTechData()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var doom = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single();
        double density = created.Game.StartingGameData.ParticleMaterials["rock"].Density;
        Assert.That(doom.TargetBodyId, Is.EqualTo(created.Body.Id));
        Assert.That((doom.PredictedImpactDate - created.Game.TimePulse.GameGlobalDateTime).TotalDays / 365.25, Is.EqualTo(AsteroidFactory.DefaultDoomYears).Within(0.01));
        Assert.That(doom.RadiusM, Is.EqualTo(2750).Within(1e-6));
        Assert.That(doom.MassKg, Is.EqualTo(4.0 / 3 * Math.PI * Math.Pow(2750, 3) * density).Within(1e-6 * doom.MassKg));
        Assert.That(doom.ImpactSpeedMs, Is.EqualTo(17000).Within(1));
        Assert.That(doom.ImpactAngleDeg, Is.EqualTo(45));
    }

    [Test]
    public void EllieStrikesEveryColonyOnEarth_AndTheFamineTakesOnlyWhoIsLeft()
    {
        var created = DoomScenario();
        var rock = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single().OwningEntity!;
        var onEarth = created.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Where(c => c.GetDataBlob<ColonyInfoDB>().PlanetEntity?.Id == created.Body.Id).OrderBy(c => c.Id).ToList();
        Assert.That(onEarth.Count, Is.GreaterThan(1), "the scenario has more than one colony on Earth");
        var before = onEarth.ToDictionary(c => c.Id, People);

        var o = DoomAsteroidStrike.Run(rock)!;

        Assert.That(o.Colonies.Select(c => c.ColonyId), Is.EqualTo(onEarth.Select(c => c.Id)), "every colony on Earth, and only those");
        foreach (var c in o.Colonies)
        {
            var colony = onEarth.Single(x => x.Id == c.ColonyId);
            Assert.That(c.PeopleBefore, Is.EqualTo(before[c.ColonyId]));
            Assert.That(People(colony), Is.EqualTo(c.PeopleAfter), $"{c.Name}: written back");
            Assert.That(colony.GetDataBlob<ColonyStrikeDB>().Impacts, Is.EqualTo(1), $"{c.Name}: struck once");
            Assert.That(colony.GetDataBlob<ColonyStrikeDB>().Casualties, Is.EqualTo(c.KilledDirect), $"{c.Name}: the strike record holds the direct deaths only");
            long left = c.PeopleBefore - c.KilledDirect;
            Assert.That(c.KilledFamine, Is.EqualTo((long)Math.Round(left * o.Aftermath.FamineDeathShare)).Within(1), $"{c.Name}: the famine takes a share of who is left");
            Assert.That(c.DistanceM, Is.InRange(0, Math.PI * 6.4e6));
        }
        Assert.That(o.PeopleAfter, Is.EqualTo(o.PeopleBefore - o.KilledDirect - o.KilledFamine));
        Assert.That(o.SurvivorShare, Is.InRange(0.01, 0.10), "Ellie leaves 1-10 % of Earth's people");

        TestContext.Out.WriteLine($"Impact point {o.ImpactUp}; global {o.Global}; aftermath {o.Aftermath}");
        foreach (var c in o.Colonies)
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"| {c.Name} | {c.DistanceM / 1000:N0} km | {c.InstallationsDestroyed} of {c.Installations} ({c.InstallationsDamaged} damaged) | {c.PeopleBefore:N0} | {c.KilledDirect:N0} | {c.KilledFamine:N0} | {c.PeopleAfter:N0} |"));
        TestContext.Out.WriteLine(FormattableString.Invariant(
            $"| Earth | | {o.Colonies.Sum(c => c.InstallationsDestroyed)} of {o.Colonies.Sum(c => c.Installations)} | {o.PeopleBefore:N0} | {o.KilledDirect:N0} | {o.KilledFamine:N0} | {o.PeopleAfter:N0} ({o.SurvivorShare:P2}) |"));
    }

    [Test]
    public void TheImpact_StrikesTheColonies_AndSaysSoInItsEvent()
    {
        var created = DoomScenario();
        var rock = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single().OwningEntity!;
        var log = created.Faction.GetDataBlob<FactionInfoDB>().EventLog;
        long before = People(created.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == created.Faction.Id));

        Assert.That(DoomAsteroidProcessor.Impact(rock), Is.True);

        var home = created.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == created.Faction.Id);
        Assert.That(home.GetDataBlob<ColonyStrikeDB>().Impacts, Is.EqualTo(1));
        Assert.That(People(home), Is.LessThan(before));
        var hit = log.GetEvents().Single(e => e.EventType == EventType.DoomAsteroidImpact);
        Assert.That(hit.Message, Does.Contain("by the impact winter").And.Contain("survive"));
    }

    sealed class Given(GlobalImpactOutputs outputs) : IGlobalImpactEffects
    {
        public GlobalImpactInputs? Asked;
        public GlobalImpactOutputs Estimate(GlobalImpactInputs impact)
        {
            Asked = impact;
            return outputs;
        }
    }

    /// <summary>Another estimator (DamageSim3D's, one day) replaces Pulsar's without the game side changing: it reads only the record.</summary>
    [Test]
    public void AnotherEstimator_ReplacesPulsars_AndTheGameSideReadsOnlyItsRecord()
    {
        var created = DoomScenario();
        var doom = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single();
        var clear = new Given(new GlobalImpactOutputs(1e24, 0, 0, Source: "stub"));
        var o = DoomAsteroidStrike.Run(doom.OwningEntity!, clear)!;
        Assert.That(clear.Asked!.MassKg, Is.EqualTo(doom.MassKg));
        Assert.That(clear.Asked.RadiusM, Is.EqualTo(doom.RadiusM));
        Assert.That(clear.Asked.SpeedMs, Is.EqualTo(doom.ImpactSpeedMs));
        Assert.That(clear.Asked.AngleDeg, Is.EqualTo(doom.ImpactAngleDeg));
        Assert.That(o.Global.Source, Is.EqualTo("stub"));
        Assert.That(o.KilledFamine, Is.Zero, "no dust and no soot: no famine, whatever the energy");
        Assert.That(o.Aftermath.CropYieldLoss, Is.Zero);

        var dark = ImpactAftermath.From(new GlobalImpactOutputs(0, 1e13, 0, SunlightLossFraction: 0.5, CoolingK: 3), 6.371e6);
        Assert.That(dark.CropYieldLoss, Is.EqualTo(0.5).Within(1e-12), "a given sunlight loss wins over the one from the dust");
        Assert.That(dark.CoolingK, Is.EqualTo(3));
        Assert.That(dark.OpticalDepth, Is.EqualTo(Math.Log(2)).Within(1e-12));
    }

    /// <summary>Pulsar's estimator with the game side's famine curve is the old curve in log energy: a quarter at 3e5 Mt, 95 % at 1e7 Mt.</summary>
    [Test]
    public void PulsarsEstimate_GivesTheOldCurve_ThroughTheRecord()
    {
        var estimate = new PulsarGlobalImpactEstimate();
        double FamineAt(double mt)
        {
            // A rock whose energy is mt megatons: 1 m/s, mass 2 E.
            var outputs = estimate.Estimate(new GlobalImpactInputs(2 * mt * PulsarGlobalImpactEstimate.JPerMt, 1000, 1, 45, 6.371e6, 9.81));
            Assert.That(outputs.EnergyJ, Is.EqualTo(mt * PulsarGlobalImpactEstimate.JPerMt).Within(1e-9 * outputs.EnergyJ));
            Assert.That(outputs.SunlightLossFraction, Is.Null, "left to the game side");
            return ImpactAftermath.From(outputs, 6.371e6).FamineDeathShare;
        }
        Assert.That(FamineAt(3e5), Is.EqualTo(ImpactAftermath.ThresholdShare).Within(1e-9));
        Assert.That(FamineAt(1e7), Is.EqualTo(ImpactAftermath.SevereShare).Within(1e-9));
        Assert.That(FamineAt(1e3), Is.LessThan(0.01));

        var ellie = ImpactAftermath.From(estimate.Estimate(new GlobalImpactInputs(2.35e14, 2750, 17000, 45, 6.371e6, 9.81)), 6.371e6);
        Assert.That(ellie.CropYieldLoss, Is.GreaterThan(0.99), "Ellie darkens the sky");
        Assert.That(ellie.RecoveryYears, Is.InRange(2, 10));
        Assert.That(ellie.CoolingK, Is.GreaterThan(10));
    }
}
