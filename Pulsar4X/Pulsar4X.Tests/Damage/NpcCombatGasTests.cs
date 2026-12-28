using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// The "Gas and fire in NPC-only combat" setting: a fight in which no player faction owns either ship runs the damage
/// engine with "ds3d.gas" false unless the setting is on; a fight with a player's ship uses the configured options.
/// </summary>
[TestFixture]
[NonParallelizable]
public class NpcCombatGasTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _npc = null!;
    Entity _planet = null!;
    ShipDesign _design = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        (_game, _player) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _npc = FactionFactory.CreateFaction(_game, "NPC Gas Test");
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _design = factionInfoDB.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _planet = (_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _player.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
    }

    [TearDown]
    public void Defaults()
    {
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Settings.DamageEngineOptions.Clear();
        _game.Settings.UseSimpleForOutOfViewNpcCombat = true;
        _game.Settings.GasAndFireInNpcOnlyCombat = false;
        _game.Damage.ResetEngines();
    }

    /// <summary>A ship of the player's design; an NPC one is handed to <see cref="_npc"/> after it is built (that bare faction knows no fuel to build it with).</summary>
    Entity NewShip(Entity owner)
    {
        var ship = ShipFactory.CreateShip(_design, _player, _planet, "Gas Test");
        ship.FactionOwnerID = owner.Id;
        return ship;
    }

    /// <summary>Records the context of every engine it makes; the engines are simple ones.</summary>
    sealed class CapturingFactory : IDamageEngineFactory
    {
        public const string Id = "gas-capture";
        public readonly List<DamageEngineContext> Contexts = new();
        public DamageEngineInfo Info { get; } = new(Id, "1", "Gas capture", DamageCaps.Kinetic, DamageCost.Instant);
        public IDamageEngine Create(DamageEngineContext context)
        {
            Contexts.Add(context);
            return new SimpleDamageEngine(context);
        }
    }

    /// <summary>All-in-3d phase A: gas and fire are on in every fight by default.</summary>
    [Test]
    public void Default_IsOnForNpcOnlyCombat()
    {
        Assert.That(new Pulsar4X.Engine.GameSettings().GasAndFireInNpcOnlyCombat, Is.True);
    }

    [TestCase(null)]
    [TestCase("true")]
    [TestCase("false")]
    public void NpcOnlyFight_HasGasOff_AndAFightWithAPlayerShip_KeepsTheConfiguredValue(string? configured)
    {
        var factory = new CapturingFactory();
        _game.Damage.Registry.Register(factory);
        _game.Settings.DamageEngineId = CapturingFactory.Id;
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        if (configured != null)
            _game.Settings.DamageEngineOptions[DamageService.GasOptionKey] = configured;
        _game.Damage.ResetEngines();

        var npcShip = NewShip(_npc);
        var npcAttacker = NewShip(_npc);
        var playerShip = NewShip(_player);
        Assert.That(_game.Damage.GasOffFor(npcShip, npcAttacker), Is.True, "NPC against NPC");
        Assert.That(_game.Damage.GasOffFor(npcShip, null), Is.True, "NPC with no attacker");
        Assert.That(_game.Damage.GasOffFor(npcShip, playerShip), Is.False, "a player's ship attacks");
        Assert.That(_game.Damage.GasOffFor(playerShip, npcAttacker), Is.False, "a player's ship is hit");

        string? GasOptionOfEngineFor(Entity target, Entity? attacker)
        {
            factory.Contexts.Clear();
            _game.Damage.ResetEngines();
            var impact = ShipFacing.GetFacing(target, target.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
            _game.Damage.ResolveAndApply(target, new DamageEvent[] { new KineticHit(impact, 0.5, new Vec3d(-15000, 0, 0)) }, attacker);
            return factory.Contexts.Single().Options.TryGetValue(DamageService.GasOptionKey, out var gas) ? gas : null;
        }

        Assert.That(GasOptionOfEngineFor(npcShip, npcAttacker), Is.EqualTo("false"), "NPC-only: gas off");
        Assert.That(GasOptionOfEngineFor(playerShip, npcAttacker), Is.EqualTo(configured), "player involved: as configured");
        Assert.That(GasOptionOfEngineFor(npcShip, playerShip), Is.EqualTo(configured), "player involved: as configured");

        _game.Settings.GasAndFireInNpcOnlyCombat = true;
        Assert.That(_game.Damage.GasOffFor(npcShip, npcAttacker), Is.False);
        Assert.That(GasOptionOfEngineFor(npcShip, npcAttacker), Is.EqualTo(configured), "setting on: NPC-only fights as configured too");
    }
}
