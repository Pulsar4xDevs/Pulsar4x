using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests
{
    [TestFixture]
    public class MultiplayerDesignScenarioTests
    {
        [Test]
        public void RealScenario_DesignData_RoundTripsWithItsDesigns_AndBuildsAComponentDesigner()
        {
            var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345);
            var info = (created.Faction.TryGetDataBlob<FactionInfoDB>(out var gdb43) ? gdb43 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB)));
            Assume.That(info.ComponentDesigns.Count + info.ShipDesigns.Count, Is.GreaterThan(0));

            var snap = DesignDataProjection.Project(info);
            var (replica, techs) = DesignDataProjection.Materialize(snap);

            Assert.That(replica.ComponentDesigns.Keys, Is.EquivalentTo(info.ComponentDesigns.Keys));
            Assert.That(replica.ShipDesigns.Keys, Is.EquivalentTo(info.ShipDesigns.Keys));
            Assert.That(replica.Data.Techs.Keys, Is.EquivalentTo(info.Data.Techs.Keys));
            Assert.That(replica.Data.ComponentTemplates.Keys, Is.EquivalentTo(info.Data.ComponentTemplates.Keys));
            Assert.That(replica.Data.CargoGoods.GetMaterialsList().Count, Is.EqualTo(info.Data.CargoGoods.GetMaterialsList().Count));
            Assert.That(replica.Data.LockedTechs.Count + replica.Data.LockedComponentTemplates.Count, Is.Zero);

            // The designer's own entry point works on the replica.
            var template = replica.Data.ComponentTemplates.Values.First();
            Assert.DoesNotThrow(() => new Pulsar4X.Components.ComponentDesigner(template, replica.Data, techs));

            // Everything the designer sees about a design survives: pick one and compare costs.
            var some = info.ComponentDesigns.Values.First();
            var copy = replica.ComponentDesigns[some.UniqueID];
            Assert.That(copy.Name, Is.EqualTo(some.Name));
            Assert.That(copy.MassPerUnit, Is.EqualTo(some.MassPerUnit));
            Assert.That(copy.ResourceCosts.Count, Is.EqualTo(some.ResourceCosts.Count));
        }
    }
}
