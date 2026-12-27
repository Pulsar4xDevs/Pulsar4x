using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Fire from orbit on a ground battle. The guns fire second by second as at anything else, and their rounds fly and come through the air as
/// those on a colony do (<see cref="GroundStrike"/>); but the clash is fought only when its window closes. So a round that lands goes into the
/// battle's ledger, with how far it fell from its mark, and the clash looks up what the mark was then.
/// </summary>
public static class BattleStrikes
{
    /// <summary>Rounds of one salvo come down at a battle.</summary>
    /// <param name="round">One of them as it reaches the top of the air.</param>
    /// <param name="sigmaM">Their spread, across their path.</param>
    internal static void Land(Entity battleEntity, int factionId, string weapon, KineticHit round, int rounds, double sigmaM, GroundApproach approach, DateTime at)
    {
        var db = battleEntity.Need<GroundBattleDB>();
        var game = battleEntity.Manager.Game;
        if (db.Battle.Over || GroundArmies.SideOf(game, db, factionId) is not { } side)
            return;
        var rules = game.GroundCombat.Rules.Clash!.Strike;
        var landed = GroundStrike.ThroughTheAir(battleEntity, new GroundImpact(round, null, 0));
        double energy = landed.Hit.IncomingEnergyJ, blastKg = energy * rules.SlugBlastShare / GroundStrike.TntJPerKg;
        var scatter = KineticBallistics.RollRounds(new Pcg32Random(SeedTree.Derive(db.Battle.Seed, "salvo", db.SalvosLanded++)), rounds, sigmaM);
        // One that bursts too high up reaches nobody, nor does one that came in so flat that it left the air again.
        if (landed.Entry is { AirBurst: true } burst && burst.BurstAltitudeM > rules.SuppressionMPerCubeRootKg * Math.Cbrt(blastKg)
            || landed.Entry is { AirBurst: false, Entry.EndAltitudeM: > 0 })
            return;
        double from = approach.FromBearingDeg * Math.PI / 180;
        Vec2d towards = new(Math.Sin(from), Math.Cos(from)), across = new(towards.Y, -towards.X);
        // On a slant the spread along the path is drawn out over the ground.
        double slant = 1 / Math.Sin(Math.Clamp(approach.AngleDeg, 5, 90) * Math.PI / 180);
        foreach (var (inPlane, outOfPlane) in scatter)
            db.Battle.StrikeLedger.Add(new StrikeEntry(at, side, weapon, energy, landed.Hit is KineticHit k ? k.RelativeVelocityMs.Length : 0, approach.AngleDeg, approach.FromBearingDeg,
                towards * (inPlane * slant) + across * outOfPlane, blastKg));
    }

    /// <summary>A salvo of missiles comes down at a battle: each of them is a strike of its own.</summary>
    /// <param name="events">What all of them together bring to the ground (<see cref="DamageMissileImpactSink.GroundEvents"/>).</param>
    /// <param name="sigmaM">How far from their mark they land, one standard deviation along each axis of the ground.</param>
    internal static void LandMissiles(Entity battleEntity, int factionId, string weapon, IReadOnlyList<DamageEvent> events, int missiles, double sigmaM, AttackProfile profile, GroundApproach approach, DateTime at)
    {
        var db = battleEntity.Need<GroundBattleDB>();
        var game = battleEntity.Manager.Game;
        if (events.Count == 0 || db.Battle.Over || GroundArmies.SideOf(game, db, factionId) is not { } side)
            return;
        // The warhead is blast; of what only strikes the ground, as much as of a slug.
        double slugs = game.GroundCombat.Rules.Clash!.Strike.SlugBlastShare;
        double energy = events.Sum(e => e.IncomingEnergyJ + ((e as KineticHit)?.InternalBurst?.EnergyJ ?? 0)) / missiles;
        double blast = events.Sum(e => e is KineticHit k ? k.IncomingEnergyJ * slugs + (k.InternalBurst?.EnergyJ ?? 0) : e.IncomingEnergyJ) / missiles;
        foreach (var (east, north) in KineticBallistics.RollRounds(new Pcg32Random(SeedTree.Derive(db.Battle.Seed, "salvo", db.SalvosLanded++)), missiles, sigmaM))
            db.Battle.StrikeLedger.Add(new StrikeEntry(at, side, weapon, energy, approach.MissileFall?.Fall.EndSpeedMs ?? approach.MissileSpeedMs, approach.AngleDeg, approach.FromBearingDeg,
                new Vec2d(east, north), blast / GroundStrike.TntJPerKg) { Profile = profile });
    }

    static IEnumerable<FireControlAbilityState> FireControls(Entity ship, Entity battle)
        => ship.TryGetDataBlob<ComponentInstancesDB>(out var parts) && parts.TryGetStates<FireControlAbilityState>(out List<FireControlAbilityState> all)
            // One that is busy with another target stays with it.
            ? all.Where(f => f.ComponentInstance.IsWorking && (!f.IsEngaging || f.Target == null || !f.Target.IsValid || f.Target == battle)) : Array.Empty<FireControlAbilityState>();

    static bool IsGun(WeaponState weapon) => weapon.ComponentInstance.Design.HasAttribute<KineticWeaponAtb>();

    /// <summary>A launcher loaded with a missile that can strike the ground.</summary>
    static bool IsMissile(WeaponState weapon) => weapon.AssignedOrdnance is { } missile && GroundAttackGuidance.CanAttackGround(missile);

    static bool CanStrike(WeaponState weapon) => IsGun(weapon) || IsMissile(weapon);

    internal static bool HasMissiles(Entity ship)
        => ship.TryGetDataBlob<ComponentInstancesDB>(out var parts) && parts.TryGetStates<WeaponState>(out List<WeaponState> weapons) && weapons.Any(IsMissile);

    /// <summary>Whether a ship has a gun or a missile for it, and a fire control to aim it.</summary>
    internal static bool CanSupport(Entity ship)
        => ship.HasDataBlob<ShipInfoDB>() && ship.TryGetDataBlob<ComponentInstancesDB>(out var parts) && parts.TryGetStates<FireControlAbilityState>(out List<FireControlAbilityState> aim) && aim.Count > 0
            && parts.TryGetStates<WeaponState>(out List<WeaponState> weapons) && weapons.Any(CanStrike);

    static void Open(Entity ship, Entity battle)
    {
        var controls = FireControls(ship, battle).ToList();
        if (controls.Count == 0)
            return;
        // Weapons that no fire control has go to the first.
        if (ship.Need<ComponentInstancesDB>().TryGetStates<WeaponState>(out List<WeaponState> weapons) && weapons.Where(w => w.ParentState == null && CanStrike(w)).ToList() is { Count: > 0 } free)
            controls[0].SetChildren(controls[0].ChildrenStates.Concat(free).ToArray());
        foreach (var control in controls.Where(c => c.ChildrenStates.OfType<WeaponState>().Any(CanStrike)))
        {
            control.SetTarget(battle);
            SetOpenFireControlOrder.OpenFire(ship, control);
        }
    }

    static void Cease(Entity ship, Entity? battle)
    {
        if (battle == null || !ship.TryGetDataBlob<ComponentInstancesDB>(out var parts) || !parts.TryGetStates<FireControlAbilityState>(out List<FireControlAbilityState> all))
            return;
        foreach (var control in all.Where(f => f.Target == battle && f.IsEngaging).ToList())
        {
            SetOpenFireControlOrder.CeaseFire(ship, control);
            control.SetTarget(null!);
        }
        // Its other fire controls go on.
        foreach (var control in all.Where(f => f.IsEngaging))
            SetOpenFireControlOrder.OpenFire(ship, control);
    }

    /// <summary>While a ship fires, it is looked at this often: whether it still can, with both places brought up to date.</summary>
    static readonly TimeSpan LookAgain = TimeSpan.FromSeconds(60);
    static readonly TimeSpan PassStep = TimeSpan.FromSeconds(30);

    /// <summary>
    /// When a ship on its orbit next has a battle in its arc of fire while a window of it is open, or, when it has not in the window that is
    /// open or opens next, just after that has closed.
    /// </summary>
    static DateTime NextPass(Entity ship, Entity battleEntity, DateTime at)
    {
        var db = battleEntity.Need<GroundBattleDB>();
        var body = battleEntity.Need<PositionDB>().Parent!;
        double radius = body.Need<MassVolumeDB>().RadiusInM, ceiling = GroundStrike.MaxStrikeAltitudeM(body);
        var closes = db.Battle.WindowCloses(ship.Manager.Game.GroundCombat.Runner);
        var from = db.Battle.WindowOpen || db.Battle.WindowOpens < at ? at : db.Battle.WindowOpens;
        if (ship.TryGetDataBlob<OrbitDB>(out var orbit) && ship.Need<PositionDB>().Parent == body)
            // The window opens in the course of its second, so the first look is one later.
            for (var then = from.AddSeconds(1); then < closes; then += PassStep)
                if (OrbitProcessor.TryRelativePosition(orbit, then, out var place, out _))
                {
                    // Where the ship will be put: ships fly in the plane.
                    var there = (Vector3)(Vector2)place;
                    if (there.Length() - radius <= ceiling && Vector3.Dot(there, ColonySites.UpAt(body, db.Site.LatitudeDeg, db.Site.LongitudeDeg, then)) > radius)
                        return then;
                }
        return (closes > at ? closes : at) + LookAgain;
    }

    /// <summary>The time has come that was worked out for a supporting ship: it opens fire, goes on, or waits for its next pass.</summary>
    internal static void Look(Entity ship, DateTime at)
    {
        if (!ship.IsValid || !ship.TryGetDataBlob<BattleSupportDB>(out var support) || support.NextLook != at)
            return;
        support.NextLook = null;
        var found = ship.Manager.TryGetEntityById(support.BattleId, out var battle) && battle.IsValid && battle.TryGetDataBlob<GroundBattleDB>(out _) ? battle : null;
        if (found == null || found.Need<GroundBattleDB>().Battle.Over)
        {
            Cease(ship, found);
            ship.RemoveDataBlob<BattleSupportDB>();
            return;
        }
        GroundArmies.RefreshPositions(ship.Manager, at);
        if (ship.HasDataBlob<OrbitDB>())
            OrbitProcessor.ProcessEntity(ship, at);
        bool inArc = found.Need<GroundBattleDB>().Battle.WindowOpen && GroundStrike.TryGetGeometry(ship, found, out _);
        if (inArc)
            Open(ship, found);
        else
            Cease(ship, found);
        Plan(ship, support, inArc ? at + LookAgain : NextPass(ship, found, at));
    }

    static void Plan(Entity ship, BattleSupportDB support, DateTime at)
    {
        support.NextLook = at;
        ship.Manager.ManagerSubpulses.AddEntityInterupt(at, nameof(BattleSupportProcessor), ship);
    }

    /// <summary>Sets a ship to support a battle from now on, or, with none, to leave the one it supports alone.</summary>
    internal static void Support(Entity ship, Entity? battle, AttackProfile profile = AttackProfile.Direct)
    {
        if (ship.TryGetDataBlob<BattleSupportDB>(out var before))
        {
            Cease(ship, ship.Manager.TryGetEntityById(before.BattleId, out var other) ? other : null);
            ship.RemoveDataBlob<BattleSupportDB>();
        }
        if (battle == null)
            return;
        var support = new BattleSupportDB { BattleId = battle.Id, Profile = profile };
        ship.SetDataBlob(support);
        Plan(ship, support, ship.Manager.ManagerSubpulses.NextSafeInterruptTime.AddSeconds(1));
    }
}

/// <summary>A ship with orders to support a ground battle: it fires its guns and missiles there whenever it passes over in a window.</summary>
public class BattleSupportDB : BaseDataBlob
{
    [JsonProperty] public int BattleId { get; internal set; } = -1;
    /// <summary>What its missiles are aimed at.</summary>
    [JsonProperty] public AttackProfile Profile { get; internal set; }
    /// <summary>When it next opens fire or looks whether it still can. An interrupt of any other time is out of date.</summary>
    [JsonProperty] internal DateTime? NextLook { get; set; }

    public BattleSupportDB() { }

    public override object Clone() => new BattleSupportDB { BattleId = BattleId, Profile = Profile, NextLook = NextLook };
}

public class BattleSupportProcessor : IInstanceProcessor
{
    internal override void ProcessEntity(Entity entity, DateTime atDateTime) => BattleStrikes.Look(entity, atDateTime);
}

/// <summary>
/// Orders a ship, or every ship of a fleet, to support a ground battle from orbit until it is over. They must be in a low orbit of the
/// battle's body by themselves, and fire when they pass over. With no battle they stop.
/// </summary>
public class SupportBattleOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;
    public override bool IsBlocking => false;
    public override string Name => "Support Ground Battle";
    public override string Details => _battle == null ? "stop" : _battle.DebuggerDisplay;

    [JsonIgnore] Entity _factionEntity = null!;
    [JsonIgnore] Entity? _battle;
    internal override Entity EntityCommanding => _entityCommanding;

    [JsonProperty] public int BattleId { get; set; } = -1;
    [JsonProperty] public AttackProfile Profile { get; set; }

    public static bool CreateCommand(Game game, int factionId, int fleetOrShipId, int battleId, AttackProfile profile = AttackProfile.Direct)
        => game.OrderHandler.HandleOrder(new SupportBattleOrder
        {
            RequestingFactionGuid = factionId, EntityCommandingGuid = fleetOrShipId, CreatedDate = game.TimePulse.GameGlobalDateTime, BattleId = battleId, Profile = profile, UseActionLanes = false,
        });

    /// <summary>The ships of a fleet and of the fleets in it.</summary>
    static IEnumerable<Entity> Ships(Entity entity)
        => entity.TryGetDataBlob<FleetDB>(out var fleet) ? fleet.Children.SelectMany(Ships) : new[] { entity };

    internal override void Execute(DateTime atDateTime)
    {
        if (IsRunning)
            return;
        foreach (var ship in Ships(_entityCommanding).Where(s => s.IsValid && (_battle == null || s.Manager == _battle.Manager && BattleStrikes.CanSupport(s))).ToList())
            BattleStrikes.Support(ship, _battle, Profile);
        Succeed();
    }

    internal override bool IsValidCommand(Game game)
    {
        if (!CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
            return false;
        if (BattleId < 0)
            return true;
        if (!game.GlobalManager.TryGetGlobalEntityById(BattleId, out var battle) || !battle.TryGetDataBlob<GroundBattleDB>(out var db) || db.Battle.Over
            || GroundArmies.SideOf(game, db, RequestingFactionGuid) == null)
            return false;
        _battle = battle;
        return Ships(_entityCommanding).Any(s => s.IsValid && s.Manager == battle.Manager && BattleStrikes.CanSupport(s));
    }

    public override EntityAction Clone() => throw new NotImplementedException();
}
