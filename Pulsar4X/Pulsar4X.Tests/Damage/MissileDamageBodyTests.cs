using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Tests.Weapons;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// A missile as a damage body (<see cref="MissileSceneBuilder"/>), its armour (<see cref="OrdnanceDesign.Armor"/>), what a hit on it
/// means (<see cref="MissileDamage"/>), and point defence strikes resolved by DamageSim3D.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MissileDamageBodyTests
{
    NewGameResult _created = null!;
    FactionInfoDB _info = null!;
    /// <summary>The start's own missile designs (the tests add armoured ones to the faction).</summary>
    List<OrdnanceDesign> _stock = null!;

    [OneTimeSetUp]
    public void Flashpoint()
    {
        _created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        _created.Game.Settings.EnforceSingleThread = true;
        if (!_created.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        _stock = _info.MissileDesigns.Values.ToList();
    }

    [TearDown]
    public void BackToSimple()
    {
        _created.Game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _created.Game.Settings.DamageEngineOptions.Clear();
        _created.Game.Damage.ResetEngines();
    }

    OrdnanceDesign Dart => _stock.Single(d => d.Name == "Dart");

    OrdnanceDesign Armoured(string armourId, float mm) => new(_info, $"Dart {armourId} {mm}", 20, Dart.Components, armor: (_info.Data.Armor[armourId], mm));

    [Test]
    public void TheScene_IsTheMissilesBody_ItsPartsFuelAndSkin()
    {
        var data = _created.Game.StartingGameData;
        foreach (var design in _stock.Where(d => d.SubmunitionMass == 0))
        {
            double fuel = design.WetMass - design.DryMass;
            var scene = MissileSceneBuilder.Build(design, data, fuel);
            var slice = scene.Slices.Single();
            Assert.That(slice.SliceId, Is.EqualTo(ShipSceneBuilder.PlanSliceId), "a ship-shaped scene, so DamageSim3D takes it");
            Assert.That(scene.Environment, Is.Null);
            int parts = design.Components.Sum(c => c.count);
            Assert.That(scene.Modules!.Count, Is.EqualTo(parts + 1), $"{design.Name}: one module per part, and the fuel");
            double structure = slice.Blocks.Where(b => b.SlotId != MissileSceneBuilder.FuelSlotId).Sum(b => b.MassKg);
            Assert.That(structure, Is.EqualTo(design.DryMass).Within(design.DryMass * 0.01), $"{design.Name}: the parts weigh the dry mass");
            Assert.That(slice.Blocks.Where(b => b.SlotId == MissileSceneBuilder.FuelSlotId).Sum(b => b.MassKg), Is.EqualTo(fuel).Within(1e-6));
            Assert.That(scene.Modules!.Count(m => m.Role == ModuleRole.Magazine), Is.GreaterThan(0), $"{design.Name}: the warhead");
            Assert.That(scene.Geometry3D!.Plates, Is.Empty, "no armour, no plates");
            Assert.That(scene.Geometry3D.Modules.All(v => v.Solid != null), Is.True, "every block in its 3D form");
            Assert.That(MissileSceneBuilder.Build(design, data, fuel / 2).SceneHash, Is.EqualTo(scene.SceneHash), "the fuel left is not structure");
        }

        var armoured = Armoured("titanium-armor", 2);
        var skin = MissileSceneBuilder.Build(armoured, data, 20);
        Assert.That(skin.Geometry3D!.Plates.Count, Is.EqualTo(3), "both sides and the nose; the tail is open");
        Assert.That(skin.Geometry3D.Plates.All(p => Math.Abs(p.ThicknessM - 0.002) < 1e-12 && p.MaterialKey == DamageMaterials.ArmorKeyPrefix + "titanium"), Is.True);
        Assert.That(skin.Geometry3D.Plates.Any(p => p.Zone == HullZone.Bow), Is.True);
        Assert.That(skin.SceneHash, Is.Not.EqualTo(MissileSceneBuilder.Build(Dart, data, 20).SceneHash));
    }

    [Test]
    public void AHit_IsReadFromTheParts_WreckMissionKillWarheadOrFuel()
    {
        var scene = MissileSceneBuilder.Build(Dart, _created.Game.StartingGameData, 20);
        string engine = scene.Modules!.Single(m => m.Role == ModuleRole.Engine).SlotId;
        string warhead = scene.Modules!.Single(m => m.Role == ModuleRole.Magazine).SlotId;
        MissileHitResult Hit(params ComponentDamage[] parts)
            => MissileDamage.Classify(scene, new DamageResult(DamageStatus.Completed, "test", parts, Array.Empty<Breach>(), Array.Empty<DebrisBody>()));

        Assert.That(Hit().Outcome, Is.EqualTo(MissileHitOutcome.NoEffect));
        Assert.That(Hit(new ComponentDamage(warhead, 1, 0, true)).Outcome, Is.EqualTo(MissileHitOutcome.Destroyed), "the warhead gone");
        Assert.That(Hit(new ComponentDamage(MissileSceneBuilder.FuelSlotId, 1, 0, true)).Outcome, Is.EqualTo(MissileHitOutcome.Destroyed), "a full tank ruptured");
        var mission = Hit(new ComponentDamage(engine, 1, 0, true));
        Assert.That(mission.Outcome, Is.EqualTo(MissileHitOutcome.MissionKill));
        Assert.That(mission.EngineLost, Is.True);
        var warheadHit = Hit(new ComponentDamage(warhead, 1, 0.6f, false));
        Assert.That(warheadHit.Outcome, Is.EqualTo(MissileHitOutcome.WarheadDamaged));
        Assert.That(warheadHit.WarheadYield, Is.EqualTo(0.6).Within(1e-6));
        var leak = Hit(new ComponentDamage(MissileSceneBuilder.FuelSlotId, 1, 0.75f, false));
        Assert.That(leak.Outcome, Is.EqualTo(MissileHitOutcome.FuelLeak));
        Assert.That(leak.FuelLost, Is.EqualTo(0.25).Within(1e-6));
    }

    [Test]
    public void DamageSim3D_ResolvesAHitOnAMissile_AndASkinStopsALightFragment()
    {
        var game = _created.Game;
        var data = game.StartingGameData;
        game.Settings.DamageEngineId = DamageEngineRegistry.DamageSim3DEngineId;
        game.Settings.DamageEngineOptions[DamageService.GasOptionKey] = "false";
        game.Damage.ResetEngines();
        // 10 g at 1 km/s on the nose (a slow fragment).
        var fragment = new KineticHit(new ImpactGeometry(null, new Vec3d(1000, 0, 0), new Vec3d(-1, 0, 0)), 0.01, new Vec3d(-1000, 0, 0), "stainless-steel", 0, "test");
        BodyDamageOutcome On(OrdnanceDesign design)
            => game.Damage.ResolveBody(new BodyDamageRequest(MissileSceneBuilder.Build(design, data, 20), new Dictionary<string, float>(), null,
                new DamageEvent[] { fragment }, 7, DateTime.UnixEpoch, -1, design.Name, 0, false));

        var bare = On(Dart);
        Assert.That(bare.Result.EngineId, Is.EqualTo(DamageEngineRegistry.DamageSim3DEngineId), bare.Result.Message);
        Assert.That(bare.Result.Status, Is.EqualTo(DamageStatus.Completed));
        Assert.That(bare.Result.Components, Is.Not.Empty, "the bare Dart is holed");
        // The vendored DamageSim3D lets this fragment through up to 15 mm of steel, a 5 mm skin hardly slowing it; 20 mm
        // stops it (agent-notes: "A thin missile skin hardly slows a fragment in DamageSim3D").
        var skinned = On(Armoured("stainless-steel-armor", 20));
        Assert.That(skinned.Result.EngineId, Is.EqualTo(DamageEngineRegistry.DamageSim3DEngineId));
        Assert.That(skinned.Result.Components.Where(c => !c.SlotId.StartsWith(ShipSceneBuilder.ArmorPrefix, StringComparison.Ordinal)), Is.Empty,
            "20 mm of steel stops it");
    }

    [Test]
    public void PointDefence_ThroughDamageSim3D_ResolvesItsBudgetOfStrikes_AndRecordsTheHit()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var game = kit.Game;
        game.Settings.DamageEngineId = DamageEngineRegistry.DamageSim3DEngineId;
        game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        game.Damage.ResetEngines();
        game.Damage.Replays.Clear();
        game.Damage.Replays.CaptureAll = true;
        try
        {
            kit.Info.Data.Unlock("ciws-turret");
            var ciws = kit.Part("ciws-turret", d => d.ComponentDesignProperties["Rate of Fire"].SetValueFromInput(100));
            Assert.That(ciws.TryGetAttribute<PointDefenceAtb>(out var mount) && mount.HasRound, Is.True, "the CIWS fires a round from the data");
            Assert.That(mount.RoundMaterialId, Is.EqualTo("tungsten"));
            var ship = kit.Ship(kit.Enemy(), "Defender");
            ship.AddComponent(ciws, 4);
            PointDefenceProcessor.SetMode(ship, PointDefenceMode.PointDefence);
            var design = kit.Missile("pd-dart", 20, (kit.Srb(), 1), (kit.Explosive(), 1));
            var missile = kit.MissileInFlight(design, ship, new Vector3(20_000, 0, 0));
            if (!missile.TryGetDataBlob<ProjectileInfoDB>(out var projectileInfoDB)) throw new KeyNotFoundException(nameof(ProjectileInfoDB));
            projectileInfoDB.Count = 30;

            var watch = Stopwatch.StartNew();
            PointDefenceProcessor.Engage(ship.Manager!, ship.StarSysDateTime);
            TestContext.Progress.WriteLine($"PD pass with DamageSim3D: {watch.Elapsed.TotalMilliseconds:0} ms");

            if (!ship.TryGetDataBlob<PointDefenceDB>(out var pointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            var record = pointDefenceDB.Engagements.Single();
            var replays = game.Damage.Replays.Snapshot();
            Assert.That(replays.Count, Is.InRange(1, MissileDamage.DetailedHitsPerPass), "a few strikes through the engine, the rest by the simple rule");
            Assert.That(replays.All(r => r.EngineId == DamageEngineRegistry.DamageSim3DEngineId && r.TargetId == missile.Id), Is.True);
            Assert.That(replays[0].TargetName, Does.StartWith("pd-dart"));
            Assert.That(replays[0].Replay!.Model, Is.Not.Null, "the X-ray has the missile's model");
            Assert.That(record.Kills, Is.GreaterThan(0));
            TestContext.Progress.WriteLine($"{record.Shots} shots, {record.Kills} of 30 out, {replays.Count} resolved by DamageSim3D: " +
                string.Join("; ", replays.Select(r => $"{r.ComponentsDestroyed} parts destroyed, {r.ComponentsDamaged} damaged")));
        }
        finally
        {
            game.Damage.Replays.CaptureAll = false;
        }
    }

    /// <summary>The cost of a hit on a ship and on a missile, per engine (the numbers in the missile-damage report). Run by name.</summary>
    [Test]
    [Explicit("a timing printout")]
    public void Timing_AHitOnAShip_AndOnAMissile()
    {
        var game = _created.Game;
        var data = game.StartingGameData;
        var ship = _created.System.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == _created.Faction.Id);
        var shipScene = ShipSceneBuilder.Build(ship);
        var armoured = Armoured("stainless-steel-armor", 5);
        foreach (string engine in new[] { DamageEngineRegistry.DamageSim3DEngineId, SimpleDamageEngine.EngineId })
            foreach (bool gas in new[] { false, true })
            {
                if (engine != DamageEngineRegistry.DamageSim3DEngineId && gas)
                    continue;
                game.Settings.DamageEngineId = engine;
                game.Settings.DamageEngineOptions.Clear();
                game.Damage.ResetEngines();
                foreach (var (name, scene) in new[]
                         {
                             ((ship.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).DefaultName, shipScene),
                             ("Dart", MissileSceneBuilder.Build(Dart, data, 20)),
                             ("Dart, 5 mm steel", MissileSceneBuilder.Build(armoured, data, 20)),
                         })
                    foreach (var (dir, side) in new[] { (new Vec3d(-1, 0, 0), "nose"), (new Vec3d(0, -1, 0), "side") })
                    {
                        var times = new List<double>();
                        for (int i = 0; i < 6; i++)
                        {
                            var hit = new KineticHit(new ImpactGeometry(null, dir * -1000, dir), 0.13, dir * 5000, "tungsten", 0.0065, "pd");
                            var watch = Stopwatch.StartNew();
                            game.Damage.ResolveBody(new BodyDamageRequest(scene, new Dictionary<string, float>(), null, new DamageEvent[] { hit }, (ulong)(i + 1),
                                DateTime.UnixEpoch, -1, name, 0, false) { GasOff = !gas });
                            times.Add(watch.Elapsed.TotalMilliseconds);
                        }
                        TestContext.Progress.WriteLine(FormattableString.Invariant(
                            $"{engine,-12} gas {(gas ? "on " : "off")} {name,-22} {side}: first {times[0],7:0.0} ms, median of the rest {times.Skip(1).OrderBy(t => t).ElementAt(2),7:0.00} ms"));
                    }
            }
    }
}
