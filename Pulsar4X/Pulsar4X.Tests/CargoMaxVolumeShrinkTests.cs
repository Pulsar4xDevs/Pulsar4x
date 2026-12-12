using NUnit.Framework;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// CargoMath.ChangeMaxVolume when storage shrinks: dumping cargo must not pick from an empty list (a component destroyed
/// in combat shrinks the store), and the random pick stays inside the list of cargo kinds still there.
/// </summary>
[TestFixture]
public class CargoMaxVolumeShrinkTests
{
    Game _game = null!;
    EntityManager _manager = null!;

    [SetUp]
    public void Init()
    {
        var loader = new ModLoader();
        var data = new ModDataStore();
        loader.LoadModManifest("Data/basemod/modInfo.json", data);
        _game = new Game(new NewGameSettings(), data);
        _manager = new EntityManager();
        _manager.Initialize(_game);
    }

    static (CargoDefinitionsLibrary library, Mineral[] minerals) Minerals(string type, int count)
    {
        var minerals = new Mineral[count];
        for (int i = 0; i < count; i++)
            minerals[i] = new Mineral { UniqueID = "shrink-mineral-" + i, CargoTypeID = type, MassPerUnit = 1000, Name = "M" + i, Description = "" };
        var library = new CargoDefinitionsLibrary();
        library.LoadMineralDefinitions(new System.Collections.Generic.List<Mineral>(minerals));
        return (library, minerals);
    }

    Entity Owner()
    {
        var entity = Entity.Create();
        _manager.AddEntity(entity);
        return entity;
    }

    [Test]
    public void Shrinking_AnEmptyStore_WhoseFreeVolumeIsShort_DoesNotThrow_AndLeavesItEmpty()
    {
        const string type = "shrink-type";
        var (library, _) = Minerals(type, 1);
        var db = new CargoStorageDB(type, 100);
        Owner().SetDataBlob(db);
        var store = db.TypeStores[type];
        store.FreeVolume = -10; // short already, with nothing stored to dump

        Assert.DoesNotThrow(() => db.ChangeMaxVolume(type, -20, library));
        Assert.That(store.MaxVolume, Is.EqualTo(80));
        Assert.That(store.CurrentStoreInUnits, Is.Empty);
        Assert.That(store.FreeVolume, Is.EqualTo(80), "an empty store has all of its capacity free");
    }

    [Test]
    public void Shrinking_AStoreWithSeveralCargoKinds_DumpsCargo_AndStaysWithinTheList()
    {
        const string type = "shrink-type";
        var (library, minerals) = Minerals(type, 3);
        var db = new CargoStorageDB(type, 1000);
        Owner().SetDataBlob(db);
        foreach (var mineral in minerals)
            db.AddRemoveCargoByVolume(mineral, 200);
        var store = db.TypeStores[type];
        Assert.That(store.CurrentStoreInUnits.Count, Is.EqualTo(3));

        for (int i = 0; i < 20 && store.CurrentStoreInUnits.Count > 0; i++)
            Assert.DoesNotThrow(() => db.ChangeMaxVolume(type, -100, library));
        Assert.That(store.FreeVolume, Is.GreaterThanOrEqualTo(0));
    }
}
