using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Storage;

namespace Pulsar4X.Weapons;

/// <summary>
/// A kinetic gun: a railgun (electric, one fast slug per shot) or an autocannon (chemical, bursts of slower rounds).
/// Each gun keeps its own <see cref="KineticWeaponState"/>: a magazine reloaded from the ship's cargo, a cycle time
/// between bursts and, for a railgun, a capacitor charged from the ship's power. A fired burst becomes a salvo entity
/// (<see cref="KineticSalvoDB"/>) that flies to the target and lands as <c>KineticHit</c>s through <c>game.Damage</c>.
/// <para>
/// The design also needs a <see cref="GenericWeaponAtb"/> (as every weapon does) so fire control can hold it; give it
/// <c>AtbConstrArgs(1, 1, 1, 1)</c>: it then calls the gun once a second and this class decides what fires.
/// </para>
/// </summary>
public class KineticWeaponAtb : IComponentDesignAttribute, IFireWeaponInstr
{
    /// <summary>The span a railgun charges over in one call, s: the fire control processor runs once a second.</summary>
    public const double ChargeSpanS = 1;

    /// <summary>"Railgun" or "Autocannon"; shown in the UI only.</summary>
    [JsonProperty] public string Kind { get; internal set; } = "Kinetic";

    /// <summary>Resource id of the slug material: its physics profile for the damage engine, and the cargo a reload draws.</summary>
    [JsonProperty] public string MaterialId { get; internal set; } = "stainless-steel";

    [JsonProperty] public double SlugMassKg { get; internal set; }
    [JsonProperty] public double MuzzleVelocityMs { get; internal set; }
    [JsonProperty] public double CaliberM { get; internal set; }

    /// <summary>Rounds per trigger pull.</summary>
    [JsonProperty] public int BurstRounds { get; internal set; } = 1;

    /// <summary>Seconds from one burst to the next.</summary>
    [JsonProperty] public double CycleTimeS { get; internal set; } = 1;

    [JsonProperty] public int MagazineRounds { get; internal set; }

    /// <summary>Seconds to refill an empty magazine from cargo.</summary>
    [JsonProperty] public double ReloadTimeS { get; internal set; }

    /// <summary>One-sigma angular spread of a round, radians.</summary>
    [JsonProperty] public double DispersionRad { get; internal set; }

    /// <summary>Muzzle energy over electrical energy drawn; 0 for a chemical gun, which draws no power.</summary>
    [JsonProperty] public double ChargeEfficiency { get; internal set; }

    /// <summary>The gun does not fire at a target further than this, metres.</summary>
    [JsonProperty] public double MaxRangeM { get; internal set; }

    /// <summary>
    /// Drag coefficient of a slug flying nose first through a planet's air (the template's Drag Coefficient; docs/plans/colony-impact.md
    /// §4.3). 0 for a design from before it: the air then treats the round as a rock (<see cref="Pulsar4X.Colonies.Impact.AtmosphericEntry.DragCoefficient"/>).
    /// </summary>
    [JsonProperty] public double DragCoefficient { get; internal set; }

    public double ProjectileRadiusM => CaliberM / 2;
    public double MuzzleEnergyJ => KineticBallistics.SlugEnergyJ(SlugMassKg, MuzzleVelocityMs);
    public double EnergyPerShotJ => KineticBallistics.ChargeEnergyJ(SlugMassKg, MuzzleVelocityMs, ChargeEfficiency);

    [JsonConstructor]
    public KineticWeaponAtb() { }

    /// <summary>Constructor for the template's <c>AtbConstrArgs</c>. Counts are truncated to whole rounds.</summary>
    /// <param name="dispersionMrad">One-sigma spread, milliradians.</param>
    /// <param name="caliberMm">Slug diameter, millimetres.</param>
    public KineticWeaponAtb(string kind, string materialId, double slugMassKg, double muzzleVelocityMs, double caliberMm,
        double burstRounds, double cycleTimeS, double magazineRounds, double reloadTimeS, double dispersionMrad,
        double chargeEfficiency, double maxRangeM)
    {
        Kind = kind;
        MaterialId = materialId;
        SlugMassKg = slugMassKg;
        MuzzleVelocityMs = muzzleVelocityMs;
        CaliberM = caliberMm / 1000;
        BurstRounds = Math.Max(1, (int)burstRounds);
        CycleTimeS = Math.Max(0, cycleTimeS);
        MagazineRounds = Math.Max(1, (int)magazineRounds);
        ReloadTimeS = Math.Max(0, reloadTimeS);
        DispersionRad = Math.Max(0, dispersionMrad) / 1000;
        ChargeEfficiency = chargeEfficiency;
        MaxRangeM = maxRangeM;
    }

    /// <summary>The template's <c>AtbConstrArgs</c> with the slug's <paramref name="dragCoefficient"/> (nose first, in air).</summary>
    public KineticWeaponAtb(string kind, string materialId, double slugMassKg, double muzzleVelocityMs, double caliberMm,
        double burstRounds, double cycleTimeS, double magazineRounds, double reloadTimeS, double dispersionMrad,
        double chargeEfficiency, double maxRangeM, double dragCoefficient)
        : this(kind, materialId, slugMassKg, muzzleVelocityMs, caliberMm, burstRounds, cycleTimeS, magazineRounds, reloadTimeS,
            dispersionMrad, chargeEfficiency, maxRangeM)
    {
        DragCoefficient = Math.Max(0, dragCoefficient);
    }

    public string WeaponType => Kind;

    public void SetWeaponState(WeaponState state)
    {
        state.WeaponType = WeaponType;
        state.WeaponStats = new (string name, double value, ValueTypeStruct valueType)[]
        {
            ("Max Range:", MaxRangeM, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Distance, ValueTypeStruct.ValueSizes.BaseUnit)),
            ("Slug Mass:", SlugMassKg, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Mass, ValueTypeStruct.ValueSizes.BaseUnit)),
            ("Muzzle Velocity:", MuzzleVelocityMs, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Velocity, ValueTypeStruct.ValueSizes.BaseUnit)),
            ("Rounds Per Burst:", BurstRounds, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Number, ValueTypeStruct.ValueSizes.BaseUnit)),
            ("Magazine:", MagazineRounds, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Number, ValueTypeStruct.ValueSizes.BaseUnit)),
            ("Energy Per Shot:", EnergyPerShotJ, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Power, ValueTypeStruct.ValueSizes.BaseUnit)),
        };
    }

    public bool CanLoadOrdnance(OrdnanceDesign ordnanceDesign) => false;

    /// <summary>Without a gun's state nothing can fire: the magazine and capacitor are per gun.</summary>
    public void FireWeapon(Entity launchingEntity, Entity tgtEntity, int count) { }

    public void FireWeapon(Entity launchingEntity, Entity tgtEntity, int count, WeaponState state)
    {
        if (state.ComponentInstance.TryGetAbilityState<KineticWeaponState>(out var gun))
            TryFire(launchingEntity, tgtEntity, gun, launchingEntity.StarSysDateTime);
    }

    /// <summary>
    /// Fires one burst from <paramref name="gun"/> at <paramref name="target"/> if it can at <paramref name="now"/>, and
    /// returns the rounds fired (0 when it did not). In order: a finished reload is loaded from cargo; an empty magazine
    /// starts a reload; the gun waits out its cycle; a target out of range or out of reach is not shot at; a railgun
    /// charges its capacitor from the ship and waits until it holds the whole burst's energy.
    /// </summary>
    public int TryFire(Entity shooter, Entity target, KineticWeaponState gun, DateTime now)
    {
        if (!gun.ComponentInstance.IsWorking || !target.IsValid)
            return 0;

        if (gun.ReloadDone != DateTime.MinValue && now >= gun.ReloadDone)
        {
            gun.RoundsLoaded += LoadFromCargo(shooter, MagazineRounds - gun.RoundsLoaded);
            gun.ReloadDone = DateTime.MinValue;
        }
        if (gun.RoundsLoaded <= 0)
        {
            if (gun.ReloadDone == DateTime.MinValue)
                gun.ReloadDone = now + TimeSpan.FromSeconds(ReloadTimeS);
            return 0;
        }
        if (now < gun.NextFire)
            return 0;

        var shooterPos = MoveMath.GetAbsolutePosition(shooter);
        var shooterVel = MoveMath.GetAbsoluteFutureVelocity(shooter, now);
        Vector3 slugVelocity, impactVelocity;
        double tof, sigma;
        if (GroundStrike.IsGroundTarget(target))
        {
            // A colony in sight below: fired along the arc that brings the round down on it (GroundStrike.Ballistic); the gun's
            // range is for ships, the ground is too big to miss.
            if (!GroundStrike.TryGetGeometry(shooter, target, out var g))
                return 0;
            // A slow round from orbit may not reach the site from where the ship is (it cannot take off the ship's speed): hold fire.
            var shot = GroundStrike.Ballistic(g, MuzzleVelocityMs);
            if (!shot.ComesDown || shot.MissM > GroundStrike.AimToleranceM)
                return 0;
            tof = shot.TimeOfFlightS;
            impactVelocity = shot.ArrivalVelocity;
            slugVelocity = shooterVel + shot.AimDirection * MuzzleVelocityMs;
            sigma = KineticBallistics.SpreadSigmaM(DispersionRad, MuzzleVelocityMs, tof);
        }
        else
        {
            var targetPos = MoveMath.GetAbsolutePosition(target);
            // A colony's guns reach a ship low enough to strike it (see PlanetaryDefenceProcessor), as a ship's reach the ground.
            if ((targetPos - shooterPos).Length() > MaxRangeM
                && !(GroundStrike.IsGroundTarget(shooter) && GroundStrike.TryGetGeometry(target, shooter, out _)))
                return 0;
            var targetVel = MoveMath.GetAbsoluteFutureVelocity(target, now);
            if (!KineticBallistics.TryIntercept(targetPos - shooterPos, targetVel - shooterVel, MuzzleVelocityMs, out var aim, out tof))
                return 0;
            sigma = KineticBallistics.SpreadSigmaM(DispersionRad, MuzzleVelocityMs, tof, KineticSalvoProcessor.TargetAccelerationMs2(target));
            impactVelocity = KineticBallistics.ImpactVelocity(shooterVel, aim, MuzzleVelocityMs, targetVel);
            slugVelocity = shooterVel + aim * MuzzleVelocityMs;
        }

        int rounds = Math.Min(BurstRounds, gun.RoundsLoaded);
        double need = EnergyPerShotJ * rounds;
        if (gun.CapacitorJ < need)
        {
            double deliveredKJ = ShipPower.DrawEnergy(shooter, (need - gun.CapacitorJ) / 1000, ChargeSpanS, now);
            gun.CapacitorJ = Math.Min(need, gun.CapacitorJ + deliveredKJ * 1000);
            if (gun.CapacitorJ < need * (1 - 1e-9))
                return 0;
        }

        gun.CapacitorJ = Math.Max(0, gun.CapacitorJ - need);
        gun.RoundsLoaded -= rounds;
        gun.RoundsFired += rounds;
        gun.RecoilImpulseNs += KineticBallistics.RecoilImpulseNs(rounds, SlugMassKg, MuzzleVelocityMs);
        gun.NextFire = now + TimeSpan.FromSeconds(CycleTimeS);
        if (gun.RoundsLoaded <= 0)
            gun.ReloadDone = now + TimeSpan.FromSeconds(ReloadTimeS);

        var salvo = KineticSalvoProcessor.FireSalvo(shooter, target, this, rounds, shooterPos, slugVelocity,
            impactVelocity, now + TimeSpan.FromSeconds(tof), sigma, gun.ComponentInstance.Design.Name);
        if (gun.ComponentInstance.TryGetAbilityState(out WeaponState? weaponState))
        {
            if (!salvo.TryGetDataBlob<KineticSalvoDB>(out var kineticSalvoDB)) throw new KeyNotFoundException(nameof(KineticSalvoDB));
            kineticSalvoDB.AimSlotId = GroundStrike.AimOf(weaponState);
        }
        ShipCombatLog.NoteWeaponFired(shooter, target, gun.ComponentInstance.Design.Name, rounds, "round", now);
        return rounds;
    }

    /// <summary>
    /// Takes up to <paramref name="rounds"/> rounds' worth of <see cref="MaterialId"/> from the ship's cargo and returns
    /// the whole rounds it made. Cargo is taken in whole units, rounded up.
    /// </summary>
    public int LoadFromCargo(Entity ship, int rounds)
    {
        if (rounds <= 0 || !ship.TryGetDataBlob<CargoStorageDB>(out var cargo))
            return 0;
        var game = ship.Manager?.Game;
        if (game == null || !game.Factions.TryGetValue(ship.FactionOwnerID, out var faction)
            || !faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.Data?.CargoGoods == null)
            return 0;
        var ammo = info.Data.CargoGoods.GetAny(MaterialId);
        if (ammo == null || !(ammo.MassPerUnit > 0) || !(SlugMassKg > 0))
            return 0;

        long stored = cargo.GetUnitsStored(ammo, false);
        long wanted = (long)Math.Ceiling(rounds * SlugMassKg / ammo.MassPerUnit - 1e-9);
        long units = Math.Min(stored, wanted);
        if (units <= 0)
            return 0;
        double taken = CargoTransferProcessor.RemoveCargoItems(ship, ammo, (int)units);
        return Math.Min(rounds, (int)Math.Floor(taken * ammo.MassPerUnit / SlugMassKg + 1e-9));
    }

    /// <summary>Chance one round hits <paramref name="tgtEntity"/> if fired now; 0 out of range or reach.</summary>
    public float ToHitChance(Entity launchingEntity, Entity tgtEntity)
    {
        // A colony is too big to miss from orbit; which installation a round lands on is rolled at landing.
        if (GroundStrike.IsGroundTarget(tgtEntity))
            return GroundStrike.TryGetGeometry(launchingEntity, tgtEntity, out _) ? 1 : 0;
        var now = launchingEntity.StarSysDateTime;
        var shooterPos = MoveMath.GetAbsolutePosition(launchingEntity);
        var targetPos = MoveMath.GetAbsolutePosition(tgtEntity);
        if ((targetPos - shooterPos).Length() > MaxRangeM)
            return 0;
        var relVel = MoveMath.GetAbsoluteFutureVelocity(tgtEntity, now) - MoveMath.GetAbsoluteFutureVelocity(launchingEntity, now);
        if (!KineticBallistics.TryIntercept(targetPos - shooterPos, relVel, MuzzleVelocityMs, out _, out double tof))
            return 0;
        double sigma = KineticBallistics.SpreadSigmaM(DispersionRad, MuzzleVelocityMs, tof, KineticSalvoProcessor.TargetAccelerationMs2(tgtEntity));
        return (float)KineticBallistics.HitChance(sigma, KineticSalvoProcessor.TargetRadiusM(tgtEntity));
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (!parentEntity.HasDataBlob<FireControlAbilityDB>())
            parentEntity.SetDataBlob(new FireControlAbilityDB());

        if (!componentInstance.HasAblity<WeaponState>())
        {
            var wpnState = new WeaponState(componentInstance, this);
            SetWeaponState(wpnState);
            componentInstance.SetAbilityState<WeaponState>(wpnState);
        }
        if (!componentInstance.HasAblity<KineticWeaponState>())
            componentInstance.SetAbilityState<KineticWeaponState>(new KineticWeaponState(componentInstance, MagazineRounds));
    }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Kinetic Weapon";

    public string AtbDescription()
        => $"{Kind}: {SlugMassKg:0.###} kg {MaterialId} slug at {MuzzleVelocityMs:0} m/s, {BurstRounds} per burst every {CycleTimeS:0.##} s, "
           + $"{MagazineRounds} round magazine.";
}
