using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>A stock missile coming down through Earth's air at a colony (docs/plans/colony-impact.md §4.5): its casing, from the mod data, decides whether it survives.</summary>
[TestFixture]
[NonParallelizable]
public class MissileEntryTests
{
    [Test]
    public void StockMissiles_AtEarth_TheirCasingFromTheData_SurviveSlowOrBreakUpInTheAir()
    {
        // The Sol Flashpoint start has the stock missiles: Dart, Torpedo, Hydra, Lance and Interceptor.
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var data = created.Game.StartingGameData;
        var earth = created.System.GetAllEntitiesWithDataBlob<Pulsar4X.Galaxy.SystemBodyInfoDB>().Single(e => e.GetDataBlob<Pulsar4X.Names.NameDB>().DefaultName == "Earth");
        var air = EntryAir.Of(earth);
        Assert.That(air, Is.Not.Null, "Earth has air");
        var designs = created.Faction.GetDataBlob<FactionInfoDB>().MissileDesigns.Values.ToList();
        Assert.That(designs, Is.Not.Empty);

        foreach (var design in designs)
        {
            var casing = MissileEntry.CasingOf(design.Components, data);
            Assert.That(casing.PartMat, Is.Not.Null, $"{design.Name}: the casing's material is a PartMat in the data");
            Assert.That(data.ParticleMaterials.ContainsKey(casing.PartMat!), Is.True);
            Assert.That(casing.CasingKg, Is.InRange(1e-3, design.WetMass), design.Name);
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"{design.Name}: {design.BodyDiameter_m * 1000:0} mm, dry {design.DryMass:0.#} kg, wet {design.WetMass:0.#} kg, casing {casing.PartMat} {casing.CasingKg:0.##} kg t/d {casing.WallToDiameter:0.###}, warhead {casing.WarheadKg:0.##} kg"));

            foreach (double speed in new[] { 3000.0, 5000, 8000 })
                foreach (double angle in new[] { 30.0, 60, 85 })
                {
                    // Out of fuel (spent on the way) and with the whole tank left for a terminal burn.
                    foreach (double used in new[] { design.WetMass - design.DryMass, 0 })
                    {
                        var o = MissileEntry.Run(air!, design, data, used, speed, angle);
                        Assert.That(o.Fall.EndSpeedMs, Is.InRange(0, speed + 2000), "the air slows it; its motor adds no more than its fuel gives");
                        if (o.Survives)
                            Assert.That(o.FailAltitudeM, Is.Zero);
                        else
                            Assert.That(o.FailAltitudeM, Is.InRange(0, air!.TopM));
                        if (used > 0)
                            Assert.That(o.Fall.EndSpeedMs, Is.LessThan(speed), "with no fuel, the air only slows it");
                        if (o.Survives && used > 0 && design.DryMass < 100)
                            Assert.That(o.Fall.EndSpeedMs, Is.InRange(50, 300), "a light missile comes down at its terminal speed, not to a stop");
                        TestContext.Out.WriteLine(FormattableString.Invariant(
                            $"  {speed / 1000:0} km/s {angle:0} deg fuel {(used > 0 ? "none" : "full")}: {(o.Survives ? "survives" : o.Fall.BrokeUp ? "breaks up" : "burns through")} at {o.FailAltitudeM / 1000:0.0} km, {o.FailSpeedMs:0} m/s; ground {o.Fall.EndSpeedMs:0} m/s, ablated {o.Fall.AblatedMassKg:0.###} kg, warhead at ground {o.WarheadShareAtGround:P0}"));
                    }
                }
        }
    }
}
