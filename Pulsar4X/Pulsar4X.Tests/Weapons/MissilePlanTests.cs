using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// The map's true-scale missile (<see cref="MissilePlans"/>): built from the design's section stack like a ship's from its
    /// layout, with the rounded nose (<see cref="MissileNoseProfile"/>), seams where sections meet and the engine nozzle as an
    /// outside part, in the same nose-to-tail order and lengths as the Missile Designer shows.
    /// </summary>
    [TestFixture]
    public class MissilePlanTests
    {
        OrdnanceTestKit _kit = null!;

        [OneTimeSetUp]
        public void SetUp() => _kit = OrdnanceTestKit.Bare();

        ComponentDesign Srb(double diameter_mm) => _kit.Part("missile-srb", d => d.ComponentDesignProperties["Diameter"].SetValueFromInput(diameter_mm));

        ComponentDesign Warhead(double diameter_mm) => _kit.Part("missile-warhead-he", d => d.ComponentDesignProperties["Diameter"].SetValueFromInput(diameter_mm));

        OrdnanceDesign Missile() => _kit.Missile("plan", 40, (Srb(300), 1), (Warhead(200), 1), (_kit.Fuze(TriggerTypes.Prox), 1));

        [Test]
        public void NoseProfile_MeetsTheBodySmoothly_AndEndsInARoundedTip()
        {
            Assert.That(MissileNoseProfile.HalfWidthFraction(1), Is.EqualTo(1).Within(1e-12), "full width at the base");
            Assert.That(MissileNoseProfile.HalfWidthFraction(0), Is.EqualTo(0).Within(1e-12), "closed at the tip");
            // No shoulder at the base: the slope there is (nearly) flat.
            double slopeAtBase = (MissileNoseProfile.HalfWidthFraction(1) - MissileNoseProfile.HalfWidthFraction(0.99)) / 0.01;
            Assert.That(slopeAtBase, Is.LessThan(0.1));
            // A rounded tip: it opens far faster than any cone of the same length near the tip.
            Assert.That(MissileNoseProfile.HalfWidthFraction(0.01) / 0.01, Is.GreaterThan(10));
            double last = 0;
            for (int i = 1; i <= 100; i++)
            {
                double y = MissileNoseProfile.HalfWidthFraction(i / 100.0);
                Assert.That(y, Is.GreaterThanOrEqualTo(last - 1e-12), "widens steadily from tip to base");
                last = y;
            }
            Assert.That(MissileNoseProfile.Length_m(4, 1), Is.EqualTo(Math.Min(1.5, 0.3 * 4)), "the nose length rule is unchanged");
        }

        [Test]
        public void StackRank_MatchesTheDesignersSectionOrder()
        {
            var parts = new[] { Srb(300), _kit.LiquidEngine(), Warhead(200), _kit.Laser(), _kit.Bay("x", 2, 100), _kit.Fuze(TriggerTypes.Contact) };
            foreach (var part in parts)
                Assert.That(MissilePlans.StackRank(part), Is.EqualTo((int)MissileStackView.KindOf(part)), part.Name);
            Assert.That(MissilePlans.StackRank(null), Is.EqualTo((int)MissileSectionKind.Fuel), "the fuel tank");
        }

        [Test]
        public void Plan_IsTheDesignsBody_TrueScale_WithARoundedNoseAtPlusX()
        {
            var missile = Missile();
            var plan = MissilePlans.Of(missile, _kit.Game.StartingGameData);
            double length = missile.BodyLength_m, diameter = missile.BodyDiameter_m;

            Assert.That(plan.OutlineM.Length % 2, Is.EqualTo(0));
            var (l, w) = TrueScaleOutline.Extent(plan.OutlineM);
            Assert.That(l, Is.EqualTo(length).Within(1e-9));
            Assert.That(w, Is.EqualTo(diameter).Within(1e-9));
            Assert.That(plan.LengthM, Is.EqualTo(length).Within(1e-12));
            Assert.That(Pulsar4X.Client.Rendering.Polygon.SignedArea2(plan.OutlineM), Is.GreaterThan(0), "counter-clockwise like a ship's hull");
            Assert.That(plan.OutlineM, Is.EqualTo(MissileNoseProfile.BodyOutline(length, diameter)), "the shared rounded-nose body");

            var mesh = HullMesh.Build(plan.OutlineM);
            Assert.That(mesh.Strips && mesh.Indices.Length > 0, Is.True, "shaded in cross-section strips like a hull");
        }

        [Test]
        public void Plan_SectionsMatchTheDesignerStack_AndSeamsSitBetweenThem()
        {
            var missile = Missile();
            var placed = MissilePlans.Place(missile.Body);
            var stack = MissileStackView.Build(missile.Name, missile.Components, missile.WetMass - missile.DryMass, null, 0, missile.FuelDensity_kgm3);
            var layout = MissileStackView.Layout(stack);
            double half = missile.BodyLength_m / 2;

            Assert.That(placed, Has.Count.EqualTo(layout.Sections.Count));
            for (int i = 0; i < placed.Count; i++)
            {
                Assert.That(placed[i].NoseX + half, Is.EqualTo(layout.Sections[i].NoseX_m).Within(1e-9), $"section {i} nose end");
                Assert.That(placed[i].TailX + half, Is.EqualTo(layout.Sections[i].TailX_m).Within(1e-9), $"section {i} tail end");
                Assert.That(placed[i].Section.Design?.UniqueID, Is.EqualTo(layout.Sections[i].Section.ComponentDesignId), $"section {i} part");
            }

            var plan = MissilePlans.Of(missile, _kit.Game.StartingGameData);
            Assert.That(plan.SeamsM.Length, Is.EqualTo(4 * (placed.Count - 1)), "one seam between each pair of sections");
            for (int i = 0; i + 3 < plan.SeamsM.Length; i += 4)
            {
                Assert.That(plan.SeamsM[i], Is.EqualTo(plan.SeamsM[i + 2]), "straight across");
                Assert.That(plan.SeamsM[i + 1], Is.EqualTo(-plan.SeamsM[i + 3]).Within(1e-12));
                Assert.That(Math.Abs(plan.SeamsM[i + 1]), Is.LessThanOrEqualTo(missile.BodyDiameter_m / 2 + 1e-12), "inside the casing");
            }
        }

        [Test]
        public void Plan_ShowsTheEngineNozzleAtTheTail()
        {
            var missile = Missile();
            var plan = MissilePlans.Of(missile, _kit.Game.StartingGameData);
            var engine = MissilePlans.Place(missile.Body).Last();

            Assert.That(plan.Parts, Is.Not.Empty);
            Assert.That(plan.Parts.All(p => p.Kind == ExternalPartKind.Engine && p.OverHull), Is.True, "the SRB nozzle, drawn over the casing");
            foreach (var part in plan.Parts)
            {
                var (minX, minY, maxX, maxY) = Pulsar4X.Client.Rendering.Polygon.Bounds(part.PolygonM);
                Assert.That(minX, Is.EqualTo(engine.TailX).Within(1e-9), "the lip sits at the tail");
                Assert.That(maxX, Is.LessThanOrEqualTo(engine.NoseX + 1e-9));
                Assert.That(Math.Max(-minY, maxY), Is.LessThanOrEqualTo(missile.BodyDiameter_m / 2 + 1e-9), "inside the body width");
                Assert.That((part.AftX, part.AftY), Is.EqualTo((-1.0, 0.0)), "exhaust leaves astern");
                Assert.That(PartMesh.Build(part).Indices, Is.Not.Empty);
            }

            Assert.That(MissilePlans.Of(missile, null).Parts, Is.Empty, "no part shapes without the templates");
        }

        [Test]
        public void Plan_OfABodyWithNoSize_IsEmpty()
        {
            var plan = MissilePlans.Build(new MissileBodyGeometry(0, Array.Empty<MissileBodySection>()), null);
            Assert.That(plan.OutlineM, Is.Empty);
            Assert.That(plan.SeamsM, Is.Empty);
            Assert.That(plan.Parts, Is.Empty);
        }
    }
}
