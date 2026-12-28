using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Damage;

/// <summary>Damage inside a real game: slot ids, the applier, ship facing, the service and the settings in the save.</summary>
[TestFixture]
[NonParallelizable]
public class DamageGameTests
{
    Game _game = null!;
    Entity _faction = null!;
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
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _design = info.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _planet = (_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
    }

    [SetUp]
    public void DefaultSettings()
    {
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Settings.DamageEngineOptions.Clear();
        _game.Settings.UseSimpleForOutOfViewNpcCombat = true;
        _game.Damage.ResetEngines();
    }

    Entity NewShip(Entity? owner = null) => ShipFactory.CreateShip(_design, owner ?? _faction, _planet, "Damage Test");

    static ComponentInstancesDB Parts(Entity ship) => ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB));

    [Test]
    public void ABuiltShip_HasEveryComponentBySlot_WithDesignRowIds()
    {
        var ship = NewShip();
        var parts = Parts(ship);
        Assert.That(parts.BySlot, Has.Count.EqualTo(parts.AllComponents.Count));
        foreach (var c in parts.AllComponents.Values)
            Assert.That(parts.BySlot[c.SlotId!], Is.SameAs(c));
        for (int row = 0; row < _design.Components.Count; row++)
        {
            var (design, count) = _design.Components[row];
            for (int n = 0; n < count; n++)
                Assert.That(parts.BySlot[ShipFactory.SlotIdFor(_design.Components, row, n)].Design, Is.SameAs(design));
        }
    }

    [Test]
    public void AComponentAddedWithoutASlot_GetsTheDesignFallback_AndRemovalFreesIt()
    {
        var ship = NewShip();
        var design = _design.Components[0].design;
        var added = new ComponentInstance(design);
        ship.AddComponent(added);
        Assert.That(added.SlotId, Is.EqualTo(design.UniqueID + "#0"));
        Assert.That(Parts(ship).BySlot[added.SlotId!], Is.SameAs(added));

        var second = new ComponentInstance(design);
        ship.AddComponent(second);
        Assert.That(second.SlotId, Is.EqualTo(design.UniqueID + "#1"));

        ship.RemoveComponent(added);
        Assert.That(Parts(ship).BySlot.ContainsKey(design.UniqueID + "#0"), Is.False);
    }

    [Test]
    public void SaveAndLoad_KeepSlotIds_AndTheDamageSettings()
    {
        var ship = NewShip();
        var slots = Parts(ship).AllComponents.Values.ToDictionary(c => c.UniqueID, c => c.SlotId);
        _game.Settings.DamageEngineId = "sand-sim";
        _game.Settings.DamageEngineOptions["sand.cellM"] = "0.25";
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;

        var loaded = Game.Load(Game.Save(_game));

        Assert.That(loaded.Settings.DamageEngineId, Is.EqualTo("sand-sim"));
        Assert.That(loaded.Settings.DamageEngineOptions, Is.EquivalentTo(new Dictionary<string, string> { ["sand.cellM"] = "0.25" }));
        Assert.That(loaded.Settings.UseSimpleForOutOfViewNpcCombat, Is.False);

        Entity? loadedShip = null;
        foreach (var system in loaded.Systems)
            if (system.TryGetEntityById(ship.Id, out var found))
                loadedShip = found;
        Assert.That(loadedShip, Is.Not.Null);
        var parts = Parts(loadedShip!);
        Assert.That(parts.AllComponents.Values.ToDictionary(c => c.UniqueID, c => c.SlotId), Is.EquivalentTo(slots));
        Assert.That(parts.BySlot, Has.Count.EqualTo(slots.Count));
        foreach (var c in parts.AllComponents.Values)
            Assert.That(parts.BySlot[c.SlotId!], Is.SameAs(c));
    }

    [Test]
    public void IsWorking_UsesDestructionPercent_ClampedBelowOne()
    {
        var component = Parts(NewShip()).AllComponents.Values.First();
        float saved = component.Design.DestructionPercent;
        try
        {
            component.Design.DestructionPercent = 0.5f;
            component.HealthPercent = 0.6f;
            Assert.That(component.IsWorking, Is.True);
            component.HealthPercent = 0.5f;
            Assert.That(component.IsWorking, Is.False, "at the threshold it stops");

            component.Design.DestructionPercent = 1.5f; // bad data: would never work
            component.HealthPercent = 1f;
            Assert.That(component.IsWorking, Is.True, "a full-health part works whatever the data says");
            component.HealthPercent = 0.99f;
            Assert.That(component.IsWorking, Is.False);

            component.Design.DestructionPercent = -1f;
            component.HealthPercent = 0.01f;
            Assert.That(component.IsWorking, Is.True);
            component.HealthPercent = 0f;
            Assert.That(component.IsWorking, Is.False);
        }
        finally
        {
            component.Design.DestructionPercent = saved;
        }
    }

    [Test]
    public void Applier_SetsHealth_DisablesBelowDestructionPercent_RemovesAtZero_AndIgnoresUnknownSlots()
    {
        var ship = NewShip();
        var parts = Parts(ship);
        var slots = parts.BySlot.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        var hurt = parts.BySlot[slots[0]];
        var gone = parts.BySlot[slots[1]];
        int before = parts.AllComponents.Count;
        float saved = hurt.Design.DestructionPercent;
        try
        {
            hurt.Design.DestructionPercent = 0.5f;
            var result = new DamageResult(DamageStatus.Completed, "test", new[]
            {
                new ComponentDamage(slots[0], 1f, 0.3f, false),
                new ComponentDamage(slots[1], 1f, 0f, true),
                new ComponentDamage("no-such-slot", 1f, 0f, true),
            }, Array.Empty<Breach>(), Array.Empty<DebrisBody>());

            var applied = DamageResultApplier.Apply(ship, result);

            Assert.That(hurt.HealthPercent, Is.EqualTo(0.3f));
            Assert.That(hurt.IsWorking, Is.False);
            Assert.That(applied.ComponentsDamaged, Is.EqualTo(2));
            Assert.That(applied.ComponentsDisabled, Is.GreaterThanOrEqualTo(1));
            Assert.That(applied.ComponentsDestroyed, Is.EqualTo(1));
            Assert.That(applied.ShipDestroyed, Is.False);
            Assert.That(parts.AllComponents.Count, Is.EqualTo(before - 1));
            Assert.That(parts.BySlot.ContainsKey(slots[1]), Is.False);
            Assert.That(parts.AllComponents.ContainsKey(gone.UniqueID), Is.False);
        }
        finally
        {
            hurt.Design.DestructionPercent = saved;
        }
    }

    [Test]
    public void Applier_ACancelledResult_ChangesNothing()
    {
        var ship = NewShip();
        var slot = Parts(ship).BySlot.Keys.First();
        var result = new DamageResult(DamageStatus.Cancelled, "test", new[] { new ComponentDamage(slot, 1f, 0f, true) },
            Array.Empty<Breach>(), Array.Empty<DebrisBody>());
        DamageResultApplier.Apply(ship, result);
        Assert.That(Parts(ship).BySlot[slot].HealthPercent, Is.EqualTo(1f));
    }

    [Test]
    public void Applier_DestroysTheShip_WhenTheLastComponentGoes()
    {
        var ship = NewShip();
        var all = Parts(ship).BySlot.Keys.Select(s => new ComponentDamage(s, 1f, 0f, true)).ToList();
        var applied = DamageResultApplier.Apply(ship, new DamageResult(DamageStatus.Completed, "test", all, Array.Empty<Breach>(), Array.Empty<DebrisBody>()));
        Assert.That(applied.ShipDestroyed, Is.True);
        Assert.That(Parts(ship).AllComponents, Is.Empty);
    }

    [Test]
    public void ShipFacing_FollowsWarpHeading_ThenPrograde_AndConvertsDirections()
    {
        var ship = NewShip();
        var orbiting = ShipFacing.GetFacing(ship, ship.StarSysDateTime);
        Assert.That(orbiting.Source, Is.EqualTo(ShipFacing.FacingSource.Prograde));
        AssertNear(orbiting.ToShipFrame(orbiting.Forward), new Vec3d(1, 0, 0));
        AssertNear(orbiting.ToShipFrame(orbiting.Port), new Vec3d(0, 1, 0));
        AssertNear(orbiting.ToShipFrame(orbiting.Port * -1), new Vec3d(0, -1, 0));

        ship.SetDataBlob(new WarpMovingDB { Heading_Radians = (float)(Math.PI / 2) });
        var warping = ShipFacing.GetFacing(ship, ship.StarSysDateTime);
        Assert.That(warping.Source, Is.EqualTo(ShipFacing.FacingSource.Warp));
        AssertNear(warping.ToShipFrame(new Vector3(0, 1, 0)), new Vec3d(1, 0, 0));    // world +Y is the nose
        AssertNear(warping.ToShipFrame(new Vector3(-1, 0, 0)), new Vec3d(0, 1, 0));   // world -X is port
        AssertNear(warping.ToShipFrame(new Vector3(0, 0, 5)), new Vec3d(0, 0, 0));    // Z is dropped on the 2D map

        // Something travelling world -Y comes at the nose: it travels aft, and enters up the line ahead of the bow.
        var impact = warping.ImpactFrom(new Vector3(0, -3, 0));
        AssertNear(impact.Direction, new Vec3d(-1, 0, 0));
        AssertNear(impact.EntryM * (1 / ShipFacing.DefaultStandoffM), new Vec3d(1, 0, 0));
        Assert.That(warping.ToWorld(new Vec3d(1, 0, 0)).Y, Is.EqualTo(1).Within(1e-6));
    }

    [Test]
    public void ShipFacing_BurnDirectionWins_AndNothingFallsBackToWorldX()
    {
        var burn = new ShipFacing(new Vector3(0, -2, 7), ShipFacing.FacingSource.Burn);
        AssertNear(burn.ToShipFrame(new Vector3(0, -1, 0)), new Vec3d(1, 0, 0));
        Assert.That(burn.Source, Is.EqualTo(ShipFacing.FacingSource.Burn));

        var none = new ShipFacing(Vector3.Zero, ShipFacing.FacingSource.Burn);
        Assert.That(none.Source, Is.EqualTo(ShipFacing.FacingSource.Default));
        AssertNear(none.ToShipFrame(new Vector3(1, 0, 0)), new Vec3d(1, 0, 0));
    }

    [Test]
    public void Service_ResolvesAHit_AndAnUnknownEngineFallsBackToSimple()
    {
        foreach (var engineId in new[] { "simple", "not-registered" })
        {
            _game.Settings.DamageEngineId = engineId;
            _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
            _game.Damage.ResetEngines();
            var ship = NewShip();
            var impact = ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
            var hit = new KineticHit(impact, 0.5, new Vec3d(-15000, 0, 0));
            var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { hit });
            Assert.That(applied.Result.EngineId, Is.EqualTo("simple"), engineId);
            Assert.That(applied.ComponentsDamaged, Is.GreaterThan(0), engineId);
            Assert.That(Parts(ship).AllComponents.Values.All(c => c.HealthPercent is >= 0f and <= 1f), Is.True);
        }
    }

    [Test]
    public void Scene_HasEveryLiveSlot_AndArmorWhenTheDesignHasIt()
    {
        var ship = NewShip();
        var scene = ShipSceneBuilder.Build(ship);
        var blocks = scene.Slices.Single().Blocks;
        // A component cut into zones has several blocks: compare the slots, not the blocks.
        // The structural supports (ShipSupports) are no component.
        Assert.That(blocks.Where(b => b.Contents != BlockContents.Armor && !ShipSupports.IsSupportSlot(b.SlotId)).Select(b => b.SlotId).Distinct(), Is.EquivalentTo(Parts(ship).BySlot.Keys));
        Assert.That(blocks.Select(b => b.MaterialKey).Distinct(), Is.SubsetOf(scene.Materials.Select(m => m.Key)));
        if (_design.Armor.type != null && _design.Armor.thickness > 0)
            Assert.That(blocks.Count(b => b.Contents == BlockContents.Armor), Is.GreaterThanOrEqualTo(scene.Slices.Single().ArmorOutlineM.Count),
                "at least one plate per edge of the contoured outline");
        Assert.That(ShipSceneBuilder.Build(ship).SceneHash, Is.EqualTo(scene.SceneHash), "same ship, same hash");

        Parts(ship).BySlot.Values.First().HealthPercent = 0.5f; // health is state, not scene
        Assert.That(ShipSceneBuilder.Build(ship).SceneHash, Is.EqualTo(scene.SceneHash));
        ship.RemoveComponent(Parts(ship).BySlot.Values.First());
        Assert.That(ShipSceneBuilder.Build(ship).SceneHash, Is.Not.EqualTo(scene.SceneHash), "a lost part changes the scene");
    }

    [Test]
    public void OutOfView_IsJudgedByOwnershipAndSensors_NotTheCamera()
    {
        _game.Settings.DamageEngineId = "sand-sim";
        var playerShip = NewShip();
        Assume.That(_game.Damage.IsOutOfPlayerView(playerShip, null), Is.False, "the quickstart faction is a player faction");
        Assert.That(_game.Damage.EngineIdFor(playerShip, null), Is.EqualTo("sand-sim"));

        var npc = _game.Factions.Values.FirstOrDefault(f => f.Id != _faction.Id && f.Id != _game.GameMasterFaction.Id
                                                            && !_game.Players.Any(p => p.AccessRoles.ContainsKey(f.Id)) && f.Id != _game.LocalHumanFactionId);
        if (npc == null)
            Assert.Ignore("the quickstart has no non-player faction");
        var npcShip = NewShip(npc);
        bool seen = _game.Systems.Any(s => s.HasSensorContact(_faction.Id, npcShip.Id));
        Assert.That(_game.Damage.IsOutOfPlayerView(npcShip, null), Is.EqualTo(!seen));
        if (!seen)
        {
            Assert.That(_game.Damage.EngineIdFor(npcShip, null), Is.EqualTo("simple"));
            Assert.That(_game.Damage.IsOutOfPlayerView(npcShip, playerShip), Is.False, "a player's ship in the fight brings it into view");
            _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
            Assert.That(_game.Damage.EngineIdFor(npcShip, null), Is.EqualTo("sand-sim"));
        }
    }

    [Test]
    public void Replays_AreCapturedForPlayerShips_AndShipsAPlayerSees_OrEverythingInDevMode()
    {
        var store = _game.Damage.Replays;
        store.Clear();
        store.CaptureAll = false;
        try
        {
            // A player's ship: captured, with the scene, the hit, the engine's rays and the per-slot summary.
            var playerShip = NewShip();
            var name = Pulsar4X.Extensions.EntityExtensions.GetOwnersName(playerShip);
            var impact = ShipFacing.GetFacing(playerShip, playerShip.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
            var hit = new KineticHit(impact, 0.5, new Vec3d(-15000, 0, 0), SourceId: "test-gun");
            var applied = _game.Damage.ResolveAndApply(playerShip, new DamageEvent[] { hit });
            var record = store.Snapshot().Single();
            Assert.That(record.TargetId, Is.EqualTo(playerShip.Id));
            Assert.That(record.TargetName, Is.EqualTo(name));
            Assert.That(record.EngineId, Is.EqualTo(SimpleDamageEngine.EngineId));
            Assert.That(record.GameTime, Is.EqualTo(playerShip.StarSysDateTime));
            Assert.That(record.Impacts.Single(), Is.EqualTo(new DamageReplayImpact("Kinetic", impact.EntryM, impact.Direction, hit.IncomingEnergyJ, "test-gun")));
            Assert.That(record.Scene.Zones.Select(z => z.SlotId).Distinct(), Is.SupersetOf(record.Slots.Select(s => s.SlotId)));
            Assert.That(record.Scene.ArmorOutlineM, Is.Not.Empty);
            Assert.That(record.Replay!.Frames.Single().Rays, Is.Not.Empty, "the simple engine records its path when a replay is wanted");
            Assert.That(record.ComponentsDamaged, Is.EqualTo(applied.ComponentsDamaged).And.GreaterThan(0));
            // Armour plates (armor.*) and structural supports (support.*) are in the result too, but a replay's slots are components.
            foreach (var change in applied.Result.Components.Where(c => !ShipArmor.IsArmorSlot(c.SlotId) && !ShipSupports.IsSupportSlot(c.SlotId)))
            {
                var slot = record.Slots.Single(s => s.SlotId == change.SlotId);
                Assert.That(slot.HealthBefore, Is.EqualTo(change.PriorHealth), slot.SlotId);
                Assert.That(slot.HealthAfter, Is.EqualTo(change.Destroyed ? 0f : change.NewHealth), slot.SlotId);
                Assert.That(slot.Destroyed, Is.EqualTo(change.Destroyed), slot.SlotId);
            }

            // A ship no player owns or sees: not captured until a player gains a contact, or dev mode is on.
            // Built by the player's faction (the game master has no materials to build with), then handed to the game master.
            Entity notAPlayers()
            {
                var ship = NewShip();
                ship.FactionOwnerID = _game.GameMasterFaction.Id;
                return ship;
            }
            var unseen = notAPlayers();
            Assume.That(_game.Damage.ShouldCaptureReplay(unseen), Is.False, "the game master is not a player and has no contact yet");
            _game.Damage.ResolveAndApply(unseen, new DamageEvent[] { hit });
            Assert.That(store.Count, Is.EqualTo(1));

            unseen.Manager!.GetSensorContacts(_faction.Id).AddContact(new SensorContact(_faction, unseen, unseen.StarSysDateTime));
            _game.Damage.ResolveAndApply(unseen, new DamageEvent[] { hit });
            Assert.That(store.Count, Is.EqualTo(2));
            Assert.That(store.Snapshot()[^1].TargetId, Is.EqualTo(unseen.Id));

            var other = notAPlayers();
            store.CaptureAll = true;
            _game.Damage.ResolveAndApply(other, new DamageEvent[] { hit });
            Assert.That(store.Snapshot()[^1].TargetId, Is.EqualTo(other.Id));
        }
        finally
        {
            store.CaptureAll = false;
            store.Clear();
        }
    }

    [Test]
    public void Replays_AreNotSaved()
    {
        _game.Damage.Replays.Clear();
        _game.Damage.ResolveAndApply(NewShip(), new DamageEvent[] { new KineticHit(new ImpactGeometry(null, new Vec3d(100, 0, 0), new Vec3d(-1, 0, 0)), 0.5, new Vec3d(-15000, 0, 0)) });
        Assert.That(_game.Damage.Replays.Count, Is.EqualTo(1));
        var json = Game.Save(_game);
        Assert.That(json, Does.Not.Contain("DamageReplay").And.Not.Contain("\"Replays\""));
        Assert.That(Game.Load(json).Damage.Replays.Count, Is.EqualTo(0));
        _game.Damage.Replays.Clear();
    }

    /// <summary>Within 1e-6: the warp heading is a float.</summary>
    static void AssertNear(Vec3d actual, Vec3d expected)
    {
        Assert.That(actual.X, Is.EqualTo(expected.X).Within(1e-6), "X");
        Assert.That(actual.Y, Is.EqualTo(expected.Y).Within(1e-6), "Y");
        Assert.That(actual.Z, Is.EqualTo(expected.Z).Within(1e-6), "Z");
    }
}
