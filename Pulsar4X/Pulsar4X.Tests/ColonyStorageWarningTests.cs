using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The colony administrator warns the player before a store is full (<see cref="ColonyStorageWarning"/>): an Alert from the
/// colony's own administrator marked NeedsYou, posted once until the store falls back below the re-arm level, and nothing when
/// the colony has no administrator. One Warp Tech quickstart; each test gives the home colony a fresh 1,000 m³ fluid store.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ColonyStorageWarningTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _colony = null!;
    ICargoable _wasteWater = null!;
    TypeStore? _originalFluids;
    DateTime _day;

    [OneTimeSetUp]
    public void CreateGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _game = created.game;
        _game.Settings.EnforceSingleThread = true;
        _player = created.faction;
        var info = _player.Blob<FactionInfoDB>();
        _colony = info.Colonies.First(c => c.IsValid);
        _wasteWater = info.Data.CargoGoods.GetAny(FluidTanks.WasteWaterId) ?? throw new KeyNotFoundException(FluidTanks.WasteWaterId);
        _colony.Blob<CargoStorageDB>().TypeStores.TryGetValue(FluidTanks.StoreTypeId, out _originalFluids);
    }

    [OneTimeTearDown]
    public void RestoreFluids()
    {
        var cargo = _colony.Blob<CargoStorageDB>();
        if (_originalFluids != null)
            cargo.TypeStores[FluidTanks.StoreTypeId] = _originalFluids;
    }

    [SetUp]
    public void Fresh()
    {
        if (_player.HasDataBlob<FactionCommsDB>())
            _player.RemoveDataBlob<FactionCommsDB>();
        if (_colony.HasDataBlob<ColonyStorageWarningDB>())
            _colony.RemoveDataBlob<ColonyStorageWarningDB>();
        _day = _game.TimePulse.GameGlobalDateTime;
        // Every other store starts empty, so only the fluid tanks can warn.
        var cargo = _colony.Blob<CargoStorageDB>();
        foreach (var id in cargo.TypeStores.Keys.ToList())
            cargo.TypeStores[id] = new TypeStore(cargo.TypeStores[id].MaxVolume);
    }

    /// <summary>Sets the fluid store to one 1,000 m³ tank holding this much waste water, and runs the day's check.</summary>
    void Day(double wasteWater_m3)
    {
        var cargo = _colony.Blob<CargoStorageDB>();
        cargo.TypeStores[FluidTanks.StoreTypeId] = new TypeStore(1000) { TankSizes = new List<double> { 1000 } };
        Assert.That(cargo.AddRemoveCargoByVolume(_wasteWater, wasteWater_m3), Is.EqualTo(wasteWater_m3).Within(1));
        ColonyStorageWarning.RunDay(_colony, _day);
        _day = _day.AddDays(1);
    }

    List<CommsMessage> Warnings() => FactionComms.Of(_player).Messages.Where(m => m.NeedsYou).ToList();

    List<CommsMessage> Waiting() => Warnings().Where(m => !m.Dismissed).ToList();

    AdminSpaceAbilityState Chair() => _colony.Blob<AdminSpaceDB>().CommanderSeats.First(s => s.SeatType >= AdminLevel.Colony);

    [Test]
    public void FluidTanksFillingWithWasteWater_TheAdministratorWarnsBeforeTheyAreFull()
    {
        int administrator = Chair().CommanderID;
        Assert.That(administrator, Is.GreaterThanOrEqualTo(0), "the quickstart home colony has an administrator");

        Day(800);
        Assert.That(Warnings(), Is.Empty, "80% is below the early warning");
        Day(860);

        var warning = Warnings().Single();
        string colonyName = _colony.GetName(_player.Id);
        Assert.That(warning.Category, Is.EqualTo(CommsCategory.Alert));
        Assert.That(warning.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Administrator));
        Assert.That(warning.SpeakerEntityId, Is.EqualTo(administrator), "the colony's own administrator speaks");
        Assert.That(warning.FocusEntityId, Is.EqualTo(_colony.Id));
        Assert.That(warning.Title, Does.Contain("Fluid Tanks").And.Contain(colonyName).And.Contain("nearly full"));
        Assert.That(warning.Body, Does.Contain("86%").And.Contain("Waste Water").And.Contain("full in about 2 days"));

        var projected = new GameProjector(_game).ProjectComms(_player.Id).Messages.Single(m => m.Id == warning.Id);
        Assert.That(projected.NeedsYou, Is.True, "the client lists it under NEEDS YOU");
    }

    [Test]
    public void ColonyWithoutAnAdministrator_GivesNoWarning_UntilOneIsSeated()
    {
        var chair = Chair();
        int administrator = chair.CommanderID;
        var commander = chair.Commander;
        chair.CommanderID = -1;
        chair.Commander = null;
        try
        {
            Day(800);
            Day(900);
            Day(1000);
            Assert.That(FactionComms.Of(_player).Messages, Is.Empty, "no administrator, no message of any kind");
        }
        finally
        {
            chair.CommanderID = administrator;
            chair.Commander = commander;
        }

        Day(1000);
        Assert.That(Warnings().Single().Title, Does.Contain("Storage full"), "once seated, the administrator warns of what is still full");
    }

    [Test]
    public void AWarning_IsNotRepeated_AndIsGivenAgainOnlyAfterTheStoreFallsBelowTheRearmLevel()
    {
        Day(800);
        Day(880);
        Day(900);
        Day(950);
        Assert.That(Warnings(), Has.Count.EqualTo(1), "one early warning while it stays high");

        Day(1000);
        Assert.That(Warnings(), Has.Count.EqualTo(2), "full is told once more");
        Assert.That(Waiting().Single().Title, Does.Contain("Storage full"), "the full warning replaces the early one under NEEDS YOU");
        Day(1000);
        Day(990);
        Assert.That(Warnings(), Has.Count.EqualTo(2));

        Day(800);
        Assert.That(Warnings(), Has.Count.EqualTo(2), "80% is above the re-arm level");
        Assert.That(Waiting(), Has.Count.EqualTo(1));
        Day(700);
        Assert.That(Waiting(), Is.Empty, "below 75% the warning is acknowledged");

        Day(800);
        Day(880);
        Assert.That(Warnings(), Has.Count.EqualTo(3), "re-armed, it warns again");
    }

    [Test]
    public void FastFilling_WarnsBelowTheEarlyLevel()
    {
        Day(400);
        Day(600);
        var warning = Warnings().Single();
        Assert.That(warning.Body, Does.Contain("60%").And.Contain("full in about 2 days"));
    }

    [Test]
    public void WasteWaterFillingItsOwnBasin_CountsAsFull_ThoughATankSetToWaterIsEmpty()
    {
        var cargo = _colony.Blob<CargoStorageDB>();
        var store = new TypeStore(1000)
        {
            Tanks = new List<FluidTankSlot>
            {
                new() { InstanceId = 1, Volume = 500, ReservedGoodId = FluidTanks.WasteWaterId },
                new() { InstanceId = 2, Volume = 500, ReservedGoodId = "water" },
            },
        };
        cargo.TypeStores[FluidTanks.StoreTypeId] = store;
        cargo.AddRemoveCargoByVolume(_wasteWater, 495);

        Assert.That(ColonyStorageWarning.Fill(FluidTanks.StoreTypeId, store), Is.EqualTo(0.99).Within(0.001),
            "the store is half empty, but waste water has 5 m³ left");
        ColonyStorageWarning.RunDay(_colony, _day);
        Assert.That(Warnings().Single().Body, Does.Contain("Waste Water"));
    }

    [Test]
    public void FullFromTheStart_WarnsAtOnce()
    {
        Day(1000);
        Assert.That(Warnings().Single().Title, Does.Contain("Storage full"));
    }
}
