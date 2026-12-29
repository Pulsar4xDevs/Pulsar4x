using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.Salvage;

/// <summary>
/// An Early Tech game round Earth for the wreck and salvage tests (docs/plans/wrecks-salvage-spec.md). The Starship has one
/// cockpit (bridge), one crew quarters, a battery and two solar panels (its power supply), a cargo hold and a fuel tank.
/// </summary>
public abstract class SalvageTestBase
{
    protected const string General = "general-storage";

    protected Game _game = null!;
    protected Entity _faction = null!;
    protected FactionInfoDB _info = null!;
    protected StarSystem _sol = null!;
    protected Entity _earth = null!;
    protected ShipDesign _design = null!;
    protected ComponentDesign _shuttlebay = null!;

    [SetUp]
    public void SetUpGame()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        _game = result!.Value.game;
        _faction = result.Value.faction;
        _game.Settings.EnforceSingleThread = true;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        // Shuttlebay rework 1219: the stock Starship carried a Light shuttlebay and a bunk for its crew; these tests start from the
        // Starship as it was, without them (a bay is added where a test needs one).
        // Early Tech tutorial 1219: the stock Starship has no cargo hold or shuttle bay now either; the hold these tests load is put back.
        var starship = _info.ShipDesigns["early-ship-design-starship"];
        var parts = starship.Components.Where(c => !c.design.HasAttribute<Pulsar4X.Storage.CargoTransferAtb>()
                                                   && c.design.UniqueID != "default-design-crew-quarters-1").ToList();
        parts.Add((_info.ComponentDesigns["default-design-cargo-hold-1t"], 1));
        // 30 Dec starter redesign: the stock Starship is unarmoured now; these tests damage armour plates, so the test hull keeps the old 13.
        _design = new ShipDesign(_info, "Starship", parts, (starship.Armor.type, 13f));
        _shuttlebay = _info.ComponentDesigns["default-design-shuttlebay"];
    }

    /// <summary>A second faction that knows the same goods, so it can own and fly ships.</summary>
    protected Entity Rival(string name = "Rival")
    {
        var rival = FactionFactory.CreateFaction(_game, name);
        if (!rival.TryGetDataBlob<FactionInfoDB>(out var rivalFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var goods = rivalFactionInfoDB.Data.CargoGoods;
        foreach (var good in _info.Data.CargoGoods.GetAll().Values)
            if (!goods.Contains(good.ID))
            {
                if (good is Pulsar4X.Industry.Mineral mineral)
                    goods.Add(mineral);
                else if (good is Pulsar4X.Industry.ProcessedMaterial material)
                    goods.Add(material);
                else
                    goods.Add(good);
            }
        return rival;
    }

    protected Entity NewShip(Entity owner, string name, double xOffset = 0, ShipDesign? design = null)
    {
        if (!_earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = massVolumeDB.RadiusInM * 6;
        return ShipFactory.CreateShip(design ?? _design, owner, new Vector3(r + xOffset, 0, 0), _earth, name);
    }

    /// <summary>The Starship's parts without its cockpit and crew quarters: an automated ship.</summary>
    protected ShipDesign DroneDesign()
        => new ShipDesign(_info, "Drone",
            _design.Components.Where(c => !ShipCrew.IsBridge(c.design) && ShipCrew.BerthsPer(c.design) == 0).ToList(), _design.Armor);

    protected static List<ComponentInstance> Parts(Entity ship, Func<ComponentDesign, bool> which)
        => (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Values.Where(c => which(c.Design)).OrderBy(c => c.SlotId).ToList();

    protected static ComponentInstance[] Bridges(Entity ship) => Parts(ship, ShipCrew.IsBridge).ToArray();

    protected static ComponentInstance[] Power(Entity ship) => Parts(ship, Wrecks.IsPowerSupply).ToArray();

    protected static ComponentInstance[] Quarters(Entity ship) => Parts(ship, d => ShipCrew.BerthsPer(d) > 0).ToArray();

    protected static DamageApplication Destroy(Entity ship, params ComponentInstance[] parts)
        => Apply(ship, parts.Select(p => new ComponentDamage(p.SlotId!, p.HealthPercent, 0f, true)).ToList());

    protected static DamageApplication Damage(Entity ship, ComponentInstance part, float health)
        => Apply(ship, new List<ComponentDamage> { new(part.SlotId!, part.HealthPercent, health, false) });

    protected static DamageApplication Apply(Entity ship, List<ComponentDamage> changes)
        => DamageResultApplier.Apply(ship, new DamageResult(DamageStatus.Completed, "test", changes, Array.Empty<Breach>(), Array.Empty<DebrisBody>()));

    protected List<Entity> WrecksIn() => _sol.GetAllEntitiesWithDataBlob<WreckDB>().Where(w => w.IsValid).ToList();

    protected List<Entity> Lifeboats() => _sol.GetAllEntitiesWithDataBlob<LifeboatDB>().Where(w => w.IsValid).ToList();

    /// <summary>Wrecks the ship by destroying its bridge (its crew stay aboard: its power still runs). Returns the wreck.</summary>
    protected Entity WreckByBridge(Entity ship)
    {
        int before = WrecksIn().Count;
        var applied = Destroy(ship, Bridges(ship));
        Assert.That(applied.ShipDestroyed, Is.True);
        var wrecks = WrecksIn();
        Assert.That(wrecks.Count, Is.EqualTo(before + 1));
        return wrecks.OrderByDescending(w => w.Id).First();
    }

    /// <summary>A design made from a basemod template with its default sizes, the template unlocked first.</summary>
    protected ComponentDesign DesignFrom(Entity faction, string templateId, string name, Action<ComponentDesigner>? set = null)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.Data.Unlock(templateId);
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(info.Data.ComponentTemplates[templateId], info.Data, factionTechDB);
        set?.Invoke(designer);
        designer.Name = name;
        return designer.CreateDesign(faction);
    }

    /// <summary>Gives the ship general storage of at least <paramref name="m3"/> m³ (copies of the faction's biggest general hold).</summary>
    protected void AddHold(Entity ship, double m3)
    {
        var hold = _info.ComponentDesigns.Values
            .Where(d => d.TryGetAttribute<CargoStorageAtb>(out var a) && a.StoreTypeID == General && ShipRefitIsShipPart(d))
            .OrderByDescending(d => d.GetAttribute<CargoStorageAtb>().MaxVolume).First();
        double each = hold.GetAttribute<CargoStorageAtb>().MaxVolume;
        for (double v = 0; v < m3; v += each)
            ship.AddComponent(new ComponentInstance(hold));
    }

    static bool ShipRefitIsShipPart(ComponentDesign d) => Pulsar4X.Industry.ShipRefitJob.IsShipPart(d);

    protected void Run(TimeSpan span, TimeSpan step)
    {
        var end = _game.TimePulse.GameGlobalDateTime + span;
        while (_game.TimePulse.GameGlobalDateTime < end)
        {
            _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + step);
            _game.TimePulse.WaitUntilStopped();
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
        }
    }
}
