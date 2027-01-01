using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    /// <summary>What a hit did to one missile (<see cref="MissileDamage.Classify"/>), the worst first.</summary>
    public enum MissileHitOutcome
    {
        /// <summary>The hit was stopped by the armour or did nothing that matters.</summary>
        NoEffect,
        /// <summary>The fuel tank was holed: some of the fuel is gone, so less range.</summary>
        FuelLeak,
        /// <summary>The warhead was hurt: it goes off with less yield.</summary>
        WarheadDamaged,
        /// <summary>The guidance or the engine was destroyed: it flies on ballistic and misses unless it was already on course.</summary>
        MissionKill,
        /// <summary>The missile is wrecked.</summary>
        Destroyed,
    }

    /// <summary>
    /// One hit on one missile, resolved. <paramref name="Detailed"/> false: the simple model (a hit is a kill), as before missiles were
    /// damage bodies, so every other field is its default.
    /// </summary>
    /// <param name="WarheadYield">Share of the warhead's yield left, 0..1.</param>
    /// <param name="FuelLost">Share of the fuel lost, 0..1.</param>
    /// <param name="ReplaySequence">The Hit Replay record, or -1.</param>
    public sealed record MissileHitResult(MissileHitOutcome Outcome, double WarheadYield, double FuelLost, bool GuidanceLost, bool EngineLost,
        string EngineId, bool Detailed, long ReplaySequence, TimeSpan WallTime)
    {
        /// <summary>The simple model: the hit destroys the missile.</summary>
        public static MissileHitResult Simple(string engineId = SimpleDamageEngine.EngineId, long replay = -1, TimeSpan wall = default)
            => new(MissileHitOutcome.Destroyed, 0, 1, false, false, engineId, false, replay, wall);

        /// <summary>A short line for the logs.</summary>
        public string Describe()
        {
            string what = Outcome switch
            {
                MissileHitOutcome.Destroyed => "destroyed",
                MissileHitOutcome.MissionKill => GuidanceLost && EngineLost ? "guidance and engine lost, ballistic"
                    : GuidanceLost ? "guidance lost, ballistic" : "engine lost, ballistic",
                MissileHitOutcome.WarheadDamaged => $"warhead damaged, {WarheadYield:P0} yield left",
                MissileHitOutcome.FuelLeak => $"fuel tank holed, {FuelLost:P0} of the fuel lost",
                _ => "the hit was stopped",
            };
            if (Outcome is MissileHitOutcome.MissionKill or MissileHitOutcome.FuelLeak && WarheadYield < 1)
                what += $", warhead at {WarheadYield:P0}";
            if (Outcome is MissileHitOutcome.MissionKill or MissileHitOutcome.WarheadDamaged && FuelLost > 0)
                what += $", {FuelLost:P0} fuel lost";
            return what;
        }
    }

    /// <summary>
    /// Hits on missiles through the damage engine chain: each missile is a damage body built from its design
    /// (<see cref="MissileSceneBuilder"/>: its parts in their 3D forms, its fuel, its armour), resolved by the engine the settings pick
    /// for the fight (<see cref="DamageService.EngineIdFor"/>, so <see cref="GameSettings.UseSimpleForOutOfViewNpcCombat"/> holds), with the
    /// gas and fire simulation as <see cref="DamageService.GasOffFor"/> says (<see cref="GameSettings.GasAndFireInNpcOnlyCombat"/>).
    /// <para>The simple model stays the fast path: a hit is a kill. It is used when the engine is not one a missile hit can afford
    /// (<see cref="AffordableEngines"/>: DamageSim3D; "simple" and SandSim are not), when a pass has
    /// spent its budget of detailed hits (<see cref="DetailedHitsPerPass"/>), when the missile's design cannot be found, and when the
    /// engine fails and the service fell back to simple.</para>
    /// <para>What the result means (<see cref="Classify"/>, Pulsar's rules): the missile is destroyed when its warhead is destroyed,
    /// its fuel tank is destroyed while it still holds fuel (a ruptured tank breaks it up), or its parts' mass-weighted health
    /// falls below <see cref="WreckedBelowHealth"/>. Otherwise a destroyed guidance suite or engine is a mission kill (no more
    /// thrust: it flies on ballistic), a damaged warhead goes off with the warhead's mass-weighted health as its share of the
    /// yield, and a damaged tank loses that share of the fuel.</para>
    /// <para>A salvo (<see cref="ProjectileInfoDB.Count"/> above 1) is one entity, so one guidance and one tank: a member that is
    /// destroyed, mission-killed or leaking falls out of the salvo; a member whose warhead was hurt stays, and the salvo's warheads
    /// are scaled by the share of yield left over the salvo. A lone missile keeps every effect.</para>
    /// </summary>
    public static class MissileDamage
    {
        /// <summary>
        /// Detailed hits one pass (a point defence pass, an interception) may resolve; the rest use the simple model. A balance of
        /// cost: DamageSim3D takes 1 to 17 ms per missile hit with the gas off (Debug build; MissileDamageBodyTests), so 6 cost up
        /// to about 0.1 s of a guidance tick.
        /// </summary>
        public const int DetailedHitsPerPass = 6;

        /// <summary>
        /// The engines a missile hit is resolved by; with any other the simple model is used. DamageSim3D takes 4 to 14 ms a hit
        /// with the gas off, 6 to 19 ms with it on; SandSim 50 to 800 ms (it steps the round through every cell it crosses), which a
        /// point defence pass cannot afford.
        /// </summary>
        public static readonly IReadOnlySet<string> AffordableEngines = new HashSet<string> { DamageEngineRegistry.DamageSim3DEngineId };

        /// <summary>The parts' mass-weighted health below which the missile is wrecked.</summary>
        public const double WreckedBelowHealth = 0.5;

        /// <summary>A missile in flight (it has missile guidance and is not a ship).</summary>
        public static bool IsMissile(Entity entity)
            => entity.HasDataBlob<MissileGuidanceDB>() && !entity.HasDataBlob<Ships.ShipInfoDB>();

        /// <summary>
        /// A beam's or a gun's <paramref name="events"/> (the target's frame, as the weapon built them) on one missile of
        /// <paramref name="missile"/>'s salvo, through the damage engine (the simple model: a kill). A member that leaves the salvo is
        /// taken off its count; the last one destroys the entity. The ship log of the missile gets the outcome.
        /// </summary>
        public static DamageApplication ApplyHits(Entity missile, IReadOnlyList<DamageEvent> events, Entity? attacker, string? source)
        {
            int count = missile.TryGetDataBlob<ProjectileInfoDB>(out var info) ? Math.Max(1, info.Count) : 1;
            var at = missile.StarSysDateTime;
            string what = source ?? "weapons fire";
            var hit = Resolve(missile, events, attacker, what, unchecked((ulong)missile.Manager.RNG.NextInt64()));
            bool leaves = Apply(missile, hit, count);
            string by = attacker != null && attacker.IsValid ? $"{what} of {ShipCombatLog.TargetNameForLauncher(missile, attacker)}" : what;
            ShipCombatLog.NoteMissileReport(missile, $"hit by {by}: {(leaves && hit.Outcome != MissileHitOutcome.Destroyed ? "falls out of the salvo, " : "")}{hit.Describe()}.", at);
            bool gone = leaves && count <= 1;
            if (leaves && info != null && count > 1)
                info.Count = count - 1;
            if (gone)
                missile.Destroy();
            return new DamageApplication(DamageResult.Empty(hit.EngineId), hit.Outcome == MissileHitOutcome.NoEffect ? 0 : 1, 0, leaves ? 1 : 0, gone);
        }

        /// <summary>The design a missile entity was built from, or null (an old save, a faction gone).</summary>
        public static OrdnanceDesign? DesignOf(Entity missile)
        {
            if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var guidance) || string.IsNullOrEmpty(guidance.DesignId))
                return null;
            var game = missile.Manager?.Game;
            if (game == null || !game.Factions.TryGetValue(missile.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return null;
            return info.MissileDesigns.TryGetValue(guidance.DesignId, out var design) ? design : null;
        }

        /// <summary>The missile's frame: nose along its facing (<see cref="MissileGuidanceDB.Facing"/>), via <see cref="ShipFacing.GetFacing"/>.</summary>
        public static ShipFacing FacingOf(Entity missile)
            => ShipFacing.GetFacing(missile, missile.Manager != null ? missile.StarSysDateTime : default);

        /// <summary>
        /// A point defence round of <paramref name="mount"/> striking <paramref name="missile"/>, in the missile's frame. The missile is at
        /// <paramref name="fromDefender_m"/> from the mount, moving at <paramref name="velocity_ms"/> relative to it; the round flies out
        /// along that line at the muzzle velocity, so it meets the missile at the muzzle velocity plus the closing speed.
        /// </summary>
        public static KineticHit PointDefenceRound(Entity missile, PointDefenceAtb mount, Vector3 fromDefender_m, Vector3 velocity_ms, string source)
        {
            double range = fromDefender_m.Length();
            Vector3 line = range > 0 ? fromDefender_m / range : velocity_ms.Length() > 0 ? -velocity_ms / velocity_ms.Length() : Vector3.UnitX;
            Vector3 v = line * mount.MuzzleVelocity_ms - velocity_ms;
            var facing = FacingOf(missile);
            // The map is 2D, so the line is flattened; the speed keeps its Z so the energy is whole (as a missile's own hits).
            var velocity = facing.ToShipFrame(v) with { Z = v.Z };
            return new KineticHit(facing.ImpactFrom(v), mount.RoundMass_kg, velocity, mount.RoundMaterialId, mount.RoundCalibre_m / 2, source);
        }

        /// <summary>
        /// <paramref name="impact"/> (a fragment, jet or body from a burst) as a hit aimed at the missile's centre, missile frame: the
        /// burst's line is taken to pass through the member it struck.
        /// </summary>
        public static KineticHit AimedAt(MissileKineticImpact impact, ShipFacing facing, string source)
        {
            var hit = DamageMissileImpactSink.Kinetic(impact, facing, Vector3.Zero, source);
            return hit with { Impact = facing.ImpactFrom(impact.RelativeVelocity_ms) };
        }

        /// <summary>
        /// Resolves <paramref name="events"/> (missile frame, <see cref="FacingOf"/>) on one missile of <paramref name="missile"/>'s salvo.
        /// The simple model when the engine for the fight is "simple", or the design is not known.
        /// </summary>
        public static MissileHitResult Resolve(Entity missile, IReadOnlyList<DamageEvent> events, Entity? attacker, string source, ulong seed)
        {
            var game = missile.Manager.Game;
            var design = DesignOf(missile);
            string engineId = game.Damage.EngineIdFor(missile, attacker);
            if (design == null || !AffordableEngines.Contains(engineId) || events.Count == 0 || game.StartingGameData == null)
                return MissileHitResult.Simple(engineId == SimpleDamageEngine.EngineId ? engineId : SimpleDamageEngine.EngineId);

            double fuel = missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var motor) ? motor.TotalFuel_kg : design.WetMass - design.DryMass;
            var scene = MissileSceneBuilder.Build(design, game.StartingGameData, fuel);
            var names = scene.Modules!.ToDictionary(m => m.SlotId, m => m.Name);
            string from = attacker != null && attacker.IsValid ? " from " + attacker.GetDefaultName() : "";
            bool capture = game.Damage.ShouldCaptureReplay(missile) || (attacker != null && attacker.IsValid && game.Damage.ShouldCaptureReplay(attacker));
            var outcome = game.Damage.ResolveBody(new BodyDamageRequest(scene, new Dictionary<string, float>(), null, events, seed,
                missile.StarSysDateTime, missile.Id, design.Name + (design.ArmorThickness_m > 0 ? $" ({design.Armor.thickness:0.#} mm armour)" : ""),
                missile.FactionOwnerID, capture, $"Hit by {source}{from}",
                slot => names.TryGetValue(slot, out var n) ? n : slot.StartsWith(ShipSceneBuilder.ArmorPrefix, StringComparison.Ordinal) ? "Armour" : slot,
                engineId)
            {
                GasOff = game.Damage.GasOffFor(missile, attacker),
            });
            // The engine failed and the service fell back to simple: the simple model.
            if (outcome.Result.EngineId == SimpleDamageEngine.EngineId || outcome.Result.Status is DamageStatus.Failed or DamageStatus.Cancelled)
                return MissileHitResult.Simple(outcome.Result.EngineId, outcome.ReplaySequence, outcome.WallTime);
            return Classify(scene, outcome.Result) with { ReplaySequence = outcome.ReplaySequence, WallTime = outcome.WallTime };
        }

        /// <summary>What <paramref name="result"/> did to the missile of <paramref name="scene"/> (see the class notes).</summary>
        public static MissileHitResult Classify(ShipScene scene, DamageResult result)
        {
            var health = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var c in result.Components)
                health[c.SlotId] = c.Destroyed ? 0 : Math.Clamp(c.NewHealth, 0, 1);
            double H(string slot) => health.TryGetValue(slot, out double h) ? h : 1;

            var modules = scene.Modules ?? Array.Empty<SceneModule>();
            var warheads = modules.Where(m => m.Role == ModuleRole.Magazine).ToList();
            var parts = modules.Where(m => m.SlotId != MissileSceneBuilder.FuelSlotId).ToList();
            var fuel = modules.FirstOrDefault(m => m.SlotId == MissileSceneBuilder.FuelSlotId);

            static double Weighted(IReadOnlyList<SceneModule> list, Func<string, double> h)
            {
                double mass = list.Sum(m => Math.Max(m.MassKg, 1e-6));
                return mass > 0 ? list.Sum(m => Math.Max(m.MassKg, 1e-6) * h(m.SlotId)) / mass : 1;
            }

            double yield = warheads.Count > 0 ? Weighted(warheads, H) : 1;
            bool warheadGone = warheads.Count > 0 && warheads.All(m => H(m.SlotId) <= 0);
            bool guidanceLost = modules.Any(m => m.Role == ModuleRole.Sensor && H(m.SlotId) <= 0);
            bool engineLost = modules.Any(m => m.Role == ModuleRole.Engine && H(m.SlotId) <= 0);
            double fuelHealth = fuel != null ? H(fuel.SlotId) : 1;
            bool tankRuptured = fuel != null && fuel.MassKg > 0 && fuelHealth <= 0;
            double structure = parts.Count > 0 ? Weighted(parts, H) : 1;

            var outcome = warheadGone || tankRuptured || structure < WreckedBelowHealth ? MissileHitOutcome.Destroyed
                : guidanceLost || engineLost ? MissileHitOutcome.MissionKill
                : yield < 1 ? MissileHitOutcome.WarheadDamaged
                : fuelHealth < 1 ? MissileHitOutcome.FuelLeak
                : MissileHitOutcome.NoEffect;
            return new MissileHitResult(outcome, yield, 1 - fuelHealth, guidanceLost, engineLost, result.EngineId, true, -1, TimeSpan.Zero);
        }

        /// <summary>
        /// Applies <paramref name="hit"/> to one missile of <paramref name="missile"/>'s salvo of <paramref name="count"/>. True when that
        /// missile leaves the salvo (destroyed, or a member of a larger salvo mission-killed or leaking, see the class notes); the caller
        /// takes it off the count. Otherwise the effects are on the entity: a lone missile's engine and guidance, fuel and warhead, a
        /// salvo's warheads scaled by the yield it lost.
        /// </summary>
        public static bool Apply(Entity missile, MissileHitResult hit, int count)
        {
            if (hit.Outcome == MissileHitOutcome.Destroyed)
                return true;
            if (hit.Outcome == MissileHitOutcome.NoEffect)
                return false;
            if (count > 1 && (hit.Outcome == MissileHitOutcome.MissionKill || hit.FuelLost > 0))
                return true;

            if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var guidance)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            if (hit.WarheadYield < 1)
            {
                double share = count > 1 ? (count - 1 + hit.WarheadYield) / count : hit.WarheadYield;
                guidance.Warheads = guidance.Warheads.Select(w => w.WithYieldScaled(share)).ToList();
            }
            if (count > 1)
                return false;

            if (missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var motor) && missile.TryGetDataBlob<MassVolumeDB>(out var mass))
            {
                if (hit.FuelLost > 0)
                {
                    double lost = motor.TotalFuel_kg * Math.Clamp(hit.FuelLost, 0, 1);
                    double total = Math.Max(0, mass.MassTotal - lost);
                    mass.SetMassTotal(total);
                    motor.SetFuel(motor.TotalFuel_kg - lost, total);
                }
                if (hit.EngineLost || hit.GuidanceLost)
                {
                    // No more burns: the propellant stays aboard, nothing can burn it.
                    motor.SetFuel(0, mass.MassTotal);
                    if (missile.TryGetDataBlob<NewtonMoveDB>(out var move))
                        move.ManuverDeltaV = Vector3.Zero;
                }
            }
            if (hit.GuidanceLost)
            {
                guidance.ParentLink = false;
                guidance.Seeker = null;
                guidance.ActiveSeeker = false;
            }
            return false;
        }
    }
}
