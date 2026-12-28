using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// Armour plate damage kept on the ship (<see cref="ShipArmorDamageDB"/>): fed to the engines in the prior state, written back from
/// their results, never a ship or component hit point, and closed by a repair.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ArmorPlatePersistenceTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _planet = null!;
    ShipDesign _design = null!;
    ProbeFactory _factory = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _design = info.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _planet = (_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
        _factory = new ProbeFactory();
        _game.Damage.Registry.Register(_factory);
    }

    [SetUp]
    public void UseProbe()
    {
        _game.Settings.DamageEngineId = ProbeFactory.Id;
        _game.Settings.DamageEngineOptions.Clear();
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        _game.Damage.ResetEngines();
        _factory.Engine = null;
    }

    [TearDown]
    public void Reset()
    {
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Damage.ResetEngines();
    }

    Entity NewShip() => ShipFactory.CreateShip(_design, _faction, _planet, "Armor Persistence Test");

    static Dictionary<string, float> Health(Entity ship)
        => ship.TryGetDataBlob<ComponentInstancesDB>(out var parts)
            ? parts.BySlot.ToDictionary(kv => kv.Key, kv => kv.Value.HealthPercent)
            : new Dictionary<string, float>();

    static ImpactGeometry Impact(Entity ship) => ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
    static KineticHit Kinetic(Entity ship, double massKg = 0.5, double speed = 15000) => new(Impact(ship), massKg, new Vec3d(-speed, 0, 0), SourceId: "test-gun");
    static BeamHit Beam(Entity ship) => new(Impact(ship), 5e7, 1.0, 500, 0.2, SourceId: "test-laser");

    static List<string> PlateIds(Entity ship)
        => ShipSceneBuilder.Build(ship).Slices.SelectMany(sl => sl.Blocks).Where(b => b.Contents == BlockContents.Armor).Select(b => b.SlotId).ToList();

    [Test]
    public void ArmorBreach_StaysInThePriorStateOfTheNextBatch_UntilRepaired()
    {
        var ship = NewShip();
        var plates = PlateIds(ship);
        Assert.That(plates, Is.Not.Empty, "the test design has armour");
        string hole = plates[0];
        _factory.PlateToBreach = hole;

        _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship) });
        var engine = _factory.Engine!;
        Assert.That(engine.Priors, Has.Count.EqualTo(1));
        Assert.That(engine.Priors[0].Keys, Is.SupersetOf(plates), "the first batch's prior names every armour plate");
        Assert.That(engine.Priors[0].Where(kv => ShipArmor.IsArmorSlot(kv.Key)).Select(kv => kv.Value), Is.All.EqualTo(1f));
        Assert.That(ShipArmor.GetArmorPlateHealth(ship, hole), Is.EqualTo(0f), "the breach is kept on the ship");
        Assert.That(ship.HasDataBlob<ShipArmorDamageDB>());

        _factory.PlateToBreach = null;
        _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship) });
        Assert.That(engine.Priors, Has.Count.EqualTo(2));
        Assert.That(engine.Priors[1][hole], Is.EqualTo(0f), "the second batch sees the hole instead of a whole plate");
        foreach (var other in plates.Skip(1))
            Assert.That(engine.Priors[1][other], Is.EqualTo(1f), other);

        ShipArmor.RestoreAllArmorPlates(ship);
        _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship) });
        Assert.That(engine.Priors[2][hole], Is.EqualTo(1f), "a repair closes the hole");
        Assert.That(ship.HasDataBlob<ShipArmorDamageDB>(), Is.False, "a whole ship carries no armour state");
    }

    [Test]
    public void ArmorBreach_IsNoComponentDamage_AndDoesNotKillTheShip()
    {
        var ship = NewShip();
        var before = Health(ship);
        _factory.PlateToBreach = PlateIds(ship)[0];

        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship) });

        Assert.That(applied.Result.Components.Select(c => c.SlotId), Does.Contain(_factory.PlateToBreach));
        Assert.That(applied.ComponentsDamaged, Is.EqualTo(0));
        Assert.That(applied.ComponentsDestroyed, Is.EqualTo(0));
        Assert.That(applied.ShipDestroyed, Is.False);
        Assert.That(ship.IsValid);
        Assert.That(Health(ship), Is.EquivalentTo(before), "no component changed");
    }

    [Test]
    public void ArmorBreach_SurvivesAMixedSalvo_AndTheLaterRunSeesIt()
    {
        var ship = NewShip();
        string hole = PlateIds(ship)[0];
        _factory.PlateToBreach = hole;

        // The probe engine takes the kinetic run; simple takes the beam run after it.
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship), Beam(ship) });

        Assert.That(applied.Result.EngineId, Is.EqualTo(ProbeFactory.Id + "+simple"));
        Assert.That(applied.Result.Components.Select(c => c.SlotId), Does.Contain(hole));
        Assert.That(ShipArmor.GetArmorPlateHealth(ship, hole), Is.EqualTo(0f));
        Assert.That(applied.ShipDestroyed, Is.False);
    }

    [Test]
    public void SimpleEngine_ThroughTheGame_KeepsDamagedPlates_AndRepairRestoresThem()
    {
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Damage.ResetEngines();
        var ship = NewShip();
        var scene = ShipSceneBuilder.Build(ship);
        Assert.That(ShipArmor.MissingArmorMassKg(ship, scene), Is.EqualTo(0));

        // A big slow slug: the plate it lands on soaks part of it and loses some of its area.
        _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship, massKg: 50, speed: 300) });
        var afterOne = ShipArmor.DamagedPlates(ship).ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.That(afterOne, Is.Not.Empty, "the plate that was hit is now damaged");
        Assert.That(afterOne.Values, Is.All.GreaterThanOrEqualTo(0f).And.LessThan(1f));
        Assert.That(ShipArmor.MissingArmorMassKg(ship, scene), Is.GreaterThan(0));
        Assert.That(ShipArmor.ArmorDamageFraction(ship, scene), Is.InRange(0.0, 1.0));

        _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship, massKg: 50, speed: 300) });
        string plate = afterOne.Keys.First();
        Assert.That(ShipArmor.GetArmorPlateHealth(ship, plate), Is.LessThan(afterOne[plate]), "the second hit widens the same breach");

        ShipArmor.RestoreAllArmorPlates(ship);
        Assert.That(ShipArmor.DamagedPlates(ship), Is.Empty);
        Assert.That(ShipArmor.MissingArmorMassKg(ship, scene), Is.EqualTo(0));
    }

    [Test]
    public void ArmorPlateHealth_IsClamped_AndWholePlatesAreNotKept()
    {
        var db = new ShipArmorDamageDB();
        Assert.That(db.GetArmorPlateHealth("armor.0"), Is.EqualTo(1f));
        db.SetArmorPlateHealth("armor.0", -3f);
        db.SetArmorPlateHealth("armor.1", 0.4f);
        db.SetArmorPlateHealth("armor.2", 1f);
        db.SetArmorPlateHealth("armor.3", 7f);
        db.SetArmorPlateHealth("armor.4", float.NaN);
        Assert.That(db.PlateHealth, Is.EquivalentTo(new Dictionary<string, float> { ["armor.0"] = 0f, ["armor.1"] = 0.4f }));
        var clone = (ShipArmorDamageDB)db.Clone();
        db.RestoreAllArmorPlates();
        Assert.That(db.IsEmpty);
        Assert.That(clone.PlateHealth, Has.Count.EqualTo(2), "a clone is independent");
    }

    /// <summary>Records every prior state it is given and, when told, reports one armour plate blown out.</summary>
    sealed class ProbeFactory : IDamageEngineFactory
    {
        public const string Id = "armor-probe-test";
        public ProbeEngine? Engine;
        public string? PlateToBreach;
        public DamageEngineInfo Info { get; } = new(Id, "1", "Armour probe (test)",
            DamageCaps.Kinetic | DamageCaps.PriorHealth | DamageCaps.Deterministic, DamageCost.Instant);

        public IDamageEngine Create(DamageEngineContext context) => Engine = new ProbeEngine(this);
    }

    sealed class ProbeEngine : IDamageEngine
    {
        readonly ProbeFactory _owner;
        public List<Dictionary<string, float>> Priors { get; } = new();
        public ProbeEngine(ProbeFactory owner) => _owner = owner;
        public DamageEngineInfo Info => _owner.Info;
        public IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior)
        {
            Priors.Add(prior?.HealthBySlot.ToDictionary(kv => kv.Key, kv => kv.Value) ?? new Dictionary<string, float>());
            return new Scene(scene.SceneHash);
        }
        public ShipDamageState? CaptureState(IDamageScene scene) => null;
        public DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget)
        {
            var changes = new List<ComponentDamage>();
            if (_owner.PlateToBreach is { } plate)
                changes.Add(new ComponentDamage(plate, Priors[^1].GetValueOrDefault(plate, 1f), 0f, true));
            return new DamageResult(DamageStatus.Completed, Info.Id, changes, Array.Empty<Breach>(), Array.Empty<DebrisBody>());
        }
        sealed class Scene : IDamageScene
        {
            public string SceneHash { get; }
            public Scene(string hash) => SceneHash = hash;
            public void Dispose() { }
        }
    }
}
