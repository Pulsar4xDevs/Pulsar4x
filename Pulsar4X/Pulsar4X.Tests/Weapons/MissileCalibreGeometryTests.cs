using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Factions;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// Calibre-driven missile geometry (<see cref="MissileBody"/>): the engine's designed diameter is the missile's calibre,
    /// warheads keep their designed diameter and length, the electronics suite and the fuel tank fill the calibre and add
    /// length, one engine per missile, and the designer's stack view lays the same sections out end to end.
    /// </summary>
    [TestFixture]
    public class MissileCalibreGeometryTests
    {
        OrdnanceTestKit _kit = null!;

        [OneTimeSetUp]
        public void SetUp() => _kit = OrdnanceTestKit.Bare();

        ComponentDesign Srb(double diameter_mm, int mass = 5) => _kit.Part("missile-srb", d =>
        {
            d.ComponentDesignProperties["Diameter"].SetValueFromInput(diameter_mm);
            d.ComponentDesignProperties["Engine Mass"].SetValueFromInput(mass);
        });

        ComponentDesign Warhead(double diameter_mm) => _kit.Part("missile-warhead-he", d => d.ComponentDesignProperties["Diameter"].SetValueFromInput(diameter_mm));

        static double Area(double diameter_m) => Math.PI * diameter_m * diameter_m / 4;

        [Test]
        public void EngineDiameter_IsTheMissileCalibre()
        {
            var missile = _kit.Missile("calibre", 20, (Srb(300), 1), (Warhead(200), 1));

            Assert.That(missile.BodyDiameter_m, Is.EqualTo(0.3).Within(1e-12));
            Assert.That(missile.IsValid, Is.True, string.Join("; ", missile.ValidationErrors));
            var warhead = missile.Body.Sections.Single(s => s.Design != null && s.Design.TemplateID == "missile-warhead-he");
            Assert.That(warhead.Diameter_m, Is.EqualTo(0.2).Within(1e-12), "a narrower warhead keeps its own diameter");
            Assert.That(Area(warhead.Diameter_m) * warhead.Length_m, Is.EqualTo(warhead.Design!.VolumePerUnit).Within(1e-12), "and its volume");
        }

        [Test]
        public void EveryWarheadAndEngineTemplate_IsACylinderOfItsDiameterAndLength()
        {
            foreach (var id in OrdnanceTestKit.WarheadTemplates.Concat(new[] { "missile-srb", "missile-liquid-engine" }))
            {
                var part = _kit.Part(id, d => d.ComponentDesignProperties["Diameter"].SetValueFromInput(250));
                Assert.That(MissileBody.DesignedDiameter_m(part), Is.EqualTo(0.25).Within(1e-12), id);
                Assert.That(MissileBody.DesignedLength_m(part)!.Value * Area(0.25), Is.EqualTo(part.VolumePerUnit).Within(1e-9), id + ": V = pi (D/2)^2 L");
            }
        }

        [Test]
        public void MoreThanOneEngine_IsInvalid()
        {
            var two = _kit.Missile("two engines", 20, (Srb(200), 2), (Warhead(200), 1));
            Assert.That(two.IsValid, Is.False);
            Assert.That(two.ValidationErrors, Has.Some.Contains("one engine"));

            var mixed = _kit.Missile("two kinds", 20, (Srb(200), 1), (_kit.LiquidEngine(), 1), (Warhead(200), 1));
            Assert.That(mixed.IsValid, Is.False);
            Assert.That(mixed.ValidationErrors, Has.Some.Contains("one engine"));
        }

        [Test]
        public void AWarheadWiderThanTheEngine_IsInvalid()
        {
            var wide = _kit.Missile("wide warhead", 20, (Srb(200), 1), (Warhead(300), 1));

            Assert.That(wide.IsValid, Is.False);
            Assert.That(wide.ValidationErrors, Has.Some.Contains("wider than the 200 mm engine"));
            Assert.That(wide.BodyDiameter_m, Is.EqualTo(0.2).Within(1e-12), "the engine still sets the calibre");
        }

        [Test]
        public void ElectronicsSuite_StretchesToTheCalibre_KeepingItsVolume()
        {
            var suite = _kit.Fuze(TriggerTypes.Prox);
            Assert.That(MissileBody.DesignedDiameter_m(suite), Is.Null, "the suite has no diameter of its own");

            var without = _kit.Missile("no suite", 20, (Srb(300), 1), (Warhead(200), 1));
            var wide = _kit.Missile("suite 300", 20, (Srb(300), 1), (Warhead(200), 1), (suite, 1));
            var narrow = _kit.Missile("suite 200", 20, (Srb(200), 1), (Warhead(200), 1), (suite, 1));

            Assert.That(wide.BodyDiameter_m, Is.EqualTo(without.BodyDiameter_m), "the suite does not widen the missile");
            foreach (var missile in new[] { wide, narrow })
            {
                var section = missile.Body.Sections.Single(s => ReferenceEquals(s.Design, suite));
                Assert.That(section.Diameter_m, Is.EqualTo(missile.BodyDiameter_m));
                Assert.That(section.Length_m * Area(missile.BodyDiameter_m), Is.EqualTo(suite.VolumePerUnit).Within(1e-12), missile.Name);
            }
            Assert.That(wide.BodyLength_m - without.BodyLength_m, Is.EqualTo(suite.VolumePerUnit / Area(0.3)).Within(1e-12));
            Assert.That(narrow.Body.Sections.Single(s => ReferenceEquals(s.Design, suite)).Length_m,
                Is.EqualTo(wide.Body.Sections.Single(s => ReferenceEquals(s.Design, suite)).Length_m * 2.25).Within(1e-9), "a narrower calibre, a longer suite");
        }

        [Test]
        public void Fuel_MakesTheMissileLonger_NotWider()
        {
            var srb = Srb(250);
            var warhead = Warhead(250);
            var light = _kit.Missile("20 kg fuel", 20, (srb, 1), (warhead, 1));
            var heavy = _kit.Missile("200 kg fuel", 200, (srb, 1), (warhead, 1));

            Assert.That(light.FuelType, Is.EqualTo("rp-1"));
            var rp1 = _kit.Info.Data.CargoGoods.GetAny("rp-1") ?? _kit.Info.Data.LockedCargoGoods.GetAny("rp-1");
            Assert.That(light.FuelDensity_kgm3, Is.EqualTo(rp1!.MassPerUnit / rp1.VolumePerUnit).Within(1e-9), "the propellant's own density");
            Assert.That(heavy.BodyDiameter_m, Is.EqualTo(light.BodyDiameter_m));
            Assert.That(heavy.BodyLength_m - light.BodyLength_m, Is.EqualTo(180 / light.FuelDensity_kgm3 / Area(0.25)).Within(1e-9));

            var tube = new MissileLauncherAtb(30, 0, 250, light.BodyLength_m * 1.01, 1000, 20);
            Assert.That(tube.CanLoadOrdnance(light), Is.True);
            Assert.That(tube.CanLoadOrdnance(heavy), Is.False, "too long, though no wider");
        }

        [Test]
        public void APartWithNoDesignedDiameter_FallsBackToTheOldCylinder()
        {
            var old = new ComponentDesign { Name = "old", UniqueID = "old-" + Guid.NewGuid(), MassPerUnit = 30, VolumePerUnit = 0.02, ComponentMountType = ComponentMountType.Missile };
            var body = MissileBody.Compute(new List<(ComponentDesign, int)> { (old, 1) }, 0, 0);

            Assert.That(body.Diameter_m, Is.EqualTo(2 * MissileBody.BodyRadius_m(0.02)).Within(1e-12));
            Assert.That(body.Length_m, Is.EqualTo(MissileBody.BodyLength_m(0.02)).Within(1e-12));
        }

        [Test]
        public void StackView_SectionLengthsSumToTheBodyLength()
        {
            var suite = _kit.Fuze(TriggerTypes.Prox);
            var missile = _kit.Missile("stack", 60, (Srb(300, 10), 1), (Warhead(200), 1), (suite, 1));

            var stack = MissileStackView.Build(missile.Name, missile.Components, missile.WetMass - missile.DryMass, null, 0, missile.FuelDensity_kgm3);
            var g = MissileStackView.Layout(stack);

            Assert.That(stack.Diameter_m, Is.EqualTo(missile.BodyDiameter_m));
            Assert.That(stack.Sections.Select(s => s.Kind), Is.EqualTo(new[]
            {
                MissileSectionKind.Guidance, MissileSectionKind.Warhead, MissileSectionKind.Fuel, MissileSectionKind.Engine,
            }));
            Assert.That(g.Sections.Sum(s => s.Length_m), Is.EqualTo(missile.BodyLength_m).Within(1e-9));
            Assert.That(g.Length_m, Is.EqualTo(missile.BodyLength_m).Within(1e-9));
            Assert.That(g.Diameter_m, Is.EqualTo(missile.BodyDiameter_m).Within(1e-12));
            for (int i = 0; i < g.Sections.Count; i++)
                Assert.That(g.Sections[i].Length_m, Is.EqualTo(stack.Sections[i].Length_m).Within(1e-9), stack.Sections[i].Label);
            Assert.That(g.Bounds.MaxY, Is.EqualTo(g.Radius_m).Within(1e-12), "no fins outside the body");
        }

        [Test]
        public void CategoryOf_AFreshMissileEngine_IsEngines()
        {
            var data = _kit.Info.Data;
            if (!_kit.Faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
            foreach (var id in new[] { "missile-srb", "missile-liquid-engine" })
            {
                var designer = new ComponentDesigner(data.ComponentTemplates[id], data, techs);
                Assert.That(ComponentDetailPreviewMath.CategoryOf(designer), Is.EqualTo(CoreCategory.Engines), id);
            }
        }
    }
}
