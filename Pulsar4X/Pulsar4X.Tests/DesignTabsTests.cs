using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>The Design window's tabs: which designer each opens, and which parts are facilities. No ImGui and no game.</summary>
[TestFixture]
public class DesignTabsTests
{
    const ComponentMountFlags Planet = ComponentMountFlags.PlanetInstallation;
    const ComponentMountFlags Cargo = ComponentMountFlags.ShipCargo;

    static ComponentTemplateSummary Template(string id, ComponentMountFlags mounts, string type = "Facility")
        => new(id, id, type, "") { MountFlags = mounts };

    [Test]
    public void EachTab_LeadsToItsDesigner_AndIsLitWhileItShows()
    {
        Assert.That(DesignTabs.Labels, Is.EqualTo(new[] { "All designs", "Ships", "Stations", "Ship Parts", "Facilities", "Ground Units", "Ground Parts", "Ground Groups" }));
        Assert.That(Enumerable.Range(0, 8).Select(DesignTabs.KeyAt),
            Is.EqualTo(new[] { null, "ship-design", "station-design", "component-design", "facility-design", "ground-unit-design", "ground-kit-design", "ground-group-design" }));
        for (int i = 0; i < DesignTabs.Labels.Length; i++)
            Assert.That(DesignTabs.IndexOf(DesignTabs.KeyAt(i)), Is.EqualTo(i));
        Assert.That(DesignTabs.IndexOf(DesignTabs.Missile), Is.EqualTo(-1), "the missile designer lights no tab");
    }

    [TestCase(Planet, true)]
    [TestCase(Planet | Cargo, true, TestName = "A prefab, shipped as a crate")]
    [TestCase(ComponentMountFlags.ShipComponent | Cargo, false)]
    [TestCase(Planet | ComponentMountFlags.ShipComponent | Cargo, false, TestName = "A part that also goes in a ship")]
    [TestCase(ComponentMountFlags.Missile, false)]
    public void Facility_IsWhatStandsOnlyOnAPlanet(ComponentMountFlags mounts, bool facility)
        => Assert.That(DesignTabs.IsFacility(Template("t", mounts)), Is.EqualTo(facility));

    [Test]
    public void ASavedPart_OpensUnderTheTabOfItsTemplate()
    {
        var designs = new ComponentDesignsSnapshot
        {
            Templates = new[] { Template("mine", Planet), Template("engine", ComponentMountFlags.ShipComponent, "Engine") },
            Designs = new[]
            {
                new ComponentDesignSummary("d-mine", "Mine", "mine", "mine"),
                new ComponentDesignSummary("d-engine", "Engine", "engine", "engine"),
                new ComponentDesignSummary("d-lost", "Lost", "gone", "gone"),
            },
        };
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Component, "d-mine", designs), Is.EqualTo(DesignTabs.Facility));
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Component, "d-engine", designs), Is.EqualTo(DesignTabs.Component));
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Component, "d-lost", designs), Is.EqualTo(DesignTabs.Component));
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Component, null, designs), Is.EqualTo(DesignTabs.Component));
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Ship, "d-mine", designs), Is.EqualTo(DesignTabs.Ship));
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Missile, null, null), Is.EqualTo(DesignTabs.Missile));
    }

    [Test]
    public void ASavedStation_OpensUnderStations_AndAShipUnderShips()
    {
        var designs = new ComponentDesignsSnapshot
        {
            ShipDesigns = new[]
            {
                new ShipDesignSummary("s-ship", "Courier"),
                new ShipDesignSummary("s-station", "Orbital Depot") { IsStation = true },
            },
        };
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Ship, "s-station", designs), Is.EqualTo(DesignTabs.Station));
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Ship, "s-ship", designs), Is.EqualTo(DesignTabs.Ship));
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Ship, null, designs), Is.EqualTo(DesignTabs.Ship), "a new design stays where it was asked for");
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Ship, "s-missing", designs), Is.EqualTo(DesignTabs.Ship));
        Assert.That(DesignTabs.DesignerFor(DesignTabs.Station, "s-ship", designs), Is.EqualTo(DesignTabs.Station));
    }
}

/// <summary>
/// The designers behind the tabs, on a real game and without drawing: each keeps its draft while another is used, and a part saved
/// in one is on offer in the ship designer.
/// </summary>
[TestFixture]
public class DesignTabDraftTests : ApiTestBase
{
    /// <summary>The game's design data, as the running client's lifecycle hands it to the designers.</summary>
    public interface IDesignLifecycle : IGameLifecycle, IDesignDataProvider { }

    public class LifecycleProxy : DispatchProxy
    {
        internal FactionInfoDB Info = null!;
        internal FactionTechDB Techs = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != nameof(IDesignDataProvider.TryGetDesignData))
                throw new NotSupportedException(method.Name);
            (args![0], args[1]) = (Info, Techs);
            return true;
        }
    }

    GlobalUIState _before = null!;
    IGameClient _client = null!;
    FactionInfoDB _info = null!;
    Game.Scope _scope;

    [SetUp]
    public void SetUpClient()
    {
        _scope = _game.EnterScope();
        _client = ClientFactory.CreateLocalClient(_server);
        Assert.That(_client.ConnectAsync(new ConnectRequest { PlayerName = "Tester" }).Result.Success, Is.True);
        var faction = _game.Factions[_client.Session.FactionId];
        Assert.That(faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        _info = info!;
        Assert.That(faction.TryGetDataBlob<FactionTechDB>(out var techs), Is.True);
        var data = _info.Data;
        foreach (var id in data.LockedComponentTemplates.Keys.Concat(data.LockedArmor.Keys).Concat(data.LockedTechs.Keys)
                     .Concat(data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID)).ToList())
            data.Unlock(id);
        foreach (var id in data.Techs.Keys.ToList())
            data.IncrementTechLevel(id);

        // Its constructor opens an SDL renderer, so the UI state is built bare and given only what the designers read.
        var state = (GlobalUIState)RuntimeHelpers.GetUninitializedObject(typeof(GlobalUIState));
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(GlobalUIState).GetProperty("GameClient", Hidden)!.SetValue(state, _client);
        typeof(GlobalUIState).GetProperty("WindowManager", Hidden)!.SetValue(state, new WindowManager());
        var lifecycle = DispatchProxy.Create<IDesignLifecycle, LifecycleProxy>();
        (((LifecycleProxy)lifecycle).Info, ((LifecycleProxy)lifecycle).Techs) = (_info, techs!);
        state.Lifecycle = lifecycle;
        _before = UpdateWindowState._uiState;
        UpdateWindowState._uiState = state;
    }

    [TearDown]
    public void TearDownClient()
    {
        UpdateWindowState._uiState = _before;
        _scope.Dispose();
    }

    ComponentDesign Save(string templateId, string name)
    {
        var result = _client.SubmitCommandAsync(new CreateComponentDesignCommand(_client.Session.FactionId, templateId, name, Array.Empty<DesignerInput>())).Result;
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        _client.Update();
        return _info.ComponentDesigns.Values.Single(d => d.Name == name);
    }

    [Test]
    public void ComponentAndFacility_KeepSeparateDrafts()
    {
        var battery = Save("battery-bank", "Test Battery");
        var farm = Save("farm-site", "Test Farm");
        var secondFarm = Save("farm-site", "Second Farm");
        var window = ComponentDesignWindow.GetInstance();

        window.Open(battery.UniqueID, facility: false);
        var draft = window.DisplayForTest(false).AutotestDesigner;
        Assert.That(draft, Is.Not.Null);

        window.Open(farm.UniqueID, facility: true);
        var facility = window.DisplayForTest(true).AutotestDesigner;
        Assert.That(window.DisplayForTest(true).Template!.UniqueID, Is.EqualTo("farm-site"));
        Assert.That(window.DisplayForTest(false).AutotestDesigner, Is.SameAs(draft), "opening a facility leaves the component as it was");

        window.Open(battery.UniqueID, facility: false);
        window.Open(null, facility: false);
        Assert.That(window.DisplayForTest(false).AutotestDesigner, Is.SameAs(draft), "the design already open is not loaded again over its changes");
        Assert.That(window.DisplayForTest(true).AutotestDesigner, Is.SameAs(facility));

        window.Open(secondFarm.UniqueID, facility: true);
        Assert.That(window.DisplayForTest(true).AutotestDesigner, Is.Not.SameAs(facility), "another design replaces the draft");
    }

    [Test]
    public void ShipsAndStations_KeepSeparateDrafts_EachOfItsOwnKind()
    {
        var battery = Save("battery-bank", "Test Battery");
        var shipDesign = new ShipDesign(_info, "Test Ship", new List<(ComponentDesign, int)> { (battery, 1) }, (_info.Data.Armor.Values.First(), 3f));
        var stationDesign = new ShipDesign(_info, "Test Station", new List<(ComponentDesign, int)> { (battery, 2) }, (_info.Data.Armor.Values.First(), 3f), station: true);
        _info.ShipDesigns[shipDesign.UniqueID] = shipDesign;
        _info.ShipDesigns[stationDesign.UniqueID] = stationDesign;
        var window = ShipDesignWindow.GetInstance();

        window.Open(shipDesign.UniqueID, station: false);
        var shipDraft = window.AutotestWorkingDesign!;
        Assert.That(shipDraft.Station, Is.False);
        shipDraft.Components.Add((battery, 4));

        window.Open(stationDesign.UniqueID, station: true);
        var stationDraft = window.AutotestWorkingDesign!;
        Assert.That(stationDraft.Name, Is.EqualTo("Test Station"));

        window.Resume(station: false);
        Assert.That(window.ScopeForTest, Is.False);
        Assert.That(window.AutotestWorkingDesign, Is.SameAs(shipDraft), "the Ships tab comes back to its own draft");
        Assert.That(shipDraft.Components.Select(c => c.count), Is.EqualTo(new[] { 1, 4 }), "with its unsaved edit");

        window.Resume(station: true);
        Assert.That(window.AutotestWorkingDesign, Is.SameAs(stationDraft), "and the Stations tab to its own");
    }

    [Test]
    public void ShipDraft_SurvivesAPartSavedInAnotherTab_AndIsOfferedIt()
    {
        var battery = Save("battery-bank", "Test Battery");
        var saved = new ShipDesign(_info, "Test Ship", new List<(ComponentDesign, int)> { (battery, 1) }, (_info.Data.Armor.Values.First(), 3f));
        _info.ShipDesigns[saved.UniqueID] = saved;
        var ship = ShipDesignWindow.GetInstance();
        ship.Open(saved.UniqueID);
        var draft = ship.AutotestWorkingDesign!;
        // An edit the player has not saved: the working design's list is the one the designer edits.
        draft.Components.Add((battery, 4));
        ship.RefreshPartsIfChanged();

        var reactor = Save("rtg", "Fresh Reactor");
        var farm = Save("farm-site", "Fresh Farm");
        ship.Resume();
        ship.RefreshPartsIfChanged();

        Assert.That(ship.AutotestWorkingDesign, Is.SameAs(draft));
        Assert.That(draft.Components.Select(c => c.count), Is.EqualTo(new[] { 1, 4 }));
        Assert.That(ship.PartsForTest, Does.Contain(reactor).And.Contain(farm));
    }
}
