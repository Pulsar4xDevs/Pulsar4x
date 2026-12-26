using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.People.Orders;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The Colony Admin holds the administrator's offices, the officer and head seats, and the logistics office. A market or industry
/// head needs a Market or Industry seat in a Colony Admin on the colony.
/// </summary>
[TestFixture]
public class ColonyAdminUnifyTests : BridgeShipsBase
{
    const string Site = "admin-complex", Prefab = "admin-complex-prefab";
    const OfficerSeatRole Market = OfficerSeatRole.Market, Industry = OfficerSeatRole.Industry;

    // ---------------- helpers ----------------

    ComponentDesign Admin(string template, int logistics, params OfficerSeatRole[] seats)
        => DesignFrom(_faction, template, $"{template} {logistics} {string.Join(" ", seats)}", designer =>
        {
            designer.ComponentDesignProperties["Logistic Capacity"].SetValueFromInput(logistics);
            for (int i = 0; i < seats.Length; i++)
                designer.ComponentDesignProperties["Seat " + (i + 1)].SetValueFromInput((int)seats[i]);
        });

    /// <summary>The player's Earth colony with every Colony Admin taken away.</summary>
    Entity ColonyWithoutAdmin()
    {
        var colony = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Single(c => c.FactionOwnerID == _faction.Id);
        foreach (var room in Instances(colony).AllComponents.Values.Where(c => c.Design.HasAttribute<AdminSpaceAtb>()).ToList())
            colony.RemoveComponent(room);
        return colony;
    }

    static ComponentInstancesDB Instances(Entity colony)
        => colony.TryGetDataBlob<ComponentInstancesDB>(out var db) ? db : throw new KeyNotFoundException(nameof(ComponentInstancesDB));

    static ComponentInstance Install(Entity colony, ComponentDesign design)
    {
        var instance = new ComponentInstance(design);
        colony.AddComponent(instance);
        return instance;
    }

    Entity Civilian(string name) => CommanderFactory.Create(_sol, _faction.Id, new CommanderDB(name, 1, CommanderTypes.Civilian));

    static int PostOf(Entity person)
        => person.TryGetDataBlob<CommanderDB>(out var db) ? db.AssignedTo : throw new KeyNotFoundException(nameof(CommanderDB));

    CommandResult Send(Entity colony, GameCommand command) => new CommandTranslator(_game).Translate(_faction, colony, command);

    ColonyView View(Entity colony) => new GameProjector(_game).ProjectEntity(colony, _faction.Id).GetView<ColonyView>()!;

    static int Capacity(Entity colony) => colony.TryGetDataBlob<LogiBaseDB>(out var db) ? db.Capacity : 0;

    // ---------------- the templates ----------------

    [Test]
    public void TheTemplates_AreOneSiteAndOnePrefab_AndTheOldOnesAreGone()
    {
        var templates = _game.StartingGameData.ComponentTemplates;
        Assert.That(templates.Keys, Does.Not.Contain("logistics-office").And.Not.Contain("logistics-office-site"));
        Assert.That(templates[Site].Name, Is.EqualTo("Colony Admin"));
        Assert.That(templates[Prefab].Name, Is.EqualTo("Prefab Colony Admin"));
        Assert.That(templates[Site].Properties.Concat(templates[Prefab].Properties).Select(p => p.Name), Does.Not.Contain("Office Space"));

        Assert.That(templates[Site].MountType.HasFlag(ComponentMountType.ShipCargo), Is.False, "assembled in place");
        Assert.That(templates[Prefab].MountType.HasFlag(ComponentMountType.ShipCargo), Is.True, "freighted");
        Assert.That(DropPods.IsPrefab(templates[Prefab]), Is.True);
        Assert.That(templates[Prefab].CargoTypeID, Is.EqualTo(General));

        foreach (var template in new[] { templates[Site], templates[Prefab] })
            for (int i = 1; i <= 6; i++)
                Assert.That(template.Properties.Single(p => p.Name == "Seat " + i).MaxFormula, Is.EqualTo("6"), "Market and Industry can be picked");
        foreach (var seat in templates["ship-command"].Properties.Where(p => p.Name.StartsWith("Seat ") && p.EnumTypeName != null))
            Assert.That(seat.MaxFormula, Is.EqualTo("4"), "a ship is not offered them");
    }

    [Test]
    public void APlainColonyAdmin_IsWhatTheOldOneWasAtTheDefaultOfficeSpace()
    {
        var plain = Admin(Site, 0);

        Assert.That(plain.MassPerUnit, Is.EqualTo(100_000));
        Assert.That(plain.CrewReq, Is.EqualTo(250));
        Assert.That(plain.CreditCost, Is.EqualTo(120));
        Assert.That(plain.IndustryPointCosts, Is.EqualTo(10_000));
        Assert.That(plain.GetAttribute<PowerConsumerAtb>().Draw_kW, Is.EqualTo(125).Within(1e-6));
        Assert.That(plain.DisplayProperties["Ground Area"], Is.EqualTo(2000).Within(1e-6));
        var space = plain.GetAttribute<AdminSpaceAtb>();
        Assert.That((space.AdminLevel, space.ConsoleSpace), Is.EqualTo((AdminLevel.Colony, 1000)));
    }

    [TestCase(Site, 20)]
    [TestCase(Prefab, 2)]
    public void LogisticCapacity_AddsAnOfficeAndItsOverhead_OnlyAboveZero(string template, int capacity)
    {
        var none = Admin(template, 0);
        var some = Admin(template, capacity);
        var more = Admin(template, capacity * 2);

        Assert.That(none.HasAttribute<LogiBaseAtb>(), Is.False);
        Assert.That(some.GetAttribute<LogiBaseAtb>().LogisicCapacity, Is.EqualTo(capacity));
        Assert.That(more.GetAttribute<LogiBaseAtb>().LogisicCapacity, Is.EqualTo(capacity * 2));
        // At the old offices' default capacities the overhead is what those offices were.
        bool site = template == Site;
        Assert.That(some.MassPerUnit - none.MassPerUnit, Is.EqualTo(site ? 25_000 : 1000));
        Assert.That(some.CrewReq - none.CrewReq, Is.EqualTo(site ? 40 : 2));
        Assert.That(some.CreditCost - none.CreditCost, Is.EqualTo(site ? 120 : 60));
        Assert.That(some.IndustryPointCosts - none.IndustryPointCosts, Is.EqualTo(site ? 8000 : 1000));
        Assert.That(more.MassPerUnit, Is.GreaterThan(some.MassPerUnit));

        var colony = ColonyWithoutAdmin();
        Assert.That(Capacity(colony), Is.EqualTo(0), "the logistics went with the City Hall");
        Install(colony, none);
        Assert.That(colony.HasDataBlob<LogiBaseDB>(), Is.False);
        var office = Install(colony, some);
        Assert.That(Capacity(colony), Is.EqualTo(capacity));
        colony.RemoveComponent(office);
        Assert.That(colony.HasDataBlob<LogiBaseDB>(), Is.False);
    }

    // ---------------- the heads' seats ----------------

    [Test]
    public void AHead_IsRefused_WithoutASeatInAColonyAdmin_AndTheSnapshotSaysWhy()
    {
        var colony = ColonyWithoutAdmin();
        Install(colony, Admin(Site, 20, OfficerSeatRole.Sensors));
        var person = Civilian("Ada");

        var market = Send(colony, new SeatMarketHeadCommand(colony.Id, person.Id));
        var industry = Send(colony, new SeatIndustryHeadCommand(colony.Id, person.Id));

        Assert.That((market.Accepted, market.RejectionReason),
            Is.EqualTo((false, "This colony has no Market seat. Build a Colony Admin with a Market seat.")));
        Assert.That((industry.Accepted, industry.RejectionReason),
            Is.EqualTo((false, "This colony has no Industry seat. Build a Colony Admin with an Industry seat.")));
        SeatMarketHeadOrder.Create(colony, person.Id).Execute(colony.StarSysDateTime);
        SeatIndustryHeadOrder.Create(colony, person.Id).Execute(colony.StarSysDateTime);
        Assert.That((MarketSeat.HasHead(colony), IndustrySeat.HasHead(colony), PostOf(person)), Is.EqualTo((false, false, -1)), "the orders refuse too");
        var view = View(colony);
        Assert.That((view.MarketSeatRefusal, view.IndustrySeatRefusal), Is.EqualTo((market.RejectionReason, industry.RejectionReason)));
    }

    [TestCase(Site)]
    [TestCase(Prefab)]
    public void AHead_IsSeated_WithASeat(string template)
    {
        var colony = ColonyWithoutAdmin();
        Install(colony, Admin(template, 0, Market, Industry));
        var trader = Civilian("Mara");
        var maker = Civilian("Ines");

        Assert.That(Send(colony, new SeatMarketHeadCommand(colony.Id, trader.Id)).Accepted, Is.True);
        // The colony's seat list does the same.
        if (!colony.TryGetDataBlob<OfficerSeatsDB>(out var seats)) throw new KeyNotFoundException(nameof(OfficerSeatsDB));
        int industrySeat = seats.Seats.Single(s => s.Role == Industry).Id;
        Assert.That(Send(colony, new AssignOfficerSeatCommand(colony.Id, industrySeat, maker.Id)).Accepted, Is.True);

        Assert.That((MarketSeat.HeadId(colony), IndustrySeat.HeadId(colony)), Is.EqualTo((trader.Id, maker.Id)));
        var view = View(colony);
        Assert.That((view.MarketSeatRefusal, view.IndustrySeatRefusal), Is.EqualTo(((string?)null, (string?)null)));
        var shown = new GameProjector(_game).ProjectEntity(colony, _faction.Id).GetView<OfficerSeatsView>()!.Seats;
        Assert.That(shown.Single(s => s.Role == "Industry").OfficerId, Is.EqualTo(maker.Id));

        Assert.That(Send(colony, new AssignOfficerSeatCommand(colony.Id, industrySeat, -1)).Accepted, Is.True);
        Assert.That((IndustrySeat.HasHead(colony), PostOf(maker)), Is.EqualTo((false, -1)));
    }

    [Test]
    public void ABackupSeat_KeepsTheHeads_AndTheyAreUnseatedWhenTheLastIsGone()
    {
        var colony = ColonyWithoutAdmin();
        var first = Install(colony, Admin(Site, 0, Market, Industry));
        var backup = Install(colony, Admin(Prefab, 0, Market, Industry));
        var trader = Civilian("Mara");
        var maker = Civilian("Ines");
        Assert.That(MarketSeat.Seat(colony, trader, colony.StarSysDateTime), Is.Null);
        Assert.That(IndustrySeat.Seat(colony, maker, colony.StarSysDateTime), Is.Null);
        Assert.That(OfficerSeatsDB.ActiveSeat(colony, Market)!.RoomId, Is.EqualTo(first.UniqueID));

        colony.RemoveComponent(first);
        Assert.That(OfficerSeatsDB.ActiveSeat(colony, Market)!.RoomId, Is.EqualTo(backup.UniqueID));
        Assert.That((MarketSeat.HeadId(colony), IndustrySeat.HeadId(colony)), Is.EqualTo((trader.Id, maker.Id)), "the backup takes over");

        colony.RemoveComponent(backup);
        Assert.That((MarketSeat.HasHead(colony), IndustrySeat.HasHead(colony)), Is.EqualTo((false, false)));
        Assert.That((PostOf(trader), PostOf(maker)), Is.EqualTo((-1, -1)), "free for another post");
    }

    [Test]
    public void ADamagedColonyAdmin_GivesNoHead_UntilItIsRepaired()
    {
        var colony = ColonyWithoutAdmin();
        var office = Install(colony, Admin(Site, 0, Industry));
        var maker = Civilian("Ines");
        Assert.That(IndustrySeat.Seat(colony, maker, colony.StarSysDateTime), Is.Null);

        office.HealthPercent = 0f;
        Assert.That(IndustrySeat.HasHead(colony), Is.False);
        Assert.That(IndustrySeat.Seat(colony, Civilian("Other"), colony.StarSysDateTime), Does.Contain("too damaged"));

        office.HealthPercent = 1f;
        Assert.That(IndustrySeat.HeadId(colony), Is.EqualTo(maker.Id));
    }

    [Test]
    public void TheAdministrator_StillRunsIndustry_WithTheAutomationTech_AndNoIndustrySeat()
    {
        var colony = ColonyWithoutAdmin();
        Install(colony, Admin(Site, 0));
        if (!colony.TryGetDataBlob<AdminSpaceDB>(out var chairs)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        var administrator = Civilian("Ada");
        Assert.That(Send(colony, new AssignAdministratorCommand(colony.Id, administrator.Id)).Accepted, Is.True);
        Assert.That(chairs.CommanderSeats.Single().CommanderID, Is.EqualTo(administrator.Id));
        Assert.That(ColonyAutomation.RunsIndustry(colony), Is.False, "not researched");

        _info.Data.Unlock(ColonyAutomation.TechId);
        if (_info.Data.Techs[ColonyAutomation.TechId].Level < ColonyAutomation.DeputyTier)
            _info.Data.IncrementTechLevel(ColonyAutomation.TechId);

        Assert.That(ColonyAutomation.RunsIndustry(colony), Is.True);
    }

    // ---------------- the starts ----------------

    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.ExpanseFlashpoint")]
    public void EveryStartColony_HasLogistics_AndASeatForBothHeads(string scenario)
    {
        var paths = new List<string> { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path };
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        Assert.That(ModDataReferences.FindMissing(store), Is.Empty);
        var game = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678))!.Value.game;

        var expected = new Dictionary<string, int>
        {
            ["Earth HQ"] = 20, ["Mars HQ"] = 2, ["Luna Concord"] = 10, ["Ceres Depot"] = 10,
            ["Americas Compact"] = 20, ["Sino-Pacific Coalition"] = 20, ["Euro Consortium"] = 20,
        };
        var colonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
        Assert.That(colonies, Is.Not.Empty);
        foreach (var colony in colonies)
        {
            if (!colony.TryGetDataBlob<NameDB>(out var name)) throw new KeyNotFoundException(nameof(NameDB));
            int capacity = scenario.EndsWith("ExpanseFlashpoint") ? 2 : expected[name.DefaultName];
            Assert.That(Capacity(colony), Is.EqualTo(capacity), name.DefaultName + " logistics");
            Assert.That(OfficerSeatsDB.HeadSeatRefusal(colony, Market), Is.Null, name.DefaultName);
            Assert.That(OfficerSeatsDB.HeadSeatRefusal(colony, Industry), Is.Null, name.DefaultName);
            // An NPC start seats both heads; the player appoints theirs.
            bool npc = colony.FactionOwnerID != game.LocalHumanFactionId;
            if (npc && !scenario.EndsWith("ExpanseFlashpoint"))
                Assert.That(MarketSeat.HasHead(colony) && IndustrySeat.HasHead(colony), Is.True, name.DefaultName + " heads");
        }
    }

    [Test]
    public void NoGameData_NamesTheOldOfficesOrTheOfficeSpaceSlider()
    {
        foreach (var file in Directory.GetFiles("Data", "*.json", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            Assert.That(text, Does.Not.Contain("logistics-office").And.Not.Contain("\"Office Space\""), file);
        }
    }
}
