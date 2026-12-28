using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Thrumbrood;
using Pulsar4X.Weapons;
using static Pulsar4X.Tests.Thrumbrood.ThrumbroodScene;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// Thrumbrood combat slice E (docs/plans/thrumbrood-combat-plan.md; proposal section 5): the daily modes and the combat pass. Packs
/// share a target (Q11), prefer jump drives and reactors (Q12), never go for colonies (Q13); the player still cannot order a creature
/// (Q17). Simple damage engine and no gas and fire, so the fights stay short.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodSliceETests
{
    static ThrumbroodScene Fight(ThrumbroodSettings? settings = null)
    {
        var s = Build(settings: settings);
        s.Game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        s.Game.Settings.GasAndFireInNpcOnlyCombat = false;
        s.Game.Settings.EnforceSingleThread = true;
        return s;
    }

    /// <summary>A ship of the player on the creatures' orbit, <paramref name="distance_m"/> ahead of them (behind for a negative distance).</summary>
    static Entity Ship(ThrumbroodScene s, double distance_m, bool armed = false, string name = "Freighter", Entity? at = null)
    {
        if (!s.Player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = factionInfoDB.ShipDesigns.Values
            .Where(d => !d.Components.Any(c => c.design.HasAttribute<GenericWeaponAtb>() || c.design.HasAttribute<PointDefenceAtb>()))
            .OrderByDescending(d => d.Components.Count).ThenBy(d => d.UniqueID)
            .First();
        var body = at ?? s.Body;
        if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = 2 * massVolumeDB.RadiusInM; // where SpawnLarva puts the creatures
        var ship = ShipFactory.CreateShip(design, s.Player, body, 2 * Math.Asin(distance_m / (2 * r)), name);
        if (armed)
            ship.SetDataBlob(new GenericFiringWeaponsDB(Array.Empty<ComponentInstance>()));
        return ship;
    }

    /// <summary>
    /// The plan's bite is a few kJ, which a freighter's armour stops in the simple engine; these jaws land (as ThrumbroodSliceCTests.Hard).
    /// Packs here take any ship, whatever its mass, unless a test sets the ratio.
    /// </summary>
    static ThrumbroodSettings Hungry() => new() { BiteSlugShare = 0.2, BiteJawSpeed_ms = 3_000, HuntMassRatio = 1_000 };

    static void Day(ThrumbroodScene s, double day) => ThrumbroodProcessor.Step(s.System, s.Day(day));

    static void Run(ThrumbroodScene s, TimeSpan span)
    {
        s.Game.TimePulse.TimeStep(s.Game.TimePulse.GameGlobalDateTime + span);
        s.Game.TimePulse.WaitUntilStopped();
        Assert.That(s.Game.TimePulse.LastFault, Is.Null, s.Game.TimePulse.LastFault?.Report);
    }

    /// <summary>A queen on another body, so a pack of one stage is not a set of rival candidates (slice G).</summary>
    static void AwayQueen(ThrumbroodScene s)
        => ThrumbroodFactory.SeedQueen(s.Brood, s.System.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Where(b => b.Id != s.Body.Id).OrderBy(b => b.Id).First());

    static bool InFight(Entity creature) => creature.HasDataBlob<ThrumbroodCombatDB>();

    [Test]
    public void APackOfLarvae_KillsALoneFreighter()
    {
        var settings = Hungry();
        settings.BiteSlugShare = 1; // whole jaws, so the test is minutes long, not hours
        settings.BiteJawSpeed_ms = 5_000;
        var s = Fight(settings);
        AwayQueen(s);
        var pack = Enumerable.Range(0, 4).Select(_ => s.Creature(4)).ToList();
        var freighter = Ship(s, 1_000);

        Day(s, 0.5);
        Assert.That(pack.Select(c => Db(c).Mode), Is.All.EqualTo(ThrumbroodMode.Hunt));
        Assert.That(pack.Select(c => Db(c).TargetId), Is.All.EqualTo(freighter.Id));
        Assert.That(pack.All(InFight), Is.True);

        for (int minute = 0; minute < 60 && freighter.IsValid; minute++)
            Run(s, TimeSpan.FromMinutes(1));

        Assert.That(freighter.IsValid, Is.False, "bitten to a wreck");
        Assert.That(s.System.GetAllEntitiesWithDataBlob<WreckDB>().Any(w => w.IsValid && (w.TryGetDataBlob<WreckDB>(out var wreckDB) ? wreckDB : throw new KeyNotFoundException(nameof(WreckDB))).FormerShipName == "Freighter"), Is.True);
        Assert.That(pack.Where(c => c.IsValid).Any(InFight), Is.False, "the fight is over");
    }

    [Test]
    public void APack_SharesOneTarget()
    {
        var s = Fight(Hungry());
        AwayQueen(s);
        var first = s.Creature(4);
        Day(s, 0.5);
        var a = Ship(s, 1_000, name: "A");
        var b = Ship(s, -1_000, name: "B");
        Day(s, 1);
        int target = Db(first).TargetId;
        Assert.That(target, Is.EqualTo(a.Id).Or.EqualTo(b.Id));

        var others = Enumerable.Range(0, 3).Select(_ => s.Creature(4)).ToList();
        Day(s, 2);

        Assert.That(others.Select(c => Db(c).Mode), Is.All.EqualTo(ThrumbroodMode.Hunt));
        Assert.That(others.Select(c => Db(c).TargetId), Is.All.EqualTo(Db(first).TargetId), "one prey for the pack");
    }

    [Test]
    public void PreyWithAJumpDrive_IsPreferred()
    {
        var s = Fight(Hungry());
        var creature = s.Creature(4);
        var plain = Ship(s, 1_000, name: "Plain");
        var drive = Ship(s, -1_000, name: "Jumper");
        drive.SetDataBlob(new JumpDriveAbilityDB(1e9, "electricity", 1));
        Assume.That(drive.Id, Is.GreaterThan(plain.Id), "the ids alone would pick the plain one");

        Day(s, 1);

        Assert.That(Db(creature).Mode, Is.EqualTo(ThrumbroodMode.Hunt));
        Assert.That(Db(creature).TargetId, Is.EqualTo(drive.Id));
    }

    [Test]
    public void PreyTooHeavyForThePack_IsLeftAlone()
    {
        var s = Fight(new ThrumbroodSettings()); // the plan's ratio, 1
        var creature = s.Creature(4);
        var freighter = Ship(s, 1_000);
        if (!freighter.TryGetDataBlob<MassVolumeDB>(out var freighterMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assume.That(freighterMassVolumeDB.MassDry, Is.GreaterThan(Mass(creature)));

        Day(s, 1);

        Assert.That(Db(creature).Mode, Is.Not.EqualTo(ThrumbroodMode.Hunt));
    }

    [Test]
    public void Colonies_AreNeverTargeted()
    {
        var s = Fight(new ThrumbroodSettings { HuntMassRatio = 1e12, NoticeRange_km = 1e9, HuntRange_km = 1e9 });
        var creature = s.Creature(8);
        Assume.That(s.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>(), Is.Not.Empty);
        foreach (var ship in s.System.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(e => e.FactionOwnerID != s.Brood.Id).ToList())
            ShipFactory.DestroyShip(ship); // only the colonies are left

        Day(s, 1);
        Assert.That(Db(creature).Mode, Is.Not.EqualTo(ThrumbroodMode.Hunt), "a colony is not prey");

        ThrumbroodAI.JoinFight(creature, s.Day(1));
        ThrumbroodAI.Fight(creature);
        Assert.That(Db(creature).Mode, Is.Not.EqualTo(ThrumbroodMode.Hunt));
        Assert.That(s.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Select(c => c.Id), Has.No.Member(Db(creature).TargetId));
        Assert.That(InFight(creature), Is.False, "a fight with no ship in it is over");
    }

    [Test]
    public void AHurtCreature_FleesTowardTheQueen()
    {
        var s = Fight(new ThrumbroodSettings { FleeAt = 0.01, KillLostOrganShare = 0.9 });
        var home = s.System.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Where(b => b.Id != s.Body.Id).OrderBy(b => b.Id).First();
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, home);
        var creature = s.Creature(4);
        creature.RemoveComponent(Part(creature, "mandibles")!);

        Day(s, 1);

        Assert.That(Db(creature).Mode, Is.EqualTo(ThrumbroodMode.Flee));
        Assert.That(Db(creature).TargetId, Is.EqualTo(queen.Id));
        if (!creature.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        bool ordered = actionQueueDB.ActionList.Any() || Db(creature).MoveNote != "";
        Assert.That(ordered, Is.True, "it set off for her body, or says why it cannot");
    }

    [Test]
    public void AFrigate_DrivesOffAStageFourBiter()
    {
        var s = Fight(Hungry());
        var creature = s.Creature(4);
        var prey = Ship(s, 1_000);
        Day(s, 1);
        Assert.That(Db(creature).Mode, Is.EqualTo(ThrumbroodMode.Hunt));

        Ship(s, 20_000, armed: true, name: "Frigate");
        ThrumbroodAI.Fight(creature);

        Assert.That(Db(creature).Mode, Is.EqualTo(ThrumbroodMode.Flee), "outmassed by guns");
        Assert.That(InFight(creature), Is.False);
        Assert.That(prey.IsValid, Is.True);
    }

    [Test]
    public void CreaturesGuard_TheirQueen()
    {
        var s = Fight(Hungry());
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        var guards = new[] { s.Creature(4), s.Creature(4) };
        var intruder = Ship(s, 5_000, name: "Intruder");

        Day(s, 1);

        Assert.That(guards.Select(g => Db(g).Mode), Is.All.EqualTo(ThrumbroodMode.Guard));
        Assert.That(guards.Select(g => Db(g).TargetId), Is.All.EqualTo(intruder.Id));
        Assert.That(guards.All(InFight), Is.True);
        Assert.That(Db(queen).IsQueen, Is.True);
    }

    [Test]
    public void AQueenThatIsHit_CallsHerGuard()
    {
        var s = Fight();
        var queen = ThrumbroodFactory.SeedQueen(s.Brood, s.Body);
        var guard = s.Creature(4);
        Day(s, 1);
        Assert.That(Db(guard).Mode, Is.Not.EqualTo(ThrumbroodMode.Guard));

        var skin = Part(queen, "solar-skin")!;
        DamageResultApplier.Apply(queen, new DamageResult(DamageStatus.Completed, "test",
            new[] { new ComponentDamage(skin.SlotId!, 1f, 0.8f, false) }, Array.Empty<Breach>(), Array.Empty<DebrisBody>()));

        Assert.That(Db(guard).Mode, Is.EqualTo(ThrumbroodMode.Guard));
        Assert.That(InFight(guard), Is.True);
        Assert.That(InFight(queen), Is.True);
    }

    [Test]
    public void ACreature_GoesToEatAReachableWreck_OnlyWhenNoArmedHostileIsNear()
    {
        var s = Fight();
        var creature = s.Creature(4);
        var wreck = Wrecks.WreckAndDestroy(Ship(s, 30_000), "a test")!;

        Day(s, 1);
        Assert.That(Db(creature).Mode, Is.EqualTo(ThrumbroodMode.Eat));
        Assert.That(Db(creature).TargetId, Is.EqualTo(wreck.Id));

        Ship(s, 50_000, armed: true, name: "Warship");
        Day(s, 2);
        Assert.That(Db(creature).Mode, Is.Not.EqualTo(ThrumbroodMode.Eat), "not with guns about");
    }

    [Test]
    public void ABiterOutOfReach_ClosesWithAnIntercept()
    {
        var s = Fight(Hungry());
        var creature = s.Creature(4);
        ThrumbroodGrowth.Feed(creature, 1_000); // biomass in the skin's store: its propellant
        var prey = Ship(s, 50_000);
        Day(s, 1);
        Assert.That(Db(creature).TargetId, Is.EqualTo(prey.Id));

        ThrumbroodAI.Fight(creature);

        if (!creature.TryGetDataBlob<ActionQueueDB>(out var creatureActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var queue = creatureActionQueueDB.ActionList;
        Assert.That(queue.OfType<ThrustToTargetCmd>().Count(), Is.EqualTo(1), Db(creature).MoveNote);
        ThrumbroodAI.Fight(creature);
        Assert.That(queue.OfType<ThrustToTargetCmd>().Count(), Is.EqualTo(1), "ordered once");
    }

    [Test]
    public void ARangedCreature_FiresInReach_AndCeasesOutOfIt()
    {
        var s = Fight(Hungry());
        var creature = s.Creature(8);
        var prey = Ship(s, 50_000);
        Day(s, 1);
        Assert.That(Db(creature).TargetId, Is.EqualTo(prey.Id));
        var fc = Part(creature, "sensor-pits")!.GetAbilityState<FireControlAbilityState>();

        ThrumbroodAI.Fight(creature);
        Assert.That(fc.IsEngaging, Is.True);
        Assert.That(fc.Target, Is.SameAs(prey));
        if (!creature.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB.ActionList.OfType<ThrustToTargetCmd>(), Is.Empty, "a ranged creature keeps its range");

        s.Settings.SpineRange_m = 1_000; // now out of reach
        Part(creature, "spine-launcher")!.Design.GetAttribute<KineticWeaponAtb>().MaxRangeM = 1_000;
        ThrumbroodAI.Fight(creature);
        Assert.That(fc.IsEngaging, Is.False);
    }

    [Test]
    public void TheCombatPass_CostsNothing_WithNoFight()
    {
        var s = Fight();
        s.Creature(4);
        Day(s, 1);
        Assert.That(new ThrumbroodCombatProcessor().ProcessManager(s.System, 5), Is.Zero);
    }

    [Test]
    public void ThePlayer_CannotOrderACreature()
    {
        var s = Fight();
        var creature = s.Creature(4);
        var translator = new CommandTranslator(s.Game);

        var mine = translator.Translate(s.Brood, creature, new MoveToBodyCommand(creature.Id, s.Body.Id));
        Assert.That(mine.Accepted, Is.False);
        // Bridge levels: a creature is not an automated ship (it has a mind level), but it still takes no orders.
        Assert.That(mine.RejectionReason, Does.StartWith(CommandGate.CreatureCause));
        Assert.That(CommandGate.IsAutomated(creature), Is.False);
    }
}
