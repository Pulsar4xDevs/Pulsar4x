using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Galaxy;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Turns a missile detonation into <see cref="DamageEvent"/>s on the target and resolves them through
    /// <see cref="Game.Damage"/>, as <see cref="BeamWeaponProcessor"/> does for a beam. Then publishes one game event:
    /// destroyed, hit, or missed when nothing reached the ship.
    /// </summary>
    public sealed class DamageMissileImpactSink : IMissileImpactSink
    {
        readonly Game _game;

        public DamageMissileImpactSink(Game game)
        {
            _game = game;
        }

        public void OnMissileDetonation(MissileDetonationResult result)
        {
            Entity? attacker = _game.GlobalManager.TryGetGlobalEntityById(result.LaunchedByEntityId, out var launcher) && launcher.IsValid
                ? launcher
                : null;

            bool found = _game.GlobalManager.TryGetGlobalEntityById(result.TargetEntityId, out var target) && target.IsValid;

            // An interceptor's burst at a missile salvo: no ship, no damage engine.
            if (found && target.HasDataBlob<MissileGuidanceDB>() && !target.HasDataBlob<ShipInfoDB>())
            {
                Intercept(result, target);
                return;
            }

            if (found && GroundStrike.IsGroundTarget(target))
            {
                OnGround(result, target, attacker);
                return;
            }

            if (found)
            {
                double targetRadius = target.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0;
                var facing = ShipFacing.GetFacing(target, result.DetonationTime);
                var events = ToDamageEvents(result, facing, targetRadius);
                var applied = events.Count > 0 ? _game.Damage.ResolveAndApply(target, events, attacker, Source(result)) : null;
                Publish(result, target, applied, true);
                Report(result, target, applied, true);
            }

            // Laser rods aimed at other ships near the burst.
            var others = new List<int>();
            foreach (var rod in result.LaserRods)
            {
                if (rod.TargetEntityId != result.TargetEntityId && !others.Contains(rod.TargetEntityId))
                    others.Add(rod.TargetEntityId);
            }
            foreach (int id in others)
            {
                if (!_game.GlobalManager.TryGetGlobalEntityById(id, out var other) || !other.IsValid)
                    continue;
                var facing = ShipFacing.GetFacing(other, result.DetonationTime);
                var events = LaserEvents(result, id, facing);
                var applied = events.Count > 0 ? _game.Damage.ResolveAndApply(other, events, attacker, Source(result)) : null;
                Publish(result, other, applied, false);
                Report(result, other, applied, false);
            }
        }

        /// <summary>
        /// Resolves the burst against the target salvo with <see cref="MissileInterceptResolver"/>, takes the kills off its
        /// count, and tells both launchers. A salvo with none left is destroyed.
        /// </summary>
        void Intercept(MissileDetonationResult result, Entity target)
        {
            if (!target.TryGetDataBlob<MissileGuidanceDB>(out var guidance)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            int count = target.TryGetDataBlob<ProjectileInfoDB>(out var info) ? Math.Max(1, info.Count) : 1;
            double mass = target.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.MassTotal : 0;
            double hitsToKill = 0;
            if (target.TryGetDataBlob<ComponentInstancesDB>(out var parts))
            {
                foreach (var part in parts.AllComponents.Values)
                    hitsToKill += part.Design.DestructionPercent;
            }

            double toughness = MissileInterceptResolver.Toughness_J(mass, hitsToKill);
            var outcome = MissileInterceptResolver.Resolve(result, count, guidance.BodyRadius_m, guidance.BodyLength_m, toughness,
                out var energy, out var struck);

            // Each struck member's own hits through the damage engine, as many as a pass may (MissileDamage); the rest, and every
            // member through the simple model, by the energy rule.
            Entity? interceptorOwner = _game.GlobalManager.TryGetGlobalEntityById(result.LaunchedByEntityId, out var launchedBy) && launchedBy.IsValid ? launchedBy : null;
            int kills = 0, detailed = 0;
            var facing = MissileDamage.FacingOf(target);
            for (int k = 0; k < count; k++)
            {
                if (struck[k].Count == 0)
                    continue;
                if (detailed < MissileDamage.DetailedHitsPerPass)
                {
                    var events = struck[k].Select(i => (DamageEvent)MissileDamage.AimedAt(i, facing, "interceptor")).ToList();
                    var hit = MissileDamage.Resolve(target, events, interceptorOwner, "an interceptor", SeedTree.Derive(result.Seed, "intercept-member", k));
                    if (hit.Detailed)
                    {
                        detailed++;
                        if (MissileDamage.Apply(target, hit, count - kills))
                            kills++;
                        else
                            ShipCombatLog.NoteMissileReport(target, $"struck by an interceptor's burst: {hit.Describe()}.", result.DetonationTime);
                        continue;
                    }
                }
                if (energy[k] >= toughness)
                    kills++;
            }
            outcome = outcome with { Kills = kills, Left = count - kills };

            // A miss is the interceptor's report to its launcher; a kill is logged as a shoot-down by the launcher
            // (its log and its faction's event log).
            if (_game.GlobalManager.TryGetGlobalEntityById(result.MissileEntityId, out var interceptor) && interceptor.IsValid)
            {
                if (outcome.Kills == 0)
                {
                    string name = ShipCombatLog.TargetNameForLauncher(interceptor, target);
                    ShipCombatLog.NoteMissileReport(interceptor, $"detonated {result.MissDistance_m:0.#} m from {name}, no kill.", result.DetonationTime);
                }
                else if (_game.GlobalManager.TryGetGlobalEntityById(result.LaunchedByEntityId, out var defender) && defender.IsValid)
                {
                    string weapon = interceptor.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var interceptorName)
                        ? "interceptor " + interceptorName.GetName(defender.FactionOwnerID)
                        : "an interceptor";
                    ShipCombatLog.NoteShotDown(defender, weapon, target, outcome.Kills, outcome.Left, result.DetonationTime);
                }
            }

            if (outcome.Kills == 0)
                return;
            string by = _game.GlobalManager.TryGetGlobalEntityById(result.LaunchedByEntityId, out var launcher) && launcher.IsValid
                ? "an interceptor from " + ShipCombatLog.TargetNameForLauncher(target, launcher)
                : "an interceptor";
            if (outcome.Left <= 0)
            {
                ShipCombatLog.NoteMissileReport(target, $"intercepted by {by}.", result.DetonationTime);
                target.Destroy();
                return;
            }
            if (info != null)
                info.Count = outcome.Left;
            ShipCombatLog.NoteMissileReport(target, $"{outcome.Kills} intercepted by {by}, {outcome.Left} still flying.", result.DetonationTime);
        }

        /// <summary>
        /// A detonation at a colony (see <see cref="GroundStrike"/>): <see cref="GroundEvents"/> on the ground round it, each
        /// landing where <see cref="GroundStrike.Land"/> rolls (missiles strike the whole colony), and the missile reports back.
        /// </summary>
        void OnGround(MissileDetonationResult result, Entity colony, Entity? attacker)
        {
            var approach = ApproachOf(result, colony);
            var events = GroundEvents(result, approach.MissileFall);
            // A ground attack missile comes down where its guidance brought it: on the aimed slot, spread by its final miss and its
            // suite's accuracy (GroundAttackGuidance.AccuracyM).
            string? aim = null;
            double sigma = 0;
            if (_game.GlobalManager.TryGetGlobalEntityById(result.MissileEntityId, out var flown) && flown.IsValid
                && flown.TryGetDataBlob<MissileGuidanceDB>(out var g) && g.GroundAttack)
                (aim, sigma) = (g.AimSlotId, GroundAttackGuidance.SpreadM(g.GroundMissM, g.GroundAccuracyM));
            if (GroundStrike.IsBattle(colony))
            {
                if (flown == null || !flown.IsValid)
                    return;
                string weapon = MissileDamage.DesignOf(flown)?.Name ?? "missile";
                var profile = flown.TryGetDataBlob<MissileGuidanceDB>(out var aimed) ? aimed.BattleProfile : default;
                GroundCombat.BattleStrikes.LandMissiles(colony, flown.FactionOwnerID, weapon, events, Math.Max(1, result.MissileCount), sigma, profile, approach, result.DetonationTime);
                ShipCombatLog.NoteMissileReport(flown, $"came down on {ShipCombatLog.TargetNameForLauncher(flown, colony)}{Landing(approach.MissileFall)}{(events.Count == 0 ? ", nothing reached the ground" : "")}.", result.DetonationTime);
                return;
            }
            ColonyStrikeOutcome? outcome = events.Count > 0
                ? GroundStrike.Land(colony, events, aim, sigma, attacker, Source(result), result.DetonationTime, approach)
                : null;
            if (!_game.GlobalManager.TryGetGlobalEntityById(result.MissileEntityId, out var missile) || !missile.IsValid)
                return;
            string name = ShipCombatLog.TargetNameForLauncher(missile, colony);
            string text = outcome == null
                ? $"detonated ({result.Trigger}) over {name}, nothing reached the ground."
                : $"struck {name} ({result.Trigger}){Landing(approach.MissileFall)}: {outcome.InstallationsDamaged} installations damaged, {outcome.InstallationsDestroyed} destroyed, {outcome.Casualties} killed.";
            ShipCombatLog.NoteMissileReport(missile, text, result.DetonationTime);
        }

        /// <summary>
        /// How the missile came down on <paramref name="colony"/> (docs/plans/colony-impact.md §4.4, §4.5): its angle and side from
        /// its velocity relative to the colony, and its fall through the body's air (<see cref="MissileEntry"/>, from the missile's
        /// own components, mass and fuel left; fuel left brakes it while it is faster than its design brakes to). Its hits are marked as
        /// already through the air.
        /// </summary>
        GroundApproach ApproachOf(MissileDetonationResult result, Entity colony)
        {
            var body = GroundStrike.BodyOf(colony);
            var v = result.RelativeVelocity_ms;
            var up = new Vec3d(0, 0, 1);
            if (body != null && body.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var bodyPos) && colony.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var colonyPos))
            {
                var d = colonyPos.AbsolutePosition - bodyPos.AbsolutePosition;
                if (d.Length() > 0)
                    up = new Vec3d(d.X, d.Y, d.Z).Normalized();
            }
            var patch = Pulsar4X.Colonies.Impact.ColonySurfacePatch.At(body?.Id ?? -1, "", 1, 1, up);
            var (angle, from) = patch.Incoming(new Vec3d(v.X, v.Y, v.Z));
            var approach = new GroundApproach(from, angle) { CameThroughTheAir = true, MissileSpeedMs = v.Length() };
            var air = Pulsar4X.Colonies.Impact.EntryAir.Of(body);
            if (air == null || !_game.GlobalManager.TryGetGlobalEntityById(result.MissileEntityId, out var missile) || !missile.IsValid
                || !missile.TryGetDataBlob<ComponentInstancesDB>(out var parts) || !missile.TryGetDataBlob<MissileGuidanceDB>(out var guidance))
                return approach;
            // A salvo's mass and fuel are one missile's (MissileProcessor.CreateMissile, NewtonianMovementProcessor).
            if (!missile.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double mass = massVolumeDB.MassTotal;
            double fuel = 0, thrust = 0, exhaust = 0;
            if (missile.TryGetDataBlob<Pulsar4X.Movement.NewtonThrustAbilityDB>(out var motor))
            {
                fuel = motor.TotalFuel_kg;
                thrust = motor.ThrustInNewtons;
                exhaust = motor.ExhaustVelocity;
            }
            // Its casing from its design, armour and all (MissileEntry.CasingOf); from its parts alone when the design is gone.
            var design = MissileDamage.DesignOf(missile);
            var casing = design != null ? MissileEntry.CasingOf(design, _game.StartingGameData) : null;
            // The fuel left brakes on in the air only while it comes in faster than its design brakes to. A missile that does not brake
            // coasts down. Once a casing-safe brake has done its work, the fuel left holds its speed through the air as fast as its
            // casing allows (GroundAttackGuidance.AirFall), so it does not reach the ground at its terminal speed.
            var components = parts.DesignsAndComponentCount.Select(kv => (kv.Key, kv.Value)).ToList();
            if (design != null && body != null && guidance.GroundAttack && !(v.Length() > GroundAttackGuidance.BrakeToMsFor(design, body, _game.StartingGameData)))
            {
                if (ElectronicsSuite.Of(design.Components)?.Brake == Pulsar4X.DataStructures.GroundAttackBrake.CasingSafe)
                    return approach with
                    {
                        MissileFall = GroundAttackGuidance.AirFall(air, components, _game.StartingGameData, 2 * guidance.BodyRadius_m, mass, fuel, thrust, exhaust,
                            v.Length(), angle, casing ?? MissileEntry.CasingOf(components, _game.StartingGameData)),
                    };
                thrust = 0;
            }
            var fall = MissileEntry.Run(air, components, _game.StartingGameData, 2 * guidance.BodyRadius_m,
                mass, fuel, thrust, exhaust, v.Length(), angle, casing, retro: true);
            return approach with { MissileFall = fall };
        }

        /// <summary>
        /// A detonation's hits on the ground, in the strike-site frame, for every missile in the salvo: the body,
        /// penetrators and jets coming straight down at the missile's speed, each blast at its height over the ground (0 on
        /// contact), half of the fragments (the rest fly up and out) merged into a few hits, and the laser rods aimed at the colony.
        /// With its <paramref name="fall"/> through the air (<see cref="MissileEntry"/>): a missile whose casing held has its body
        /// and penetrators slowed as the air slowed it. One whose casing failed in the air has its warhead go off there: its
        /// blasts at that height (none when higher than their radius), and no body, penetrator, jet or fragment reaches the ground.
        /// </summary>
        public static List<DamageEvent> GroundEvents(MissileDetonationResult result, MissileEntryOutcome? fall = null)
        {
            string source = result.LaunchedByEntityId.ToString();
            double height = result.Trigger == MissileDetonationTrigger.Contact ? 0 : Math.Max(0, result.MissDistance_m - GroundStrike.MissileFuzeRadiusM);
            bool failed = fall != null && !fall.Survives;
            if (failed)
                height = fall!.FailAltitudeM;
            double slowed = fall != null && fall.Survives && fall.Fall.EntrySpeedMs > 0 ? fall.Fall.EndSpeedMs / fall.Fall.EntrySpeedMs : 1;
            var one = new List<DamageEvent>();
            KineticHit Down(MissileKineticImpact p, double scale = 1)
            {
                string? material = p.Source is MissileKineticSource.ShapedJet or MissileKineticSource.EfpSlug ? MissileImpactBuilder.LinerMaterialKey : null;
                var burst = p.InternalBurst;
                return GroundStrike.KineticRound(p.Mass_kg, p.RelativeVelocity_ms.Length() * scale, 0, material, p.Radius_m, source) with
                {
                    InternalBurst = burst == null ? null
                        : new InternalBurstSpec(burst.Energy_J, burst.FuzeDelay_s, burst.FragmentCount, burst.FragmentMass_kg, burst.FragmentSpeed_ms),
                };
            }
            if (result.Body != null && !failed)
                one.Add(Down(result.Body, slowed));
            foreach (var blast in result.Blasts)
            {
                bool contact = blast.IsContact && !failed;
                if (!contact && height > blast.Radius_m)
                    continue;
                one.Add(GroundStrike.Blast(blast.Energy_J, height, contact, blast.PadRadius_m, source));
            }
            if (!failed)
            {
                foreach (var jet in result.ShapedJets)
                    one.Add(Down(jet));
                foreach (var penetrator in result.Penetrators)
                    one.Add(Down(penetrator, slowed));
            }
            foreach (var rod in result.LaserRods)
            {
                if (rod.TargetEntityId == result.TargetEntityId && rod.EmittedEnergy_J > 0)
                    one.Add(GroundStrike.BeamPulse(rod.EmittedEnergy_J, rod.Wavelength_nm, rod.SpotRadius_m, source));
            }

            int missiles = Math.Max(1, result.MissileCount);
            var all = new List<DamageEvent>(one.Count * missiles + MaxFragmentHitsPerTarget);
            for (int i = 0; i < missiles; i++)
                all.AddRange(one);
            var down = failed ? new List<(MissileKineticImpact, int)>() : result.Fragments.Select(f => (f, Math.Max(1, f.Count * missiles / 2))).ToList();
            foreach (var merged in MergeFragmentHits(down, MaxFragmentHitsPerTarget))
                all.Add(Down(merged));
            return all;
        }

        /// <summary>" at 612 m/s" when the missile came down through the air with its casing whole, else "".</summary>
        static string Landing(MissileEntryOutcome? fall) => fall != null && fall.Survives ? $" at {fall.Fall.EndSpeedMs:0} m/s" : "";

        /// <summary>What hit the ship, as its own log names it.</summary>
        static string Source(MissileDetonationResult result) => result.MissileCount > 1 ? "missiles" : "a missile";

        /// <summary>The missile tells the ship that launched it what the burst did to <paramref name="target"/>.</summary>
        void Report(MissileDetonationResult result, Entity target, DamageApplication? applied, bool isTheTarget)
        {
            if (!_game.GlobalManager.TryGetGlobalEntityById(result.MissileEntityId, out var missile) || !missile.IsValid)
                return;
            string? outcome = ShipCombatLog.DetonationOutcome(ShipCombatLog.TargetNameForLauncher(missile, target),
                result.Trigger.ToString(), result.MissDistance_m, applied, isTheTarget);
            if (outcome != null)
                ShipCombatLog.NoteMissileReport(missile, outcome, result.DetonationTime);
        }

        void Publish(MissileDetonationResult result, Entity target, DamageApplication? applied, bool isTheTarget)
        {
            EventType type;
            string message;
            if (applied != null && applied.ShipDestroyed)
            {
                type = EventType.TargetDestroyed;
                message = "Target has been destroyed";
            }
            else if (applied != null && applied.ComponentsDamaged > 0)
            {
                type = EventType.TargetHit;
                message = $"Missile hit ({result.Trigger}): {applied.ComponentsDamaged} components damaged, {applied.ComponentsDestroyed} destroyed";
            }
            else if (isTheTarget)
            {
                type = EventType.TargetMissed;
                message = $"Missile detonated ({result.Trigger}) {result.MissDistance_m:0.#} m from target, no damage";
            }
            else
            {
                return; // a bystander that took nothing is not news
            }

            _game.Events.Publish(
                Event.Create(
                    type,
                    result.DetonationTime,
                    message,
                    result.FactionId,
                    result.SystemId,
                    target.Id,
                    new List<int> { result.FactionId, target.FactionOwnerID },
                    target.FactionOwnerID));
        }

        /// <summary>
        /// The hits a detonation puts on a target of radius <paramref name="targetRadius_m"/>, in the ship frame of
        /// <paramref name="facing"/>, for every missile in the salvo:
        /// the body on a contact burst; each blast whose reach (<see cref="MissileBlastImpact.Radius_m"/>) gets to the
        /// hull, with the standoff from the burst to the hull; and one <see cref="KineticHit"/> per fragment or jet
        /// whose straight line from the burst passes through the target sphere. Fragments that miss are left out:
        /// an engine re-aims a line that misses the ship, so it must only get the ones that hit.
        /// </summary>
        public static List<DamageEvent> ToDamageEvents(MissileDetonationResult result, ShipFacing facing, double targetRadius_m)
        {
            var one = new List<DamageEvent>();
            string source = result.LaunchedByEntityId.ToString();
            Vector3 offset = result.DetonationOffset_m;

            if (result.Body != null)
                one.Add(Kinetic(result.Body, facing, offset, source));

            double standoff = Math.Max(0, offset.Length() - targetRadius_m);
            foreach (var blast in result.Blasts)
            {
                Vector3 toCentre = offset.Length() > 0 ? -offset : result.RelativeVelocity_ms;
                if (blast.IsContact)
                {
                    one.Add(new BlastHit(Geometry(facing, offset, toCentre), blast.Energy_J, 0, source) { IsContact = true, PadRadiusM = blast.PadRadius_m });
                    continue;
                }
                if (standoff > blast.Radius_m)
                    continue;
                one.Add(new BlastHit(Geometry(facing, offset, toCentre), blast.Energy_J, standoff, source));
            }

            foreach (var jet in result.ShapedJets)
                AddIfItHits(one, jet, facing, offset, targetRadius_m, source);
            // A penetrator carries its filler: the engine that resolves the hit resolves the burst, so no blast is added for it.
            foreach (var penetrator in result.Penetrators)
                AddIfItHits(one, penetrator, facing, offset, targetRadius_m, source);
            AddLaserRods(one, result, result.TargetEntityId, facing);

            int missiles = Math.Max(1, result.MissileCount);
            var all = new List<DamageEvent>(one.Count * missiles + MaxFragmentHitsPerTarget);
            for (int i = 0; i < missiles; i++)
                all.AddRange(one);

            // Fragments of the whole salvo that reach the hull, merged into a few heavier hits.
            var fragmentHits = new List<(MissileKineticImpact impact, int count)>();
            foreach (var projectile in result.Fragments)
            {
                if (LineHitsSphere(offset, projectile.RelativeVelocity_ms, targetRadius_m))
                    fragmentHits.Add((projectile, projectile.Count * missiles));
            }
            foreach (var merged in MergeFragmentHits(fragmentHits, MaxFragmentHitsPerTarget))
                all.Add(Kinetic(merged, facing, offset, source));
            return all;
        }

        /// <summary>Most fragment hits one detonation puts on one ship; more are merged (see <see cref="MergeFragmentHits"/>).</summary>
        public const int MaxFragmentHitsPerTarget = 16;

        /// <summary>
        /// The fragments in <paramref name="hits"/> (each entry standing for <c>count</c> fragments) as at most
        /// <paramref name="maxHits"/> hits. With no more fragments than that, one hit per fragment, as they are.
        /// Otherwise the fragments, in the order given (the builder's seeded order, so the same burst always groups the
        /// same way), are split into <paramref name="maxHits"/> runs of as near equal a number as can be, and each run
        /// becomes one fragment of the run's total mass moving at its momentum-weighted mean velocity: total mass and
        /// momentum are kept. A merged fragment is a round steel ball of its mass (<see cref="MissileImpactBuilder.FragmentRadius_m"/>).
        /// </summary>
        public static List<MissileKineticImpact> MergeFragmentHits(IReadOnlyList<(MissileKineticImpact impact, int count)> hits, int maxHits)
        {
            var merged = new List<MissileKineticImpact>();
            long total = 0;
            foreach (var (_, count) in hits)
                total += Math.Max(0, count);
            if (total == 0 || maxHits < 1)
                return merged;

            if (total <= maxHits)
            {
                foreach (var (impact, count) in hits)
                {
                    for (int i = 0; i < count; i++)
                        merged.Add(impact);
                }
                return merged;
            }

            int entry = 0;
            long leftInEntry = Math.Max(0, hits[0].count);
            for (int g = 0; g < maxHits; g++)
            {
                long take = total * (g + 1) / maxHits - total * g / maxHits;
                double mass = 0;
                Vector3 momentum = Vector3.Zero;
                while (leftInEntry == 0)
                {
                    entry++;
                    leftInEntry = Math.Max(0, hits[entry].count);
                }
                var first = hits[entry].impact;
                while (take > 0)
                {
                    while (leftInEntry == 0)
                    {
                        entry++;
                        leftInEntry = Math.Max(0, hits[entry].count);
                    }
                    long n = Math.Min(take, leftInEntry);
                    var impact = hits[entry].impact;
                    mass += impact.Mass_kg * n;
                    momentum += impact.RelativeVelocity_ms * (impact.Mass_kg * n);
                    take -= n;
                    leftInEntry -= n;
                }

                Vector3 velocity = mass > 0 ? momentum / mass : first.RelativeVelocity_ms;
                double radius = MissileImpactBuilder.FragmentRadius_m(mass);
                merged.Add(new MissileKineticImpact
                {
                    Source = MissileKineticSource.Fragment,
                    Mass_kg = mass,
                    Count = 1,
                    Radius_m = radius,
                    Length_m = 2 * radius,
                    RelativeVelocity_ms = velocity,
                    ImpactPoint_m = first.ImpactPoint_m,
                    Direction = MissileGuidance.Facing(Vector3.Zero, velocity, first.Direction),
                });
            }
            return merged;
        }

        /// <summary>
        /// The laser rods of a detonation aimed at ship <paramref name="targetEntityId"/>, as one <see cref="BeamHit"/>
        /// each in that ship's frame, for every missile in the salvo. Used for ships other than the target; the
        /// target's rods are part of <see cref="ToDamageEvents"/>.
        /// </summary>
        public static List<DamageEvent> LaserEvents(MissileDetonationResult result, int targetEntityId, ShipFacing facing)
        {
            var one = new List<DamageEvent>();
            AddLaserRods(one, result, targetEntityId, facing);
            var all = new List<DamageEvent>(one.Count * Math.Max(1, result.MissileCount));
            for (int i = 0; i < Math.Max(1, result.MissileCount); i++)
                all.AddRange(one);
            return all;
        }

        /// <summary>
        /// A rod is a beam along the line from the burst to the ship's centre, like a <see cref="BeamWeaponProcessor"/>
        /// hit, with the energy that lands and the spot cut to the ship's size.
        /// </summary>
        static void AddLaserRods(List<DamageEvent> events, MissileDetonationResult result, int targetEntityId, ShipFacing facing)
        {
            string source = result.LaunchedByEntityId.ToString();
            foreach (var rod in result.LaserRods)
            {
                if (rod.TargetEntityId != targetEntityId || rod.Energy_J <= 0)
                    continue;
                double radius = Math.Max(0, rod.Offset_m.Length() - rod.Standoff_m);
                events.Add(new BeamHit(
                    facing.ImpactFrom(rod.Direction),
                    rod.Energy_J,
                    rod.Duration_s,
                    rod.Wavelength_nm,
                    Math.Min(rod.SpotRadius_m, radius > 0 ? radius : rod.SpotRadius_m),
                    source));
            }
        }

        /// <summary>
        /// True when a straight line from <paramref name="offset"/> (relative to the target centre) along
        /// <paramref name="travel"/> passes within <paramref name="radius"/> of the centre ahead of it, or starts inside.
        /// </summary>
        public static bool LineHitsSphere(Vector3 offset, Vector3 travel, double radius)
        {
            if (radius <= 0)
                return false;
            if (offset.Length() <= radius)
                return true;
            double speed = travel.Length();
            if (speed <= 0)
                return false;
            Vector3 dir = travel / speed;
            double along = -Vector3.Dot(offset, dir);
            return along > 0 && (offset + dir * along).Length() <= radius;
        }

        static void AddIfItHits(List<DamageEvent> events, MissileKineticImpact projectile, ShipFacing facing, Vector3 offset, double targetRadius_m, string source)
        {
            if (!LineHitsSphere(offset, projectile.RelativeVelocity_ms, targetRadius_m))
                return;
            var hit = Kinetic(projectile, facing, offset, source);
            for (int i = 0; i < projectile.Count; i++)
                events.Add(hit);
        }

        internal static KineticHit Kinetic(MissileKineticImpact projectile, ShipFacing facing, Vector3 offset, string source)
        {
            // The map is 2D, so the line is flattened; the speed keeps its Z so the energy is whole.
            Vector3 v = projectile.RelativeVelocity_ms;
            var velocity = facing.ToShipFrame(v) with { Z = v.Z };
            // A jet or slug is the copper liner; the body and fragments are left to the engine's default projectile.
            string? material = projectile.Source is MissileKineticSource.ShapedJet or MissileKineticSource.EfpSlug
                ? MissileImpactBuilder.LinerMaterialKey
                : null;
            var burst = projectile.InternalBurst;
            return new KineticHit(Geometry(facing, offset, v), projectile.Mass_kg, velocity, material, projectile.Radius_m, source)
            {
                InternalBurst = burst == null ? null
                    : new InternalBurstSpec(burst.Energy_J, burst.FuzeDelay_s, burst.FragmentCount, burst.FragmentMass_kg, burst.FragmentSpeed_ms),
            };
        }

        /// <summary>A line from the burst along <paramref name="travel"/>, ship frame. With no flat direction, a hit aimed at the centre.</summary>
        static ImpactGeometry Geometry(ShipFacing facing, Vector3 offset, Vector3 travel)
        {
            var dir = facing.ToShipFrame(travel).Normalized();
            if (dir == Vec3d.Zero)
                return facing.ImpactFrom(-offset);
            return new ImpactGeometry(null, facing.ToShipFrame(offset), dir);
        }
    }
}
