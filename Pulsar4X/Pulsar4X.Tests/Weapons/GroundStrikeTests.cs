using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>Space-to-ground combat (docs/plans/space-to-ground-combat.md): ships in low orbit striking a colony's installations and people.</summary>
[TestFixture]
[NonParallelizable]
public class GroundStrikeTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _planet = null!;
    Entity _colony = null!;
    ShipDesign _hull = null!;
    ComponentDesign _autocannon = null!;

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
        var info = _faction.GetDataBlob<FactionInfoDB>();
        _hull = info.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _colony = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).First(c => c.FactionOwnerID == _faction.Id);
        _planet = _colony.GetDataBlob<ColonyInfoDB>().PlanetEntity;
        _autocannon = Design("autocannon");
    }

    [SetUp]
    public void SimpleEngine()
    {
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Damage.ResetEngines();
    }

    ComponentDesign Design(string templateId)
    {
        var data = _faction.GetDataBlob<FactionInfoDB>().Data;
        data.Unlock(templateId);
        var designer = new ComponentDesigner(data.ComponentTemplates[templateId], data, _faction.GetDataBlob<FactionTechDB>());
        ComponentDesigner.StartResearched = true;
        try { return designer.CreateDesign(_faction); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    double Radius => _planet.GetDataBlob<MassVolumeDB>().RadiusInM;

    /// <summary>A ship over the colony (straight above its site on the body) at <paramref name="altitudeM"/>.</summary>
    Entity ShipOver(double altitudeM, Entity? faction = null)
        => ShipFactory.CreateShip(_hull, faction ?? _faction,
            Vector3.Normalise(_colony.GetDataBlob<Pulsar4X.Movement.PositionDB>().RelativePosition) * (Radius + altitudeM), _planet, "Ground Strike Test");

    static (ComponentInstance Instance, KineticWeaponState Gun) Mount(Entity ship, ComponentDesign design)
    {
        var instance = new ComponentInstance(design);
        ship.AddComponent(instance);
        return (instance, instance.GetAbilityState<KineticWeaponState>());
    }

    ComponentInstance SomeInstallation() => GroundStrike.Installations(_colony).OrderBy(i => i.Design.MassPerUnit).First();

    List<ShipLogEntry> Log() => _colony.TryGetDataBlob<ShipLogDB>(out var book) ? book.Entries : new List<ShipLogEntry>();

    long Population => _colony.GetDataBlob<ColonyInfoDB>().Population.Values.Sum();

    // ---- rules and geometry ----

    [Test]
    public void LowOrbit_CanStrike_HighOrbitCannot()
    {
        var low = ShipOver(0.1 * Radius);
        Assert.That(GroundStrike.TryGetGeometry(low, _colony, out var g), Is.True);
        Assert.That(g.AltitudeM, Is.EqualTo(0.1 * Radius).Within(1000));
        var site = Vector3.Normalise(_colony.GetDataBlob<Pulsar4X.Movement.PositionDB>().RelativePosition);
        Assert.That((g.Up - site).Length(), Is.LessThan(1e-9), "up is towards the colony's own site on the body");

        var (down, along) = GroundStrike.ImpactSpeeds(g, 1000);
        Assert.That(down, Is.GreaterThan(1000), "the slug gains its fall from orbit");
        Assert.That(along, Is.GreaterThan(5000), "and keeps the ship's orbital speed");
        Assert.That(GroundStrike.TimeOfFlightS(g, 1000), Is.InRange(g.AltitudeM / down, g.AltitudeM / 1000));

        var high = ShipFactory.CreateShip(_hull, _faction, _planet, "High"); // twice the radius out
        Assert.That(GroundStrike.TryGetGeometry(high, _colony, out _), Is.False);
        Assert.That(GroundStrike.OrbitsBodyOf(high, _colony), Is.True, "it can still see the colony to target it");
        Assert.That(GroundStrike.TryGetGeometry(_colony, _colony, out _), Is.False, "a colony is on the ground, not in orbit");
        Assert.That(GroundStrike.OrbitsBodyOf(_colony, _colony), Is.False);
    }

    [Test]
    public void Site_IsTheColonysSideCutOnRegolithAndRock_TheStruckColumnCarriesItsSlot_AndAHitComesDownOntoIt()
    {
        Assert.That(ColonyStrikeSite.BuildingSize(1e6), Is.EqualTo((ColonyStrikeSite.MaxWidthM, ColonyStrikeSite.MaxHeightM)));
        Assert.That(ColonyStrikeSite.BuildingSize(1), Is.EqualTo((ColonyStrikeSite.MinSideM, ColonyStrikeSite.MinSideM)));

        var target = SomeInstallation();
        var site = ColonyStrikeSite.Build(_colony, new[] { target.SlotId! });
        var slice = site.Scene.Slices.Single();
        Assert.That(slice.SliceId, Is.EqualTo(ColonyStrikeSite.SliceId));
        Assert.That(slice.Blocks.Any(b => b.SlotId == ColonyStrikeSite.RegolithSlot) && slice.Blocks.Any(b => b.SlotId == ColonyStrikeSite.RockSlot), Is.True);
        Assert.That(slice.Blocks.Any(b => b.SlotId == target.SlotId), Is.True, "the struck column carries the struck installation's slot");
        Assert.That(site.Health.Keys, Does.Contain(target.SlotId));
        Assert.That(site.Health.Keys.All(k => _colony.GetDataBlob<ComponentInstancesDB>().BySlot.ContainsKey(k)), Is.True, "only installations have health");
        Assert.That(site.SlotName(ColonyStrikeSite.RockSlot), Is.EqualTo("Bedrock"));
        Assert.That(site.SlotName(target.SlotId!), Is.EqualTo(target.Design.Name));

        var (lot, cell) = site.Cut.Find(target.SlotId!)!.Value;
        double lateral = lot.Lot.Footprint.LengthM / 4;
        var hit = site.Aim(GroundStrike.KineticRound(1, 3000, 4000, "tungsten", 0.01, "x"), target.SlotId!, lateral);
        Assert.That(hit.Impact.Direction.Y, Is.LessThan(0), "coming down");
        Assert.That(hit.Impact.Direction.X, Is.GreaterThan(0), "drifting east with the ship");
        Assert.That(hit.Impact.EntryM.Y, Is.GreaterThan(lot.Elevation.TopM), "from above the facility");
        var landsAt = hit.Impact.EntryM + hit.Impact.Direction * ColonyStrikeSite.StandoffM;
        Assert.That(landsAt.Y, Is.EqualTo(lot.Elevation.TopM).Within(1e-9));
        Assert.That(landsAt.X, Is.EqualTo(cell.CentreX + lateral).Within(1e-9));
        var held = site.Aim(hit, target.SlotId!, 1e9).Impact;
        Assert.That((held.EntryM + held.Direction * ColonyStrikeSite.StandoffM).X, Is.EqualTo(cell.CentreX + lot.Lot.Footprint.LengthM / 2).Within(1e-9),
            "held on the column");
    }

    [Test]
    public void Site_StandsInTheBodysGravityAndAir_AShipSceneInNone()
    {
        var site = ColonyStrikeSite.Build(_colony, new[] { SomeInstallation().SlotId! });
        var env = site.Scene.Environment!;
        Assert.That(env, Is.Not.Null);
        double g = _planet.GetDataBlob<SystemBodyInfoDB>().Gravity;
        Assert.That((env.GravityMs2.X, env.GravityMs2.Y), Is.EqualTo((0.0, -g)), "the body's surface gravity, down");
        var air = _planet.GetDataBlob<AtmosphereDB>();
        Assert.That(env.AirPressurePa, Is.EqualTo(air.Pressure * ColonySceneBuilder.PaPerAtm).Within(1e-6));
        Assert.That(env.AirPressurePa, Is.GreaterThan(0), "the quickstart colony has air");
        Assert.That(env.AirTemperatureK, Is.EqualTo(air.SurfaceTemperature + 273.15).Within(1e-3));
        Assert.That(env.AirComposition.Values.Sum(), Is.EqualTo(1).Within(1e-9));
        Assert.That(env.AirComposition.Keys, Does.Contain("nitrogen"));
        Assert.That(env.GroundLevelM, Is.EqualTo(0));
        Assert.That(env.SettleS, Is.EqualTo(Math.Min(ColonySceneBuilder.MaxSettleS, Math.Sqrt(2 * site.Cut.TopM / g))).Within(1e-9));

        var bare = ColonySceneBuilder.Build(site.Cut, _game.StartingGameData, null, site.Scene.DesignId);
        Assert.That(bare.Environment, Is.Null);
        Assert.That(bare.SceneHash, Is.Not.EqualTo(ColonySceneBuilder.Build(site.Cut, _game.StartingGameData, null, site.Scene.DesignId, null, env).SceneHash),
            "the environment is in the hash");
        Assert.That(ShipSceneBuilder.Build(ShipOver(0.1 * Radius)).Environment, Is.Null, "a ship is in space");
    }

    [Test]
    public void PickTarget_AimedWithNoSpread_AlwaysLandsOnTheAim_UnaimedMostlyOnOpenGround()
    {
        var aim = SomeInstallation();
        var rng = new Pcg32Random(7);
        for (int i = 0; i < 20; i++)
            Assert.That(GroundStrike.PickTarget(_colony, aim.SlotId, 0, rng).Installation, Is.SameAs(aim));

        int open = Enumerable.Range(0, 200).Count(_ => GroundStrike.PickTarget(_colony, null, 0, rng).Installation == null);
        Assert.That(open, Is.GreaterThan(150), "a populated colony is mostly open ground and people");
    }

    // ---- resolving a strike ----

    [Test]
    public void AHeavyStrike_DamagesTheInstallation_KillsPeople_LogsItWithAReplay_AndUpsetsTheColony()
    {
        var installation = SomeInstallation();
        string slot = installation.SlotId!;
        long people = Population;
        int logBefore = Log().Count;
        // 50 t at 10 km/s, 2.5 TJ: lethal over a ~120 m radius.
        var hit = GroundStrike.KineticRound(50_000, 8000, 6000, "tungsten", 1, "x");
        var outcome = GroundStrike.Strike(_colony, new[] { new GroundImpact(hit, slot, 0) }, null, "a test rod", _colony.StarSysDateTime, 42);

        Assert.That(outcome.Impacts, Is.EqualTo(1));
        Assert.That(outcome.InstallationsDamaged + outcome.InstallationsDestroyed, Is.GreaterThan(0));
        bool gone = !_colony.GetDataBlob<ComponentInstancesDB>().BySlot.ContainsKey(slot);
        Assert.That(gone || installation.HealthPercent < 1, Is.True);
        Assert.That(outcome.Casualties, Is.GreaterThan(0));
        Assert.That(Population, Is.EqualTo(people - outcome.Casualties));
        Assert.That(_colony.IsValid, Is.True);

        var lines = Log().Skip(logBefore).ToList();
        Assert.That(lines.Any(l => l.Text.StartsWith("Struck from orbit by a test rod") && l.Text.Contains(installation.Design.Name) && l.ReplaySequence >= 0), Is.True,
            string.Join("\n", lines.Select(l => l.Text)));
        var replay = _game.Damage.Replays.Snapshot().Single(r => r.Sequence == outcome.Replays.Single());
        Assert.That(replay.TargetId, Is.EqualTo(_colony.Id));
        Assert.That(replay.Slots.Select(s => s.Name), Does.Contain("Bedrock"));

        var record = _colony.GetDataBlob<ColonyStrikeDB>();
        Assert.That(record.RecentlyStruck(_colony.StarSysDateTime), Is.True);
        var breakdown = ColonyNeeds.Breakdown(_colony, new ColonyNeedsDB());
        Assert.That(breakdown, Does.Contain(("Bombarded from orbit", GroundStrike.BombardedSatisfaction)));
    }

    [Test]
    public void OpenGroundImpact_KillsByItsLethalArea_AndDamagesNoInstallation()
    {
        long people = Population;
        int parts = _colony.GetDataBlob<ComponentInstancesDB>().AllComponents.Count;
        var hit = GroundStrike.KineticRound(1000, 10000, 0, null, 0.5, "x"); // 50 GJ
        double expected = GroundStrike.LethalAreaM2(hit.IncomingEnergyJ) * GroundStrike.UrbanDensityPerM2;
        var outcome = GroundStrike.Strike(_colony, new[] { new GroundImpact(hit, null, 0) }, null, "a test rod", _colony.StarSysDateTime, 1);

        Assert.That(outcome.OpenGroundImpacts, Is.EqualTo(1));
        Assert.That(outcome.Casualties, Is.InRange((long)Math.Floor(expected), (long)Math.Ceiling(expected)));
        Assert.That(Population, Is.EqualTo(people - outcome.Casualties));
        Assert.That(_colony.GetDataBlob<ComponentInstancesDB>().AllComponents.Count, Is.EqualTo(parts));
    }

    [Test]
    public void AColonyOutlivesItsLastInstallation()
    {
        var instances = _colony.GetDataBlob<ComponentInstancesDB>();
        var keep = instances.BySlot.ToList();
        var result = new DamageResult(DamageStatus.Completed, "test",
            new[] { new ComponentDamage(keep[0].Key, 1, 0, true) }, Array.Empty<Breach>(), Array.Empty<DebrisBody>());
        // Applied to a ship this would destroy it once its last part went; for a colony only the part goes.
        var applied = DamageResultApplier.Apply(_colony, result);
        Assert.That(applied.ComponentsDestroyed, Is.EqualTo(1));
        Assert.That(applied.ShipDestroyed, Is.False);
        Assert.That(_colony.IsValid, Is.True);
    }

    [Test]
    public void TheSettingsEngine_ResolvesAStrikeOnTheWholeSideCut_InAFewSeconds_WithAReplay()
    {
        Assume.That(_game.Damage.Registry.TryGet(DamageEngineRegistry.DamageSim3DEngineId, out _), Is.True, "the DamageSim3D package is beside the tests");
        _game.Settings.DamageEngineId = DamageEngineRegistry.DamageSim3DEngineId;
        _game.Damage.ResetEngines();
        try
        {
            var installation = GroundStrike.Installations(_colony).OrderByDescending(i => i.Design.VolumePerUnit).First(); // the biggest
            string slot = installation.SlotId!;
            var site = ColonyStrikeSite.Build(_colony, new[] { slot });
            var slice = site.Scene.Slices.Single();
            foreach (var (name, round) in new[]
                     {
                         ("railgun slug", GroundStrike.KineticRound(0.15, 6000, 7500, "tungsten", 0.0075, "x")),
                         ("2 GJ rod", GroundStrike.KineticRound(10, 16000, 12000, "tungsten", 0.05, "x")),
                     })
            {
                var outcome = _game.Damage.ResolveBody(new BodyDamageRequest(site.Scene, site.Health, null,
                    new[] { site.Aim(round, slot, 0) }, 7, _colony.StarSysDateTime, _colony.Id, "test", _colony.FactionOwnerID, true, name, site.SlotName));
                TestContext.Out.WriteLine($"{name} on {installation.Design.Name} in a {slice.WidthM:0} x {slice.HeightM:0} m cut of {slice.Blocks.Count} blocks: "
                                          + $"{outcome.Result.EngineId} {outcome.Result.Status} in {outcome.WallTime.TotalSeconds:0.00} s, health "
                                          + $"{outcome.Result.Components.FirstOrDefault(c => c.SlotId == slot)?.NewHealth ?? 1f:0.###}; {outcome.Result.Message}");
                // DamageSim3D resolves ships only; it declines the cut and simple answers.
                Assert.That(outcome.Result.EngineId, Is.EqualTo(SimpleDamageEngine.EngineId), outcome.Result.Message);
                Assert.That(outcome.Result.Status, Is.EqualTo(DamageStatus.Completed));
                Assert.That(outcome.ReplaySequence, Is.GreaterThanOrEqualTo(0));
                Assert.That(outcome.WallTime, Is.LessThan(TimeSpan.FromSeconds(10)));
            }
        }
        finally
        {
            _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
            _game.Damage.ResetEngines();
        }
    }

    // ---- weapons at a colony ----

    [Test]
    public void Autocannon_FromLowOrbit_FiresDownAtTheAimedInstallation_AndTheSalvoStrikesIt()
    {
        var shooter = ShipOver(0.1 * Radius);
        var (instance, gun) = Mount(shooter, _autocannon);
        var atb = _autocannon.GetAttribute<KineticWeaponAtb>();
        var aim = SomeInstallation();
        AimFireControl(shooter, instance, aim.SlotId);
        long impactsBefore = _colony.TryGetDataBlob<ColonyStrikeDB>(out var r0) ? r0.Impacts : 0;

        Assert.That(atb.ToHitChance(shooter, _colony), Is.EqualTo(1));
        Assert.That(atb.TryFire(shooter, _colony, gun, shooter.StarSysDateTime), Is.EqualTo(atb.BurstRounds),
            "the gun's ship range does not apply to the ground");
        var salvo = shooter.Manager.GetAllDataBlobsOfType<KineticSalvoDB>().Last();
        Assert.That(salvo.TargetEntity, Is.SameAs(_colony));
        Assert.That(salvo.AimSlotId, Is.EqualTo(aim.SlotId));
        Assert.That(Vector3.Dot(salvo.ImpactVelocity, new Vector3(1, 0, 0)), Is.LessThan(-atb.MuzzleVelocityMs), "coming down faster than the muzzle");

        KineticSalvoProcessor.UpdateSalvo(salvo, (int)Math.Ceiling((salvo.ArrivalTime - salvo.FiredAt).TotalSeconds) + 1);

        Assert.That(salvo.OwningEntity.IsValid, Is.False);
        Assert.That(_colony.GetDataBlob<ColonyStrikeDB>().Impacts, Is.EqualTo(impactsBefore + atb.BurstRounds));

        var high = ShipFactory.CreateShip(_hull, _faction, _planet, "High");
        var (_, highGun) = Mount(high, _autocannon);
        Assert.That(atb.TryFire(high, _colony, highGun, high.StarSysDateTime), Is.EqualTo(0), "too high to strike");
    }

    [Test]
    public void Beam_FromLowOrbit_ReachesTheGround_ThroughTheAtmosphere()
    {
        Assert.That(GroundStrike.BeamTransmission(_planet), Is.InRange(0.5, 0.95), "an Earth-like atmosphere takes some of it");
        var shooter = ShipOver(0.1 * Radius);
        var beamAtb = new GenericBeamWeaponAtb(1e6, 700, 5e7);
        var weapon = new ComponentInstance(_autocannon); // any weapon component carries the fire control's aim
        shooter.AddComponent(weapon);
        AimFireControl(shooter, weapon, null);
        long impactsBefore = _colony.TryGetDataBlob<ColonyStrikeDB>(out var r0) ? r0.Impacts : 0;
        int beamsBefore = shooter.Manager.GetAllDataBlobsOfType<BeamInfoDB>().Count;

        beamAtb.FireWeapon(shooter, _colony, 1, weapon.GetAbilityState<WeaponState>());
        var beams = shooter.Manager.GetAllDataBlobsOfType<BeamInfoDB>();
        Assert.That(beams.Count, Is.EqualTo(beamsBefore + 1));
        var beam = beams.Last();
        for (int i = 0; i < 10 && beam.OwningEntity.IsValid; i++)
            BeamWeaponProcessor.UpdateBeam(beam, 1);

        Assert.That(beam.OwningEntity.IsValid, Is.False);
        if (beam.HitsTarget)
            Assert.That(_colony.GetDataBlob<ColonyStrikeDB>().Impacts, Is.EqualTo(impactsBefore + 1));

        var high = ShipFactory.CreateShip(_hull, _faction, _planet, "High");
        int before = shooter.Manager.GetAllDataBlobsOfType<BeamInfoDB>().Count;
        beamAtb.FireWeapon(high, _colony, 1, weapon.GetAbilityState<WeaponState>());
        Assert.That(shooter.Manager.GetAllDataBlobsOfType<BeamInfoDB>().Count, Is.EqualTo(before), "too high to strike");
    }

    [Test]
    public void MissileDetonation_AtAColony_StrikesItsGround()
    {
        var result = new MissileDetonationResult
        {
            TargetEntityId = _colony.Id,
            LaunchedByEntityId = -1,
            MissileEntityId = -1,
            MissileCount = 2,
            Trigger = MissileDetonationTrigger.Contact,
            DetonationTime = _colony.StarSysDateTime,
            Body = new MissileKineticImpact { Mass_kg = 200, Radius_m = 0.2, RelativeVelocity_ms = new Vector3(-3000, 0, 0) },
            Blasts = { new MissileBlastImpact { Energy_J = 4.184e8, Radius_m = 30, IsContact = true } },
        };
        var events = DamageMissileImpactSink.GroundEvents(result);
        Assert.That(events, Has.Count.EqualTo(4), "body and blast, for each of the two missiles");
        Assert.That(events.OfType<KineticHit>().All(k => k.RelativeVelocityMs.Y < 0), Is.True, "coming down (-Y in the side cut)");
        Assert.That(events.OfType<BlastHit>().All(b => b.IsContact), Is.True);

        long impactsBefore = _colony.TryGetDataBlob<ColonyStrikeDB>(out var r0) ? r0.Impacts : 0;
        new DamageMissileImpactSink(_game).OnMissileDetonation(result);
        Assert.That(_colony.GetDataBlob<ColonyStrikeDB>().Impacts, Is.EqualTo(impactsBefore + 4));
    }

    [Test]
    public void FireControl_TargetsAHostileColonyBelow_WithAnAim_AndTheViewListsIt()
    {
        var enemy = FactionFactory.CreateBasicFaction(_game, "Ground Strike Raiders", "GSR", 0);
        var shooter = ShipOver(0.1 * Radius);
        var fc = new ComponentInstance(Design("beam-fire-control"));
        shooter.AddComponent(fc);
        shooter.FactionOwnerID = enemy.Id;
        enemy.GetDataBlob<FactionOwnerDB>().SetOwned(shooter);
        var aim = SomeInstallation();

        var view = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(shooter, enemy.Id).GetView<Pulsar4X.Api.FireControlView>()!;
        var below = view.GroundTargets.Single(g => g.ColonyId == _colony.Id);
        Assert.That(below.InStrikeRange, Is.True);
        Assert.That(below.Installations.Select(i => i.SlotId), Does.Contain(aim.SlotId));

        Assert.That(SetTargetFireControlOrder.CreateCommand(_game, shooter.StarSysDateTime, enemy.Id, shooter.Id, fc.UniqueID, _colony.Id, aim.SlotId), Is.True);
        var state = fc.GetAbilityState<FireControlAbilityState>();
        Assert.That(state.Target, Is.SameAs(_colony));
        Assert.That(state.AimSlotId, Is.EqualTo(aim.SlotId));
        view = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(shooter, enemy.Id).GetView<Pulsar4X.Api.FireControlView>()!;
        Assert.That(view.FireControls.Single(f => f.Id == fc.UniqueID).AimSlotId, Is.EqualTo(aim.SlotId));
    }

    // ---- planetary defences ----

    [Test]
    public void PlanetaryDefences_EngageAHostileShipThatCanStrikeTheColony_AndFireAtIt()
    {
        // Other tests leave hostile ships over the colony: only this test's raiders are about.
        foreach (var leftover in _colony.Manager.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(e => e.FactionOwnerID != _faction.Id).ToList())
            leftover.Destroy();
        var enemy = FactionFactory.CreateBasicFaction(_game, "Defence Test Raiders", "DTR", 0);
        var raider = ShipOver(0.1 * Radius);
        raider.FactionOwnerID = enemy.Id;
        var far = ShipFactory.CreateShip(_hull, _faction, _planet, "Far raider"); // twice the radius out: cannot strike
        far.FactionOwnerID = enemy.Id;

        var fcDesign = Design("beam-fire-control");
        Assert.That(fcDesign.ComponentMountType.HasFlag(Pulsar4X.DataStructures.ComponentMountType.PlanetInstallation), Is.True,
            "a colony can build the fire control");
        // A laser: a gun's slug is far slower than a ship in orbit and cannot catch it (a straight-line intercept fails).
        var laser = Design("laser-weapon");
        _colony.AddComponent(fcDesign, 1);
        _colony.AddComponent(laser, 1);
        var fc = _colony.GetDataBlob<ComponentInstancesDB>().AllComponents.Values.Single(c => c.Design == fcDesign).GetAbilityState<FireControlAbilityState>();

        PlanetaryDefenceProcessor.Defend(_colony);
        Assert.That(fc.Target, Is.SameAs(raider), "the nearest hostile ship that can strike the colony");
        Assert.That(fc.IsEngaging, Is.True);
        Assert.That(fc.ChildrenStates.OfType<WeaponState>().Any(w => w.ComponentInstance.Design == laser), Is.True, "the laser joined it");
        Assert.That(_colony.HasDataBlob<GenericFiringWeaponsDB>(), Is.True);

        int beams = _colony.Manager.GetAllDataBlobsOfType<BeamInfoDB>().Count(b => b.FiredBy == _colony.Id);
        new GenericFiringWeaponsProcessor().ProcessEntity(_colony, 1);
        Assert.That(_colony.Manager.GetAllDataBlobsOfType<BeamInfoDB>().Count(b => b.FiredBy == _colony.Id && b.TargetEntity == raider),
            Is.GreaterThan(beams), "the laser fired up at the raider");

        raider.Destroy();
        PlanetaryDefenceProcessor.Defend(_colony);
        Assert.That(fc.IsEngaging, Is.False, "nothing left in reach: the far raider cannot strike the colony and is out of the laser's range");
        Assert.That(_colony.HasDataBlob<GenericFiringWeaponsDB>(), Is.False);
    }

    /// <summary>Puts a fire control on <paramref name="ship"/> holding <paramref name="weapon"/>, aimed at the colony (and <paramref name="aimSlot"/>).</summary>
    void AimFireControl(Entity ship, ComponentInstance weapon, string? aimSlot)
    {
        var fc = new ComponentInstance(Design("beam-fire-control"));
        ship.AddComponent(fc);
        var state = fc.GetAbilityState<FireControlAbilityState>();
        state.SetChildren(new[] { weapon.GetAbilityState<WeaponState>() });
        state.SetTarget(_colony, aimSlot);
    }
}
