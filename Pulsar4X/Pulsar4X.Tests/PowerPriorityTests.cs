using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// The colony power priority order (docs/plans/power-priority-order.md): consumer tiers and the two
/// battery entries in a player-editable, saved order, with today's rule as the default.
/// </summary>
[TestFixture]
public class PowerPriorityTests
{
    const double Day = 86400;

    ModDataStore _store = null!;
    Game _game = null!;
    StarSystem _sol = null!;
    Entity _player = null!;
    Entity _species = null!;
    Entity _earth = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);

        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        _game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(_game, _store.Systems["system-sol"]);

        _player = FactionFactory.CreateBasicFaction(_game, "United Earth Corp", "UEC", 0);
        _player.FactionOwnerID = _player.Id;
        _game.LocalHumanFactionId = _player.Id;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _species = SpeciesFactory.CreateFromBlueprint(_sol, _store.Species["species-human"]);
        _species.FactionOwnerID = _player.Id;
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Species.Add(_species);

        var earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        _earth = ColonyFactory.CreateFromBlueprint(_game, _player, _species, _sol, earth, _store.Colonies["colony-earth"]);
        // Take the scenario's start bank off: each test sets up the batteries it needs.
        if (!_earth.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        if (instances.TryGetComponentsByAttribute<EnergyStoreAtb>(out var bank))
            foreach (var unit in bank.ToList())
                _earth.RemoveComponent(unit);
        Assert.That(Power.StoreMax_kJ, Is.EqualTo(0));
    }

    ColonyPowerDB Power => _earth.TryGetDataBlob<ColonyPowerDB>(out var colonyPowerDB) ? colonyPowerDB : throw new KeyNotFoundException(nameof(ColonyPowerDB));

    static List<PowerPriority> Order(params PowerPriority[] entries) => entries.ToList();

    /// <summary>The default order with <paramref name="entry"/> moved to just above <paramref name="above"/>.</summary>
    static List<PowerPriority> Moved(PowerPriority entry, PowerPriority above)
    {
        var order = PowerPriorityOrder.Default.Where(e => e != entry).ToList();
        order.Insert(order.IndexOf(above), entry);
        return order;
    }

    static readonly Dictionary<PowerTier, double> HandDemand = new()
    {
        [PowerTier.LifeSupport] = 100,
        [PowerTier.Control] = 50,
        [PowerTier.Industry] = 200,
        [PowerTier.Mining] = 100,
        [PowerTier.Research] = 100,
    };

    // ---- the dispatch rule ----

    [Test]
    public void ResearchAboveIndustry_ShortPowerServesResearch_AndCutsIndustry()
    {
        // 300 kW for 550 kW of demand: 150 go to life support and control, 150 are left.
        var fallback = ColonyPowerProcessor.Dispatch(PowerPriorityOrder.Default, 300, 0, 0, HandDemand).Shares;
        Assert.That(fallback[PowerTier.Industry], Is.EqualTo(0.75), "default: industry takes the 150 first");
        Assert.That(fallback[PowerTier.Research], Is.EqualTo(0), "default: research is last");

        var order = Moved(PowerPriority.Research, PowerPriority.Industry);
        var shares = ColonyPowerProcessor.Dispatch(order, 300, 0, 0, HandDemand).Shares;
        Assert.That(shares[PowerTier.LifeSupport], Is.EqualTo(1));
        Assert.That(shares[PowerTier.Control], Is.EqualTo(1));
        Assert.That(shares[PowerTier.Research], Is.EqualTo(1), "research now comes before industry");
        Assert.That(shares[PowerTier.Industry], Is.EqualTo(0.25), "industry gets the 50 left");
        Assert.That(shares[PowerTier.Mining], Is.EqualTo(0));
    }

    [Test]
    public void BatteryChargeAboveAConsumer_TakesThePowerThatConsumerHad()
    {
        // 600 kW covers all 550 kW of demand; the batteries want 120 kW.
        var fallback = ColonyPowerProcessor.Dispatch(PowerPriorityOrder.Default, 600, 0, 120, HandDemand);
        Assert.That(fallback.Shares.Values, Is.All.EqualTo(1));
        Assert.That(fallback.ChargeIn_kW, Is.EqualTo(50), "default: only the spare 50 kW charges");

        var order = Moved(PowerPriority.BatteryCharge, PowerPriority.Research);
        var charged = ColonyPowerProcessor.Dispatch(order, 600, 0, 120, HandDemand);
        Assert.That(charged.ChargeIn_kW, Is.EqualTo(120), "charging is served before research");
        Assert.That(charged.Shares[PowerTier.Research], Is.EqualTo(0.3), "research gets the 30 kW left");
        Assert.That(charged.Shares[PowerTier.Mining], Is.EqualTo(1));
    }

    [Test]
    public void BatteryDischargeBelowAConsumer_GivesThatConsumerNoBackup()
    {
        // 100 kW from the grid, 1,000 kW the batteries could give.
        var fallback = ColonyPowerProcessor.Dispatch(PowerPriorityOrder.Default, 100, 1000, 0, HandDemand);
        Assert.That(fallback.Shares.Values, Is.All.EqualTo(1), "default: the batteries cover every tier");
        Assert.That(fallback.DischargeOut_kW, Is.EqualTo(450));

        // Discharge just above research: only research may draw on the batteries.
        var order = Moved(PowerPriority.BatteryDischarge, PowerPriority.Research);
        var low = ColonyPowerProcessor.Dispatch(order, 100, 1000, 0, HandDemand);
        Assert.That(low.Shares[PowerTier.LifeSupport], Is.EqualTo(1), "the grid's 100 kW");
        Assert.That(low.Shares[PowerTier.Control], Is.EqualTo(0));
        Assert.That(low.Shares[PowerTier.Industry], Is.EqualTo(0));
        Assert.That(low.Shares[PowerTier.Mining], Is.EqualTo(0));
        Assert.That(low.Shares[PowerTier.Research], Is.EqualTo(1));
        Assert.That(low.DischargeOut_kW, Is.EqualTo(100));
    }

    [Test]
    public void DefaultOrder_IsTheOldRule()
    {
        Assert.That(PowerPriorityOrder.Default, Is.EqualTo(new[]
        {
            PowerPriority.BatteryDischarge, PowerPriority.LifeSupport, PowerPriority.Control, PowerPriority.Storage,
            PowerPriority.Industry, PowerPriority.Mining, PowerPriority.Research, PowerPriority.BatteryCharge,
        }));
        Assert.That(PowerPriorityOrder.Default.Any(e => (int)e == (int)PowerTier.Charging), Is.False,
            "the reserved Charging tier is not an entry");

        // Old rule: a surplus charges up to the want, a shortfall draws the batteries up to their supply,
        // and the tiers share delivered - charge + discharge in PowerTier order.
        foreach (double delivered in new[] { 0.0, 120, 300, 549.9999, 550, 600, 900 })
        foreach (double supply in new[] { 0.0, 80, 1000 })
        foreach (double want in new[] { 0.0, 40, 500 })
        {
            double demand = HandDemand.Values.Sum();
            double surplus = delivered - demand;
            double chargeIn = surplus > 0 ? Math.Min(surplus, want) : 0;
            double dischargeOut = surplus < 0 ? Math.Min(-surplus, supply) : 0;
            var old = new Dictionary<PowerTier, double>();
            double left = delivered - chargeIn + dischargeOut;
            foreach (PowerTier tier in Enum.GetValues(typeof(PowerTier)))
            {
                double d = HandDemand.TryGetValue(tier, out var v) ? v : 0;
                if (d <= 0) { old[tier] = 1; continue; }
                double got = Math.Min(left, d);
                old[tier] = got >= d * (1 - 1e-9) ? 1 : got / d;
                left -= got;
            }

            var now = ColonyPowerProcessor.Dispatch(PowerPriorityOrder.Default, delivered, supply, want, HandDemand);
            string at = $"delivered {delivered}, supply {supply}, want {want}";
            Assert.That(now.ChargeIn_kW, Is.EqualTo(chargeIn).Within(1e-9), at);
            Assert.That(now.DischargeOut_kW, Is.EqualTo(dischargeOut).Within(1e-9), at);
            foreach (var (tier, share) in old)
                Assert.That(now.Shares[tier], Is.EqualTo(share).Within(1e-9), $"{tier}, {at}");
        }
    }

    // ---- the daily pass ----

    [Test]
    public void DailyPass_ResearchAboveIndustry_OnEarth()
    {
        // Size the population so that, after life support, control and storage, there is industry's
        // demand plus half of research's: the default order then fills industry and cuts research.
        ColonyPowerProcessor.Recalc(_earth);
        var power = Power;
        double Tier(PowerTier t) => power.DemandByTier.TryGetValue(t, out var d) ? d : 0;
        double research = Tier(PowerTier.Research);
        double industry = Tier(PowerTier.Industry);
        Assert.That(research, Is.GreaterThan(0));
        Assert.That(industry, Is.GreaterThan(0));
        double lifeSupport = power.Delivered_kW - Tier(PowerTier.Control) - Tier(PowerTier.Storage) - industry - research / 2;
        double perPerson = power.LifeSupport_kW / power.LifeSupportColonists;
        if (!_earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var population = colonyInfoDB.Population;
        long pool = power.LifeSupportColonists - population.Values.Sum();
        long people = (long)(lifeSupport / perPerson) - pool;
        Assert.That(people, Is.GreaterThan(0));
        population[_species.Id] = people;

        ColonyPowerProcessor.RunDay(_earth);
        Assert.That(power.TierSatisfaction[PowerTier.LifeSupport], Is.EqualTo(1));
        Assert.That(power.TierSatisfaction[PowerTier.Industry], Is.EqualTo(1), "default: industry first");
        Assert.That(power.TierSatisfaction[PowerTier.Research], Is.LessThan(1), "default: research short");

        Assert.That(ColonyPowerProcessor.SetPriorityOrder(_earth, Moved(PowerPriority.Research, PowerPriority.Industry)), Is.Null);
        ColonyPowerProcessor.RunDay(_earth);
        Assert.That(power.TierSatisfaction[PowerTier.LifeSupport], Is.EqualTo(1));
        Assert.That(power.TierSatisfaction[PowerTier.Research], Is.EqualTo(1), "research before industry");
        Assert.That(power.TierSatisfaction[PowerTier.Industry], Is.LessThan(1), "industry short");
        Assert.That(ColonyPowerProcessor.Satisfaction(_earth, PowerTier.Research), Is.EqualTo(1));
    }

    [Test]
    public void DailyPass_BatteryChargeAboveResearch_ChargingTakesResearchsPower()
    {
        // Fifty empty 1000 t packs want far more than Earth's spare (2.5e10 kJ over a day is ~320 MW).
        _earth.AddComponent(TemplateDesign("grid-battery"), 50);
        var power = Power;
        Assert.That(power.Delivered_kW - power.Demand_kW, Is.LessThan(ColonyPowerProcessor.ChargeWant_kW(power, Day)),
            "the batteries want more than the plants have spare");

        ColonyPowerProcessor.RunDay(_earth);
        double delivered = power.Dispatched_kW * power.GridEfficiency;
        double research = power.DemandByTier[PowerTier.Research];
        Assert.That(research, Is.GreaterThan(0));
        Assert.That(power.TierSatisfaction.Values, Is.All.EqualTo(1), "default: charging waits for all demand");
        Assert.That(power.BatteryCharge_kW, Is.EqualTo(delivered - power.Demand_kW).Within(1e-6), "only the spare charges");

        Assert.That(ColonyPowerProcessor.SetPriorityOrder(_earth, Moved(PowerPriority.BatteryCharge, PowerPriority.Research)), Is.Null);
        // Empty again: discharge is still first, so a charged store would cover research from the batteries.
        power.Stored_kJ = 0;
        ColonyPowerProcessor.RunDay(_earth);
        delivered = power.Dispatched_kW * power.GridEfficiency;
        Assert.That(power.TierSatisfaction[PowerTier.Research], Is.EqualTo(0), "the batteries took research's power");
        Assert.That(power.BatteryCharge_kW, Is.EqualTo(delivered - (power.Demand_kW - research)).Within(1e-6));
        foreach (var tier in new[] { PowerTier.LifeSupport, PowerTier.Control, PowerTier.Storage, PowerTier.Industry, PowerTier.Mining })
            Assert.That(power.TierSatisfaction[tier], Is.EqualTo(1), tier.ToString());
    }

    // ---- saved state ----

    [Test]
    public void OldSave_WithoutTheField_LoadsTheDefaultOrder()
    {
        var old = Newtonsoft.Json.JsonConvert.DeserializeObject<ColonyPowerDB>("{\"EnergyTypeID\":\"electricity\",\"Demand_kW\":5.0}")!;
        Assert.That(old.PriorityOrder, Is.EqualTo(PowerPriorityOrder.Default));
        Assert.That(ColonyPowerProcessor.PriorityOrder(old), Is.EqualTo(PowerPriorityOrder.Default));

        // A saved null or a broken list reads as the default.
        var broken = Newtonsoft.Json.JsonConvert.DeserializeObject<ColonyPowerDB>("{\"PriorityOrder\":null}")!;
        Assert.That(ColonyPowerProcessor.PriorityOrder(broken), Is.EqualTo(PowerPriorityOrder.Default));
        broken.PriorityOrder = Order(PowerPriority.Research, PowerPriority.Research);
        Assert.That(ColonyPowerProcessor.PriorityOrder(broken), Is.EqualTo(PowerPriorityOrder.Default));
        Assert.That(((ColonyPowerDB)broken.Clone()).PriorityOrder, Is.EqualTo(broken.PriorityOrder), "the copy keeps what was saved");
    }

    [Test]
    public void SaveRoundTrip_KeepsACustomOrder_WithoutAppendingToTheDefault()
    {
        var custom = Moved(PowerPriority.Research, PowerPriority.LifeSupport);
        Assert.That(ColonyPowerProcessor.SetPriorityOrder(_earth, custom), Is.Null);

        var json = Newtonsoft.Json.JsonConvert.SerializeObject(Power);
        var copy = Newtonsoft.Json.JsonConvert.DeserializeObject<ColonyPowerDB>(json)!;
        Assert.That(copy.PriorityOrder, Is.EqualTo(custom));

        var loaded = Game.Load(Game.Save(_game));
        var colony = loaded.Systems.Single(s => s.ID == "system-sol")
            .GetAllEntitiesWithDataBlob<ColonyPowerDB>().Single(e => e.Id == _earth.Id);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var colonyColonyPowerDB)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        Assert.That(colonyColonyPowerDB.PriorityOrder, Is.EqualTo(custom));
    }

    // ---- API ----

    CommandResult Send(GameCommand command) => new CommandTranslator(_game).Translate(_player, _earth, command);

    IReadOnlyList<PowerPriorityEntry> ViewOrder()
        => new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<ColonyPowerView>()!.PriorityOrder;

    [Test]
    public void Api_ReadsTheOrder_AndReordersIt()
    {
        Assert.That(ViewOrder(), Is.EqualTo(new[]
        {
            PowerPriorityEntry.BatteryDischarge, PowerPriorityEntry.LifeSupport, PowerPriorityEntry.Control, PowerPriorityEntry.Storage,
            PowerPriorityEntry.Industry, PowerPriorityEntry.Mining, PowerPriorityEntry.Research, PowerPriorityEntry.BatteryCharge,
        }));

        var reordered = new[]
        {
            PowerPriorityEntry.LifeSupport, PowerPriorityEntry.BatteryCharge, PowerPriorityEntry.Research, PowerPriorityEntry.Control,
            PowerPriorityEntry.Storage, PowerPriorityEntry.Industry, PowerPriorityEntry.BatteryDischarge, PowerPriorityEntry.Mining,
        };
        var result = Send(new SetPowerPriorityCommand(_earth.Id, reordered));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(ViewOrder(), Is.EqualTo(reordered));
        Assert.That(Power.PriorityOrder.Select(p => (int)p), Is.EqualTo(reordered.Select(p => (int)p)));
    }

    [Test]
    public void Api_RejectsAnIncompleteOrDuplicateOrder()
    {
        var before = ViewOrder().ToList();
        var incomplete = before.Where(e => e != PowerPriorityEntry.Mining).ToArray();
        var duplicate = before.Select(e => e == PowerPriorityEntry.Mining ? PowerPriorityEntry.Research : e).ToArray();
        var extra = before.Append(PowerPriorityEntry.Research).ToArray();
        var unknown = before.Select(e => e == PowerPriorityEntry.Mining ? (PowerPriorityEntry)6 : e).ToArray();

        var r = Send(new SetPowerPriorityCommand(_earth.Id, incomplete));
        Assert.That(r.Accepted, Is.False);
        Assert.That(r.RejectionReason, Does.Contain("missing Mining"));
        r = Send(new SetPowerPriorityCommand(_earth.Id, duplicate));
        Assert.That(r.Accepted, Is.False);
        Assert.That(r.RejectionReason, Does.Contain("Research"));
        Assert.That(Send(new SetPowerPriorityCommand(_earth.Id, extra)).Accepted, Is.False);
        Assert.That(Send(new SetPowerPriorityCommand(_earth.Id, unknown)).Accepted, Is.False, "6 is the reserved Charging tier, not an entry");
        Assert.That(Send(new SetPowerPriorityCommand(_earth.Id, Array.Empty<PowerPriorityEntry>())).Accepted, Is.False);
        Assert.That(Send(new SetPowerPriorityCommand(_earth.Id, null!)).Accepted, Is.False);

        Assert.That(ViewOrder(), Is.EqualTo(before), "a refused order changes nothing");
    }

    ComponentDesign TemplateDesign(string templateId, params (string key, double value)[] properties)
    {
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = playerFactionInfoDB.Data;
        data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = templateId + "-prio-" + string.Join("-", properties.Select(p => p.value)) + "-" + Guid.NewGuid().ToString("N")[..6],
            Name = templateId + " " + string.Join(" ", properties.Select(p => p.value)),
            TemplateId = templateId,
            Properties = properties.Select(p => new ComponentDesignBlueprint.Property
            {
                Key = p.key,
                Value = new Newtonsoft.Json.Linq.JValue(p.value),
            }).ToList(),
        };
        return ComponentDesignFromJson.Create(_player, data, blueprint);
    }
}
