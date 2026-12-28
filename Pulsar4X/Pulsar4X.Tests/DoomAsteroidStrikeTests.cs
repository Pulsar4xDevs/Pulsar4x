using System;
using System.Linq;
using System.Collections.Generic;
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
        var created = DoomImpactStart.Create();
        created.Game.Settings.EnforceSingleThread = true;
        created.Game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        created.Game.Damage.ResetEngines();
        return created;
    }

    static long People(Entity colony) => (colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).Population.Values.Sum();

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
            .Where(c => (c.TryGetDataBlob<ColonyInfoDB>(out var cColonyInfoDB) ? cColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity?.Id == created.Body.Id).OrderBy(c => c.Id).ToList();
        Assert.That(onEarth.Count, Is.GreaterThan(1), "the scenario has more than one colony on Earth");
        var before = onEarth.ToDictionary(c => c.Id, People);

        var o = DoomAsteroidStrike.Run(rock)!;

        Assert.That(o.Colonies.Select(c => c.ColonyId), Is.EqualTo(onEarth.Select(c => c.Id)), "every colony on Earth, and only those");
        foreach (var c in o.Colonies)
        {
            var colony = onEarth.Single(x => x.Id == c.ColonyId);
            Assert.That(c.PeopleBefore, Is.EqualTo(before[c.ColonyId]));
            Assert.That(People(colony), Is.EqualTo(c.PeopleAfter), $"{c.Name}: written back");
            if (!colony.TryGetDataBlob<ColonyStrikeDB>(out var colonyStrikeDB)) throw new KeyNotFoundException(nameof(ColonyStrikeDB));
            Assert.That(colonyStrikeDB.Impacts, Is.EqualTo(1), $"{c.Name}: struck once");
            if (!colony.TryGetDataBlob<ColonyStrikeDB>(out var colonyColonyStrikeDB)) throw new KeyNotFoundException(nameof(ColonyStrikeDB));
            Assert.That(colonyColonyStrikeDB.Casualties, Is.EqualTo(c.KilledDirect), $"{c.Name}: the strike record holds the direct deaths only");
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
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var log = factionInfoDB.EventLog;
        long before = People(created.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == created.Faction.Id));

        Assert.That(DoomAsteroidProcessor.Impact(rock), Is.True);

        var home = created.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == created.Faction.Id);
        if (!home.TryGetDataBlob<ColonyStrikeDB>(out var homeColonyStrikeDB)) throw new KeyNotFoundException(nameof(ColonyStrikeDB));
        Assert.That(homeColonyStrikeDB.Impacts, Is.EqualTo(1));
        Assert.That(People(home), Is.LessThan(before));
        var hit = log.GetEvents().Single(e => e.EventType == EventType.DoomAsteroidImpact);
        Assert.That(hit.Message, Does.Contain("by the impact winter").And.Contain("survive"));
    }

    /// <summary>Ellie's orbit is aimed at the scenario's site: its own path meets Earth there, at about the scenario's angle, and the side it comes from is the path's.</summary>
    [Test]
    public void EllieComesIn_AlongHerOrbit_OnTheScenariosSite_AtItsAngle()
    {
        var created = DoomScenario();
        var doom = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single();
        var rock = doom.OwningEntity!;
        var earth = created.Body;
        Assert.That(doom.ImpactLatitudeDeg, Is.Not.Null);
        // The site as Earth has turned at the impact (map-zoom item 9).
        var site = ColonySites.UpAt(earth, doom.ImpactLatitudeDeg!.Value, doom.ImpactLongitudeDeg!.Value, doom.PredictedImpactDate);
        var hit = DoomAsteroidStrike.ImpactPoint(rock, earth, doom.PredictedImpactDate);
        double apartDeg = Math.Acos(Math.Clamp(hit.X * site.X + hit.Y * site.Y + hit.Z * site.Z, -1, 1)) * 180 / Math.PI;
        Assert.That(apartDeg, Is.LessThan(1), "the path comes down on the site");

        var approach = DoomAsteroidStrike.Approach(rock, earth, doom);
        Assert.That(approach.FromOrbit, Is.True);
        Assert.That(approach.AngleDeg, Is.EqualTo(doom.ImpactAngleDeg).Within(5));
        Assert.That(approach.FromBearingDeg, Is.InRange(0, 360));
        TestContext.Out.WriteLine(FormattableString.Invariant($"Ellie: {approach.AngleDeg:0.0} degrees, from {approach.FromBearingDeg:0} ({DoomAsteroidStrike.Compass(approach.FromBearingDeg)}), {apartDeg:0.000} degrees from the site"));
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
        // What reaches the ground: a 10 km rock loses next to nothing in the air. The angle is the orbit's, at the scenario's site.
        Assert.That(clear.Asked!.MassKg, Is.EqualTo(doom.MassKg).Within(1).Percent);
        Assert.That(clear.Asked.RadiusM, Is.EqualTo(doom.RadiusM).Within(1).Percent);
        Assert.That(clear.Asked.SpeedMs, Is.EqualTo(doom.ImpactSpeedMs).Within(1).Percent);
        Assert.That(o.Approach.FromOrbit, Is.True);
        Assert.That(clear.Asked.AngleDeg, Is.EqualTo(o.Approach.AngleDeg));
        Assert.That(o.Approach.AngleDeg, Is.EqualTo(doom.ImpactAngleDeg).Within(5), "the orbit is aimed to come in at the scenario's angle");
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
