using NUnit.Framework;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// <see cref="CargoMath.AddRemoveCargoByMass"/> moves mass / MassPerUnit units. It used to multiply by the unit mass, which
/// is only right for 1 kg units (every fuel and material today): a 250 kg item asked for 1,000 kg stored 250,000 units, as
/// many as the hold had room for.
/// </summary>
[TestFixture]
public class CargoByMassTests
{
    sealed record Crate(long MassPerUnit, double VolumePerUnit) : ICargoable
    {
        public int ID => 4711;
        public string UniqueID => "test-crate";
        public string CargoTypeID => "general-storage";
        public string Name => "Test Crate";
    }

    [Test]
    public void AddingAndRemovingByMass_CountsUnitsOfTheItemsMass()
    {
        var hold = new CargoStorageDB("general-storage", 1000);
        var crate = new Crate(250, 1);

        Assert.That(hold.AddRemoveCargoByMass(crate, 1000), Is.EqualTo(1000));
        Assert.That(hold.TypeStores["general-storage"].CurrentStoreInUnits[crate.ID], Is.EqualTo(4));
        Assert.That(hold.TotalStoredMass, Is.EqualTo(1000));
        Assert.That(hold.TypeStores["general-storage"].FreeVolume, Is.EqualTo(996));

        Assert.That(hold.AddRemoveCargoByMass(crate, -500), Is.EqualTo(-500));
        Assert.That(hold.TypeStores["general-storage"].CurrentStoreInUnits[crate.ID], Is.EqualTo(2));
        Assert.That(hold.TotalStoredMass, Is.EqualTo(500));
    }

    [Test]
    public void OneKilogramUnits_AreUnchanged_AndAMasslessItemIsNotMoved()
    {
        var hold = new CargoStorageDB("general-storage", 1000);
        Assert.That(hold.AddRemoveCargoByMass(new Crate(1, 0.001), 300), Is.EqualTo(300));
        Assert.That(hold.TotalStoredMass, Is.EqualTo(300));
        Assert.That(hold.AddRemoveCargoByMass(new Crate(0, 0.001), 300), Is.EqualTo(0));
    }
}
